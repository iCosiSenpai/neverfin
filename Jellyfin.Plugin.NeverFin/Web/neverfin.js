/*
 * The dashboard loads this file as a module and calls its default export with the page.
 * The rest comes from /NeverFin/Web: it is the same page that stands on its own at /NeverFin.
 */
import { open } from '../NeverFin/Web/app.js';

export default function (view) {
  view.addEventListener('viewshow', () => open(view.querySelector('.nf'), {
    base: ApiClient.serverAddress(),
    token: ApiClient.accessToken(),
    hint: document.documentElement.lang
  }));
}
