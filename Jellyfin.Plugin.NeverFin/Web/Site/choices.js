/* What to be told, where and when: one form for the person who chooses and for the admin who decides where everybody starts. */
import { LINK, act, button, explained, field, h, messageView, say, statusLine, t } from './common.js';

export const PROFILES = ['essential', 'recommended', 'everything', 'custom'];
const END = ['read', 'watch', 'over'];
const EVENTS = [...END, 'news'];
const WORKS = ['seasons', 'spinoffs', 'extras', 'others'];
const NEWS = ['announced', 'dated', 'out', 'here', 'volume'];
const HOURS = Array.from({ length: 24 }, (_, hour) => hour);
const MOST = [0, 1, 2, 3, 5, 10];

/** The hours and the days, as they are written in the language of the page. */
function clock() {
  const hour = new Intl.DateTimeFormat(t('page.lang'), { hour: '2-digit', minute: '2-digit', timeZone: 'UTC' });
  const day = new Intl.DateTimeFormat(t('page.lang'), { weekday: 'long', timeZone: 'UTC' });
  return {
    hours: HOURS.map(n => [n, hour.format(Date.UTC(2023, 0, 1, n))]),
    days: [1, 2, 3, 4, 5, 6, 0].map(n => [n, day.format(Date.UTC(2023, 0, 1 + n))]) // the first of January 2023 was a Sunday
  };
}

/** The name the server gives to the time zone of this browser: they do not always agree on it. Empty when it is not clear. */
export function zoneHere(zones) {
  const { timeZone } = new Intl.DateTimeFormat().resolvedOptions();
  const isSame = name => {
    try {
      return new Intl.DateTimeFormat('en', { timeZone: name }).resolvedOptions().timeZone === timeZone;
    } catch {
      return false;
    }
  };
  return zones.includes(timeZone) ? timeZone : zones.find(isSame) ?? '';
}

/** One line that says what was chosen. */
export function choicesSummary({ Profile, Ends, When, Day, Hour, QuietFrom, QuietTo, MaxPerDay }) {
  const { hours, days } = clock();
  const at = When === 'now' ? '' : ` (${When === 'weekly' ? days.find(d => d[0] === Day)[1] + ', ' : ''}${hours[Hour][1]})`;
  return [
    t('page.choices.' + Profile),
    Ends === 'all' && t('page.choices.ends.all'),
    t('page.choices.' + When) + at,
    QuietFrom != null && t('page.choices.summary.quiet', { from: hours[QuietFrom][1], to: hours[QuietTo][1] }),
    MaxPerDay > 0 && t('page.choices.summary.max', { count: MaxPerDay })
  ].filter(Boolean).join('. ') + '.';
}

/** What would arrive, with a story that does not exist. It follows the form while it is being filled in. */
function example(preview, read) {
  const end = h('div', { class: 'nf-group' });
  const news = h('div', { class: 'nf-group' });
  let round = 0;
  const show = async () => {
    const mine = ++round;
    await new Promise(done => setTimeout(done, mine > 1 ? 200 : 0)); // somebody may be going down a list
    if (mine !== round) return;
    try {
      const now = read();
      const { End, News } = await preview(now);
      if (mine !== round) return;
      end.replaceChildren(End ? messageView(End) : h('p', { class: 'nf-muted' }, t('page.choices.example.none')),
        now.Events.over === 'none' ? '' : h('p', { class: 'nf-muted nf-small' }, t('page.choices.example.over')));
      news.replaceChildren(News ? messageView(News) : h('p', { class: 'nf-muted' }, t('page.choices.example.none')));
    } catch (error) {
      console.warn('NeverFin', error); // the example is a help: the form works without it
    }
  };
  const title = h('h3', { tabindex: '-1' }, t('page.choices.example'));
  const box = h('div', { class: 'nf-example nf-group' },
    title,
    h('p', { class: 'nf-muted nf-small' }, t('page.choices.example.help')),
    h('h4', {}, t('page.choices.end')), end,
    h('h4', {}, t('page.choices.later')), news);
  // On a phone it is far below the choices.
  const look = button(t('page.choices.example.see'), () => title.focus(), LINK, { class: `${LINK} nf-narrow` });
  return { box, show, look };
}

