/* The first setup, which can be repeated: one question at a time, and each can be skipped. */
import { LINK, PLAIN, act, again, api, brand, button, explain, fill, fox, h, languageOptions, lostOf, opened, say, statusLine, t, way } from './common.js';
import { aiPart } from './ai.js';
import { connectPanel, nameOf, reachedText, setupForm, testPanel } from './channels.js';
import { PROFILES, zoneHere } from './choices.js';
import { chooser } from './guide.js';
import { appPart, isInstalled } from './install.js';
import { earlierPart } from './series.js';

/** Opens it again from the first step. Only here: somebody who leaves it halfway does not find it again on their phone. */
export async function setUpAgain({ person, show }) {
  again.set(person.Id, 'hello');
  await show();
  const title = document.querySelector('.nf-setup h2');
  title?.closest('.nf-app').scrollIntoView({ block: 'start' });
  title?.focus({ preventScroll: true });
}

/** A question with a few big answers. */
const answers = (name, title, options, chosen, pressed) => h('fieldset', { class: 'nf-choices' }, h('legend', { class: 'nf-sr' }, title),
  options.map(([value, text, about]) => h('label', { class: 'nf-choice' },
    h('input', { type: 'radio', name, value, checked: value === chosen, onchange: () => pressed(value) }),
    h('span', {}, h('strong', {}, text), about && h('span', { class: 'nf-muted' }, about)))));

/** The language, which changes the page at once. */
function languageStep({ path, person, isAdmin, show }) {
  const status = statusLine();
  const box = h('div', { class: 'nf-stack' }, answers('nf-language', t('page.language'), languageOptions(person), isAdmin ? person.PageLanguage ?? 'auto' : person.Language, value => act(box, status, '', async () => {
    await api(path + '/Settings', { Language: value });
    if (isAdmin) await api('Settings', { Language: value });
    await show();
    document.querySelector('[name="nf-language"]:checked')?.focus();
  })), status);
  return box;
}

/** The channels that nearly everybody looks for, in this order. */
const COMMON = ['telegram', 'ntfy', 'discord', 'email'];

const channelOptions = channels => channels.map(({ Id }) => ({ id: Id, title: nameOf(Id), about: t(`page.${Id}.best`), isBest: Id === COMMON[0], isLess: channels.length > COMMON.length && !COMMON.includes(Id) }));

/** The channel of the server: the guide of the best one for almost everybody is open, and the others are one press away. */
async function channelStep(ctx, next) {
  const { Channels } = await api('Setup');
  const ready = Channels.filter(c => c.IsReady);
  const choice = chosen => chooser(channelOptions(Channels), chosen, { name: 'channel', change: t('page.guide.more'), label: t('page.guide.choose'), build: id => {
    const form = setupForm(Channels.find(c => c.Id === id), async () => {
      if (!form.isConnected) return; // whoever is already looking at another channel stays there
      ctx.channel = id;
      ctx.person = await api(ctx.path);
      await next();
    });
    return form;
  } });
  if (!ready.length) return choice(Channels[0].Id);
  const box = h('div', { class: 'nf-stack' }, ready.map(c => h('p', { class: 'nf-ok' }, t('page.setup.ready', { service: nameOf(c.Id), name: c.Name }))),
    button(t('page.channels.add'), () => {
      fill(box, choice());
      box.querySelector('button').focus();
    }, LINK));
  return box;
}

/** Connects this person, and tries. */
function connectStep(ctx, next) {
  const { path } = ctx;
  const { Channels } = ctx.person;
  if (!Channels.length) return h('p', {}, t(ctx.isAdmin ? 'page.setup.nochannel' : 'page.me.none'));
  const first = Channels.find(c => c.Id === ctx.channel) ?? Channels.find(c => c.Connection) ?? Channels[0];
  return chooser(channelOptions(Channels), first.Id, { change: t('page.guide.more'), label: t('page.setup.where'), build: id => {
    const place = h('div', { class: 'nf-stack' });
    const draw = () => {
      const channel = ctx.person.Channels.find(c => c.Id === id);
      fill(place, channel.Connection
        ? [h('p', { class: channel.Connection.Confirmed ? 'nf-ok' : 'nf-muted' }, reachedText(channel)), testPanel(channel, path, async () => {
          ctx.person = await api(path);
          await next();
        })]
        : connectPanel(channel, path, async () => {
          ctx.person = await api(path);
          const fresh = ctx.person.Channels.find(c => c.Id === id);
          // Where people answer a bot or copy a code, they have already read a message.
          if (fresh.Connection && (fresh.Connection.Confirmed || fresh.ConnectBy !== 'Address')) return next();
          draw();
        }));
    };
    draw();
    return place;
  } });
}

/** What to be told. The details are for later. */
function choicesStep(ctx) {
  const { person } = ctx;
  const { Profile, Ends, When, Day, Hour, QuietFrom, QuietTo, MaxPerDay, Zone } = person.Choices;
  ctx.profile = undefined;
  // What a profile does not decide stays as it is.
  ctx.chosen = () => ctx.profile && ctx.profile !== 'custom' && {
    ...person.Profiles.find(p => p.Id === ctx.profile).Choices, Profile: ctx.profile, Ends, When, Day, Hour, QuietFrom, QuietTo, MaxPerDay, Zone: Zone ?? (zoneHere(person.Zones) || null)
  };
  return answers('nf-profile', t('page.choices.what'), PROFILES.filter(p => p !== 'custom' || Profile === 'custom').map(p => [p, t('page.choices.' + p), t(`page.choices.${p}.about`)]), Profile, value => { ctx.profile = value; });
}

