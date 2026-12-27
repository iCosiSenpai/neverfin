/*
 * The first file of NeverFin's page: it gets all the others. In Jellyfin's dashboard neverfin.html loads it and calls
 * show(); at /NeverFin, where the page stands on its own, it starts by itself.
 * It imports nothing at the top: when one file is lost, or is an old one that something on the way had kept, the browser
 * runs none of them and tells nobody, and the page would show its logo for ever.
 */
const isAlone = !!document.querySelector('main.nf');
/** Its address says the version, unless it came the other way: from Jellyfin, as NeverFinJs. */
const isDated = new URL(import.meta.url).pathname.endsWith('/start.js');
const WEB = new URL(isDated ? '../' : '../NeverFin/Web/', import.meta.url).href;

/** What the page is made of from the beginning, besides its own first part. */
const PARTS = ['common', 'install', 'channels', 'choices', 'series'];

const wait = seconds => new Promise(done => setTimeout(done, seconds * 1000));

/** Gives up after a while. */
const late = seconds => wait(seconds).then(() => { throw new Error(`No answer in ${seconds} seconds`); });

/** The address of the files of today. It changes with every version, so an old file is never taken for a new one. */
async function today() {
  const response = await fetch(WEB + '../Build', { cache: 'no-store' });
  const build = await response.text();
  // Something in front of the server may answer in its place, with a page of its own.
  if (!/^[0-9a-f]{32}$/.test(build)) throw new Error('Build: ' + response.status);
  return WEB + build;
}

/** Gets the styles, once for each address. At the end of the page, where they keep nothing else waiting. */
const styled = folder => new Promise(done => {
  const href = folder + '/neverfin.css';
  if ([...document.styleSheets].some(s => s.href === href)) return done();
  document.body.append(Object.assign(document.createElement('link'), { rel: 'stylesheet', href, onload: done, onerror: done }));
});

/** Everything at once: otherwise the browser finds the files one step after the other, and every step is a trip to the server. */
async function from(folder, name) {
  const style = styled(folder);
  const [page] = await Promise.all([name, ...PARTS].map(part => import(`${folder}/${part}.js`)
    // The browser does not always say which one.
    .catch(error => { throw new Error(`${part}.js: ${error.message}`); })));
  // Without its styles the page can still be read: it does not stop for them, and they may come later.
  await Promise.race([style, wait(2)]);
  return page;
}

async function get(name) {
  const first = isDated ? from(new URL('.', import.meta.url).href.slice(0, -1), name) : today().then(folder => from(folder, name));
  try {
    return await Promise.race([first, late(10)]);
  } catch (error) {
    console.warn('NeverFin', error);
    // Once more, at an address that nothing on the way has seen yet. The first try may still make it before.
    const second = today().then(folder => from(`${folder}.${Date.now()}`, name));
    return Promise.race([Promise.any([first, second]), late(10)]);
  }
}

/** Says that something is missing, in the language of the reader if at least the texts arrive. */
async function sorry(root, error, isMine, again) {
  const language = isAlone ? navigator.language : document.documentElement.lang;
  const texts = await Promise.race([fetch(`${WEB}../Strings?language=${encodeURIComponent(language)}`).then(r => r.json()), late(3)]).catch(() => ({}));
  if (!isMine()) return;
  const line = (tag, text, look) => Object.assign(document.createElement(tag), { textContent: text, className: look ?? '' });
  const card = line('section', '', 'nf-card nf-error');
  const button = line('button', texts['page.retry'] ?? 'Try again', 'nf-btn');
  button.type = 'button';
  button.addEventListener('click', () => {
    // The button goes away: without this who uses the keyboard would start from the top of the page.
    root.tabIndex = -1;
    root.focus();
    root.replaceChildren();
    again();
  });
  card.setAttribute('role', 'alert');
  card.append(
    line('h2', texts['page.error.lost'] ?? 'A part of NeverFin did not arrive'),
    line('p', texts['page.error.lost.help'] ?? 'Check your connection, then try again. If it happens again, turn off for this address the extensions of the browser that block ads or scripts.'),
    // The reasons, without the address of the server: people send photos of it.
    Object.assign(line('p', [...new Set((error.errors ?? [error]).map(e => e.message.replace(/:? ?https?:\S+/g, '')))].join(' / '), 'nf-muted'), { lang: 'en' }),
    line('div', ''));
  card.lastChild.append(button);
  root.replaceChildren(card);
  root.removeAttribute('aria-busy');
}

let page;

/** Jellyfin may show a page again while it is still on its way: only the last time counts. */
const turns = new WeakMap();

async function start(root, name, show) {
  const turn = {};
  const isMine = () => turns.get(root) === turn;
  turns.set(root, turn);
  root.setAttribute('aria-busy', 'true');
  let found;
  try {
    found = await (page ??= get(name));
  } catch (error) {
    console.error('NeverFin', error);
    page = undefined;
    return sorry(root, error, isMine, () => start(root, name, show));
  }
  if (isMine()) return show(found);
}

/** Shows NeverFin in Jellyfin's dashboard. */
export const show = root => start(root, 'app', ({ open }) => open(root, {
  base: ApiClient.serverAddress(),
  token: ApiClient.accessToken(),
  hint: document.documentElement.lang
}));

/** What Jellyfin calls, where the lines in neverfin.html could not run. */
export default function (view) {
  view.addEventListener('viewbeforeshow', () => show(view.querySelector('.nf'))); // "viewshow" may never come: see there
}

if (isAlone) start(document.querySelector('main'), 'me', ({ begin }) => begin());
