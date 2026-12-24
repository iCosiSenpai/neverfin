/*
 * NeverFin's page. Jellyfin loads this file as a module and calls its default export with the page.
 * Every text that comes from outside goes through textContent, never through HTML.
 */

const REPOSITORY = 'https://github.com/iCosiSenpai/neverfin';

let texts = {};

/** Text by key, with its {placeholders} filled. */
function t(key, values = {}) {
  return (texts[key] ?? key).replace(/\{(\w+)\}/g, (whole, name) => values[name] ?? whole);
}

/** Creates an element: h('p', { class: 'x', onclick: f }, 'text', otherElement). */
function h(tag, props = {}, ...children) {
  const node = document.createElement(tag);
  for (const [name, value] of Object.entries(props)) {
    if (name.startsWith('on')) node.addEventListener(name.slice(2), value);
    else if (value === true) node.setAttribute(name, '');
    else if (value !== false && value != null) node.setAttribute(name, value);
  }
  node.append(...children.flat().filter(c => c != null && c !== false));
  return node;
}

function get(path) {
  return ApiClient.getJSON(ApiClient.getUrl('NeverFin/' + path));
}

/** Endpoints that have nothing to say answer 204, which gives undefined here. */
async function post(path, body = {}) {
  const response = await ApiClient.ajax({
    type: 'POST',
    url: ApiClient.getUrl('NeverFin/' + path),
    data: JSON.stringify(body),
    contentType: 'application/json'
  });
  return response.status === 204 ? undefined : response.json();
}

/** Runs a slow action once at a time and says how it went. The action returns a problem key, or nothing. */
function act(button, status, busy, action) {
  return async event => {
    event?.preventDefault();
    if (button.getAttribute('aria-disabled')) return;
    button.setAttribute('aria-disabled', 'true');
    say(status, busy ? t(busy) : '');
    let problem;
    try {
      problem = await action();
    } catch (error) {
      console.warn('NeverFin', error);
      problem = 'request';
    }
    button.removeAttribute('aria-disabled');
    if (status.isConnected) say(status, problem ? t('page.problem.' + problem) : '', problem ? 'nf-bad' : 'nf-muted');
  };
}

function say(status, text, look = 'nf-muted') {
  status.className = look;
  status.textContent = text;
}

/** The status line of a form. Screen readers announce what is written in it. */
function statusLine() {
  return h('p', { role: 'status', class: 'nf-muted' });
}

/** Paints a QR code from rows of 0 and 1, always dark on white so that every camera reads it. */
function qrCode(rows) {
  const svg = (tag, props) => {
    const node = document.createElementNS('http://www.w3.org/2000/svg', tag);
    for (const [name, value] of Object.entries(props)) node.setAttribute(name, value);
    return node;
  };
  const picture = svg('svg', { viewBox: `0 0 ${rows.length} ${rows.length}`, class: 'nf-qr', role: 'img', 'aria-label': t('page.link.qr'), 'shape-rendering': 'crispEdges' });
  const dots = rows.flatMap((row, y) => [...row].map((dot, x) => dot === '1' ? `M${x} ${y}h1v1h-1z` : ''));
  picture.append(svg('rect', { width: rows.length, height: rows.length, fill: '#fff' }), svg('path', { d: dots.join(''), fill: '#000' }));
  return picture;
}

