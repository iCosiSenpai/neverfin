/*
 * What NeverFin's pages share.
 * Every text that comes from outside goes through textContent, never through HTML.
 */

const REPOSITORY = 'https://github.com/iCosiSenpai/neverfin';

let texts = {};
let session = { base: '', token: '' };

/**
 * Chooses the server to talk to and who is asking.
 * @param lost what to do, once, when the server says that their sign-in is over
 */
export function use(base, token, lost) {
  session = { base, token, lost };
}

/** Talks to Jellyfin. Without a body it reads. Endpoints that have nothing to say answer 204, which gives undefined. */
export async function call(path, body, authorization = `MediaBrowser Token="${session.token}"`, signal = undefined) {
  const response = await fetch(session.base + path, {
    signal,
    method: body === undefined ? 'GET' : 'POST',
    headers: { ...(authorization && { Authorization: authorization }), ...(body !== undefined && { 'Content-Type': 'application/json' }) },
    body: body === undefined ? undefined : JSON.stringify(body)
  });
  if (!response.ok) throw Object.assign(new Error(`${path}: ${response.status}`), { status: response.status });
  return response.status === 204 ? undefined : response.json();
}

/** Stops a request that takes too long. iOS 15 has no AbortSignal.timeout. */
function within(seconds) {
  const stop = new AbortController();
  setTimeout(() => stop.abort(), seconds * 1000);
  return stop.signal;
}

/** The address of the picture of an item of the library, twice as tall as it is shown. */
export const image = (item, height) => `${session.base}/Items/${item}/Images/Primary?maxHeight=${height}&quality=90`;

/** The address of a file of ours, next to this one. */
export const file = name => new URL(name, import.meta.url).href;

/** Where NeverFin stands on its own, on this server. */
export const home = () => session.base + '/NeverFin';

/** Talks to NeverFin. */
export async function api(path, body) {
  const mine = session;
  try {
    return await call('/NeverFin/' + path, body);
  } catch (error) {
    if (error.status === 401 && mine === session) {
      const { lost } = mine;
      mine.lost = undefined;
      lost?.();
    }
    throw error;
  }
}

let asked;
/** Loads the texts, once for each language: they can be asked for before it is known who is reading. */
export async function loadTexts(language = '') {
  if (asked?.language !== language) asked = { language, answer: call('/NeverFin/Strings?language=' + encodeURIComponent(language), undefined, '', within(14)) }; // or whoever tries again would wait for the same lost answer
  const mine = asked;
  try {
    const found = await mine.answer;
    if (asked === mine) texts = found;
  } catch (error) {
    if (asked === mine) asked = undefined; // the next try asks again
    throw error;
  }
}

export const has = key => key in texts;

const filled = (text, values) => text.replace(/\{(\w+)\}/g, (whole, name) => values[name] ?? whole);

/** Text by key, with its {placeholders} filled. */
export const t = (key, values = {}) => filled(texts[key] ?? key, values);

/** Some names, as they are listed in the language of the page. */
export const names = list => new Intl.ListFormat(t('page.lang')).format(list);

/**
 * What there is to show: lists are opened, and what is missing or not wanted is left out. Texts become nodes. The browser takes
 * them as they are too, but its extensions may stand in between: Wipr Extra, in Safari, breaks at whatever is not a node.
 */
const shown = children => children.flat(4).filter(c => c != null && c !== false && c !== '').map(c => c instanceof Node ? c : new Text(c));

/** Shows something after what is already in an element. */
export function add(node, ...children) {
  node.append(...shown(children));
  return node;
}

/** Shows something in place of what was in an element. */
export function fill(node, ...children) {
  node.replaceChildren(...shown(children));
  return node;
}

/** Shows something in place of an element. */
export const swap = (node, ...children) => node.replaceWith(...shown(children));

/** Creates an element: h('p', { class: 'x', onclick: f }, 'text', otherElement). */
export function h(tag, props = {}, ...children) {
  const node = document.createElement(tag);
  for (const [name, value] of Object.entries(props)) {
    if (name.startsWith('on')) node.addEventListener(name.slice(2), value);
    else if (value === true) node.setAttribute(name, '');
    else if (value !== false && value != null) node.setAttribute(name, value);
  }
  return add(node, ...children);
}

