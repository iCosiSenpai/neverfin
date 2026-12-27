/* The first setup, which can be repeated: one question at a time, and each can be skipped. */
import { LINK, PLAIN, act, api, button, explain, fill, fox, h, languageOptions, opened, pitch, say, statusLine, t, way } from './common.js';
import { connectPanel, nameOf, reachedText, setupForm, testPanel } from './channels.js';
import { PROFILES, zoneHere } from './choices.js';
import { appPart } from './install.js';
import { earlierPart } from './series.js';

/** Where somebody was, for when the phone reloads the page while they are in another app. */
const reached = {
  key: person => 'neverfin.step.' + person.Id,
  get: person => {
    try {
      return sessionStorage.getItem(reached.key(person));
    } catch {
      return null;
    }
  },
  set: (person, step) => {
    try {
      if (step) sessionStorage.setItem(reached.key(person), step);
      else sessionStorage.removeItem(reached.key(person));
    } catch { /* it starts from the beginning */ }
  }
};

/** Opens it again from the first step, and keeps it open also when the page is loaded again, as after choosing the language. */
export async function setUpAgain({ path, person, show }) {
  reached.set(person);
  await api(path + '/SetUp', { IsDone: false });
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

/** The channel of the server: the best one for almost everybody is ready to fill in, and the others are one press away. */
function channelStep(ctx, next) {
  const box = h('div', { class: 'nf-stack' });
  const draw = async () => {
    const { Channels } = await api('Setup');
    const ready = Channels.filter(c => c.IsReady);
    const body = h('div', { class: 'nf-stack' });
    const show = id => {
      const form = setupForm(Channels.find(c => c.Id === id), async () => {
        if (!form.isConnected) return; // whoever is already looking at another channel stays there
        ctx.channel = id;
        ctx.person = await api(ctx.path);
        await next();
      });
      // Among the answers the reasons are already there.
      fill(body, !all.open && h('div', { class: 'nf-pitch' }, h('strong', {}, nameOf(id)), pitch(id)), all.open && h('h3', {}, nameOf(id)), form);
    };
    const first = Channels.find(c => !c.IsReady) ?? Channels[0];
    // With a finger or a mouse the choice is made: the list closes and what to do is in front. With the arrows one goes through them all.
    let isPointed = false;
    const all = h('details', { class: 'nf-wide', onpointerdown: () => { isPointed = true; }, onkeydown: () => { isPointed = false; } }, h('summary', {}, t('page.guide.more')),
      answers('nf-channel', t('page.guide.choose'), Channels.map(({ Id }) => [Id, nameOf(Id), pitch(Id)]), first.Id, id => {
        if (isPointed) all.open = false;
        show(id);
        if (!isPointed) return;
        const title = body.querySelector('strong');
        title.tabIndex = -1;
        title.focus({ preventScroll: true });
        body.scrollIntoView({ block: 'center' });
      }));
    if (!ready.length) {
      show(first.Id);
      return void fill(box, all, body);
    }
    const other = button(t('page.channels.add'), () => {
      other.replaceWith(all);
      all.open = true;
      show(first.Id);
    }, LINK);
    fill(box, ready.map(c => h('p', { class: 'nf-ok' }, t('page.setup.ready', { service: nameOf(c.Id), name: c.Name }))), other, body);
  };
  return draw().then(() => box);
}

/** Connects this person, and tries. */
function connectStep(ctx, next) {
  const { path } = ctx;
  const box = h('div', { class: 'nf-stack' });
  const draw = id => {
    const { Channels } = ctx.person;
    const channel = Channels.find(c => c.Id === id);
    const again = async () => {
      ctx.person = await api(path);
      const fresh = ctx.person.Channels.find(c => c.Id === id);
      // Where people answer a bot or copy a code, they have already read a message.
      if (fresh.Connection && (fresh.Connection.Confirmed || fresh.ConnectBy !== 'Address')) return next();
      draw(id);
    };
    const which = Channels.length > 1 && answers('nf-mine', t('page.setup.where'), Channels.map(c => [c.Id, nameOf(c.Id), c.Connection ? reachedText(c) : t(`page.${c.Id}.best`)]), id, draw);
    fill(box, which, channel.Connection
      ? [h('p', { class: channel.Connection.Confirmed ? 'nf-ok' : 'nf-muted' }, reachedText(channel)), testPanel(channel, path, next)]
      : connectPanel(channel, path, again));
  };
  const { Channels } = ctx.person;
  if (Channels.length) draw((Channels.find(c => c.Id === ctx.channel) ?? Channels.find(c => c.Connection) ?? Channels[0]).Id);
  else box.append(h('p', {}, t(ctx.isAdmin ? 'page.setup.nochannel' : 'page.me.none')));
  return box;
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
  return h('div', { class: 'nf-stack' },
    answers('nf-profile', t('page.choices.what'), PROFILES.filter(p => p !== 'custom' || Profile === 'custom').map(p => [p, t('page.choices.' + p), t(`page.choices.${p}.about`)]), Profile, value => { ctx.profile = value; }),
    h('p', { class: 'nf-muted' }, t('page.setup.later')));
}

/**
 * The steps, for who is reading: { id, build, isOpen, leave }. The text of each is in "page.setup.<id>" and "page.setup.<id>.say".
 * isOpen says that there is still something to do in it, so going on means skipping it.
 * leave saves what was chosen before going on, and gives a problem, if any.
 */
const stepsFor = ctx => [
  { id: 'hello', build: languageStep },
  ctx.isAdmin && { id: 'channel', build: channelStep, isOpen: () => !ctx.person.Channels.length },
  { id: 'connect', build: connectStep, isOpen: () => ctx.person.Channels.length > 0 && !ctx.person.Channels.some(c => c.Connection?.Confirmed) },
  { id: 'choices', build: choicesStep, leave: async () => {
    const value = ctx.chosen();
    if (!value) return;
    const { Problem } = await api(ctx.path + '/Choices', { Choices: value });
    ctx.person = await api(ctx.path);
    return Problem;
  } },
  { id: 'earlier', build: ({ path, isAdmin }) => earlierPart(path, isAdmin, Series => { ctx.person = { ...ctx.person, Series }; }) },
  { id: 'done', build: appPart }
].filter(Boolean);

export function setup(ctx) {
  const steps = stepsFor(ctx);
  const box = h('div', { class: 'nf-main nf-setup' });
  let now = Math.max(0, steps.findIndex(s => s.id === reached.get(ctx.person)));
  // Before the first step there is the page it was opened from.
  const been = way(ctx.isAlone, id => {
    const step = steps.findIndex(s => s.id === id);
    if (step >= 0) return go(step);
    opened.set('app', id);
    end().catch(() => go(now));
  });
  const end = async () => {
    reached.set(ctx.person);
    await api(ctx.path + '/SetUp', { IsDone: true });
    await ctx.show();
    // On a phone the parts are at the bottom: going there would hide what the fox has to say.
    document.querySelector('.nf-tab[aria-selected="true"]')?.focus({ preventScroll: true });
    document.querySelector('.nf-app')?.scrollIntoView({ block: 'start' });
  };
  const go = async (to, isMoved = true) => {
    now = to;
    const step = steps[now];
    reached.set(ctx.person, step.id);
    been(step.id);
    const isLast = now === steps.length - 1;
    const status = statusLine();
    const title = h('h2', { tabindex: '-1' }, t(`page.setup.${step.id}`, { user: ctx.person.Name }));
    const body = h('div', { class: 'nf-card' });
    const isOpen = step.isOpen?.();
    const forward = button(t(isLast ? 'page.setup.end' : isOpen ? 'page.setup.pass' : 'page.setup.next'), () => act(forward, status, '', async () => {
      const problem = await step.leave?.();
      if (problem) return problem;
      await (isLast ? end() : go(now + 1));
    }), isOpen ? PLAIN : undefined);
    const skip = button(t('page.setup.skip'), () => act(skip, status, '', end), LINK);
    fill(box,
      h('div', { class: 'nf-progress' },
        h('p', { class: 'nf-muted nf-small' }, t('page.setup.progress', { number: now + 1, count: steps.length })),
        h('div', { class: 'nf-story', 'aria-hidden': 'true' }, steps.map((_, i) => h('span', { class: i < now ? 'nf-past' : i === now ? 'nf-now' : '' })))),
      fox(title, h('p', {}, t(`page.setup.${step.id}.say`))),
      body,
      h('div', { class: 'nf-row nf-setup-end' },
        now > 0 && button(t('page.setup.back'), () => go(now - 1), PLAIN), forward, !isLast && skip),
      status);
    if (isMoved) {
      box.scrollIntoView({ block: 'start' });
      title.focus();
    }
    try {
      // Its own "next" is for what goes on by itself once it works.
      const content = await step.build(ctx, () => steps[now] === step && go(now + 1));
      if (steps[now] === step) fill(body, content);
    } catch (error) {
      console.warn('NeverFin', error);
      say(status, explain('request'), 'nf-bad');
    }
  };
  go(now, false);
  return h('div', { class: 'nf-app nf-app--setup' }, ctx.top, box);
}