function botStep(setup, next) {
  const status = statusLine();
  const token = h('input', { id: 'nf-token', type: 'password', autocomplete: 'off', spellcheck: 'false', required: true, 'aria-describedby': 'nf-token-help' });
  const server = h('input', { id: 'nf-server', type: 'url', value: setup.Server, autocomplete: 'off' });
  const button = h('button', { type: 'submit', class: 'nf-btn' }, t('page.bot.check'));
  const [before, after] = t('page.bot.2').split('{command}');
  const save = act(button, status, 'page.bot.checking', async () => {
    const result = await post('Setup/Token', { Token: token.value, Server: server.value });
    if (result.Problem) {
      token.focus();
      return result.Problem;
    }
    token.value = '';
    await next();
  });
  return h('form', { class: 'nf-stack', onsubmit: save },
    h('p', { class: 'nf-muted' }, t('page.bot.why')),
    setup.People.some(p => p.Telegram) && h('p', {}, t('page.bot.change.note')),
    h('ol', { class: 'nf-todo' },
      h('li', {}, h('p', {}, t('page.bot.1')),
        h('a', { class: 'nf-btn nf-btn--plain', href: 'https://t.me/BotFather', target: '_blank', rel: 'noopener' }, t('page.bot.open'))),
      h('li', {}, h('p', {}, before, h('code', {}, '/newbot'), after)),
      h('li', {}, h('p', {}, t('page.bot.3')),
        h('div', { class: 'nf-field' },
          h('label', { for: 'nf-token' }, t('page.bot.token')), token,
          h('p', { id: 'nf-token-help', class: 'nf-muted' }, t('page.bot.secret'))),
        h('details', { open: setup.Server !== 'https://api.telegram.org' },
          h('summary', {}, t('page.bot.advanced')),
          h('div', { class: 'nf-field' }, h('label', { for: 'nf-server' }, t('page.bot.server')), server)))),
    h('div', { class: 'nf-row' }, button),
    status);
}

function linkStep(setup, person, next) {
  const status = statusLine();
  const who = h('select', { id: 'nf-who' }, setup.People.map(p => h('option', { value: p.Id }, p.Name)));
  who.value = person?.Id ?? ApiClient.getCurrentUserId();
  if (who.selectedIndex < 0) who.selectedIndex = 0;
  const button = h('button', { type: 'submit', class: 'nf-btn' }, t('page.link.create'));
  const code = h('div', { class: 'nf-code', hidden: true });
  let round = 0;

  const watch = async mine => {
    let failures = 0;
    while (mine === round && code.isConnected) {
      await new Promise(done => setTimeout(done, 2000));
      if (mine !== round || !code.isConnected) return;
      let link;
      try {
        link = await get('Setup/Link');
        failures = 0;
      } catch {
        if (++failures === 5) say(status, t('page.problem.request'), 'nf-bad');
        continue;
      }
      if (link?.State === 'Linked') {
        if (await next(link.UserId)) return;
        continue;
      }
      if (link?.State === 'Waiting') {
        const minutes = Math.floor(link.SecondsLeft / 60);
        const text = minutes ? t('page.link.waiting', { minutes }) : t('page.link.waiting.last');
        if (status.textContent !== text) say(status, text);
        continue;
      }
      code.hidden = true;
      button.textContent = t('page.link.again');
      say(status, t(link?.State === 'Failed' ? 'page.problem.' + link.Problem : 'page.link.expired'), 'nf-bad');
      return;
    }
  };
  const show = act(button, status, null, async () => {
    const link = await post('Setup/Link', { UserId: who.value });
    code.replaceChildren(qrCode(link.Qr), h('div', { class: 'nf-stack' },
      h('p', {}, t('page.link.scan')),
      h('a', { class: 'nf-btn nf-btn--plain', href: link.Url, target: '_blank', rel: 'noopener' }, t('page.link.here'))));
    code.hidden = false;
    button.textContent = t('page.link.again');
    watch(++round);
  });
  who.addEventListener('change', () => {
    round++;
    code.hidden = true;
    button.textContent = t('page.link.create');
    say(status, '');
  });
  return h('form', { class: 'nf-stack', onsubmit: show },
    h('p', { class: 'nf-muted' }, t('page.link.help')),
    h('div', { class: 'nf-field' }, h('label', { for: 'nf-who' }, t('page.link.who')), who),
    h('div', { class: 'nf-row' }, button),
    code,
    status);
}