/** Turns [links](https://…) and `code` inside our own texts into elements. What fills their {placeholders} comes from outside: it stays text. */
export function rich(text, values = {}) {
  return text.split(/(`[^`]+`|\[[^\]]+\]\(https:\/\/[^)\s]+\))/).filter(Boolean).map(part => {
    const [, label, address] = /^\[(.+)\]\((https:.+)\)$/.exec(part) ?? [];
    if (address) return h('a', { href: address, target: '_blank', rel: 'noopener' }, filled(label, values));
    return part.length > 2 && part.startsWith('`') && part.endsWith('`') ? h('code', {}, filled(part.slice(1, -1), values)) : filled(part, values);
  });
}

/** Who a choice is best for and why, above what the admin needs for it. */
export const pitch = id => [h('span', { class: 'nf-best' }, t(`page.${id}.best`)), h('span', { class: 'nf-muted' }, t(`page.${id}.about`))];

/** The numbered instructions whose keys are prefix.1, prefix.2 and so on; nothing when there are none. */
export function instructions(prefix, values) {
  const steps = [];
  while (has(`${prefix}.${steps.length + 1}`)) steps.push(h('li', {}, rich(t(`${prefix}.${steps.length + 1}`), values)));
  return steps.length > 1 ? h('ol', { class: 'nf-todo' }, steps) : steps.length > 0 && h('p', {}, [...steps[0].childNodes]);
}

/** What the reader is holding. An iPad says that it is a Mac, but no Mac has a touch screen. */
export const device = () => /iPhone|iPad|iPod/.test(navigator.userAgent) || (/Macintosh/.test(navigator.userAgent) && navigator.maxTouchPoints > 1) ? 'iphone'
  : /Android/.test(navigator.userAgent) ? 'android' : 'computer';

/** Explains a problem, in the words of the channel when it has its own. */
export function explain(problem, channel) {
  const own = `page.${channel}.problem.${problem}`;
  return has(own) ? t(own) : t('page.problem.' + problem, { service: channel ? t(`page.${channel}.name`) : 'Jellyfin' });
}

/** What went wrong with a question to the server that got no answer. */
export const lostOf = error => error.status === 401 ? 'signedout' : 'request';

export function button(text, action, look = 'nf-btn', props = {}) {
  return h('button', { type: action ? 'button' : 'submit', class: look, ...(action && { onclick: action }), ...props }, text);
}

export const PLAIN = 'nf-btn nf-btn--plain';
export const LINK = 'nf-link';

/**
 * Something to tick that is saved at once. Until the last press is saved the next one does nothing, or the page could say
 * the opposite of the server.
 * @param save gets whether it is on; when it fails the tick goes back
 */
export function tick(label, checked, status, save) {
  const box = h('input', { type: 'checkbox', checked, onclick: event => box.getAttribute('aria-disabled') && event.preventDefault(), onchange: () => act(box, status, t('page.settings.saving'), async () => {
    try {
      await save(box.checked);
    } catch (error) {
      box.checked = !box.checked;
      throw error;
    }
  }) });
  return h('label', { class: 'nf-check' }, box, h('span', {}, label));
}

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
    problem = lostOf(error);
  }
  node.removeAttribute('aria-disabled');
  if (status.isConnected && (problem || status.textContent === (busy ?? ''))) say(status, problem ? explain(problem, channel) : '', problem ? 'nf-bad' : 'nf-muted');
  // On a phone it could be under the bar at the bottom. Where it is in sight already nothing moves.
  if (status.textContent) status.scrollIntoView({ block: 'nearest' });
}

let infos = 0;

/**
 * An "i" that explains what it is next to, for who wants to know.
 * @param about what it explains, for screen readers
 * @param text the explanation; screen readers find it also while it is closed, when `id` describes a field
 */
function info(about, text, id = 'nf-info-' + ++infos) {
  const box = h('p', { id, class: 'nf-info', hidden: true }, rich(text));
  const node = button('i', () => {
    box.hidden = !box.hidden;
    node.setAttribute('aria-expanded', String(!box.hidden));
  }, 'nf-i', { 'aria-expanded': 'false', 'aria-controls': id, 'aria-label': t('page.info', { about }) });
  return { node, box };
}

/** A title, a label or a line with its "i" beside it, and the explanation below. */
export function explained(node, text, id) {
  const { node: open, box } = info(node.textContent, text, id);
  return [h('div', { class: 'nf-label' }, node, open), box];
}

/** A label with its input, which can also be a textarea or a select of values or [value, text] pairs, and an optional explanation. */
export function field(id, label, { type, value, options = [], ...props }, help) {
  const isInput = type !== 'select' && type !== 'textarea';
  const content = type === 'select' ? options.map(o => Array.isArray(o) ? o : [o, o]).map(([v, text]) => h('option', { value: v, selected: v === value }, String(text))) : isInput ? [] : [value ?? ''];
  const name = h('label', { for: id }, label);
  return h('div', { class: 'nf-field' },
    help ? explained(name, help, id + '-help') : name,
    h(isInput ? 'input' : type, { id, autocomplete: 'off', ...(isInput && { type, value }), ...props, ...(help && { 'aria-describedby': id + '-help' }) }, content));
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

/** The languages there are, by the name each one gives itself: whoever is lost in a foreign page finds their own. */
export function languageOptions({ Languages }) {
  const own = code => {
    const name = new Intl.DisplayNames([code], { type: 'language' }).of(code);
    return name[0].toLocaleUpperCase(code) + name.slice(1);
  };
  return [['auto', t('page.language.auto')], ...Languages.map(code => [code, own(code)])];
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
  const draw = () => fill(box, ['follow', item.HasBook && 'read', 'skip'].filter(Boolean).map(mark => {
    const isOn = item.Marks.includes(mark);
    const text = t(isOn && mark === 'follow' ? 'page.series.followed' : 'page.series.' + mark);
    const node = button(text, () => act(node, status, '', async () => {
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
    }), 'nf-chip', { 'aria-pressed': String(isOn), 'aria-label': `${text}: ${title}`, 'data-mark': mark });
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

/** A part of a page. The title can be [title, explanation]. */
export function card(id, title, ...children) {
  const [text, help] = [title].flat();
  const heading = h('h2', { id, tabindex: '-1' }, text);
  return h('section', { class: 'nf-card', 'aria-labelledby': id }, help ? explained(heading, help) : heading, ...children);
}

/** The name, at the top of every page. */
export const brand = () => h('div', { class: 'nf-brand' }, h('img', { src: file('logo.svg'), alt: '', width: '44', height: '44' }), h('h1', {}, 'NeverFin'));

/** NeverFin speaks: the fox of the logo, and what it says. */
export const fox = (...words) => h('div', { class: 'nf-fox' },
  h('img', { src: file('logo.svg'), alt: '', width: '72', height: '72' }),
  h('div', { class: 'nf-balloon' }, ...words));

const ICONS = {
  series: 'M4 5h11v14H4zM18 7v10M21 9v6M8 9l4 3-4 3z',
  notices: 'M6 17V11a6 6 0 0 1 12 0v6l2 2H4zM10 21h4',
  manage: 'M4 7h9M17 7h3M4 17h3M11 17h9M15 5v4M9 15v4',
  help: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM9.5 9.5a2.5 2.5 0 1 1 3.5 2.3c-.7.3-1 .8-1 1.7M12 16.5v.1',
  phone: 'M7 3h10v18H7zM11 18h2',
  spark: 'M12 3l2 6 6 2-6 2-2 6-2-6-6-2 6-2zM19 3v4M21 5h-4',
  share: 'M12 15V3M8 7l4-4 4 4M7 11H5v10h14V11h-2',
  add: 'M7 3h10a4 4 0 0 1 4 4v10a4 4 0 0 1-4 4H7a4 4 0 0 1-4-4V7a4 4 0 0 1 4-4zM12 8v8M8 12h8',
  dots: 'M12 5v.1M12 12v.1M12 19v.1',
  install: 'M4 4h16v12H4zM9 20h6M12 7v6M9 10.5l3 3 3-3'
};

export function icon(name) {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
  for (const [key, value] of Object.entries({ viewBox: '0 0 24 24', class: 'nf-icon', 'aria-hidden': 'true' })) svg.setAttribute(key, value);
  path.setAttribute('d', ICONS[name]);
  svg.append(path);
  return svg;
}

/** Where to thank who writes NeverFin. The pictures are the ones the two services give, as they are. */
export function sponsors() {
  const link = (address, picture, label, width) => h('a', { class: 'nf-sponsor', href: address, target: '_blank', rel: 'noopener' },
    h('img', { src: file(picture), alt: label, width, height: '40' }));
  return h('aside', { class: 'nf-support', 'aria-label': t('page.support') },
    h('p', { class: 'nf-muted nf-small' }, t('page.support')),
    h('div', { class: 'nf-row' },
      link('https://buymeacoffee.com/iCosiSenpai', 'coffee.png', t('page.support.coffee'), '142'),
      link('https://www.paypal.com/donate/?hosted_button_id=5A4E26XC45GLQ', 'paypal.svg', t('page.support.paypal'), '142')));
}

/** What was to be remembered, for where the browser's memory is switched off. */
const pageMemory = new Map();

/** What is remembered for as long as the browser's own tab lasts. Where its memory is switched off, until the page is closed. */
export const kept = prefix => ({
  get: (of = '') => {
    try {
      return sessionStorage.getItem(prefix + of);
    } catch {
      return pageMemory.get(prefix + of) ?? null;
    }
  },
  /** Tells whether the browser will remember it too when the page is loaded again. Without a value it forgets. */
  set: (of, value) => {
    pageMemory.set(prefix + of, value);
    try {
      if (value) sessionStorage.setItem(prefix + of, value);
      else sessionStorage.removeItem(prefix + of);
      return true;
    } catch {
      return false;
    }
  }
});

/** The tab that was open last. */
export const opened = kept('neverfin.tab.');

/** The step of the setup where somebody who is doing it again is: they have a page to go back to. */
export const again = kept('neverfin.again.');

/**
 * The way back of the browser, where the page is ours: each place has a name, and going back returns to the one of before.
 * @param restore goes to a place by its name
 * @returns to be called with the name of every place one gets to
 */
export function way(isAlone, restore) {
  if (!isAlone) return () => { /* inside Jellyfin the way back is its own */ };
  onpopstate = ({ state }) => state?.neverfin && restore(state.neverfin);
  return id => {
    // The browser remembers the place also when the page is loaded again.
    const now = history.state?.neverfin;
    if (now !== id) history[now ? 'pushState' : 'replaceState']({ neverfin: id }, '');
  };
}

const reloaded = kept('neverfin.reloaded');
let isTold = false;

/** The files that were asked for and have not arrived yet, and since when. */
const waiting = new Map();

/**
 * Loads files that not everybody needs. After an update the page that is open may ask for one that does not go with it any more:
 * then the page is loaded again. By itself only once, never over something not saved and never when the person has gone elsewhere
 * in Jellyfin: after that, when somebody tries again. One that is only slow is waited for.
 * @returns what each file has
 */
export async function part(...files) {
  const name = files.join();
  const since = waiting.get(name) ?? Date.now();
  waiting.set(name, since);
  const loading = Promise.all(files.map(file => import(file)));
  loading.finally(() => waiting.delete(name)).catch(() => { /* said below */ });
  let isLate = false;
  try {
    // To ask again for a file that is still on its way is to wait for the same answer: only the page loaded again asks anew.
    if (Date.now() - since > 10000) throw new Error('Still no answer: ' + name);
    const found = await Promise.race([loading, new Promise((_, fail) => setTimeout(() => {
      isLate = true;
      fail(new Error('No answer yet: ' + name));
    }, 30000))]);
    reloaded.set('');
    return found;
  } catch (error) {
    if (isLate) throw error;
    await call('/System/Info/Public', undefined, '', within(5)); // without an answer from the server there is nothing better to load
    if (![...document.querySelectorAll('.nf')].some(page => page.getClientRects().length)) throw error;
    if (!isTold && (document.querySelector('.nf-unsaved') || reloaded.get() || !reloaded.set('', 'yes'))) {
      isTold = true;
      throw error;
    }
    location.reload();
    return new Promise(() => { /* the page is going away */ });
  }
}

/**
 * The parts of the page, one at a time. What was written in the others stays there.
 * @param parts the tabs: { id, title, content } or, for what is read only when somebody opens it, { id, title, load }
 * @param isAlone the page is ours, so the way back of the browser goes to the part of before instead of leaving
 */
export function tabs(parts, isAlone = false) {
  const all = parts.map(({ id, title, content, load }) => ({
    id,
    load,
    tab: h('button', { type: 'button', role: 'tab', id: 'nf-tab-' + id, 'aria-controls': 'nf-panel-' + id, class: 'nf-tab', onclick: () => open(id, true) }, icon(id), h('span', {}, title)),
    panel: h('div', { role: 'tabpanel', id: 'nf-panel-' + id, 'aria-labelledby': 'nf-tab-' + id, class: 'nf-panel' }, content)
  }));
  const main = h('div', { class: 'nf-main' }, all.map(p => p.panel));
  /** Gives a promise that ends when the part is there. */
  const open = async (id, isPressed) => {
    const chosen = all.find(p => p.id === id) ?? all[0];
    been(chosen.id);
    for (const { tab, panel } of all) {
      const isOpen = tab === chosen.tab;
      tab.setAttribute('aria-selected', String(isOpen));
      tab.tabIndex = isOpen ? 0 : -1;
      panel.hidden = !isOpen;
    }
    opened.set('app', chosen.id);
    // On a phone the tabs are at the bottom: the new part begins from its beginning.
    if (isPressed && main.getBoundingClientRect().top < 0) main.scrollIntoView({ block: 'start' });
    if (chosen.load) {
      const { load } = chosen;
      chosen.load = undefined;
      chosen.ready = render(chosen.panel, load);
    }
    await chosen.ready;
  };
  const move = event => {
    const now = all.findIndex(p => p.tab === document.activeElement);
    const next = { ArrowRight: now + 1, ArrowDown: now + 1, ArrowLeft: now - 1, ArrowUp: now - 1, Home: 0, End: all.length - 1 }[event.key];
    if (next === undefined || now < 0) return;
    event.preventDefault();
    const { id, tab } = all.at(next % all.length);
    open(id);
    tab.focus();
  };
  // The steps of a setup that is over are not places to go back to.
  const been = way(isAlone, id => all.some(p => p.id === id) ? open(id, true) : history.back());
  open(opened.get('app') ?? parts[0].id);
  return {
    list: h('div', { role: 'tablist', 'aria-label': 'NeverFin', class: 'nf-tablist', onkeydown: move }, all.map(p => p.tab)),
    main,
    open,
    /** Opens the tab where something is and goes there. */
    async reveal(id, find) {
      await open(id);
      find()?.focus();
    }
  };
}

const SOURCES = [
  ['MangaUpdates', 'https://www.mangaupdates.com'],
  ['AniList', 'https://anilist.co'],
  ['MangaBaka', 'https://mangabaka.org'],
  ['Fribb/anime-lists', 'https://github.com/Fribb/anime-lists']
];

export function credits() {
  const link = (text, href) => h('a', { href, target: '_blank', rel: 'noopener' }, text);
  return h('footer', { class: 'nf-foot' },
    h('p', {}, link(t('page.footer.source'), REPOSITORY)),
    h('p', {}, t('page.footer.data') + ' ', SOURCES.map(([name, url], i) => [i ? ', ' : '', link(name, url)])),
    h('p', {}, t('page.footer.unofficial')));
}

/** What each place is waiting for: only the last thing asked for may fill it. */
const turns = new WeakMap();

/**
 * Loads a page and, when that fails or takes too long, says so and offers to try again.
 * @param again what to try again, when it is more than this
 * @returns whether this is still what was asked for last
 */
export async function render(root, build, again = () => render(root, build, again)) {
  const turn = {};
  turns.set(root, turn);
  const failed = error => {
    console.error('NeverFin', error);
    // The texts themselves may be what failed to load, so English is written here.
    const either = (key, fallback) => texts[key] ?? fallback;
    fill(root, h('section', { class: 'nf-card nf-error', role: 'alert' },
      error.status === 401 ? h('h2', {}, either('page.problem.signedout', 'Your sign-in to Jellyfin is over. Reload the page and sign in again.'))
        : [h('h2', {}, either('page.error.title', 'NeverFin did not answer')), h('p', {}, either('page.error.help', 'Check that Jellyfin is running, then try again.'))],
      h('div', {}, button(either('page.retry', 'Try again'), () => {
        // The button goes away: without this who uses the keyboard would start from the top of the page.
        root.tabIndex = -1;
        root.focus();
        fill(root);
        again();
      }))));
    root.removeAttribute('aria-busy');
  };
  root.setAttribute('aria-busy', 'true');
  // Nobody waits in front of a logo for ever. If the answer comes after all, it takes the place of these words.
  const late = setTimeout(() => turns.get(root) === turn && !root.firstElementChild && failed(new Error('No answer yet')), 15000);
  let found, problem;
  try {
    found = await build();
  } catch (error) {
    problem = error;
  }
  clearTimeout(late);
  if (turns.get(root) !== turn) return false;
  if (problem) failed(problem);
  else fill(root, found);
  root.removeAttribute('aria-busy');
  return true;
}
