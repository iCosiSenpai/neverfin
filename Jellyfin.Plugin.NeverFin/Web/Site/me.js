/* NeverFin on its own, outside Jellyfin's dashboard: the sign-in, then the same page. As an app on a phone it stays signed in. */
import { PLAIN, act, add, api, brand, button, call, card, credits, field, fox, h, loadTexts, render, say, sponsors, statusLine, t, use } from './common.js';
import { open } from './app.js';
import { isInstalled } from './install.js';

const BASE = document.baseURI.replace(/\/$/, '');
const KEY = 'neverfin';
const root = document.querySelector('main');
const hint = navigator.language;

// Jellyfin may stand under a path of its own: also what is asked for before anybody signs in must go there.
use(BASE);

/** In a browser our own sign-in lasts as long as its tab: on a shared computer the next person must not find it. An app belongs to one person. */
const ours = () => isInstalled() ? localStorage : sessionStorage;

/** The browser's memory may be switched off: then the page works until it is closed. */
let mine;
const memory = {
  get(place, key) {
    try {
      return JSON.parse(place().getItem(key));
    } catch {
      return null;
    }
  },
  set(value) {
    try {
      if (value) ours().setItem(KEY, JSON.stringify(value));
      else ours().removeItem(KEY);
    } catch { /* see above */ }
  }
};

/** What Jellyfin wants to know about who signs in. */
function device() {
  const id = Array.from(crypto.getRandomValues(new Uint8Array(12)), b => b.toString(16).padStart(2, '0')).join('');
  return `MediaBrowser Client="NeverFin", Device="${isInstalled() ? 'App' : 'Browser'}", DeviceId="${id}", Version="1"`;
}

/** Tries our sign-in, then the one of Jellyfin in the same browser. Gives the one that works and who it is, or nothing. */
async function resume() {
  const first = async tokens => {
    for (const token of tokens.filter(Boolean)) {
      use(BASE, token);
      try {
        return { token, known: await api('Me') };
      } catch (error) {
        if (![401, 403, 404].includes(error.status)) throw error;
      }
    }
  };
  const own = await first([mine, memory.get(ours, KEY)?.token]);
  if (own) return own;
  // The browser may know several Jellyfin servers: only the sign-in for this one is any good.
  const servers = memory.get(() => localStorage, 'jellyfin_credentials')?.Servers ?? [];
  if (!servers.length) return;
  const { Id } = await call('/System/Info/Public', undefined, '');
  return first(servers.filter(s => s.Id === Id).map(s => s.AccessToken));
}

function signIn(result) {
  mine = result.AccessToken;
  memory.set({ token: mine });
  return begin();
}

function signInCard() {
  const status = statusLine();
  const submit = button(t('page.signin.enter'));
  const form = h('form', { class: 'nf-stack', onsubmit: event => {
    event.preventDefault();
    const [user, password] = form.querySelectorAll('input');
    act(submit, status, t('page.signin.busy'), async () => {
      let result;
      try {
        result = await call('/Users/AuthenticateByName', { Username: user.value, Pw: password.value }, device());
      } catch (error) {
        if (error.status !== 401 && error.status !== 403) throw error;
        password.select();
        return 'signin';
      }
      await signIn(result);
    });
  } },
  field('nf-user', t('page.signin.user'), { type: 'text', autocomplete: 'username', autocapitalize: 'none', required: true }),
  field('nf-password', t('page.signin.password'), { type: 'password', autocomplete: 'current-password' }),
  h('div', { class: 'nf-row' }, submit),
  status);
  const quick = h('div', { class: 'nf-stack' });
  call('/QuickConnect/Enabled', undefined, '').then(isOn => isOn && add(quick, quickConnect()), () => { /* the form above is enough */ });
  return card('nf-signin', t('page.signin.title'), form, quick);
}

/** Signs in with a code approved from a device that already is. */
function quickConnect() {
  const status = statusLine();
  const start = button(t('page.signin.quick'), () => act(start, status, '', async () => {
    const authorization = device();
    const { Code, Secret } = await call('/QuickConnect/Initiate', {}, authorization);
    const text = t('page.signin.quick.code', { code: Code });
    say(status, text, '');
    (async () => {
      while (status.isConnected && status.textContent === text) {
        await new Promise(done => setTimeout(done, 3000));
        let answer;
        try {
          answer = await call('/QuickConnect/Connect?secret=' + encodeURIComponent(Secret), undefined, authorization);
        } catch (error) {
          if (error.status) return say(status, t('page.problem.expired'), 'nf-bad');
          continue;
        }
        if (answer.Authenticated && status.isConnected) return signIn(await call('/Users/AuthenticateWithQuickConnect', { Secret }, authorization));
      }
    })().catch(() => say(status, t('page.problem.request', { service: 'Jellyfin' }), 'nf-bad'));
  }), PLAIN);
  return h('div', { class: 'nf-stack' }, start, status);
}

const welcome = () => h('div', { class: 'nf-main nf-setup' }, brand(),
  fox(h('h2', {}, t('page.tagline')), h('p', {}, t('page.signin.help'))), signInCard(), sponsors(), credits());

/** What is behind is not to be seen any more: going back goes past it. */
const closeWay = () => { onpopstate = ({ state }) => state?.neverfin && history.back(); };

async function leave() {
  const token = mine ?? memory.get(ours, KEY)?.token;
  if (token) {
    // Only our own sign-in: the one of Jellyfin in the same browser is not ours to end.
    use(BASE, token);
    try {
      await call('/Sessions/Logout', {});
    } catch (error) {
      // Already over is fine. Without an answer it would still be open on the server: better to say so than to look signed out.
      if (error.status !== 401 && error.status !== 403) throw error;
    }
    mine = undefined;
    memory.set();
  }
  closeWay();
  await render(root, () => [welcome()]); // and nothing that is still on its way takes its place
  root.querySelector('input').focus();
}

/** The sign-in is over, for example because it was ended from another device. */
function lost() {
  mine = undefined;
  memory.set();
  closeWay();
  return begin();
}

export async function begin() {
  let found;
  const early = loadTexts(hint).catch(() => { /* asked again below */ });
  const isLast = await render(root, async () => {
    found = await resume();
    if (found) return [];
    await early;
    await loadTexts(hint);
    document.documentElement.lang = t('page.lang');
    return [welcome()];
  }, begin);
  if (found && isLast) await open(root, { base: BASE, ...found, hint, isAlone: true, leave, lost, wanted: location.hash === '#app' ? 'app' : undefined });
}
