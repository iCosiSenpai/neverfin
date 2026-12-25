/*
 * What NeverFin's pages share.
 * Every text that comes from outside goes through textContent, never through HTML.
 */

const REPOSITORY = 'https://github.com/iCosiSenpai/neverfin';

let texts = {};
let session = { base: '', token: '' };

/** Chooses the server to talk to and who is asking. */
export function use(base, token) {
  session = { base, token };
}

/** Talks to Jellyfin. Without a body it reads. Endpoints that have nothing to say answer 204, which gives undefined. */
export async function call(path, body, authorization = `MediaBrowser Token="${session.token}"`) {
  const response = await fetch(session.base + path, {
    method: body === undefined ? 'GET' : 'POST',
    headers: { ...(authorization && { Authorization: authorization }), ...(body !== undefined && { 'Content-Type': 'application/json' }) },
    body: body === undefined ? undefined : JSON.stringify(body)
  });
  if (!response.ok) throw Object.assign(new Error(`${path}: ${response.status}`), { status: response.status });
  return response.status === 204 ? undefined : response.json();
}

/** The address of the picture of an item of the library, twice as tall as it is shown. */
export const image = (item, height) => `${session.base}/Items/${item}/Images/Primary?maxHeight=${height}&quality=90`;

/** Talks to NeverFin. */
export const api = (path, body) => call('/NeverFin/' + path, body);

export async function loadTexts(language) {
  texts = await call('/NeverFin/Strings?language=' + encodeURIComponent(language || ''), undefined, '');
}

export const has = key => key in texts;

/** Text by key, with its {placeholders} filled. */
export function t(key, values = {}) {
  return (texts[key] ?? key).replace(/\{(\w+)\}/g, (whole, name) => values[name] ?? whole);
}

/** Creates an element: h('p', { class: 'x', onclick: f }, 'text', otherElement). */
export function h(tag, props = {}, ...children) {
  const node = document.createElement(tag);
  for (const [name, value] of Object.entries(props)) {
    if (name.startsWith('on')) node.addEventListener(name.slice(2), value);
    else if (value === true) node.setAttribute(name, '');
    else if (value !== false && value != null) node.setAttribute(name, value);
  }
  node.append(...children.flat(3).filter(c => c != null && c !== false && c !== ''));
  return node;
}

