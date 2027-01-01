/*
 * Connecting a person to a channel: the same steps for the guide, for the admin's list and for the personal page.
 * "path" is who it is about: "Me" or "People/<id>".
 */
import { LINK, PLAIN, act, add, api, button, device, explain, field, fill, h, has, instructions, lostOf, qrCode, rich, say, statusLine, t } from './common.js';
import { chooser, guide, over } from './guide.js';

/** The token of a bot, also inside the whole answer of BotFather. */
const TOKEN = /\b\d{6,}:[\w-]{30,}/;

/** The mail providers whose answers are known: what is left to write is the address, and a password made for this. */
const MAIL = {
  gmail: { server: 'smtp.gmail.com', port: '465' },
  icloud: { server: 'smtp.mail.me.com', port: '587' }
};

export const nameOf = id => t(`page.${id}.name`);
const name = channel => nameOf(channel.Id);
/** Where the messages arrive, and whether anybody has seen one there. */
export const reachedText = ({ Connection }) => t(Connection.Confirmed ? 'page.connected' : 'page.connected.unproven', { address: Connection.Name });

const optionName = (key, value) => has(key) ? t(key) : value;
const at = (path, channel, action) => `${path}/Channels/${channel.Id}/${action}`;

/**
 * The code of a bot, and the wait for the person to press Start.
 * @param isAuto shows the code at once, for who has just asked to connect
 */
function startForm(channel, path, next, isAuto) {
  const status = statusLine();
  const code = h('div', { class: 'nf-code nf-code--start', hidden: true });
  const show = button(t('page.connect.start'));
  let round = 0;
  const watch = async mine => {
    let failures = 0;
    while (true) {
      await new Promise(done => setTimeout(done, 2000));
      if (mine !== round || !code.isConnected) return;
      let attempt;
      try {
        attempt = await api(at(path, channel, 'Connect'));
        if (mine !== round || !code.isConnected) return;
        // What comes next asks the server too: when that is lost, the next turn does it again.
        if (attempt.State === 'Connected') return void await next();
        failures = 0;
      } catch (error) {
        if (++failures === 5) say(status, explain(lostOf(error)), 'nf-bad');
        continue;
      }
      if (attempt.State === 'Waiting') {
        const minutes = Math.floor(attempt.SecondsLeft / 60);
        const text = minutes ? t('page.connect.waiting', { minutes }) : t('page.connect.waiting.last');
        if (status.textContent !== text) say(status, text);
        continue;
      }
      code.hidden = true;
      show.textContent = t('page.connect.start.again');
      say(status, explain(attempt.State === 'Failed' ? attempt.Problem : 'expired', channel.Id), 'nf-bad');
      return;
    }
  };
  const ask = () => act(show, status, '', async () => {
    const attempt = await api(at(path, channel, 'Connect'), {});
    if (!attempt.Url) return attempt.Problem ?? 'other';
    const service = name(channel);
    const here = look => h('a', { class: look, href: attempt.Url, target: '_blank', rel: 'noopener' }, t('page.connect.here', { service }));
    const qr = qrCode(attempt.Qr, t('page.connect.qr', { service }));
    const how = instructions(`page.${channel.Id}.connect`);
    // Nobody can scan the screen they are holding: there the code is for another phone.
    fill(code, device() === 'computer' ? [qr, h('div', { class: 'nf-stack' }, how, here(PLAIN))]
      : h('div', { class: 'nf-stack' }, h('p', {}, t('page.connect.press', { service })), here('nf-btn'), h('details', { class: 'nf-wide' }, h('summary', {}, t('page.connect.other')), h('div', { class: 'nf-stack' }, how, qr))));
    code.hidden = false;
    show.textContent = t('page.connect.start.again');
    show.className = LINK;
    watch(++round);
  }, channel.Id);
  if (isAuto) ask();
  return h('form', { class: 'nf-stack', onsubmit: event => {
    event.preventDefault();
    ask();
  } }, code, status, h('div', { class: 'nf-row' }, show));
}

