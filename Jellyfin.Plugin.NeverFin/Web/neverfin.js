/*
 * The dashboard loads this file as a module and calls its default export with the page.
 * The rest comes from /NeverFin/Web, which the personal page uses too.
 */
import { start } from '../NeverFin/Web/admin.js';

export default function (view) {
  view.addEventListener('viewshow', () => start(view.querySelector('.nf'), {
    base: ApiClient.serverAddress(),
    token: ApiClient.accessToken(),
    user: ApiClient.getCurrentUserId()
  }));
}
