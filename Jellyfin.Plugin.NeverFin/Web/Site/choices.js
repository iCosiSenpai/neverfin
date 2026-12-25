/* What to be told, where and when: one form for the person who chooses and for the admin who decides where everybody starts. */
import { LINK, act, button, field, h, say, statusLine, t } from './common.js';

const PROFILES = ['essential', 'recommended', 'everything', 'custom'];
const EVENTS = ['read', 'watch', 'news', 'over'];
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
export function choicesSummary({ Profile, When, Day, Hour, QuietFrom, QuietTo, MaxPerDay }) {
  const { hours, days } = clock();
  const at = When === 'now' ? '' : ` (${When === 'weekly' ? days.find(d => d[0] === Day)[1] + ', ' : ''}${hours[Hour][1]})`;
  return [
    t('page.choices.' + Profile),
    t('page.choices.' + When) + at,
    QuietFrom != null && t('page.choices.summary.quiet', { from: hours[QuietFrom][1], to: hours[QuietTo][1] }),
    MaxPerDay > 0 && t('page.choices.summary.max', { count: MaxPerDay })
  ].filter(Boolean).join('. ') + '.';
}

/**
 * The form.
 * @param id where its fields' IDs begin
 * @param choices what is chosen now
 * @param channels the IDs of the channels that can be chosen one by one
 * @param zones the time zones the server knows
 * @param zone the one to propose when none was chosen; empty for the one of the server
 * @param save saves the choices and gives a problem, if any; null to go back to those of the admin
 * @param isMine true when they can be given back
 */
export function choicesForm(id, choices, { channels, zones, zone = '', save, isMine }) {
  const { hours, days } = clock();
  const select = (key, label, options, value, help) => field(`${id}-${key}`, label, { type: 'select', name: key, options, value }, help);
  const check = (key, label, checked, onchange) => h('label', { class: 'nf-check' }, h('input', { type: 'checkbox', name: key, checked, onchange }), h('span', {}, label));
  const status = statusLine();

  const places = h('div', { class: 'nf-group' });
  /** Offers the channels there are, and the ones chosen before that may come back. */
  const offer = (ids, now) => {
    const chosen = Object.values(now).filter(c => c !== 'all' && c !== 'none');
    const options = [['all', t('page.choices.all')], ...[...new Set([...ids, ...chosen])].map(c => [c, t('page.choices.only', { service: t(`page.${c}.name`) })]), ['none', t('page.choices.none')]];
    const where = event => options.find(o => o[0] === now[event])?.[0] ?? (event === 'over' && !(event in now) ? 'none' : 'all');
    places.replaceChildren(...EVENTS.map(event => select(event, t('page.choices.' + event), options, where(event))));
  };
  offer(channels, choices.Events);
  const custom = h('div', { class: 'nf-group', hidden: choices.Profile !== 'custom' },
    places,
    select('detail', t('page.choices.detail'), [['full', t('page.choices.detail.full')], ['brief', t('page.choices.detail.brief')]], choices.Brief ? 'brief' : 'full'),
    check('follow', t('page.choices.follow'), choices.Profile === 'custom' ? choices.Follow : choices.Profile !== 'essential'),
    check('screen', t('page.choices.screen'), choices.OnScreen));
  const profiles = h('fieldset', { class: 'nf-choices' }, h('legend', {}, t('page.choices.what')),
    PROFILES.map(profile => h('label', { class: 'nf-choice' },
      h('input', { type: 'radio', name: 'profile', value: profile, checked: profile === choices.Profile, onchange: () => { custom.hidden = profile !== 'custom'; } }),
      h('span', {}, h('strong', {}, t('page.choices.' + profile)), h('span', { class: 'nf-muted' }, t(`page.choices.${profile}.about`))))));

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
    check('quiet', t('page.choices.quiet'), isQuiet, event => { quietTimes.hidden = !event.target.checked; }),
    h('p', { class: 'nf-muted nf-small' }, t('page.choices.quiet.help')),
    quietTimes);

  const most = [...new Set([...MOST, choices.MaxPerDay])].sort((a, b) => a - b).map(n => [n, n || t('page.choices.max.none')]);
  const more = h('details', { class: 'nf-wide', open: choices.MaxPerDay > 0 }, h('summary', {}, t('page.choices.more')),
    select('max', t('page.choices.max'), most, choices.MaxPerDay, t('page.choices.max.help')),
    select('zone', t('page.choices.zone'), [['', t('page.choices.zone.server')], ...zones.map(z => [z, z.replaceAll('_', ' ')])], choices.Zone ?? zone));

  const submit = button(t('page.settings.save'));
  const reset = isMine && button(t('page.choices.reset'), () => act(reset, status, t('page.settings.saving'), () => save(null)), LINK);
  const form = h('form', { class: 'nf-stack', onsubmit: event => {
    event.preventDefault();
    const { elements } = form;
    const value = key => elements[key].value;
    act(submit, status, t('page.settings.saving'), async () => {
      const problem = await save({
        Profile: value('profile'),
        Events: Object.fromEntries(EVENTS.map(e => [e, value(e)])),
        Brief: value('detail') === 'brief',
        OnScreen: elements.screen.checked,
        Follow: elements.follow.checked,
        When: value('when'),
        Day: Number(value('day')),
        Hour: Number(value('hour')),
        ...(elements.quiet.checked && { QuietFrom: Number(value('from')), QuietTo: Number(value('to')) }),
        MaxPerDay: Number(value('max')),
        ...(value('zone') && { Zone: value('zone') })
      });
      if (!problem) say(status, t('page.settings.saved'), 'nf-ok');
      return problem;
    });
  } },
  profiles, custom, when, h('div', { class: 'nf-pair' }, day, hour), quiet, more, h('div', { class: 'nf-row' }, submit, reset), status);
  /** To be called when a channel comes or goes: what was chosen meanwhile stays. */
  form.offer = ids => offer(ids, Object.fromEntries(EVENTS.map(e => [e, form.elements[e].value])));
  return form;
}
