/*
 * NeverFin's page. Jellyfin loads this file as a module and calls its default export with the page.
 * Every text that comes from outside goes through textContent, never through HTML.
 */

const REPOSITORY = 'https://github.com/iCosiSenpai/neverfin';

let texts = {};

/** Text by key, with its {placeholders} filled. */
function t(key, values = {}) {
  return (texts[key] ?? key).replace(/\{(\w+)\}/g, (whole, name) => values[name] ?? whole);
}

/** Creates an element: h('p', { class: 'x', onclick: f }, 'text', otherElement). */
function h(tag, props = {}, ...children) {
  const node = document.createElement(tag);
  for (const [name, value] of Object.entries(props)) {
    if (name.startsWith('on')) node.addEventListener(name.slice(2), value);
    else if (value === true) node.setAttribute(name, '');
    else if (value !== false && value != null) node.setAttribute(name, value);
  }
  node.append(...children.flat().filter(c => c != null && c !== false));
  return node;
}

function get(path) {
  return ApiClient.getJSON(ApiClient.getUrl('NeverFin/' + path));
}

function post(path, body = {}) {
  return ApiClient.ajax({
    type: 'POST',
    url: ApiClient.getUrl('NeverFin/' + path),
    data: JSON.stringify(body),
    contentType: 'application/json'
  });
}

function libraryCard(library) {
  const { Total: total, Recognised: recognised, Unknown: unknown } = library;
  const card = h('section', { class: 'nf-card', 'aria-labelledby': 'nf-library' },
    h('h2', { id: 'nf-library' }, t('page.library.title')));
  if (!total) {
    card.append(h('p', {}, t('page.library.empty')));
    return card;
  }
  const bar = h('span');
  bar.style.width = (100 * recognised / total) + '%';
  card.append(
    h('p', {}, t(unknown.length ? 'page.library.some' : 'page.library.all', { recognised, total })),
    h('div', { class: 'nf-meter', 'aria-hidden': 'true' }, bar),
    h('p', { class: 'nf-muted' }, t('page.library.help')));
  if (unknown.length) {
    card.append(...[
      h('h3', {}, t('page.library.unknown')),
      h('ul', { class: 'nf-list' }, unknown.map(name => h('li', {}, name))),
      total - recognised > unknown.length && h('p', {}, t('page.library.more', { count: total - recognised - unknown.length })),
      h('p', { class: 'nf-muted' }, t('page.library.fix'))].filter(Boolean));
  }
  return card;
}

function settingsCard(status) {
  // The browser knows the name of every language, so a new translation needs no other text.
  const names = new Intl.DisplayNames([document.documentElement.lang || 'en'], { type: 'language' });
  const name = code => names.of(code) ?? code;
  const select = h('select', { id: 'nf-language' },
    h('option', { value: 'auto' }, t('page.settings.language.auto', { language: name(status.ServerLanguage) })),
    status.Languages.map(code => h('option', { value: code }, name(code))));
  select.value = status.Language;
  const result = h('span', { role: 'status' });
  const button = h('button', { type: 'submit', class: 'nf-btn' }, t('page.settings.save'));
  const save = async event => {
    event.preventDefault();
    if (button.getAttribute('aria-disabled')) return;
    button.setAttribute('aria-disabled', 'true');
    result.className = 'nf-muted';
    result.textContent = t('page.settings.saving');
    try {
      await post('Settings', { Language: select.value });
      result.className = 'nf-ok';
      result.textContent = t('page.settings.saved');
    } catch {
      result.className = 'nf-bad';
      result.textContent = t('page.settings.failed');
    }
    button.removeAttribute('aria-disabled');
  };
  return h('form', { class: 'nf-card', 'aria-labelledby': 'nf-settings', onsubmit: save },
    h('h2', { id: 'nf-settings' }, t('page.settings.title')),
    h('div', { class: 'nf-field' }, h('label', { for: 'nf-language' }, t('page.settings.language')), select),
    h('div', { class: 'nf-row' }, button, result));
}

async function render(root) {
  root.setAttribute('aria-busy', 'true');
  try {
    texts = await get('Strings?language=' + encodeURIComponent(document.documentElement.lang || ''));
    root.replaceChildren(h('p', { class: 'nf-muted', role: 'status' }, t('page.loading')));
    const [status, library] = await Promise.all([get('Status'), get('Library')]);
    root.replaceChildren(
      h('header', { class: 'nf-head' },
        h('h1', {}, t('page.tagline')),
        h('p', { class: 'nf-muted' }, t('page.intro'))),
      libraryCard(library),
      settingsCard(status),
      h('p', { class: 'nf-muted' }, t('page.soon')),
      h('footer', { class: 'nf-foot' },
        h('span', {}, `NeverFin ${status.Version}. `, h('a', { href: REPOSITORY, target: '_blank', rel: 'noopener' }, t('page.footer.source'))),
        h('span', {}, t('page.footer.unofficial'))));
  } catch (error) {
    console.error('NeverFin', error);
    // The texts themselves may be what failed to load, so English is written here.
    const say = (key, fallback) => texts[key] ?? fallback;
    root.replaceChildren(h('section', { class: 'nf-card nf-error', role: 'alert' },
      h('h2', {}, say('page.error.title', 'NeverFin did not answer')),
      h('p', {}, say('page.error.help', 'Check that Jellyfin is running, then try again.')),
      h('div', {}, h('button', { type: 'button', class: 'nf-btn', onclick: () => render(root) }, say('page.retry', 'Try again')))));
  }
  root.removeAttribute('aria-busy');
}

export default function (view) {
  view.addEventListener('viewshow', () => render(view.querySelector('.nf')));
}