/**
 * The steps, for who is reading: { id, build, say, isOpen, leave }. The text of each is in "page.setup.<id>" and "page.setup.<id>.say".
 * say gives another text for the second, when that one would not be true.
 * isOpen says that there is still something to do in it, so going on means skipping it.
 * leave saves what was chosen before going on, and gives a problem, if any.
 */
const stepsFor = ctx => [
  { id: 'hello', build: languageStep },
  ctx.isAdmin && { id: 'channel', build: channelStep, isOpen: () => !ctx.person.Channels.length },
  { id: 'connect', build: connectStep, isOpen: () => ctx.person.Channels.length > 0 && !ctx.person.Channels.some(c => c.Connection?.Confirmed) },
  ctx.isAdmin && { id: 'ai', isOpen: () => ctx.person.LacksAi, build: (_, __, redraw) => aiPart((___, isOn) => {
    ctx.person = { ...ctx.person, LacksAi: !isOn };
    redraw();
  }, true) },
  { id: 'choices', build: choicesStep, leave: async () => {
    const value = ctx.chosen();
    if (!value) return;
    const { Problem } = await api(ctx.path + '/Choices', { Choices: value });
    ctx.person = await api(ctx.path);
    return Problem;
  } },
  { id: 'earlier', build: ({ path, isAdmin }) => earlierPart(path, isAdmin, Series => { ctx.person = { ...ctx.person, Series }; }) },
  { id: 'done', say: () => ctx.person.Channels.some(c => c.Connection) ? undefined : t('page.setup.done.quiet'), build: () => isInstalled() ? [] : [h('h3', {}, t('page.app.want')), appPart(ctx)] }
].filter(Boolean);

export function setup(ctx) {
  const { Id, IsSetUp, Step } = ctx.person;
  const isAgain = Boolean(again.get(Id));
  const steps = stepsFor(ctx);
  const last = steps.length - 1;
  const box = h('div', { class: 'nf-main nf-setup' });
  let now = Math.max(0, steps.findIndex(s => s.id === (again.get(Id) ?? Step)));
  let saved = Step ?? steps[0].id;
  let saving = Promise.resolve();
  let isOver = IsSetUp;
  /** The server knows how far one is, so another device goes on from there. At the last step it is over: from there people go to the app, and must not begin again in it. */
  const remember = id => {
    if (isAgain) return again.set(Id, id);
    saving = saving.then(async () => {
      // An answer that is lost is asked for again, for as long as somebody is there.
      while (!isOver && steps[now].id === id && saved !== id) {
        try {
          await api(ctx.path + '/SetUp', { IsDone: id === steps[last].id, Step: id });
          saved = id;
          isOver = id === steps[last].id;
        } catch (error) {
          console.warn('NeverFin', error);
          if (error.status) return;
          await new Promise(done => setTimeout(done, 3000));
        }
      }
    });
  };
  // Before the first step there is the page it was opened from. The first time there is none: it can only be of who was here before.
  const been = way(ctx.isAlone, id => {
    const step = steps.findIndex(s => s.id === id);
    if (step >= 0) return go(step);
    if (!isAgain) return history.back();
    opened.set('app', id);
    end().catch(() => go(now));
  });
  const end = async () => {
    if (!isAgain) await api(ctx.path + '/SetUp', { IsDone: true });
    isOver = true;
    again.set(Id);
    await ctx.show();
    // On a phone the parts are at the bottom: going there would hide what the fox has to say.
    document.querySelector('.nf-tab[aria-selected="true"]')?.focus({ preventScroll: true });
    document.querySelector('.nf-app')?.scrollIntoView({ block: 'start' });
  };
  const go = async (to, isMoved = true) => {
    now = to;
    const step = steps[now];
    remember(step.id);
    been(step.id);
    const status = statusLine();
    const title = h('h2', { tabindex: '-1' }, t(`page.setup.${step.id}`, { user: ctx.person.Name }));
    const body = h('div', { class: 'nf-card' });
    const forward = button('', () => act(forward, status, '', async () => {
      const problem = await step.leave?.();
      if (problem) return problem;
      await (now === last ? end() : go(now + 1));
    }));
    const redraw = () => {
      const isOpen = step.isOpen?.();
      forward.textContent = t(now === last ? 'page.setup.end' : isOpen ? 'page.setup.pass' : 'page.setup.next');
      forward.className = isOpen ? PLAIN : 'nf-btn';
    };
    redraw();
    fill(box,
      h('div', { class: 'nf-progress' },
        h('p', { class: 'nf-muted nf-small' }, t('page.setup.progress', { number: now + 1, count: steps.length })),
        h('div', { class: 'nf-story', 'aria-hidden': 'true' }, steps.map((_, i) => h('span', { class: i < now ? 'nf-past' : i === now ? 'nf-now' : '' })))),
      fox(title, h('p', {}, step.say?.() ?? t(`page.setup.${step.id}.say`))),
      body,
      h('div', { class: 'nf-row nf-setup-end' }, now > 0 && button(t('page.setup.back'), () => go(now - 1), PLAIN), forward),
      status);
    exit.hidden = now === last;
    if (isMoved) {
      box.scrollIntoView({ block: 'start' });
      title.focus();
    }
    try {
      // Its own "next" is for what goes on by itself once it works.
      const content = await step.build(ctx, () => steps[now] === step && go(now + 1), () => steps[now] === step && redraw());
      if (steps[now] === step) fill(body, content);
    } catch (error) {
      console.warn('NeverFin', error);
      say(status, explain(lostOf(error)), 'nf-bad');
    }
  };
  const told = statusLine();
  const exit = button(t('page.close'), () => act(exit, told, '', end), LINK);
  const top = h('header', { class: 'nf-top' }, brand(), h('div', { class: 'nf-top-end' }, exit), told);
  go(now, false);
  return h('div', { class: 'nf-app nf-app--setup' }, top, box);
}