/** Turns [links](https://…) and `code` inside our own texts into elements. */
export function rich(text) {
  return text.split(/(`[^`]+`|\[[^\]]+\]\(https:\/\/[^)\s]+\))/).filter(Boolean).map(part => {
    const [, label, address] = /^\[(.+)\]\((https:.+)\)$/.exec(part) ?? [];
    if (address) return h('a', { href: address, target: '_blank', rel: 'noopener' }, label);
    return part.length > 2 && part.startsWith('`') && part.endsWith('`') ? h('code', {}, part.slice(1, -1)) : part;
  });
}

/** Who a choice is best for and why, above what the admin needs for it. */
export const pitch = id => [h('span', { class: 'nf-best' }, t(`page.${id}.best`)), h('span', { class: 'nf-muted' }, t(`page.${id}.about`))];

/** The numbered instructions whose keys are prefix.1, prefix.2 and so on; nothing when there are none. */
export function instructions(prefix, values) {
  const steps = [];
  while (has(`${prefix}.${steps.length + 1}`)) steps.push(h('li', {}, rich(t(`${prefix}.${steps.length + 1}`, values))));
  return steps.length > 1 ? h('ol', { class: 'nf-todo' }, steps) : steps.length > 0 && h('p', {}, [...steps[0].childNodes]);
}

/** Explains a problem, in the words of the channel when it has its own. */
export function explain(problem, channel) {
  const own = `page.${channel}.problem.${problem}`;
  return has(own) ? t(own) : t('page.problem.' + problem, { service: channel ? t(`page.${channel}.name`) : 'Jellyfin' });
}

export function button(text, action, look = 'nf-btn', props = {}) {
  return h('button', { type: action ? 'button' : 'submit', class: look, ...(action && { onclick: action }), ...props }, text);
}

export const PLAIN = 'nf-btn nf-btn--plain';
export const LINK = 'nf-link';

/** The status line of a form. Screen readers announce what is written in it. */
export function statusLine() {
  return h('p', { role: 'status', class: 'nf-muted' });
}

export function say(status, text, look = 'nf-muted') {
  status.className = look;
  status.textContent = text;
}

/**
 * Runs a slow action once at a time and says how it went. The action returns a problem, or nothing.
 * @param channel whose words explain the problem, if any
 */
export async function act(node, status, busy, action, channel) {
  if (node.getAttribute('aria-disabled')) return;
  node.setAttribute('aria-disabled', 'true');
  say(status, busy ?? '');
  let problem;
  try {
    problem = await action();
  } catch (error) {
    console.warn('NeverFin', error);
    problem = 'request';
  }
  node.removeAttribute('aria-disabled');
  if (status.isConnected && (problem || status.textContent === (busy ?? ''))) say(status, problem ? explain(problem, channel) : '', problem ? 'nf-bad' : 'nf-muted');
}

/** A label with its input, which can also be a textarea or a select of values or [value, text] pairs, and an optional line of help. */
export function field(id, label, { type, value, options = [], ...props }, help) {
  const isInput = type !== 'select' && type !== 'textarea';
  const content = type === 'select' ? options.map(o => Array.isArray(o) ? o : [o, o]).map(([v, text]) => h('option', { value: v, selected: v === value }, String(text))) : isInput ? [] : [value ?? ''];
  return h('div', { class: 'nf-field' },
    h('label', { for: id }, label),
    h(isInput ? 'input' : type, { id, autocomplete: 'off', ...(isInput && { type, value }), ...props, ...(help && { 'aria-describedby': id + '-help' }) }, content),
    help && h('p', { id: id + '-help', class: 'nf-muted nf-small' }, rich(help)));
}

/** Paints a QR code from rows of 0 and 1, always dark on white so that every camera reads it. */
export function qrCode(rows, label) {
  const svg = (tag, props) => {
    const node = document.createElementNS('http://www.w3.org/2000/svg', tag);
    for (const [name, value] of Object.entries(props)) node.setAttribute(name, value);
    return node;
  };
  const picture = svg('svg', { viewBox: `0 0 ${rows.length} ${rows.length}`, class: 'nf-qr', role: 'img', 'aria-label': label, 'shape-rendering': 'crispEdges' });
  const dots = rows.flatMap((row, y) => [...row].map((dot, x) => dot === '1' ? `M${x} ${y}h1v1h-1z` : ''));
  picture.append(svg('rect', { width: rows.length, height: rows.length, fill: '#fff' }), svg('path', { d: dots.join(''), fill: '#000' }));
  return picture;
}

/** A text to copy. Without https the browser has no clipboard for pages, so the old way is the way back. */
export function copyBox(id, label, text) {
  const status = h('span', { role: 'status', class: 'nf-muted' });
  const box = h('input', { id, type: 'text', readonly: true, value: text, onfocus: () => box.select() });
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(text);
    } catch {
      box.select();
      document.execCommand('copy');
    }
    status.textContent = t('page.copied');
  };
  return h('div', { class: 'nf-field' }, h('label', { for: id }, label),
    h('div', { class: 'nf-copy' }, box, button(t('page.copy'), copy, PLAIN)), status);
}

/** The choice of the language of the messages. The browser knows the name of every language, so a new translation needs no other text. */
export function languageForm(id, { Language, DefaultLanguage, Languages }, save) {
  const names = new Intl.DisplayNames([t('page.lang')], { type: 'language' });
  const status = statusLine();
  const select = h('select', { id },
    h('option', { value: 'auto' }, t('page.settings.language.auto', { language: names.of(DefaultLanguage) })),
    Languages.map(code => h('option', { value: code }, names.of(code))));
  select.value = Language;
  const submit = button(t('page.settings.save'));
  return h('form', { class: 'nf-stack', onsubmit: event => {
    event.preventDefault();
    act(submit, status, t('page.settings.saving'), async () => {
      await save({ Language: select.value });
      say(status, t('page.settings.saved'), 'nf-ok');
    });
  } },
  h('div', { class: 'nf-field' }, h('label', { for: id }, t('page.settings.language')), select),
  h('div', { class: 'nf-row' }, submit, status));
}

/** What happened lately. For one person their name says nothing, so it is left out. `check` gives a button for what the admin may correct. */
export function activityList(activity, isMine, check) {
  const when = new Intl.DateTimeFormat(t('page.lang'), { dateStyle: 'medium', timeStyle: 'short' });
  const looks = { sent: 'nf-ok', popup: 'nf-ok', failed: 'nf-bad' };
  return activity.length
    ? h('ul', { class: 'nf-rows' }, activity.map(item => h('li', {}, h('div', {},
      h('p', { class: looks[item.Kind] }, t(`page.activity.${isMine ? 'my.' : ''}${item.Kind}`, {
        title: item.Title,
        user: item.User,
        service: item.Channel ? t(`page.${item.Channel}.name`) : 'NeverFin'
      })),
      item.Reason && h('p', { class: 'nf-muted' }, isMine && has('page.problem.my.' + item.Reason) ? t('page.problem.my.' + item.Reason) : explain(item.Reason, item.Channel)),
      h('p', { class: 'nf-muted nf-small' }, h('time', { datetime: item.Time }, when.format(new Date(item.Time))))),
      check && item.ItemId && check(item))))
    : h('p', { class: 'nf-muted' }, t('page.activity.empty'));
}

/**
 * What a person can say about a series. A pressed button is pressed again to take it back.
 * @param changed gets all their series, as they are after a button
 */
export function markButtons(item, title, path, status, changed) {
  const box = h('div', { class: 'nf-row' });
  const draw = () => box.replaceChildren(...['follow', item.HasBook && 'read', 'skip'].filter(Boolean).map(mark => {
    const isOn = item.Marks.includes(mark);
    const node = button(t('page.series.' + mark), () => act(node, status, '', async () => {
      const { Anime, Marks } = item;
      const series = await api(`${path}/Series/${Anime}`, { Mark: mark, IsOn: !isOn });
      if (!series.some(other => other.Ids.includes(Anime))) {
        // One added by hand leaves the list with the last button. Here it stays until the page is opened again: it may have been a slip.
        item = { ...item, Marks: isOn ? Marks.filter(m => m !== mark) : [...Marks.filter(m => m !== 'follow'), mark] };
        draw();
      }
      changed(series);
      const silence = mark === 'follow' && !isOn && series.find(other => other.Ids.includes(Anime))?.Silence;
      box.querySelector(`[data-mark="${mark}"]`)?.focus();
      say(status, t(`page.series.${mark}.${silence || (isOn ? 'off' : 'on')}`, { title }), 'nf-ok');
    }), 'nf-chip', { 'aria-pressed': String(isOn), 'aria-label': `${t('page.series.' + mark)}: ${title}`, 'data-mark': mark });
    return node;
  }));
  draw();
  return { box, draw: series => {
    const { Marks } = series.find(other => other.Ids.includes(item.Anime)) ?? item;
    if (Marks.join() !== item.Marks.join()) {
      item = { ...item, Marks };
      draw();
    }
  } };
}

/** What a message says, after its title. */
export function messageBody(message) {
  return [
    message.Sections.map(section => h('div', {},
      section.Heading && h('p', {}, h('strong', {}, section.Heading)),
      section.Lines.map(line => h('p', {}, line.WebLink ? h('a', { href: line.WebLink, target: '_blank', rel: 'noopener' }, line.Text) : line.Text, line.Rest)))),
    h('p', { class: 'nf-muted nf-small' }, message.Footer)
  ];
}

/** A message as it would arrive. */
export function messageView(message) {
  return h('div', { class: 'nf-message' }, h('p', {}, h('strong', {}, message.Title)), messageBody(message));
}

export function card(id, title, ...children) {
  return h('section', { class: 'nf-card', 'aria-labelledby': id }, h('h2', { id, tabindex: '-1' }, title), ...children);
}

/** The tab that was open last, for as long as the browser's own tab lasts. */
const opened = {
  key: page => 'neverfin.tab.' + page,
  get(page) {
    try {
      return sessionStorage.getItem(this.key(page));
    } catch {
      return null; // the browser's memory is switched off
    }
  },
  set(page, id) {
    try {
      sessionStorage.setItem(this.key(page), id);
    } catch { /* see above */ }
  }
};

/**
 * The parts of a page, one at a time. What was written in the others stays there.
 * @param page the name of the page
 * @param parts the tabs: { id, title, content, isHidden }
 * @param first the one to open when none was open before
 */
export function tabs(page, parts, first = parts[0].id) {
  const all = parts.map(({ id, title, content, isHidden = false }) => ({
    id,
    tab: h('button', { type: 'button', role: 'tab', id: 'nf-tab-' + id, 'aria-controls': 'nf-panel-' + id, class: 'nf-tab', hidden: isHidden, onclick: () => open(id) }, title),
    panel: h('div', { role: 'tabpanel', id: 'nf-panel-' + id, 'aria-labelledby': 'nf-tab-' + id, class: 'nf-panel' }, content)
  }));
  const open = id => {
    const chosen = all.find(p => p.id === id && !p.tab.hidden) ?? all.find(p => !p.tab.hidden);
    for (const { tab, panel } of all) {
      const isOpen = tab === chosen.tab;
      tab.setAttribute('aria-selected', String(isOpen));
      tab.tabIndex = isOpen ? 0 : -1;
      panel.hidden = !isOpen;
    }
    opened.set(page, chosen.id);
  };
  const move = event => {
    const seen = all.filter(p => !p.tab.hidden);
    const now = seen.findIndex(p => p.tab === document.activeElement);
    const next = { ArrowRight: now + 1, ArrowLeft: now - 1, Home: 0, End: seen.length - 1 }[event.key];
    if (next === undefined || now < 0) return;
    event.preventDefault();
    const { id, tab } = seen.at(next % seen.length);
    open(id);
    tab.focus();
  };
  open(opened.get(page) ?? first);
  return {
    node: h('div', { class: 'nf-tabs' }, h('div', { role: 'tablist', 'aria-label': 'NeverFin', class: 'nf-tablist', onkeydown: move }, all.map(p => p.tab)), all.map(p => p.panel)),
    open,
    /** Shows a tab or takes it away. */
    offer(id, isOffered) {
      const { tab } = all.find(p => p.id === id);
      tab.hidden = !isOffered;
      open(all.find(p => !p.panel.hidden).id);
    },
    /** Opens the tab where something is and goes there. */
    reveal(node) {
      const part = all.find(p => p.panel.contains(node));
      if (part) open(part.id);
      node?.focus();
    }
  };
}

const SOURCES = [
  ['MangaUpdates', 'https://www.mangaupdates.com'],
  ['AniList', 'https://anilist.co'],
  ['MangaBaka', 'https://mangabaka.org'],
  ['Fribb/anime-lists', 'https://github.com/Fribb/anime-lists']
];

export function footer(version) {
  const link = (text, href) => h('a', { href, target: '_blank', rel: 'noopener' }, text);
  return h('footer', { class: 'nf-foot' },
    h('p', {}, version ? `NeverFin ${version}. ` : '', link(t('page.footer.source'), REPOSITORY)),
    h('p', {}, t('page.footer.data') + ' ', SOURCES.map(([name, url], i) => [i ? ', ' : '', link(name, url)])),
    h('p', {}, t('page.footer.unofficial')));
}

/** Loads a page and, when that fails, says so and offers to try again. */
export async function render(root, build) {
  root.setAttribute('aria-busy', 'true');
  try {
    root.replaceChildren(...await build());
  } catch (error) {
    console.error('NeverFin', error);
    // The texts themselves may be what failed to load, so English is written here.
    const either = (key, fallback) => texts[key] ?? fallback;
    root.replaceChildren(h('section', { class: 'nf-card nf-error', role: 'alert' },
      h('h2', {}, either('page.error.title', 'NeverFin did not answer')),
      h('p', {}, either('page.error.help', 'Check that Jellyfin is running, then try again.')),
      h('div', {}, button(either('page.retry', 'Try again'), () => render(root, build)))));
  }
  root.removeAttribute('aria-busy');
}