/** The code that arrived by message. */
function codeForm(channel, path, address, next, back) {
  const status = statusLine();
  const id = `nf-${channel.Id}-code`;
  const submit = button(t('page.code.check'));
  const form = h('form', { class: 'nf-stack', onsubmit: event => {
    event.preventDefault();
    act(submit, status, '', async () => {
      const attempt = await api(at(path, channel, 'Code'), { Value: form.querySelector('input').value });
      if (attempt.State === 'Connected') return void await next();
      form.querySelector('input').select();
      return attempt.Problem;
    }, channel.Id);
  } },
  h('p', {}, t(has(`page.${channel.Id}.code`) ? `page.${channel.Id}.code` : 'page.code.sent', { address })),
  field(id, t('page.code.label'), { type: 'text', inputmode: 'numeric', autocomplete: 'one-time-code', maxlength: '10', required: true }),
  h('div', { class: 'nf-row' }, submit, button(t('page.code.back'), back, LINK)),
  status);
  return form;
}

/** Everything that connects by writing something. Where there is nothing to write, isAuto connects at once. */
function addressForm(channel, path, next, isAuto) {
  const status = statusLine();
  const box = h('div', { class: 'nf-stack' });
  const id = `nf-${channel.Id}-address`;
  const submit = button(t(channel.ConnectBy === 'Code' ? 'page.connect.code' : 'page.connect.address'));
  const askCode = address => fill(box, codeForm(channel, path, address, next, () => fill(box, form)));
  let isTouched = false;
  const connect = () => act(submit, status, t('page.connect.busy'), async () => {
    const value = form.querySelector('input')?.value ?? '';
    const attempt = await api(at(path, channel, 'Connect'), { Value: value });
    if (attempt.State === 'Connected') return void await next();
    if (attempt.State !== 'Code') return attempt.Problem;
    askCode(attempt.Address);
    box.querySelector('input').focus();
  }, channel.Id);
  const form = h('form', { class: 'nf-stack', oninput: () => { isTouched = true; }, onsubmit: event => {
    event.preventDefault();
    isTouched = true;
    connect();
  } },
  guide(`page.${channel.Id}.connect`, {}, channel.Field && field(id, t(`page.${channel.Id}.field.${channel.Field.Name}`), {
    type: channel.Field.Type, required: true, spellcheck: 'false', ...(channel.Field.Type === 'email' && { autocomplete: 'email' })
  }),
  h('div', { class: 'nf-row' }, submit),
  status));
  add(box, form);
  if (channel.ConnectBy === 'Code') {
    // A phone may reload the page while its owner reads the code in another app: the code still works.
    api(at(path, channel, 'Connect')).then(
      attempt => attempt.State === 'Code' && !isTouched && askCode(attempt.Address),
      () => { /* the form is there anyway */ });
  }
  if (isAuto && !channel.Field) connect();
  return box;
}

/**
 * What to follow in the app, for the channels that have something to follow. Nobody can scan the screen they are holding: on a
 * phone there are the steps for that phone, and the code is for another one.
 */
function subscription(channel) {
  const { App, Qr, Server, Topic } = channel.Subscription;
  const code = h('div', { class: 'nf-code' },
    qrCode(Qr, t('page.connect.qr', { service: name(channel) })),
    h('div', { class: 'nf-stack' }, instructions(`page.${channel.Id}.subscribe`, { topic: Topic, server: Server })));
  const kind = device();
  if (kind === 'computer') return code;
  return h('div', { class: 'nf-stack' },
    guide(`page.${channel.Id}.${kind}`, { values: { topic: Topic, server: Server } }, kind === 'android' && h('a', { class: 'nf-btn', href: App }, t('page.connect.here', { service: name(channel) }))),
    h('details', { class: 'nf-wide' }, h('summary', {}, t('page.connect.other')), code));
}

