/*
 * Connecting a person to a channel: the same steps for the guide, for the admin's list and for the personal page.
 * "path" is who it is about: "Me" or "People/<id>".
 */
import { LINK, PLAIN, act, api, button, explain, field, h, has, instructions, qrCode, say, statusLine, t } from './common.js';

const name = channel => t(`page.${channel.Id}.name`);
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
        failures = 0;
      } catch {
        if (++failures === 5) say(status, explain('request'), 'nf-bad');
        continue;
      }
      if (mine !== round || !code.isConnected) return;
      if (attempt.State === 'Connected') return next();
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
    code.replaceChildren(qrCode(attempt.Qr, t('page.connect.qr', { service: name(channel) })), h('div', { class: 'nf-stack' },
      instructions(`page.${channel.Id}.connect`),
      h('a', { class: PLAIN, href: attempt.Url, target: '_blank', rel: 'noopener' }, t('page.connect.here', { service: name(channel) }))));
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
  const askCode = address => box.replaceChildren(codeForm(channel, path, address, next, () => box.replaceChildren(form)));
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
  instructions(`page.${channel.Id}.connect`),
  channel.Field && field(id, t(`page.${channel.Id}.field.${channel.Field.Name}`), {
    type: channel.Field.Type, required: true, spellcheck: 'false', ...(channel.Field.Type === 'email' && { autocomplete: 'email' })
  }),
  h('div', { class: 'nf-row' }, submit),
  status);
  box.append(form);
  if (channel.ConnectBy === 'Code') {
    // A phone may reload the page while its owner reads the code in another app: the code still works.
    api(at(path, channel, 'Connect')).then(
      attempt => attempt.State === 'Code' && !isTouched && askCode(attempt.Address),
      () => { /* the form is there anyway */ });
  }
  if (isAuto && !channel.Field) connect();
  return box;
}

/** What to follow in the app, for the channels that have something to follow. */
function subscription(channel) {
  const { App, Qr, Server, Topic } = channel.Subscription;
  return h('div', { class: 'nf-code' },
    qrCode(Qr, t('page.connect.qr', { service: name(channel) })),
    h('div', { class: 'nf-stack' },
      instructions(`page.${channel.Id}.subscribe`, { topic: Topic, server: Server }),
      h('a', { class: PLAIN, href: App }, t('page.connect.here', { service: name(channel) }))));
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
  }, channel.Id));
  const yes = button(t('page.test.yes'), () => act(yes, status, '', async () => {
    await api(at(path, channel, 'Arrived'), {});
    await next();
  }));
  const no = button(t('page.test.no'), () => {
    answer.hidden = true;
    say(status, t(`page.${channel.Id}.missing`, { name: channel.Name, address: channel.Connection.Name }));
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
    list.replaceChildren(...current.Channels.map(channel => {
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
            !connection ? t(`page.${channel.Id}.best`) : t(connection.Confirmed ? 'page.connected' : 'page.connected.unproven', { address: connection.Name }))),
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