/**
 * The form.
 * @param id where its fields' IDs begin
 * @param choices what is chosen now
 * @param profiles what each profile means, to start from one and change it
 * @param channels the IDs of the channels that can be chosen one by one
 * @param zones the time zones the server knows
 * @param zone the one to propose when none was chosen; empty for the one of the server
 * @param preview gives the example of some choices
 * @param save saves the choices and gives a problem, if any; null to go back to those of the admin
 * @param isMine true when they can be given back
 */
export function choicesForm(id, choices, { profiles, channels, zones, zone = '', preview, save, isMine }) {
  const { hours, days } = clock();
  const select = (key, label, options, value, help) => field(`${id}-${key}`, label, { type: 'select', name: key, options, value }, help);
  const check = (key, label, checked, onchange) => h('label', { class: 'nf-check' }, h('input', { type: 'checkbox', name: key, checked, onchange }), h('span', {}, label));
  const checks = (kind, all, hidden) => h('div', { class: 'nf-checks' }, all.map(key => check(`${kind}-${key}`, t(`page.choices.${kind}.${key}`), !hidden.includes(key))));
  const group = (title, help, ...content) => h('fieldset', { class: 'nf-set' }, h('legend', {}, title), help, content);
  /** A line to tick with its "i". */
  const told = (key, text, checked) => h('div', { class: 'nf-group' }, explained(check(key, t(`page.choices.${key}`), checked), t(text)));
  const spelled = profile => profiles.find(p => p.Id === profile)?.Choices;
  const status = statusLine();
  const start = spelled(choices.Profile) ?? choices;

  /** Where one thing arrives: the channels there are, and the ones chosen before that may come back. */
  const places = Object.fromEntries(EVENTS.map(event => [event, h('div', {})]));
  const offer = (ids, now) => {
    const chosen = Object.values(now).filter(c => c !== 'all' && c !== 'none');
    const options = [['all', t('page.choices.all')], ...[...new Set([...ids, ...chosen])].map(c => [c, t('page.choices.only', { service: t(`page.${c}.name`) })]), ['none', t('page.choices.none')]];
    for (const event of EVENTS) {
      const where = options.find(o => o[0] === now[event])?.[0] ?? (event === 'over' && !(event in now) ? 'none' : 'all');
      places[event].replaceChildren(select(event, t('page.choices.' + event), options, where));
    }
  };
  offer(channels, start.Events);

  const details = h('details', { class: 'nf-wide nf-details', open: choices.Profile === 'custom' }, h('summary', {}, t('page.choices.change')),
    group(t('page.choices.end'), null,
      h('div', { class: 'nf-pair' }, END.map(event => places[event]),
        select('detail', t('page.choices.detail'), [['full', t('page.choices.detail.full')], ['brief', t('page.choices.detail.brief')]], start.Brief ? 'brief' : 'full', t('page.info.detail'))),
      told('screen', 'page.info.screen', start.OnScreen)),
    group(t('page.choices.later'), null,
      told('follow', 'page.info.follow', start.Follow),
      places.news,
      h('div', { class: 'nf-group' }, explained(h('strong', {}, t('page.choices.newsof')), t('page.info.news')), checks('news', NEWS, start.HiddenNews))),
    group(t('page.choices.works'), explained(h('strong', {}, t('page.choices.worksof')), t('page.choices.works.help')), checks('works', WORKS, start.HiddenWorks)));

  const chosen = h('fieldset', { class: 'nf-choices' }, h('legend', {}, t('page.choices.what')),
    PROFILES.map(profile => h('label', { class: 'nf-choice' },
      h('input', { type: 'radio', name: 'profile', value: profile, checked: profile === choices.Profile }),
      h('span', {}, h('strong', {}, t('page.choices.' + profile)), h('span', { class: 'nf-muted' }, t(`page.choices.${profile}.about`))))));

  /** The details say what a profile means. */
  const fill = ({ Events, HiddenWorks, HiddenNews, Brief, OnScreen, Follow }) => {
    const { elements } = form;
    for (const event of EVENTS) elements[event].value = Events[event];
    for (const work of WORKS) elements['works-' + work].checked = !HiddenWorks.includes(work);
    for (const news of NEWS) elements['news-' + news].checked = !HiddenNews.includes(news);
    elements.detail.value = Brief ? 'brief' : 'full';
    elements.screen.checked = OnScreen;
    elements.follow.checked = Follow;
  };
  chosen.addEventListener('change', event => {
    const profile = spelled(event.target.value);
    if (profile) fill(profile);
    else details.open = true;
  });
  /** Whoever changes a detail of a profile has made their own: the rest stays as it was. */
  details.addEventListener('change', () => { form.elements.profile.value = 'custom'; });

  const ends = select('ends', t('page.choices.ends'), ['last', 'all'].map(e => [e, t('page.choices.ends.' + e)]), choices.Ends, t('page.choices.ends.help'));
  const day = select('day', t('page.choices.day'), days, choices.Day);
  const hour = select('hour', t('page.choices.hour'), hours, choices.Hour);
  const when = select('when', t('page.choices.when'), ['now', 'daily', 'weekly'].map(w => [w, t('page.choices.' + w)]), choices.When, t('page.choices.when.help'));
  const showTime = () => {
    const { value } = when.querySelector('select');
    day.hidden = value !== 'weekly';
    hour.hidden = value === 'now';
  };
  when.addEventListener('change', showTime);
  showTime();

  const isQuiet = choices.QuietFrom != null;
  const quietTimes = h('div', { class: 'nf-pair', hidden: !isQuiet },
    select('from', t('page.choices.quiet.from'), hours, choices.QuietFrom ?? 22),
    select('to', t('page.choices.quiet.to'), hours, choices.QuietTo ?? 8));
  const quiet = h('div', { class: 'nf-group' },
    explained(check('quiet', t('page.choices.quiet'), isQuiet, event => { quietTimes.hidden = !event.target.checked; }), t('page.choices.quiet.help')),
    quietTimes);

  const most = [...new Set([...MOST, choices.MaxPerDay])].sort((a, b) => a - b).map(n => [n, n || t('page.choices.max.none')]);
  const more = h('details', { class: 'nf-wide', open: choices.MaxPerDay > 0 }, h('summary', {}, t('page.choices.more')),
    select('max', t('page.choices.max'), most, choices.MaxPerDay, t('page.choices.max.help')),
    select('zone', t('page.choices.zone'), [['', t('page.choices.zone.server')], ...zones.map(z => [z, z.replaceAll('_', ' ')])], choices.Zone ?? zone, t('page.info.zone')));

  /** What is chosen in the form. */
  const read = () => {
    const { elements } = form;
    const value = key => elements[key].value;
    const hidden = (kind, all) => all.filter(key => !elements[`${kind}-${key}`].checked);
    return {
      Profile: value('profile'),
      Events: Object.fromEntries(EVENTS.map(e => [e, value(e)])),
      HiddenWorks: hidden('works', WORKS),
      HiddenNews: hidden('news', NEWS),
      Brief: value('detail') === 'brief',
      OnScreen: elements.screen.checked,
      Follow: elements.follow.checked,
      Ends: value('ends'),
      When: value('when'),
      Day: Number(value('day')),
      Hour: Number(value('hour')),
      ...(elements.quiet.checked && { QuietFrom: Number(value('from')), QuietTo: Number(value('to')) }),
      MaxPerDay: Number(value('max')),
      ...(value('zone') && { Zone: value('zone') })
    };
  };

  const { box, show, look } = example(preview, read);
  const submit = button(t('page.settings.save'));
  const reset = isMine && button(t('page.choices.reset'), () => act(reset, status, t('page.settings.saving'), () => save(null)), LINK);
  const form = h('form', { class: 'nf-stack', onsubmit: event => {
    event.preventDefault();
    act(submit, status, t('page.settings.saving'), async () => {
      const problem = await save(read());
      if (!problem) say(status, t('page.settings.saved'), 'nf-ok');
      return problem;
    });
  } },
  chosen, details, look, ends, when, h('div', { class: 'nf-pair' }, day, hour), quiet, more, h('div', { class: 'nf-row' }, submit, reset), status);

  form.addEventListener('change', event => {
    // Nothing is saved by itself, and what was saved a while ago is not what the form says now.
    say(status, t('page.choices.unsaved'), 'nf-muted nf-unsaved');
    if (event.target.closest('.nf-choices, .nf-details')) show();
  });
  // The example is asked for when somebody gets to see it: until then it would be a question to the server for nothing.
  const seen = new IntersectionObserver(entries => {
    if (!entries.some(e => e.isIntersecting)) return;
    seen.disconnect();
    show();
  }, { rootMargin: '600px' });
  seen.observe(box);
  return {
    node: h('div', { class: 'nf-beside' }, h('div', {}, form, box)),
    /** To be called when a channel comes or goes: what was chosen meanwhile stays. */
    offer: ids => offer(ids, Object.fromEntries(EVENTS.map(e => [e, form.elements[e].value])))
  };
}
