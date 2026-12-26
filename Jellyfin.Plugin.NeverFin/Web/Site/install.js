/* NeverFin as an app on a phone or a computer: how to have it, for the device of who is reading. */
import { LINK, PLAIN, act, api, button, card, copyBox, fill, h, home, icon, instructions, qrCode, statusLine, t } from './common.js';

const HIDDEN = 'neverfin.app.hidden';

/** Some browsers offer to install it by themselves: the offer comes once, and early. */
let offer;
addEventListener('beforeinstallprompt', event => {
  event.preventDefault();
  offer = event;
  document.dispatchEvent(new Event('nf-offer'));
});

export const isInstalled = () => matchMedia('(display-mode: standalone)').matches || navigator.standalone === true;

/** An iPad says that it is a Mac, but no Mac has a touch screen. */
const device = () => /iPhone|iPad|iPod/.test(navigator.userAgent) || (/Macintosh/.test(navigator.userAgent) && navigator.maxTouchPoints > 1) ? 'iphone'
  : /Android/.test(navigator.userAgent) ? 'android' : 'computer';

const isHidden = () => {
  try {
    return localStorage.getItem(HIDDEN) !== null;
  } catch {
    return false; // the browser's memory is switched off
  }
};

/** Installs it at once, where the browser lets a page do it. */
function installButton() {
  const status = statusLine();
  const node = button(t('page.app.install'), () => act(node, status, '', async () => {
    const mine = offer;
    offer = undefined;
    await mine.prompt();
    const { outcome } = await mine.userChoice;
    box.replaceChildren(h('p', { class: 'nf-ok' }, t(outcome === 'accepted' ? 'page.app.installed' : 'page.app.later')));
  }));
  const box = h('div', { class: 'nf-stack', hidden: !offer }, node, status);
  document.addEventListener('nf-offer', () => { box.hidden = false; });
  return box;
}

/** The steps for one kind of device. */
const steps = kind => h('div', { class: 'nf-group' },
  instructions('page.app.' + kind),
  kind !== 'iphone' && location.protocol === 'http:' && h('p', { class: 'nf-muted' }, t('page.app.http')));

/**
 * How to have the app.
 * @param isAlone the reader is on the page that becomes the app; inside Jellyfin's dashboard they have to open it first
 */
export function appPart({ path, isAlone }) {
  if (isInstalled()) return h('p', { class: 'nf-ok' }, t('page.app.here'));
  const mine = device();
  const others = ['iphone', 'android', 'computer'].filter(kind => kind !== mine);
  const phone = h('div', { class: 'nf-code' });
  if (mine === 'computer') {
    // Whoever reads on a computer has the phone in their pocket: it only has to look at the screen.
    api(`${path}/App?at=${encodeURIComponent(home())}`).then(found => found && fill(phone,
      qrCode(found.Qr, t('page.app.qr')),
      h('div', { class: 'nf-stack' }, h('p', {}, t('page.app.scan')), copyBox('nf-app-address', t('page.app.address'), found.Url))), () => { /* the steps below are enough */ });
  }
  return h('div', { class: 'nf-group' },
    h('p', {}, t('page.app.why')),
    installButton(),
    phone,
    h('h3', {}, t('page.app.on.' + mine)),
    !isAlone && h('p', {}, h('a', { class: PLAIN, href: home() + '#app', target: '_blank', rel: 'noopener' }, t('page.app.open'))),
    steps(mine),
    others.map(kind => h('details', {}, h('summary', {}, t('page.app.on.' + kind)), steps(kind))));
}

export const appCard = ctx => card('nf-app', t('page.app.title'), appPart(ctx));

/** The offer in plain sight, until the app is there or somebody says no. */
export function appBanner(show) {
  if (isInstalled() || isHidden()) return '';
  const banner = h('section', { class: 'nf-card nf-banner', 'aria-labelledby': 'nf-banner' },
    icon('phone'),
    h('div', { class: 'nf-group' },
      h('h2', { id: 'nf-banner' }, t('page.app.want')),
      h('p', {}, t('page.app.want.help')),
      h('div', { class: 'nf-row' },
        button(t('page.app.how'), show, PLAIN),
        button(t('page.app.no'), () => {
          try {
            localStorage.setItem(HIDDEN, '1');
          } catch { /* it comes back next time */ }
          banner.remove();
        }, LINK))));
  return banner;
}
