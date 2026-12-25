/* The personal page: whoever has a Jellyfin account decides where their messages arrive. */
import { LINK, PLAIN, act, activityList, api, button, call, card, field, footer, h, languageForm, loadTexts, render, say, statusLine, t, tabs, use } from './common.js';
import { channelList } from './channels.js';
import { choicesForm, zoneHere } from './choices.js';
import { seriesCards } from './series.js';

const BASE = document.baseURI.replace(/\/$/, '');
const KEY = 'neverfin';
const root = document.querySelector('main');

/** This page's own sign-in lasts as long as its tab: on a shared computer the next person must not find it. */
const tab = () => sessionStorage;
const browser = () => localStorage;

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
      if (value) sessionStorage.setItem(KEY, JSON.stringify(value));
      else sessionStorage.removeItem(KEY);
    } catch { /* see above */ }
  }
};

/** What Jellyfin wants to know about who signs in. */
function device() {
  const id = Array.from(crypto.getRandomValues(new Uint8Array(12)), b => b.toString(16).padStart(2, '0')).join('');
  return `MediaBrowser Client="NeverFin", Device="Browser", DeviceId="${id}", Version="1"`;
}

/** Tries the sign-in of this page, then the one of Jellyfin in the same browser. Gives the person, or nothing. */
async function resume() {
  const { Id } = await call('/System/Info/Public', undefined, '');
  const tokens = [
    mine,
    memory.get(tab, KEY)?.token,
    ...(memory.get(browser, 'jellyfin_credentials')?.Servers ?? []).filter(s => s.Id === Id).map(s => s.AccessToken)
  ].filter(Boolean);
  for (const token of tokens) {
    use(BASE, token);
    try {
      return await api('Me');
    } catch (error) {
      if (![401, 403, 404].includes(error.status)) throw error;
    }
  }
}

function signIn(result) {
  mine = result.AccessToken;
  memory.set({ token: mine });
  use(BASE, result.AccessToken);
  return render(root, page);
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
  call('/QuickConnect/Enabled', undefined, '').then(isOn => isOn && quick.append(quickConnect()), () => { /* the form above is enough */ });
  return card('nf-signin', t('page.signin.title'), h('p', { class: 'nf-muted' }, t('page.signin.help')), form, quick);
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

function header(person) {
  return h('header', { class: 'nf-head' },
    h('div', { class: 'nf-row' },
      h('img', { src: 'NeverFin/Web/logo.svg', alt: '', width: '64', height: '64' }),
      h('h1', {}, person ? t('page.me.title', { user: person.Name }) : t('page.tagline'))),
    h('p', { class: 'nf-muted' }, t('page.me.intro')));
}

async function page() {
  const person = await resume();
  if (!person) return [header(), signInCard(), footer()];
  const status = statusLine();
  const leave = async () => {
    const token = mine ?? memory.get(tab, KEY)?.token;
    if (token) {
      // Only the sign-in of this page: the one of Jellyfin in the same browser is not ours to end.
      use(BASE, token);
      await call('/Sessions/Logout', {}).catch(() => { /* already over */ });
      mine = undefined;
      memory.set();
    }
    root.replaceChildren(header(), signInCard(), footer());
    root.querySelector('input').focus();
  };
  const forget = button(t('page.me.forget'), () => {
    if (!confirm(t('page.me.forget.sure'))) return;
    act(forget, status, '', async () => {
      await api('Me/Forget', {});
      await render(root, page);
    });
  }, LINK);
  const connected = ({ Channels }) => Channels.filter(c => c.Connection).map(c => c.Id);
  const save = async value => {
    const { Problem } = await api('Me/Choices', { Choices: value });
    if (Problem || person.IsChosen === (value !== null)) return Problem;
    // The page is drawn again, and the line under the form goes with the old one.
    await render(root, page);
    const title = document.getElementById('nf-choices-card');
    const status = statusLine();
    title.after(status);
    // From the next touch on the form speaks.
    for (const event of ['change', 'submit']) title.parentNode.addEventListener(event, () => status.remove(), { once: true });
    title.focus();
    say(status, t('page.settings.saved'), 'nf-ok');
  };
  const choices = choicesForm('nf-choice', person.Choices, {
    profiles: person.Profiles, channels: connected(person), zones: person.Zones, zone: person.IsChosen ? '' : zoneHere(person.Zones), save, isMine: person.IsChosen,
    preview: value => api('Me/Preview?language=' + encodeURIComponent(t('page.lang')), { Choices: value })
  });
  const again = async () => {
    const fresh = await api('Me');
    choices.offer(connected(fresh));
    return fresh;
  };
  return [
    header(person),
    tabs('me', [
      { id: 'series', title: t('page.tab.series'), content: seriesCards(person, 'Me') },
      { id: 'choices', title: t('page.tab.choices'), content: card('nf-choices-card', t('page.choices.title'), !person.IsChosen && h('p', { class: 'nf-muted' }, t('page.choices.following')), choices.node) },
      { id: 'channels', title: t('page.tab.channels'), content: card('nf-channels', t('page.me.channels'), person.Channels.length
        ? channelList(person, 'Me', again)
        : h('p', {}, t('page.me.none'))) },
      { id: 'more', title: t('page.tab.more'), content: [
        card('nf-activity', t('page.me.activity'), activityList(person.Activity, true)),
        card('nf-language-card', t('page.settings.title'), languageForm('nf-language', person, body => api('Me/Settings', body)),
          h('div', { class: 'nf-row' }, button(t('page.me.other'), leave, LINK), forget), status)] }
    ], person.Channels.some(c => c.Connection) || !person.Channels.length ? 'series' : 'channels').node,
    footer()
  ];
}

use(BASE, '');
render(root, async () => {
  await loadTexts(navigator.language);
  document.documentElement.lang = t('page.lang');
  return page();
});