/** Sends a test message and asks whether it arrived. */
export function testPanel(channel, path, next) {
  const status = statusLine();
  const send = button(t('page.test.send'), () => act(send, status, t('page.test.sending'), async () => {
    answer.hidden = true;
    const { Problem } = await api(at(path, channel, 'Test'), {});
    if (Problem) return Problem;
    say(status, t('page.test.ask'), 'nf-ok');
    answer.hidden = false;
  }, channel.Id), channel.Connection.Confirmed ? PLAIN : undefined);
  const yes = button(t('page.test.yes'), () => act(yes, status, '', async () => {
    await api(at(path, channel, 'Arrived'), {});
    await next();
  }));
  const no = button(t('page.test.no'), () => {
    answer.hidden = true;
    say(status, '');
    fill(status, rich(t(`page.${channel.Id}.missing`), { name: channel.Name, address: channel.Connection.Name }));
    send.focus();
  }, PLAIN);
  const answer = h('div', { class: 'nf-row', hidden: true }, yes, no);
  return h('div', { class: 'nf-stack' },
    channel.Subscription && subscription(channel),
    h('p', { class: 'nf-muted' }, t('page.test.help', { address: channel.Connection.Name })),
    h('div', { class: 'nf-row' }, send),
    status,
    answer);
}

export function connectPanel(channel, path, next, isAuto = true) {
  return (channel.ConnectBy === 'Start' ? startForm : addressForm)(channel, path, next, isAuto);
}

/**
 * The channels of one person, each with what can be done now.
 * @param person as NeverFin/Me gives it
 * @param refresh reads the person again
 */
export function channelList(person, path, refresh) {
  const status = statusLine();
  const list = h('ul', { class: 'nf-rows' });
  let opened;
  const draw = (current, focus) => {
    fill(list, current.Channels.map(channel => {
      const { Connection: connection } = channel;
      const again = async () => {
        const fresh = await refresh();
        // Connected but not tested yet: the next thing to do stays in front.
        opened = fresh.Channels.find(c => c.Id === channel.Id)?.Connection?.Confirmed === false ? channel.Id : undefined;
        draw(fresh, channel.Id);
      };
      const toggle = () => {
        opened = opened === channel.Id ? undefined : channel.Id;
        draw(current, channel.Id);
      };
      const isOpen = opened === channel.Id;
      const label = isOpen ? 'page.close' : !connection ? 'page.connect' : connection.Confirmed ? 'page.test.again' : 'page.connect.finish';
      const more = action => ({ 'aria-label': `${action}: ${name(channel)}` });
      const off = button(t('page.disconnect'), () => {
        if (!confirm(t('page.disconnect.sure', { service: name(channel) }))) return;
        act(off, status, '', async () => {
          await api(at(path, channel, 'Disconnect'), {});
          await again();
        });
      }, LINK, more(t('page.disconnect')));
      return h('li', { id: `nf-channel-${channel.Id}` },
        h('div', {},
          h('strong', {}, name(channel)),
          h('p', { class: connection?.Confirmed ? 'nf-ok' : 'nf-muted' },
            connection ? reachedText(channel) : t(`page.${channel.Id}.best`))),
        h('div', { class: 'nf-row' },
          button(t(label), toggle, connection || isOpen ? LINK : PLAIN, { ...more(t(label)), 'aria-expanded': String(isOpen) }),
          connection && off),
        isOpen && h('div', { class: 'nf-open' }, (connection ? testPanel : connectPanel)(channel, path, again)));
    }));
    if (focus) list.querySelector(`#nf-channel-${focus} button`)?.focus();
  };
  draw(person);
  return h('div', { class: 'nf-wide' }, list, status);
}

