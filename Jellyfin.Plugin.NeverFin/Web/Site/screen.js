/*
 * The only script NeverFin adds to Jellyfin's page. It waits for a video to be closed and asks whether there is something
 * to say about it. Everything else is loaded only then, and whatever goes wrong here stays here.
 */
const VIDEO = '#/video';

/** How many times to ask. Each answer takes up to 25 seconds, and finding a story for the first time can take a while. */
const TIMES = 3;

let wasVideo = false;
let asking = new AbortController();

async function ask({ signal }) {
  const client = window.ApiClient;
  // On a television there is no way to open a link: Jellyfin shows its line there, which says what matters.
  if (!client?.accessToken?.() || document.documentElement.classList.contains('layout-tv')) return;
  const [base, token] = [client.serverAddress(), client.accessToken()];
  for (let i = 0; i < TIMES; i++) {
    const response = await fetch(`${base}/NeverFin/Me/Screen?language=${encodeURIComponent(document.documentElement.lang)}`, { headers: { Authorization: `MediaBrowser Token="${token}"` }, signal });
    if (response.status === 200) {
      const [message, { popup }] = await Promise.all([response.json(), import('./popup.js')]);
      if (!signal.aborted) await popup(base, token, message);
      return;
    }
    if (response.status !== 204) return;
  }
}

document.addEventListener('viewshow', () => {
  const isVideo = location.hash.startsWith(VIDEO);
  if (isVideo || wasVideo) asking.abort();
  if (wasVideo && !isVideo) {
    const mine = asking = new AbortController();
    ask(mine).catch(error => mine.signal.aborted || console.warn('NeverFin', error));
  }
  wasVideo = isVideo;
});
