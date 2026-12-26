/* The series of a person: what they follow, what comes next, and how to add others. */
import { LINK, PLAIN, act, api, button, card, explained, field, h, image, markButtons, messageView, say, statusLine, t } from './common.js';

/** How many are in sight at first. Those that are followed come first, and are always there. */
const FEW = 8;

const list = names => new Intl.ListFormat(t('page.lang')).format(names);
const language = () => 'language=' + encodeURIComponent(t('page.lang'));

/** Which seasons and films of the story they finished. */
function parts({ Seasons, Others }) {
  return [
    Seasons.length > 0 && t(Seasons.length > 1 ? 'page.series.seasons' : 'page.series.season', { seasons: list(Seasons.map(String)) }),
    Others.length > 0 && list(Others)
  ].filter(Boolean).join(', ');
}

/** The picture is the one of this Jellyfin. Without it, the first letter of the title. */
function cover({ Picture, Title }) {
  const letter = h('span', { class: 'nf-cover', 'aria-hidden': 'true' }, [...Title][0]);
  if (!Picture) return letter;
  const picture = h('img', { class: 'nf-cover', src: image(Picture, 288), alt: '', loading: 'lazy', width: '64', height: '96', onerror: () => picture.replaceWith(letter) });
  return picture;
}

/** What comes after a story, asked for when somebody wants to know. */
function nextPart(item, path, status) {
  const box = h('div', { class: 'nf-group' });
  const look = button(t('page.series.next'), () => {
    if (box.hasChildNodes()) {
      box.replaceChildren();
      look.setAttribute('aria-expanded', 'false');
      return;
    }
    act(look, status, t('page.fix.looking'), async () => {
      const { Problem, Message } = await api(`${path}/Series/${item.Anime}/Next?${language()}`);
      if (Problem) return Problem;
      box.replaceChildren(messageView(Message));
      look.setAttribute('aria-expanded', 'true');
    });
  }, LINK, { 'aria-expanded': 'false', 'aria-label': `${t('page.series.next')}: ${item.Title}` });
  return { look, box };
}

/**
 * A person's series, and how to add others.
 * @param changed gets the series whenever they change
 * @returns the two cards
 */
export function seriesCards({ person, path, isAdmin }, changed) {
  const rows = h('ul', { class: 'nf-shelf' });
  const empty = h('p', {}, t('page.series.empty'));
  const count = h('p', { class: 'nf-muted' });
  const find = h('div', { hidden: true }, field('nf-series-find', t('page.series.find'), { type: 'search', oninput: () => arrange() }));
  const more = button('', () => {
    const first = lines[limit()]?.node;
    isAll = true;
    arrange();
    first?.querySelector('button').focus();
  }, LINK);
  let series = person.Series;
  let lines = [];
  let isAll = false;

  const isFollowed = item => item.Marks.includes('follow');
  const limit = () => isAll ? lines.length : Math.max(FEW, lines.filter(l => l.isFollowed).length);
  /** Decides which lines are in sight. */
  const arrange = () => {
    const wanted = find.querySelector('input').value.trim().toLocaleLowerCase();
    lines.forEach((line, i) => { line.node.hidden = wanted ? !line.text.includes(wanted) : i >= limit(); });
    more.hidden = Boolean(wanted) || lines.length <= limit();
    more.textContent = t('page.series.more', { count: lines.length - limit() });
  };
  const tell = () => {
    // What was just left is still in sight, for who changes their mind.
    count.textContent = t('page.series.count', { followed: series.filter(isFollowed).length, count: lines.length });
  };
  const draw = now => {
    series = now;
    lines = series.map(item => {
      // A button is for the whole story, and pressing it does not move the line: it would run away from under the finger.
      const status = statusLine();
      const marks = markButtons(item, item.Title, path, status, fresh => {
        series = fresh;
        lines.forEach(line => line.marks.draw(fresh));
        tell();
        changed(fresh);
      });
      const next = nextPart(item, path, status);
      return {
        marks,
        isFollowed: isFollowed(item),
        text: [item.Title, ...item.Others].join(' ').toLocaleLowerCase(),
        node: h('li', { class: 'nf-series' }, cover(item),
          h('div', { class: 'nf-series-title' }, h('h3', {}, item.Title), h('p', { class: 'nf-muted nf-small' }, parts(item))),
          h('div', { class: 'nf-row' }, marks.box, next.look),
          h('div', { class: 'nf-group' }, status, next.box))
      };
    });
    rows.replaceChildren(...lines.map(l => l.node));
    empty.hidden = series.length > 0;
    count.hidden = series.length === 0;
    find.hidden = series.length <= FEW;
    tell();
    arrange();
  };
  draw(series);
  return [
    card('nf-series', [t('page.series.title'), t('page.series.help')],
      h('div', { class: 'nf-row nf-count' }, count, button(t('page.series.add'), () => {
        const title = document.getElementById('nf-series-add');
        title.scrollIntoView({ block: 'start' });
        title.focus({ preventScroll: true });
      }, `${LINK} nf-stacked`)),
      find, empty, h('div', { class: 'nf-group' }, rows, more)),
    addCard(person, path, isAdmin, fresh => {
      draw(fresh);
      changed(fresh);
    })
  ];
}