function testStep(setup, person, next) {
  const status = statusLine();
  const send = h('button', { type: 'button', class: 'nf-btn' }, t('page.test.send'));
  const yes = h('button', { type: 'button', class: 'nf-btn' }, t('page.test.yes'));
  const no = h('button', { type: 'button', class: 'nf-btn nf-btn--plain', onclick: () => {
    answer.hidden = true;
    say(status, t('page.test.no.help', { bot: setup.Bot }));
    send.focus();
  } }, t('page.test.no'));
  const answer = h('div', { class: 'nf-row', hidden: true }, yes, no);
  send.addEventListener('click', act(send, status, 'page.test.sending', async () => {
    answer.hidden = true;
    const result = await post('Setup/Test', { UserId: person.Id });
    if (result.Problem) return result.Problem;
    // After act() has cleared the line, so that the question is what gets announced.
    setTimeout(() => {
      say(status, t('page.test.ask'), 'nf-ok');
      answer.hidden = false;
    });
  }));
  yes.addEventListener('click', act(yes, status, null, async () => {
    await post('Setup/Confirm', { UserId: person.Id });
    await next();
  }));
  return h('div', { class: 'nf-stack' },
    h('p', { class: 'nf-muted' }, t('page.test.help', { telegram: person.Telegram })),
    h('div', { class: 'nf-row' }, send),
    status,
    answer);
}

/**
 * The guide. Where to start is worked out from what is saved on the server, so it resumes by itself.
 * @param wanted what the reader asked for: { step, person }
 */
function guideCard(setup, wanted, go) {
  const person = setup.People.find(p => p.Id === wanted.person) ?? setup.People.find(p => p.Telegram && !p.Confirmed);
  const step = !setup.HasToken ? 1 : wanted.step ?? (person?.Telegram ? 3 : 2);
  const steps = [
    { title: 'page.bot.title', body: () => botStep(setup, () => go({ step: 2 })), summary: t('page.bot.summary', { bot: setup.Bot }), change: () => go({ step: 1, person: person?.Id }), again: 'page.bot.change' },
    { title: 'page.link.title', body: () => linkStep(setup, person, id => go({ step: 3, person: id })), summary: person?.Telegram && t('page.link.summary', { user: person.Name, telegram: person.Telegram }), change: () => go({ step: 2 }), again: 'page.link.other' },
    { title: 'page.test.title', body: () => testStep(setup, person, () => go({})) }
  ];
  return h('section', { class: 'nf-card', 'aria-labelledby': 'nf-guide' },
    h('h2', { id: 'nf-guide' }, t('page.guide.title')),
    h('p', { class: 'nf-muted' }, t('page.guide.intro')),
    h('ol', { class: 'nf-steps' }, steps.map(({ title, body, summary, change, again }, i) => {
      const number = i + 1;
      const state = number < step ? 'done' : number === step ? 'now' : 'later';
      return h('li', { class: 'nf-step nf-step--' + state, 'aria-current': state === 'now' && 'step' },
        h('h3', { tabindex: state === 'now' && '-1' },
          h('span', { class: 'nf-sr' }, t('page.guide.step', { number }) + (state === 'done' ? ', ' + t('page.guide.done') : '') + ': '), t(title)),
        state === 'now' && body(),
        state === 'done' && h('div', { class: 'nf-row' },
          h('p', { class: 'nf-ok' }, summary),
          h('button', { type: 'button', class: 'nf-link', onclick: change }, t(again))));
    })),
    setup.People.some(p => p.Confirmed) && h('div', { class: 'nf-row' },
      h('button', { type: 'button', class: 'nf-btn nf-btn--plain', onclick: () => go({}) }, t('page.guide.close'))));
}

