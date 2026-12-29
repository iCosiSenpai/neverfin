/* The whole message inside Jellyfin, after the last episode. Loaded by screen.js when there is one. */
import { add, button, h, loadTexts, markButtons, messageBody, statusLine, t, use } from './common.js';

/** The page has no styles of ours until it needs them. Without them the message can still be read, so it does not wait for long. */
const style = () => new Promise(done => {
  const href = new URL('neverfin.css', import.meta.url).href;
  if ([...document.styleSheets].some(s => s.href === href)) return done();
  add(document.head, h('link', { rel: 'stylesheet', href, onload: done, onerror: done }));
  setTimeout(done, 2000);
});

export async function popup(base, token, { Language, Message }) {
  use(base, token);
  await Promise.all([loadTexts(Language), style()]);
  document.querySelector('.nf-popup')?.close();

  const status = statusLine();
  const buttons = Message.Buttons.flat();
  const marks = buttons.length > 0 && markButtons(
    { Anime: buttons[0].Anime, HasBook: buttons.some(b => b.Mark === 'read'), Marks: buttons.filter(b => b.IsOn).map(b => b.Mark) },
    buttons[0].About, 'Me', status, now => marks.draw(now));
  const gone = new AbortController();
  const dialog = h('dialog', { class: 'nf-page nf-popup', lang: Language, 'aria-labelledby': 'nf-popup-title' },
    h('div', { class: 'nf' },
      // It takes the focus, so that the key that closed the video presses nothing here.
      h('h2', { id: 'nf-popup-title', tabindex: '-1', autofocus: true }, Message.Title),
      messageBody(Message),
      marks && marks.box,
      status,
      h('div', { class: 'nf-row nf-popup-end' },
        button(t('page.screen.close'), () => dialog.close()),
        h('a', { href: base + '/NeverFin', target: '_blank', rel: 'noopener' }, t('page.screen.mine')))));
  dialog.addEventListener('click', event => event.target === dialog && dialog.close());
  dialog.addEventListener('keydown', event => event.stopPropagation()); // Jellyfin has shortcuts for the whole page
  dialog.addEventListener('close', () => {
    gone.abort();
    dialog.remove();
  });
  addEventListener('popstate', () => dialog.close(), { signal: gone.signal }); // the way back is a way out
  add(document.body, dialog);
  dialog.showModal();
}
