/*
 * NeverFin's page: the same inside Jellyfin's dashboard, in a browser and as an app. Everything a person can do is here,
 * and whoever looks after the server has one part more.
 */
import { PLAIN, LINK, act, activityList, again, api, brand, button, card, credits, fill, fox, h, languageOptions, loadTexts, names, part, render, say, sponsors, statusLine, t, tabs, use, way } from './common.js';
import { channelList, nameOf } from './channels.js';
import { choicesForm, zoneHere } from './choices.js';
import { appCard, appPage, offers } from './install.js';
import { seriesCards } from './series.js';

/** The channels where a person gets their messages. */
const reached = ({ Channels }) => Channels.filter(c => c.Connection);

/**
 * Opens NeverFin.
 * @param root where to show it
 * @param token who is reading
 * @param hint the language to use when nobody chose one
 * @param isAlone it is the whole page, not a part of Jellyfin's dashboard
 * @param leave signs out, where the sign-in is ours
 * @param wanted "app" for only how to install it
 * @param known who is reading, when it was just asked
 * @param lost what to do when the sign-in is over, where it is ours
 */
export function open(root, { base, token, hint, isAlone = false, leave, wanted, known, lost }) {
  use(base, token, lost);
  const show = () => render(root, async () => {
    // Most people have the language of their browser: the texts are on their way while the server says who is reading.
    loadTexts(hint).catch(() => { /* asked again below */ });
    const person = known ?? await api('Me');
    known = undefined;
    const { PageLanguage: language } = person;
    await loadTexts(!language || hint?.startsWith(language) ? hint : language);
    if (language && t('page.lang') !== language) await loadTexts(language);
    (isAlone ? document.documentElement : root).lang = t('page.lang');
    const ctx = { base, path: 'Me', person, isAlone, isAdmin: person.IsAdmin, leave, show, openApp };
    if (wanted === 'app') {
      const back = async () => {
        wanted = undefined;
        // Or the same page would come back when it is loaded again.
        if (isAlone && location.hash) history.replaceState(null, '', location.pathname);
        await show();
      };
      way(isAlone, back)('app');
      return [appPage(ctx, back)];
    }
    ctx.top = topBar(ctx);
    // Most of the time it is over long ago: it is loaded only for who needs it, with the AI that is one of its steps.
    return [person.IsSetUp && !again.get(person.Id) ? page(ctx) : (await part('./setup.js', './ai.js'))[0].setup(ctx)];
  });
  const openApp = async () => {
    wanted = 'app';
    await show();
    root.scrollIntoView({ block: 'start' });
    root.querySelector('h2')?.focus({ preventScroll: true });
  };
  return show();
}

/** The name, the language and the way out. */
function topBar({ path, person, isAdmin, leave, show }) {
  const status = statusLine();
  const language = h('select', { id: 'nf-language', 'aria-label': t('page.language') },
    languageOptions(person).map(([value, text]) => h('option', { value, selected: value === (isAdmin ? person.PageLanguage ?? 'auto' : person.Language) }, text)));
  language.addEventListener('change', () => act(language, status, '', async () => {
    const chosen = { Language: language.value };
    await api(path + '/Settings', chosen);
    // The one of whoever looks after the server is for everybody who has not chosen.
    if (isAdmin) await api('Settings', chosen);
    await show();
    document.getElementById('nf-language')?.focus();
  }));
  const out = leave && button(t('page.me.leave'), () => act(out, status, '', leave), LINK, { title: t('page.me.leave.who', { user: person.Name }) });
  return h('header', { class: 'nf-top' },
    brand(),
    h('div', { class: 'nf-top-end' }, language, out),
    status);
}

/** The button that opens the guided setup. */
function toSetUp(ctx, text) {
  const status = statusLine();
  const node = button(text, () => act(node, status, '', async () => (await part('./setup.js'))[0].setUpAgain(ctx)));
  return h('div', { class: 'nf-group' }, h('div', { class: 'nf-row' }, node), status);
}

/** What the fox says about how things are, and the one thing to do next. */
function news(ctx) {
  const box = fox();
  const balloon = box.lastChild;
  const draw = ({ Channels, Series }) => {
    const mine = reached({ Channels });
    const followed = Series.filter(s => s.Marks.includes('follow')).length;
    if (!mine.length) {
      const may = ctx.isAdmin || Channels.length > 0;
      fill(balloon, h('p', { class: 'nf-say' }, t(may ? 'page.fox.nowhere' : 'page.fox.nochannel')),
        may ? toSetUp(ctx, t('page.setup.begin')) : h('p', {}, t('page.me.none')));
      return;
    }
    const sure = mine.filter(c => c.Connection.Confirmed);
    fill(balloon,
      h('p', { class: 'nf-say' }, sure.length ? t('page.fox.ready', { service: names(sure.map(c => nameOf(c.Id))) }) : t('page.fox.almost')),
      h('p', {}, t(followed === 0 ? 'page.fox.nothing' : followed === 1 ? 'page.fox.one' : 'page.fox.followed', { count: followed })),
      sure.length < mine.length && h('div', { class: 'nf-row' }, button(t('page.connect.finish'), () => ctx.go('notices', 'nf-channels'), sure.length ? PLAIN : undefined)));
  };
  draw(ctx.person);
  return { box, draw };
}