function peopleCard(setup, go, refresh) {
  const status = statusLine();
  const button = (person, key, action) => {
    const node = h('button', { type: 'button', class: 'nf-link', 'aria-label': t('page.people.for', { action: t(key), user: person.Name }) }, t(key));
    node.addEventListener('click', () => action(node));
    return node;
  };
  const forget = h('button', { type: 'button', class: 'nf-link', onclick: () => {
    if (!confirm(t('page.bot.forget.sure'))) return;
    act(forget, status, null, async () => {
      await post('Setup/Forget');
      await refresh();
    })();
  } }, t('page.bot.forget'));
  return h('section', { class: 'nf-card', 'aria-labelledby': 'nf-people' },
    h('h2', { id: 'nf-people' }, t('page.people.title')),
    h('p', {}, h('strong', { class: 'nf-ok' }, t('page.ready.title')), ' ', h('span', { class: 'nf-muted' }, t('page.ready.help'))),
    h('ul', { class: 'nf-rows' }, setup.People.map(person => h('li', {},
      h('div', {},
        h('strong', {}, person.Name),
        h('p', { class: 'nf-muted' }, t(!person.Telegram ? 'page.people.none' : person.Confirmed ? 'page.people.linked' : 'page.people.unproven', { telegram: person.Telegram }))),
      h('div', { class: 'nf-row' }, person.Telegram
        ? [button(person, 'page.people.test', () => go({ step: 3, person: person.Id })),
          button(person, 'page.people.unlink', node => {
            if (!confirm(t('page.people.unlink.sure', { user: person.Name }))) return;
            act(node, status, null, async () => {
              await post('Setup/Unlink', { UserId: person.Id });
              await refresh();
            })();
          })]
        : button(person, 'page.people.link', () => go({ step: 2, person: person.Id })))))),
    status,
    h('div', { class: 'nf-row' },
      h('p', { class: 'nf-ok' }, t('page.bot.summary', { bot: setup.Bot })),
      h('button', { type: 'button', class: 'nf-link', onclick: () => go({ step: 1 }) }, t('page.bot.change')),
      forget));
}

function activityCard(setup) {
  const when = new Intl.DateTimeFormat(document.documentElement.lang || 'en', { dateStyle: 'medium', timeStyle: 'short' });
  const looks = { sent: 'nf-ok', popup: 'nf-ok', failed: 'nf-bad' };
  return h('section', { class: 'nf-card', 'aria-labelledby': 'nf-activity' },
    h('h2', { id: 'nf-activity' }, t('page.activity.title')),
    setup.Waiting > 0 && h('p', {}, t('page.activity.waiting', { count: setup.Waiting })),
    setup.Activity.length
      ? h('ul', { class: 'nf-rows' }, setup.Activity.map(item => h('li', {}, h('div', {},
        h('p', { class: looks[item.Kind] }, t(item.Kind === 'waiting' ? 'page.activity.waiting.item' : 'page.activity.' + item.Kind, { title: item.Title, user: item.User })),
        item.Reason && h('p', { class: 'nf-muted' }, t('page.problem.' + item.Reason)),
        h('p', { class: 'nf-muted nf-small' }, h('time', { datetime: item.Time }, when.format(new Date(item.Time))))))))
      : h('p', { class: 'nf-muted' }, t('page.activity.empty')));
}

function libraryCard(library) {
  const { Total: total, Recognised: recognised, Unknown: unknown } = library;
  const card = h('section', { class: 'nf-card', 'aria-labelledby': 'nf-library' },
    h('h2', { id: 'nf-library' }, t('page.library.title')));
  if (!total) {
    card.append(h('p', {}, t('page.library.empty')));
    return card;
  }
  const bar = h('span');
  bar.style.width = (100 * recognised / total) + '%';
  card.append(
    h('p', {}, t(unknown.length ? 'page.library.some' : 'page.library.all', { recognised, total })),
    h('div', { class: 'nf-meter', 'aria-hidden': 'true' }, bar),
    h('p', { class: 'nf-muted' }, t('page.library.help')));
  if (unknown.length) {
    card.append(...[
      h('h3', {}, t('page.library.unknown')),
      h('ul', { class: 'nf-list' }, unknown.map(name => h('li', {}, name))),
      total - recognised > unknown.length && h('p', {}, t('page.library.more', { count: total - recognised - unknown.length })),
      h('p', { class: 'nf-muted' }, t('page.library.fix'))].filter(Boolean));
  }
  return card;
}

