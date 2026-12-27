/*
 * The first file of NeverFin's page: it gets all the others. Jellyfin's dashboard loads it as a module and calls its default
 * export; at /NeverFin, where the page stands on its own, it starts by itself.
 * It imports nothing at the top: when one file is lost, or is an old one that something on the way had kept, the browser
 * runs none of them and tells nobody, and the page would show its logo for ever.
 */
const isAlone = document.body.classList.contains('nf-alone');
const WEB = new URL(isAlone ? '../' : '../NeverFin/Web/', import.meta.url).href;

/** What the page is made of from the beginning, besides its own first part. */
const PARTS = ['common', 'install', 'channels', 'choices', 'series'];

/** Gives up after a while. */
const late = seconds => new Promise((_, fail) => setTimeout(() => fail(new Error(`No answer in ${seconds} seconds`)), seconds * 1000));

/** The address of the files of today. It changes with every version, so an old file is never taken for a new one. */
async function today() {
  const response = await fetch(WEB + '../Build', { cache: 'no-store' });
  if (!response.ok) throw new Error('Build: ' + response.status);
  return WEB + await response.text();
}

/** Without its styles the page can still be read, so it does not stop for them. */
const styled = folder => new Promise(done => {
  const href = folder + '/neverfin.css';
  if ([...document.styleSheets].some(s => s.href === href)) return done();
  document.head.append(Object.assign(document.createElement('link'), { rel: 'stylesheet', href, onload: done, onerror: done }));
});

/** Everything at once: otherwise the browser finds the files one step after the other, and every step is a trip to the server. */
async function from(folder, name) {
  const [page] = await Promise.all([...[name, ...PARTS].map(part => import(`${folder}/${part}.js`)), styled(folder)]);
  return page;
}

async function get(name) {
  // On its own the page was sent with the address in it.
  const first = isAlone ? from(new URL('.', import.meta.url).href.slice(0, -1), name) : today().then(folder => from(folder, name));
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
async function sorry(root, again) {
  const language = isAlone ? navigator.language : document.documentElement.lang;
  const texts = await Promise.race([fetch(`${WEB}../Strings?language=${encodeURIComponent(language)}`).then(r => r.json()), late(3)]).catch(() => ({}));
  const line = (tag, text, look) => Object.assign(document.createElement(tag), { textContent: text, className: look ?? '' });
  const card = line('section', '', 'nf-card nf-error');
  const button = line('button', texts['page.retry'] ?? 'Try again', 'nf-btn');
  button.type = 'button';
  button.addEventListener('click', () => {
    root.replaceChildren();
    again();
  });
  card.setAttribute('role', 'alert');
  card.append(
    line('h2', texts['page.error.lost'] ?? 'A part of NeverFin did not arrive'),
    line('p', texts['page.error.lost.help'] ?? 'Check your connection, then try again.'),
    line('div', ''));
  card.lastChild.append(button);
  root.replaceChildren(card);
  root.removeAttribute('aria-busy');
}

let page;

async function start(root, name, show) {
  root.setAttribute('aria-busy', 'true');
  let found;
  try {
    found = await (page ??= get(name));
  } catch (error) {
    console.error('NeverFin', error);
    page = undefined;
    return sorry(root, () => start(root, name, show));
  }
  return show(found);
}

export default function (view) {
  const root = view.querySelector('.nf');
  view.addEventListener('viewshow', () => start(root, 'app', ({ open }) => open(root, {
    base: ApiClient.serverAddress(),
    token: ApiClient.accessToken(),
    hint: document.documentElement.lang
  })));
}

if (isAlone) start(document.querySelector('main'), 'me', ({ begin }) => begin());
