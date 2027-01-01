/* NeverFin as an app on a phone or a computer: how to have it, for the device of who is reading. */
import { LINK, PLAIN, act, api, brand, button, card, copyBox, device, file, fill, fox, h, home, icon, qrCode, statusLine, t } from './common.js';

const HIDDEN = 'neverfin.app.hidden';

/** Some browsers offer to install it by themselves: the offer comes once, and early. */
let offer;
addEventListener('beforeinstallprompt', event => {
  event.preventDefault();
  offer = event;
  document.dispatchEvent(new Event('nf-offer'));
});

export const isInstalled = () => matchMedia('(display-mode: standalone)').matches || navigator.standalone === true;

/** What each step looks like on the screen of that device. */
const PICTURES = { iphone: ['share', 'add', 'fox'], android: ['dots', 'add', 'fox'], computer: ['install', 'fox'] };

/** The steps for one kind of device. They are all in sight: the menus of the browser cover the page while somebody follows them. */
function steps(kind) {
  const list = h('div', { class: 'nf-group' },
    h('ol', { class: 'nf-taps' }, PICTURES[kind].map((picture, i) => h('li', {},
      h('span', { class: 'nf-tap', 'aria-hidden': 'true' }, picture === 'fox' ? h('img', { src: file('logo.svg'), alt: '' }) : icon(picture)),
      h('div', {}, h('h3', {}, t(`page.app.${kind}.${i + 1}.title`)), h('p', { class: 'nf-muted' }, t(`page.app.${kind}.${i + 1}`)))))),
    kind !== 'iphone' && location.protocol === 'http:' && h('p', { class: 'nf-muted nf-small' }, t('page.app.http')));
  if (kind === 'iphone') return list;
  // Where the browser lets a page do it, one press is enough.
  const status = statusLine();
  const now = button(t('page.app.install'), () => act(now, status, '', async () => {
    const mine = offer;
    offer = undefined;
    await mine.prompt();
    const { outcome } = await mine.userChoice;
    if (outcome === 'accepted') return void fill(box, h('p', { class: 'nf-ok' }, t('page.app.installed')));
    draw();
  }));
  const box = h('div', { class: 'nf-stack' });
  const draw = () => fill(box, offer ? [now, status] : list);
  document.addEventListener('nf-offer', draw);
  draw();
  return box;
}

/**
 * How to have the app.
 * @param isAlone the reader is on the page that becomes the app; inside Jellyfin's dashboard a phone has to open it first
 */
export function appPart({ path, isAlone }) {
  if (isInstalled()) return h('p', { class: 'nf-ok' }, t('page.app.here'));
  const mine = device();
  if (mine !== 'computer') return isAlone ? steps(mine) : toPage('nf-btn');
  // Whoever reads on a computer has the phone in their pocket: it only has to look at the screen.
  const box = h('div', { class: 'nf-stack' });
  const here = () => fill(box, isAlone ? steps('computer') : toPage('nf-btn'));
  api(`${path}/App?at=${encodeURIComponent(home())}`).then(found => found
    ? fill(box, h('div', { class: 'nf-code' }, qrCode(found.Qr, t('page.app.qr')),
      h('div', { class: 'nf-stack' }, h('p', {}, t('page.app.scan')), copyBox('nf-app-address', t('page.app.address'), found.Url))),
    isAlone ? button(t('page.app.computer'), here, LINK) : h('a', { class: LINK, href: home() + '#app', target: '_blank', rel: 'noopener' }, t('page.app.computer')))
    : here(), here);
  return box;
}

/** NeverFin on its own, with these steps in front. */
const toPage = look => h('a', { class: look, href: home() + '#app', target: '_blank', rel: 'noopener' }, t('page.app.how'));

/** Only how to have the app, for who came for that. */
export function appPage(ctx, leave) {
  return h('div', { class: 'nf-app nf-app--setup' }, h('header', { class: 'nf-top' }, brand()),
    h('div', { class: 'nf-main nf-setup' },
      fox(h('h2', { tabindex: '-1' }, t('page.app.title')), h('p', {}, t('page.app.say'))),
      h('div', { class: 'nf-card' }, appPart(ctx)),
      h('div', { class: 'nf-row' }, button(t('page.app.leave'), leave, PLAIN))));
}

const canOpenHere = ({ isAlone }) => isAlone || device() === 'computer';

/** The way to those steps, among the other parts of the page. */
export const appCard = ctx => card('nf-app', t('page.app.title'), isInstalled() ? h('p', { class: 'nf-ok' }, t('page.app.here'))
  : [h('p', {}, t('page.app.why')), h('div', { class: 'nf-row' }, canOpenHere(ctx) ? button(t('page.app.how'), ctx.openApp, PLAIN) : toPage(PLAIN))]);

const isHidden = key => {
  try {
    return localStorage.getItem(key) !== null;
  } catch {
    return false; // the browser's memory is switched off
  }
};

/** An offer in plain sight, until it is taken or somebody says no. */
function banner(key, picture, title, text, action) {
  const box = h('section', { class: 'nf-card nf-banner', 'aria-labelledby': 'nf-banner' },
    icon(picture),
    h('div', { class: 'nf-group' },
      h('h2', { id: 'nf-banner' }, title),
      h('p', {}, text),
      h('div', { class: 'nf-row' }, action,
        button(t('page.app.no'), () => {
          try {
            localStorage.setItem(key, '1');
          } catch { /* it comes back next time */ }
          box.remove();
        }, LINK))));
  return box;
}

/** One thing at a time: first what makes the messages better, for who can do it, then the app. */
export function offers(ctx) {
  const ofAi = 'neverfin.ai.hidden';
  if (ctx.person.LacksAi && !isHidden(ofAi)) {
    return banner(ofAi, 'spark', t('page.ai.want'), t('page.ai.want.help'), button(t('page.ai.want.yes'), async () => {
      await ctx.go('manage', 'nf-manage-ai');
      await ctx.manage?.open('nf-manage-ai');
    }, PLAIN));
  }
  if (isInstalled() || isHidden(HIDDEN)) return '';
  return banner(HIDDEN, 'phone', t('page.app.want'), t('page.app.want.help'), canOpenHere(ctx) ? button(t('page.app.how'), ctx.openApp, PLAIN) : toPage(PLAIN));
}