/** Two ways to follow what was not finished under NeverFin's eyes. */
function addCard(person, path, isAdmin, draw) {
  const results = h('ul', { class: 'nf-rows', hidden: true });
  const status = statusLine();
  const search = button(t('page.fix.search'), undefined, PLAIN);
  const line = ({ Id, Title, Kind, Year }) => {
    const about = [Kind, Year].filter(Boolean).join(', ');
    const add = button(t('page.series.follow'), () => act(add, status, t('page.settings.saving'), async () => {
      const { Problem, Series } = await api(`${path}/Series/${Id}/Add`, {});
      if (Problem) return Problem;
      draw(Series);
      const mine = Series.find(s => s.Ids.includes(Id));
      add.replaceWith(h('span', { class: 'nf-ok', tabindex: '-1' }, t('page.series.followed')));
      say(status, t(`page.series.follow.${mine?.Silence ?? 'on'}`, { title: Title }), 'nf-ok');
    }), PLAIN, { 'aria-label': `${t('page.series.follow')}: ${Title}` });
    const isThere = person.Series.some(s => s.Ids.includes(Id) && s.Marks.includes('follow'));
    return h('li', {}, h('div', {}, h('strong', {}, Title), h('p', { class: 'nf-muted nf-small' }, about)), isThere ? h('span', { class: 'nf-ok' }, t('page.series.followed')) : add);
  };
  const form = h('form', { class: 'nf-stack', role: 'search', onsubmit: event => {
    event.preventDefault();
    act(search, status, t('page.loading'), async () => {
      results.hidden = true;
      const { Problem, Anime } = await api(`${path}/Series/Search?${language()}&title=${encodeURIComponent(form.elements.title.value)}`);
      if (Problem) return Problem;
      person = await api(path); // what is followed may have changed since the page was opened
      results.replaceChildren(...Anime.map(line));
      results.hidden = !Anime.length;
      say(status, t(Anime.length ? 'page.series.found' : 'page.series.notfound'));
    });
  } },
  field('nf-series-title', t('page.series.search'), { type: 'search', name: 'title', required: true, minlength: '2', maxlength: '100' }, t('page.series.search.help')),
  h('div', { class: 'nf-row' }, search));

  return card('nf-series-add', t('page.series.add'),
    earlierPart(path, isAdmin, draw),
    person.MaySearch && [form, status, results]);
}

/** Follows what was finished in this library before NeverFin came. */
export function earlierPart(path, isAdmin, draw) {
  const told = statusLine();
  const [label, help] = explained(h('strong', {}, t('page.series.earlier.title')), t('page.series.earlier.help'));
  const earlier = button(t('page.series.earlier'), () => act(earlier, told, t('page.series.earlier.busy'), async () => {
    const { Problem, Added, Left, Unclear, Series } = await api(`${path}/Series/Earlier`, {});
    if (Problem) return Problem;
    draw(Series);
    say(told, [
      t(Added || Left ? 'page.series.earlier.done' : 'page.series.earlier.none', { count: Added }),
      Left > 0 && t('page.series.earlier.left', { count: Left }),
      // Whoever looks after the server can do it by themselves.
      Unclear.length > 0 && t(isAdmin ? 'page.series.earlier.unclear.mine' : 'page.series.earlier.unclear', { titles: list(Unclear) })
    ].filter(Boolean).join(' '), 'nf-ok');
  }), PLAIN);
  return h('div', { class: 'nf-stack' }, label, help, earlier, told);
}