function page(ctx) {
  const said = news(ctx);
  const channels = h('div', { class: 'nf-stack' });
  const drawChannels = () => fill(channels,
    ctx.person.Channels.length ? channelList(ctx.person, ctx.path, ctx.refresh) : h('p', {}, t(ctx.isAdmin ? 'page.people.nochannels' : 'page.me.none')),
    ctx.isAdmin && h('div', { class: 'nf-row' }, button(t(ctx.person.Channels.length ? 'page.channels.add' : 'page.channels.first'), async () => {
      await ctx.go('manage', 'nf-manage-channels');
      await ctx.manage?.open('nf-manage-channels');
    }, LINK)));
  /**
   * To be called when a channel comes or goes.
   * @param isElsewhere it was not done in the list of the channels, which draws itself
   */
  ctx.refresh = async isElsewhere => {
    ctx.person = await api(ctx.path);
    if (isElsewhere) drawChannels();
    said.draw(ctx.person);
    choices.offer(reached(ctx.person).map(c => c.Id));
    return ctx.person;
  };
  const choices = choicesPart(ctx);
  const [shelf, add] = seriesCards(ctx, Series => {
    ctx.person = { ...ctx.person, Series };
    said.draw(ctx.person);
  });
  drawChannels();
  const offer = h('div', { class: 'nf-offer' });
  /** What is offered changes once it is taken. */
  ctx.drawOffer = () => fill(offer, offers(ctx));
  ctx.drawOffer();
  const parts = tabs([
    { id: 'series', title: t('page.tab.series'), content: [
      said.box,
      h('div', { class: 'nf-columns' }, h('div', {}, shelf), h('div', {}, offer, add))] },
    { id: 'notices', title: t('page.tab.notices'), content: h('div', { class: 'nf-columns nf-columns--turned' },
      h('div', {},
        card('nf-channels', [t('page.me.channels'), t('page.info.channels')], channels),
        card('nf-activity', t('page.me.activity'), activityList(ctx.person.Activity, true))),
      h('div', {}, choices.node)) },
    ...ctx.isAdmin ? [{ id: 'manage', title: t('page.tab.manage'), load: async () => {
      const [{ manage }] = await part('./manage.js', './ai.js'); // manage.js needs it: asked for together, they take one trip
      return manage(ctx);
    } }] : [],
    { id: 'help', title: t('page.tab.help'), load: () => [helpPart(ctx)] }
  ], ctx.isAlone);
  ctx.go = (tab, id) => parts.reveal(tab, () => document.getElementById(id));
  return h('div', { class: 'nf-app' }, h('div', { class: 'nf-rail' }, ctx.top, parts.list, sponsors()), parts.main);
}

/** What to be told and when, with an example. */
function choicesPart(ctx) {
  const { person, path } = ctx;
  const box = h('div', {});
  let form;
  const draw = now => {
    form = choicesForm('nf-choice', now.Choices, {
      profiles: now.Profiles, channels: reached(now).map(c => c.Id), zones: now.Zones, zone: now.IsChosen ? '' : zoneHere(now.Zones), isMine: now.IsChosen,
      preview: value => api(`${path}/Preview?language=${encodeURIComponent(t('page.lang'))}`, { Choices: value }),
      save: async value => {
        const { Problem } = await api(path + '/Choices', { Choices: value });
        if (Problem || now.IsChosen === (value !== null)) return Problem;
        // Chosen for the first time or given back: the form is drawn again, and the line under it goes with the old one.
        ctx.person = await api(path);
        draw(ctx.person);
        const status = statusLine();
        const title = document.getElementById('nf-choices-card');
        (title.closest('.nf-label') ?? title).insertAdjacentElement('afterend', status);
        // From the next touch on the form speaks.
        for (const event of ['change', 'submit']) box.addEventListener(event, () => status.remove(), { once: true });
        title.focus();
        say(status, t('page.settings.saved'), 'nf-ok');
      }
    });
    fill(box, card('nf-choices-card', [t('page.choices.title'), t('page.info.choices')], !now.IsChosen && h('p', { class: 'nf-muted' }, t('page.choices.following')), form.node));
  };
  draw(person);
  return { node: box, offer: ids => form.offer(ids) };
}

/** How it works, the app, and the way back to the first setup. */
function helpPart(ctx) {
  const { path, person } = ctx;
  const status = statusLine();
  const forget = button(t('page.me.forget'), () => {
    if (!confirm(t('page.me.forget.sure'))) return;
    act(forget, status, '', async () => {
      await api(path + '/Forget', {});
      await ctx.show();
    });
  }, LINK);
  const questions = [1, 2, 3, 4, 5, 6].map(n => h('details', {}, h('summary', {}, t(`page.help.q${n}`)), h('p', {}, t(`page.help.a${n}`))));
  return h('div', { class: 'nf-columns' },
    h('div', {},
      card('nf-how', t('page.help.title'),
        h('ol', { class: 'nf-steps' }, [1, 2, 3].map(n => h('li', { class: 'nf-step nf-step--now' }, h('h3', {}, t(`page.help.how${n}`)), h('p', { class: 'nf-muted' }, t(`page.help.how${n}.more`))))),
        toSetUp(ctx, t('page.setup.repeat'))),
      card('nf-questions', t('page.help.questions'), questions)),
    h('div', {},
      appCard(ctx),
      card('nf-mine', t('page.help.data'), h('p', {}, t('page.help.data.about', { user: person.Name })), h('div', { class: 'nf-row' }, forget), status),
      credits()));
}