/** The instructions and the fields of a channel. Nothing is saved until the service says that it works. */
export const setupForm = (channel, next) => channel.Id === 'email' && !channel.IsReady
  ? chooser([...Object.keys(MAIL), 'other'].map(id => ({ id, title: t('page.email.' + id) })), undefined, { name: 'email', change: t('page.email.change'), label: t('page.email.choose'), build: id => formOf(channel, next, id) })
  : formOf(channel, next);

/** @param provider the mail provider, where its answers are known */
function formOf(channel, next, provider) {
  const known = MAIL[provider];
  const prefix = `page.${channel.Id}.${known ? provider : 'setup'}`;
  const status = statusLine();
  const submit = button(t(channel.Fields.length ? 'page.setup.check' : 'page.setup.on'));
  const input = f => field(`nf-${channel.Id}-${f.Name}`, t(`page.${channel.Id}.field.${known && f.Name === 'user' ? 'address' : f.Name}`), {
    name: f.Name, type: known && f.Name === 'user' ? 'email' : f.Type, value: f.Value, options: f.Options.map(o => [o, optionName(`page.${channel.Id}.field.${f.Name}.${o}`, o)]), spellcheck: 'false', required: (f.IsRequired || Boolean(known)) && !f.IsSaved,
    ...(f.Type === 'password' && { autocomplete: 'new-password' }), ...(f.IsSaved && { placeholder: t('page.setup.saved') })
  }, f.IsSecret ? optionName(`page.${channel.Id}.secret`, t('page.setup.secret')) : undefined);
  /** A token says by itself where it begins and ends: once it is pasted there is nothing left to press. */
  const paste = event => {
    if (channel.Id !== 'telegram' || event.target.type !== 'password') return;
    const [token] = event.clipboardData.getData('text').match(TOKEN) ?? [];
    if (!token) return say(status, explain('shape', channel.Id), 'nf-bad');
    event.preventDefault();
    event.target.value = token;
    form.requestSubmit();
  };
  const advanced = channel.Fields.filter(f => f.IsAdvanced);
  const form = h('form', { class: 'nf-stack', onpaste: paste, onsubmit: event => {
    event.preventDefault();
    const inputs = [...form.querySelectorAll('[name]')];
    const given = { ...known, ...Object.fromEntries(inputs.map(i => [i.name, i.value.trim()])) };
    if (known) given.from = given.user;
    // Some keyboards write what was copied without pasting it.
    if (channel.Id === 'telegram') given.token = TOKEN.exec(given.token)?.[0] ?? given.token;
    const place = address => address.replace(/\/+$/, '');
    const moves = channel.IsReady && channel.Fields.some(f => f.MovesPeople && (f.IsSecret ? given[f.Name] : place(given[f.Name]) !== place(f.Value)));
    if (moves && !confirm(t('page.setup.move.sure'))) return;
    act(submit, status, t('page.setup.checking', { service: name(channel) }), async () => {
      const { Problem } = await api('Setup/Channels/' + channel.Id, { Values: given });
      if (Problem) {
        // What is missing may be in there.
        form.querySelectorAll('details').forEach(d => { d.open = true; });
        inputs[0]?.focus();
        return Problem;
      }
      over('channel', prefix);
      over('email', prefix);
      await next();
    }, channel.Id);
  } },
  guide(prefix, { values: { example: `neverfin_${Math.random().toString(36).slice(2, 7)}_bot` }, isDone: channel.IsReady },
  channel.Fields.filter(f => !f.IsAdvanced && !(known && (f.Name === 'from' || f.Name in known))).map(input),
  advanced.length > 0 && h('details', { class: 'nf-wide', open: advanced.some(f => f.IsSaved) }, h('summary', {}, t(`page.${channel.Id}.advanced`)),
    has(`page.${channel.Id}.advanced.help`) && h('p', { class: 'nf-muted' }, rich(t(`page.${channel.Id}.advanced.help`))), advanced.map(input)),
  h('div', { class: 'nf-row' }, submit),
  status));
  return form;
}