function settingsCard(status) {
  // The browser knows the name of every language, so a new translation needs no other text.
  const names = new Intl.DisplayNames([document.documentElement.lang || 'en'], { type: 'language' });
  const name = code => names.of(code) ?? code;
  const select = h('select', { id: 'nf-language' },
    h('option', { value: 'auto' }, t('page.settings.language.auto', { language: name(status.ServerLanguage) })),
    status.Languages.map(code => h('option', { value: code }, name(code))));
  select.value = status.Language;
  const result = h('span', { role: 'status' });
  const button = h('button', { type: 'submit', class: 'nf-btn' }, t('page.settings.save'));
  const save = async event => {
    event.preventDefault();
    if (button.getAttribute('aria-disabled')) return;
    button.setAttribute('aria-disabled', 'true');
    result.className = 'nf-muted';
    result.textContent = t('page.settings.saving');
    try {
      await post('Settings', { Language: select.value });
      result.className = 'nf-ok';
      result.textContent = t('page.settings.saved');
    } catch {
      result.className = 'nf-bad';
      result.textContent = t('page.settings.failed');
    }
    button.removeAttribute('aria-disabled');
  };
  return h('form', { class: 'nf-card', 'aria-labelledby': 'nf-settings', onsubmit: save },
    h('h2', { id: 'nf-settings' }, t('page.settings.title')),
    h('div', { class: 'nf-field' }, h('label', { for: 'nf-language' }, t('page.settings.language')), select),
    h('div', { class: 'nf-row' }, button, result));
}

const SOURCES = [
  ['MangaUpdates', 'https://www.mangaupdates.com'],
  ['AniList', 'https://anilist.co'],
  ['MangaBaka', 'https://mangabaka.org'],
  ['Fribb/anime-lists', 'https://github.com/Fribb/anime-lists']
];

/** Everything about notifications: the guide until one has arrived, then the people. */
function notifications(setup, refresh) {
  const problem = h('p', { role: 'alert', class: 'nf-bad' });
  const cards = h('div');
  const show = (state, wanted, moved) => {
    const isGuide = !state.HasToken || wanted.step || !state.People.some(p => p.Confirmed);
    cards.replaceChildren(
      isGuide ? guideCard(state, wanted, go) : peopleCard(state, go, () => go({})),
      activityCard(state));
    if (moved) (cards.querySelector('[aria-current] h3') ?? cards.querySelector('h2')).focus();
  };
  /** Moves to another step; tells whether it could. */
  const go = async wanted => {
    let state;
    try {
      state = await refresh();
    } catch {
      problem.textContent = t('page.problem.request');
      return false;
    }
    problem.textContent = '';
    show(state, wanted, true);
    return true;
  };
  show(setup, {}, false);
  return h('div', {}, problem, cards);
}

async function render(root) {
  root.setAttribute('aria-busy', 'true');
  try {
    texts = await get('Strings?language=' + encodeURIComponent(document.documentElement.lang || ''));
    root.replaceChildren(h('p', { class: 'nf-muted', role: 'status' }, t('page.loading')));
    const [status, library, setup] = await Promise.all([get('Status'), get('Library'), get('Setup')]);
    root.replaceChildren(
      h('header', { class: 'nf-head' },
        h('div', { class: 'nf-story', 'aria-hidden': 'true' }, h('span'), h('span')),
        h('h1', {}, t('page.tagline')),
        h('p', { class: 'nf-muted' }, t('page.intro'))),
      notifications(setup, () => get('Setup')),
      libraryCard(library),
      settingsCard(status),
      h('footer', { class: 'nf-foot' },
        h('p', {}, `NeverFin ${status.Version}. `, h('a', { href: REPOSITORY, target: '_blank', rel: 'noopener' }, t('page.footer.source'))),
        h('p', {}, t('page.footer.data') + ' ', SOURCES.flatMap(([name, url], i) => [i ? ', ' : '', h('a', { href: url, target: '_blank', rel: 'noopener' }, name)])),
        h('p', {}, t('page.footer.unofficial'))));
  } catch (error) {
    console.error('NeverFin', error);
    // The texts themselves may be what failed to load, so English is written here.
    const either = (key, fallback) => texts[key] ?? fallback;
    root.replaceChildren(h('section', { class: 'nf-card nf-error', role: 'alert' },
      h('h2', {}, either('page.error.title', 'NeverFin did not answer')),
      h('p', {}, either('page.error.help', 'Check that Jellyfin is running, then try again.')),
      h('div', {}, h('button', { type: 'button', class: 'nf-btn', onclick: () => render(root) }, either('page.retry', 'Try again')))));
  }
  root.removeAttribute('aria-busy');
}

export default function (view) {
  view.addEventListener('viewshow', () => render(view.querySelector('.nf')));
}
