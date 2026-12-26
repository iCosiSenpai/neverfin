/*
 * The dashboard loads this file as a module and calls its default export with the page.
 * The rest comes from /NeverFin/Web: it is the same page that stands on its own at /NeverFin.
 */
// All at once: otherwise the browser finds them one step after the other, and every step is a trip to the server.
import '../NeverFin/Web/common.js';
import '../NeverFin/Web/install.js';
import '../NeverFin/Web/channels.js';
import '../NeverFin/Web/choices.js';
import '../NeverFin/Web/series.js';
import { open } from '../NeverFin/Web/app.js';

export default function (view) {
  view.addEventListener('viewshow', () => open(view.querySelector('.nf'), {
    base: ApiClient.serverAddress(),
    token: ApiClient.accessToken(),
    hint: document.documentElement.lang
  }));
}
