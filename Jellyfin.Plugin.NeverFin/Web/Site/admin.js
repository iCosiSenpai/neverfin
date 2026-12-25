/* The page of the administrators, inside Jellyfin's dashboard. */
import { LINK, PLAIN, act, activityList, api, button, card, copyBox, explain, field, footer, h, has, instructions, languageForm, loadTexts, messageView, pitch, render, rich, say, statusLine, t, tabs, use } from './common.js';
import { aiCard } from './ai.js';
import { channelList, connectPanel, testPanel } from './channels.js';
import { choicesForm, choicesSummary } from './choices.js';

/** Where Jellyfin finds File Transformation, which is not ours. */
const FILE_TRANSFORMATION = 'https://www.iamparadox.dev/jellyfin/plugins/manifest.json';

/** The token of a bot, also inside the whole answer of BotFather. */
const TOKEN = /\b\d{6,}:[\w-]{30,}/;

let me;

const name = id => t(`page.${id}.name`);
const optionName = (key, value) => has(key) ? t(key) : value;

/** The instructions and the fields of a channel. Nothing is saved until the service says that it works. */
function setupForm(channel, next) {
  const status = statusLine();
  const submit = button(t(channel.Fields.length ? 'page.setup.check' : 'page.setup.on'));
  const input = f => field(`nf-${channel.Id}-${f.Name}`, t(`page.${channel.Id}.field.${f.Name}`), {
    name: f.Name, type: f.Type, value: f.Value, options: f.Options.map(o => [o, optionName(`page.${channel.Id}.field.${f.Name}.${o}`, o)]), spellcheck: 'false', required: f.IsRequired && !f.IsSaved,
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
    const given = Object.fromEntries(inputs.map(i => [i.name, i.value.trim()]));
    // Some keyboards write what was copied without pasting it.
    if (channel.Id === 'telegram') given.token = TOKEN.exec(given.token)?.[0] ?? given.token;
    const place = address => address.replace(/\/+$/, '');
    const moves = channel.IsReady && channel.Fields.some(f => f.MovesPeople && (f.IsSecret ? given[f.Name] : place(given[f.Name]) !== place(f.Value)));
    if (moves && !confirm(t('page.setup.move.sure'))) return;
    act(submit, status, t('page.setup.checking', { service: name(channel.Id) }), async () => {
      const { Problem } = await api('Setup/Channels/' + channel.Id, { Values: given });
      if (Problem) {
        // What is missing may be in there.
        form.querySelectorAll('details').forEach(d => { d.open = true; });
        inputs[0]?.focus();
        return Problem;
      }
      await next();
    }, channel.Id);
  } },
  instructions(`page.${channel.Id}.setup`, { example: `neverfin_${Math.random().toString(36).slice(2, 7)}_bot` }),
  channel.Fields.filter(f => !f.IsAdvanced).map(input),
  advanced.length > 0 && h('details', { class: 'nf-wide', open: advanced.some(f => f.IsSaved) }, h('summary', {}, t(`page.${channel.Id}.advanced`)), advanced.map(input)),
  h('div', { class: 'nf-row' }, submit),
  status);
  return form;
}

/** The first channel: the best one for almost everybody is ready to fill in, and the others are one press away. */
function chooseStep(setup, wanted, go) {
  const body = h('div', { class: 'nf-stack' });
  const show = id => {
    // Whoever is already looking at another channel stays there.
    const form = setupForm(setup.Channels.find(c => c.Id === id), () => form.isConnected && go({ step: 2, channel: id, isNew: true }));
    body.replaceChildren(h('div', { class: 'nf-pitch' }, h('strong', {}, name(id)), pitch(id)), form);
  };
  const first = setup.Channels[0].Id;
  const chosen = wanted.channel ?? first;
  show(chosen);
  const choice = ({ Id }) => h('label', { class: 'nf-choice' },
    h('input', { type: 'radio', name: 'nf-channel', value: Id, checked: Id === chosen, onchange: () => show(Id) }),
    h('span', {}, h('strong', {}, name(Id)), pitch(Id)));
  return h('div', { class: 'nf-stack' },
    h('details', { class: 'nf-wide', open: chosen !== first }, h('summary', {}, t('page.guide.more')),
      h('fieldset', { class: 'nf-choices' }, h('legend', {}, t('page.guide.choose')), setup.Channels.map(choice))),
    body);
}

/** Whether a test message is needed: where people answer a bot or copy a code, they have already read one. */
const isTested = channel => channel.ConnectBy === 'Address';

/** Connects a person, by default the one who is reading. */
function connectStep(setup, channel, wanted, go) {
  const body = h('div', { class: 'nf-wide' });
  const who = h('select', { id: 'nf-who' }, setup.People.map(p => h('option', { value: p.Id }, p.Name)));
  // A code does nothing until somebody uses it. Anything else connects at once: only when there is no doubt for whom.
  const isAuto = channel.ConnectBy === 'Start' || (wanted.isNew === true && setup.People.length === 1 && !setup.People[0].Connections.some(c => c.Channel === channel.Id));
  const show = () => {
    const person = who.value;
    const next = () => go({ ...(isTested(channel) && { step: 3 }), channel: channel.Id, person });
    body.replaceChildren(connectPanel(channel, 'People/' + person, next, isAuto));
  };
  who.value = wanted.person ?? me;
  if (who.selectedIndex < 0) who.selectedIndex = 0;
  who.addEventListener('change', show);
  show();
  return h('div', { class: 'nf-stack' }, setup.People.length > 1 && h('div', { class: 'nf-field' }, h('label', { for: 'nf-who' }, t('page.guide.who')), who), body);
}

/**
 * The guide to the first notification. Where to start is worked out from what is saved, so it resumes by itself.
 * @param wanted what the reader asked for: { step, channel, person }
 */
async function guideCard(setup, wanted, go) {
  const connected = setup.People.flatMap(p => p.Connections.map(c => ({ person: p, connection: c })));
  const last = connected.find(c => c.person.Id === wanted.person && c.connection.Channel === wanted.channel) ?? (wanted.step ? undefined : connected[0]);
  const ready = setup.Channels.find(c => c.IsReady && c.Id === (last?.connection.Channel ?? wanted.channel)) ?? (wanted.step === 1 ? undefined : setup.Channels.find(c => c.IsReady));
  const step = !ready || wanted.step === 1 ? 1 : last && wanted.step !== 2 ? 3 : 2;
  let body;
  if (step === 1) {
    body = chooseStep(setup, wanted, go);
  } else if (step === 2) {
    const channel = (await api('People/' + (wanted.person ?? setup.People[0].Id))).Channels.find(c => c.Id === ready.Id);
    body = connectStep(setup, { ...channel, Connection: null, Subscription: null }, wanted, go);
  } else {
    const path = 'People/' + last.person.Id;
    body = testPanel((await api(path)).Channels.find(c => c.Id === ready.Id), path, () => go({}));
  }
  const steps = [
    { title: t('page.guide.1'), summary: ready && t('page.setup.ready', { service: name(ready.Id), name: ready.Name }), change: () => go({ step: 1, channel: ready.Id }), again: t('page.setup.change') },
    { title: t('page.guide.2'), summary: last && `${last.person.Name}: ${last.connection.Name}`, change: () => go({ step: 2, channel: ready.Id, person: last.person.Id }), again: t('page.setup.change') },
    ...step === 3 || (ready && isTested(ready)) ? [{ title: t('page.guide.3') }] : []
  ];
  return card('nf-guide', t('page.guide.title'),
    h('p', { class: 'nf-muted' }, t('page.guide.intro')),
    h('ol', { class: 'nf-steps' }, steps.map(({ title, summary, change, again }, i) => {
      const number = i + 1;
      const state = number < step ? 'done' : number === step ? 'now' : 'later';
      return h('li', { class: 'nf-step nf-step--' + state, 'aria-current': state === 'now' && 'step' },
        h('h3', { tabindex: state === 'now' && '-1' },
          h('span', { class: 'nf-sr' }, t('page.guide.step', { number }) + (state === 'done' ? ', ' + t('page.guide.done') : '') + ': '), title),
        state === 'now' && body,
        state === 'done' && h('div', { class: 'nf-row' }, h('p', { class: 'nf-ok' }, summary), button(again, change, LINK, { 'aria-label': `${again}: ${title}` })));
    })));
}

/** A list where one line at a time opens. */
function rows(items, { id, title, detail, look, label, more, open }) {
  const list = h('ul', { class: 'nf-rows' });
  let opened;
  const line = item => h('p', { class: look(item) }, detail(item));
  const draw = focus => {
    list.replaceChildren(...items.map(item => {
      const isOpen = opened === item;
      let shown = line(item);
      // What is done inside may change the line above.
      const update = () => {
        const fresh = line(item);
        shown.replaceWith(fresh);
        shown = fresh;
      };
      const box = isOpen && h('div', { class: 'nf-open' });
      if (box) Promise.resolve(open(item, update)).then(node => box.append(node), () => box.append(h('p', { class: 'nf-bad', role: 'alert' }, explain('request'))));
      const text = isOpen ? t('page.close') : label(item);
      return h('li', { id: `${id}-${item.Id}` },
        h('div', {}, h('strong', {}, title(item)), shown),
        h('div', { class: 'nf-row' },
          button(text, () => {
            opened = isOpen ? undefined : item;
            draw(item);
          }, LINK, { 'aria-expanded': String(isOpen), 'aria-label': `${text}: ${title(item)}` }),
          more?.(item)),
        box);
    }));
    if (focus) document.getElementById(`${id}-${focus.Id}`)?.querySelector('button').focus();
  };
  draw();
  return list;
}

function channelsCard(setup, refresh) {
  const status = statusLine();
  return card('nf-channels', t('page.channels.title'),
    h('p', { class: 'nf-muted' }, t('page.channels.help')),
    rows(setup.Channels, {
      id: 'nf-setup',
      title: c => name(c.Id),
      detail: c => c.IsReady ? t('page.setup.ready', { service: name(c.Id), name: c.Name }) : pitch(c.Id),
      look: c => c.IsReady ? 'nf-ok' : 'nf-muted',
      label: c => t(c.IsReady ? 'page.setup.change' : 'page.setup'),
      open: c => h('div', { class: 'nf-stack' }, setupForm(c, () => refresh('nf-channels')), c.IsReady && !c.IsForAdmin && openToAll(c)),
      more: c => {
        const remove = c.IsReady && button(t('page.setup.remove'), () => {
          if (!confirm(t('page.setup.remove.sure', { service: name(c.Id) }))) return;
          act(remove, status, '', async () => {
            await api(`Setup/Channels/${c.Id}/Remove`, {});
            await refresh('nf-channels');
          });
        }, LINK, { 'aria-label': `${t('page.setup.remove')}: ${name(c.Id)}` });
        return remove;
      }
    }),
    status);
}

/** Whether people connect to a channel by themselves. */
function openToAll(channel) {
  const status = statusLine();
  const wait = event => box.getAttribute('aria-disabled') && event.preventDefault(); // still saving the last one
  const box = h('input', { type: 'checkbox', checked: !channel.IsReserved, onclick: wait, onchange: () => act(box, status, t('page.settings.saving'), async () => {
    try {
      await api(`Setup/Channels/${channel.Id}/Reserve`, { IsReserved: !box.checked });
    } catch (error) {
      box.checked = !box.checked;
      throw error;
    }
    channel.IsReserved = !box.checked;
    say(status, t('page.settings.saved'), 'nf-ok');
  }) });
  return h('div', { class: 'nf-group' }, h('label', { class: 'nf-check' }, box, h('span', {}, t('page.setup.open'))), status);
}

/**
 * What is told to those who have not chosen yet.
 * @param saved is called when it changes
 */
function defaultsCard(setup, saved) {
  return card('nf-defaults', t('page.choices.admin'),
    h('p', { class: 'nf-muted' }, t('page.choices.admin.help')),
    choicesForm('nf-default', setup.Defaults, {
      profiles: setup.Profiles,
      channels: setup.Channels.filter(c => c.IsReady).map(c => c.Id),
      zones: setup.Zones,
      preview: value => api(`People/${me}/Preview?language=${encodeURIComponent(t('page.lang'))}`, { Choices: value }),
      save: async value => {
        const { Problem } = await api('Setup/Defaults', value);
        if (!Problem) saved(value);
        return Problem;
      }
    }).node);
}

/** The address of the personal page under the messages: the server cannot know by itself which one works from outside. */
function linkForm(setup, here) {
  const status = statusLine();
  const submit = button(t('page.settings.save'), undefined, PLAIN);
  const form = h('form', { class: 'nf-stack', onsubmit: event => {
    event.preventDefault();
    act(submit, status, t('page.settings.saving'), async () => {
      const { Problem } = await api('Setup/Address', { Value: form.elements.link.value });
      if (!Problem) say(status, t('page.settings.saved'), 'nf-ok');
      return Problem;
    });
  } }, field('nf-link', t('page.people.link'), { type: 'url', name: 'link', value: setup.Address ?? '', placeholder: here }, t('page.people.link.help')),
  h('div', { class: 'nf-row' }, submit, status));
  return h('details', {}, h('summary', {}, t('page.people.link.title')), form);
}

function peopleCard(setup, base) {
  return card('nf-people', t('page.people.title'),
    h('p', { class: 'nf-muted' }, t('page.people.help')),
    copyBox('nf-address', t('page.people.address'), base + '/NeverFin'),
    linkForm(setup, base + '/NeverFin'),
    rows(setup.People, {
      id: 'nf-person',
      title: p => p.Name,
      detail: p => p.Connections.length ? p.Connections.map(c => [...new Set([name(c.Channel), c.Name])].join(': ') + (c.Confirmed ? '' : ` (${t('page.people.unproven')})`)).join(', ') : t('page.people.none'),
      look: p => p.Connections.some(c => c.Confirmed) ? 'nf-ok' : 'nf-muted',
      label: () => t('page.people.manage'),
      open: async (p, update) => {
        const path = 'People/' + p.Id;
        const person = await api(path);
        const again = async () => {
          const fresh = await api(path);
          p.Connections = fresh.Channels.filter(c => c.Connection).map(c => c.Connection);
          update();
          return fresh;
        };
        return person.Channels.length ? channelList(person, path, again) : h('p', {}, t('page.people.nochannels'));
      }
    }));
}

/**
 * Shows what NeverFin would say about a season, and lets the admin say better.
 * @param reveal brings something of this card in front
 */
function correctionsCard(reveal) {
  const status = statusLine();
  const results = h('div', { class: 'nf-wide' });
  const preview = h('div', { class: 'nf-stack' });
  const label = ({ Title, Season, Year }) => (Season ? t('page.fix.season', { title: Title, season: Season }) : Title) + (Year ? ` (${Year})` : '');
  const search = button(t('page.fix.search'), undefined, PLAIN);

  const open = async ({ Id, Year }, isCleared) => {
    const shown = await api(`Corrections/${Id}?language=${encodeURIComponent(t('page.lang'))}`);
    const item = { Id, Year, Title: shown.Title, Season: shown.Season };
    const result = statusLine();
    const { Anime, Book, Chapter, Volume, About } = shown.Correction;
    const about = shown.Books.length > 1 && h('select', { id: 'nf-fix-about' }, shown.Books.map(b => h('option', { value: b.Id }, `${b.Title} (${t(b.IsNovel ? 'page.fix.novel' : 'page.fix.manga')})`)));
    if (about && About) about.value = About;
    // Where the message starts from now, so that the numbers to write below are clear.
    const now = h('p', { class: 'nf-small' });
    const showNow = () => {
      const { Chapter: chapter, Volume: volume } = shown.Books.find(b => String(b.Id) === about?.value) ?? shown.Books[0] ?? {};
      const point = [chapter && t('page.fix.now.chapter', { chapter }), volume && t('page.fix.now.volume', { volume })].filter(Boolean).join(', ');
      now.textContent = point && t('page.fix.now', { point });
      now.hidden = !point;
    };
    if (about) about.addEventListener('change', showNow);
    showNow();
    const inputs = {
      Anime: field('nf-fix-anime', t('page.fix.anime'), { type: 'text', value: Anime, inputmode: 'url', placeholder: 'https://anilist.co/anime/…' }, t('page.fix.anime.help')),
      Book: field('nf-fix-book', t('page.fix.book'), { type: 'text', value: Book, inputmode: 'url', placeholder: 'https://anilist.co/manga/…' }, t('page.fix.book.help')),
      Chapter: field('nf-fix-chapter', t('page.fix.chapter'), { type: 'number', min: '1', value: Chapter }, t('page.fix.chapter.help')),
      Volume: field('nf-fix-volume', t('page.fix.volume'), { type: 'number', min: '1', value: Volume }, t('page.fix.volume.help'))
    };
    const value = key => inputs[key].querySelector('input').value.trim() || null;
    const number = key => value(key) && Number(value(key));
    const save = (node, body) => act(node, result, t('page.settings.saving'), async () => {
      const { Problem, Field } = await api('Corrections/' + item.Id, body);
      for (const key in inputs) inputs[key].querySelector('input').setAttribute('aria-invalid', key === Field);
      if (Problem) {
        // Next to what is wrong: the end of the form may be far away.
        (inputs[Field] ?? form).append(result);
        inputs[Field]?.querySelector('input').focus();
        return Problem;
      }
      await showAll();
      await go(item, node === clear);
    });
    const submit = button(t('page.settings.save'));
    const clear = shown.IsCorrected && button(t('page.fix.clear'), () => save(clear, {}), LINK);
    const form = h('form', { class: 'nf-stack', onsubmit: event => {
      event.preventDefault();
      save(submit, { Anime: value('Anime'), Book: value('Book'), Chapter: number('Chapter'), Volume: number('Volume'), About: about && !value('Book') && (value('Chapter') || value('Volume')) ? Number(about.value) : null });
    } }, h('p', { class: 'nf-muted' }, t('page.fix.help')), inputs.Anime, inputs.Book,
    about && h('div', { class: 'nf-field' }, h('label', { for: 'nf-fix-about' }, t('page.fix.about')), about),
    now, inputs.Chapter, inputs.Volume, h('div', { class: 'nf-row' }, submit, clear), result);
    preview.replaceChildren(h('div', { class: 'nf-stack' },
      h('h3', { tabindex: '-1' }, label(item)),
      isCleared && h('p', { class: 'nf-ok' }, t('page.fix.cleared')),
      shown.IsCorrected && h('p', { class: 'nf-ok' }, t('page.fix.corrected')),
      shown.IsDoubtful && h('p', { class: 'nf-muted' }, t('page.fix.doubt')),
      shown.Message ? messageView(shown.Message) : h('p', {}, shown.Problem === 'unclear' ? t('page.fix.unclear') : explain(shown.Problem)),
      shown.Anime && h('p', { class: 'nf-small' }, h('a', { href: shown.Anime, target: '_blank', rel: 'noopener' }, t('page.fix.recognised'))),
      h('details', { class: 'nf-wide', open: shown.IsCorrected || !shown.Message },
        h('summary', {}, t('page.fix.wrong')),
        form)));
  };

  /** Opens a season and goes there. */
  const go = async (item, isCleared) => {
    await open(item, isCleared);
    reveal(preview.querySelector('h3'));
  };
  const choice = item => {
    const choose = button(label(item), () => act(choose, status, t('page.fix.looking'), () => go(item)), LINK);
    return choose;
  };

  /** What was corrected so far. */
  const all = h('div', { class: 'nf-wide' });
  const showAll = async () => {
    const list = await api('Corrections');
    const isOpen = all.querySelector('details')?.open;
    all.replaceChildren(...list.length ? [h('details', { open: isOpen }, h('summary', {}, t('page.fix.all', { count: list.length })),
      h('ul', { class: 'nf-found' }, list.map(({ Id, Correction, Title, Season }) => {
        if (Id) return h('li', {}, choice({ Id, Title, Season }));
        const clear = button(t('page.fix.clear'), () => act(clear, status, t('page.settings.saving'), async () => {
          await api('Corrections/' + Correction, {});
          await showAll();
          say(status, t('page.settings.saved'), 'nf-ok');
        }), LINK);
        return h('li', {}, t('page.fix.gone', { title: label({ Title, Season }) }), ' ', clear);
      })))] : []);
  };

  const form = h('form', { class: 'nf-stack', onsubmit: event => {
    event.preventDefault();
    act(search, status, t('page.loading'), async () => {
      preview.replaceChildren();
      const found = await api('Corrections/Search?query=' + encodeURIComponent(form.querySelector('input').value));
      results.replaceChildren(...found.length ? [h('ul', { class: 'nf-found' }, found.map(item => h('li', {}, choice(item))))] : []);
      if (!found.length) say(status, t('page.fix.nothing'));
    });
  } },
  field('nf-fix-title', t('page.fix.title.label'), { type: 'search', required: true }),
  h('div', { class: 'nf-row' }, search));
  return {
    box: card('nf-fix', t('page.fix.title'), h('p', { class: 'nf-muted' }, t('page.fix.intro')), form, status, results, preview, all),
    showAll,
    /** A button next to what happened, for a season that was not clear. */
    check: ({ ItemId, Title }) => {
      const told = statusLine();
      const look = button(t('page.fix.check'), () => act(look, told, t('page.fix.looking'), () => go({ Id: ItemId })), PLAIN);
      look.setAttribute('aria-label', `${t('page.fix.check')}: ${Title}`);
      return h('div', {}, look, told);
    }
  };
}

function libraryCard({ Total: total, Recognised: recognised, Unknown: unknown }) {
  if (!total) return card('nf-library', t('page.library.title'), h('p', {}, t('page.library.empty')));
  const bar = h('span');
  bar.style.width = (100 * recognised / total) + '%';
  return card('nf-library', t('page.library.title'),
    h('p', {}, t(unknown.length ? 'page.library.some' : 'page.library.all', { recognised, total })),
    h('div', { class: 'nf-meter', 'aria-hidden': 'true' }, bar),
    h('p', { class: 'nf-muted' }, t('page.library.help')),
    unknown.length > 0 && h('details', {}, h('summary', {}, t('page.library.unknown')),
      h('ul', { class: 'nf-list' }, unknown.map(title => h('li', {}, title))),
      total - recognised > unknown.length && h('p', {}, t('page.library.more', { count: total - recognised - unknown.length })),
      h('p', { class: 'nf-muted' }, t('page.library.fix'))));
}

/**
 * A setting that is saved as soon as it is changed.
 * @param on what to say once it is on
 * @param off what to say once it is off
 */
function switchFor(status, name, label, on, off, result) {
  const box = h('input', { type: 'checkbox', checked: status[name], onchange: () => act(box, result, t('page.settings.saving'), async () => {
    try {
      await api('Settings', { [name]: box.checked });
    } catch (error) {
      box.checked = !box.checked;
      throw error;
    }
    status[name] = box.checked;
    say(result, box.checked ? on : off, 'nf-ok');
  }) });
  return h('label', { class: 'nf-check' }, box, h('span', {}, label));
}

/** The line on the page of a season, in every app. */
function notesCard(status) {
  const result = statusLine();
  return card('nf-notes', t('page.notes.title'), h('p', { class: 'nf-muted' }, t('page.notes.help')),
    switchFor(status, 'SeasonNotes', t('page.notes.on'), t('page.notes.saved'), t('page.notes.off'), result), result,
    h('p', { class: 'nf-muted' }, t('page.notes.edit')));
}

/** The whole message in the browser, which needs a plugin that is not ours. */
function screenCard(status) {
  const result = statusLine();
  return card('nf-screen', t('page.screen.title'), h('p', { class: 'nf-muted' }, t('page.screen.help')),
    status.HasWebPopup
      ? switchFor(status, 'WebPopup', t('page.screen.on'), t('page.screen.reload'), t('page.screen.reload'), result)
      : h('details', { class: 'nf-wide' }, h('summary', {}, t('page.screen.how')), h('div', { class: 'nf-stack' }, h('p', {}, t('page.screen.missing')), h('ol', { class: 'nf-todo' },
        h('li', {}, h('p', {}, rich(t('page.screen.setup.1'))), copyBox('nf-catalog', t('page.screen.catalog'), FILE_TRANSFORMATION)),
        ['page.screen.setup.2', 'page.screen.setup.3'].map(key => h('li', {}, t(key)))))),
    result);
}

function settingsCard(status, refresh) {
  const result = statusLine();
  const forget = button(t('page.forget'), () => {
    if (!confirm(t('page.forget.sure'))) return;
    act(forget, result, '', async () => {
      await api('Setup/Forget', {});
      await refresh('nf-guide');
    });
  }, LINK);
  return card('nf-settings', t('page.settings.title'),
    languageForm('nf-language', { ...status, DefaultLanguage: status.ServerLanguage }, async body => {
      await api('Settings', body);
      status.Language = body.Language; // this card is drawn again when a channel changes
    }),
    h('div', { class: 'nf-row' }, forget), result);
}

/** How things are, at a glance. Each part opens where it can be changed. */
function overview(setup, library, open) {
  const ready = setup.Channels.filter(c => c.IsReady).map(c => name(c.Id));
  const connected = setup.People.filter(p => p.Connections.some(c => c.Confirmed)).length;
  const tile = (title, value, id) => h('button', { type: 'button', class: 'nf-tile', onclick: () => open(id) }, h('span', { class: 'nf-muted' }, title), h('strong', {}, value));
  return h('div', { class: 'nf-tiles' },
    tile(t('page.channels.title'), ready.length ? new Intl.ListFormat(t('page.lang')).format(ready) : t('page.home.none'), 'nf-channels'),
    tile(t('page.people.title'), t('page.home.people', { count: connected, total: setup.People.length }), 'nf-people'),
    tile(t('page.library.title'), t('page.home.library', { count: library.Recognised, total: library.Total }), 'nf-library'),
    tile(t('page.choices.admin'), choicesSummary(setup.Defaults), 'nf-defaults'));
}

/** Everything that changes when a channel or a person changes. */
async function live(base, status, library, places, page, check) {
  const problem = h('p', { role: 'alert', class: 'nf-bad' });
  /** Reads everything again and shows it. */
  const show = async (wanted, focus) => {
    const setup = await api('Setup');
    const isGuide = wanted.step || !setup.People.some(p => p.Connections.some(c => c.Confirmed));
    let glance = overview(setup, library, id => page().reveal(document.getElementById(id)));
    const look = Defaults => {
      const fresh = overview({ ...setup, Defaults }, library, id => page().reveal(document.getElementById(id)));
      glance.replaceWith(fresh);
      glance = fresh;
    };
    places.home.replaceChildren(problem,
      isGuide ? await guideCard(setup, wanted, go) : card('nf-ready', t('page.ready.title'),
        glance,
        h('p', { class: 'nf-muted' }, t('page.ready.help')),
        h('div', { class: 'nf-row' }, h('a', { class: PLAIN, href: base + '/NeverFin', target: '_blank', rel: 'noopener' }, t('page.home.mine')))),
      card('nf-activity', t('page.activity.title'),
        setup.Waiting > 0 && h('p', {}, t('page.activity.count', { count: setup.Waiting })),
        activityList(setup.Activity, false, check)));
    // The guide has the same fields: one thing at a time.
    places.people.replaceChildren(...isGuide ? [] : [peopleCard(setup, base), channelsCard(setup, refresh)]);
    places.choices.replaceChildren(...isGuide ? [] : [defaultsCard(setup, look)]);
    places.settings.replaceChildren(settingsCard(status, refresh));
    places.isGuide = isGuide;
    if (!page()) return;
    for (const id of ['people', 'choices']) page().offer(id, !isGuide);
    if (focus) page().reveal(places.home.querySelector('[aria-current] h3') ?? document.getElementById(focus) ?? places.home.querySelector('h2'));
  };
  const attempt = async (wanted, focus) => {
    try {
      await show(wanted, focus);
      problem.textContent = '';
    } catch (error) {
      console.warn('NeverFin', error);
      problem.textContent = explain('request');
      page().reveal(places.home.querySelector('h2'));
    }
  };
  const go = wanted => attempt(wanted, 'nf-ready');
  const refresh = focus => attempt({}, focus);
  await show({});
}

export function start(root, { base, token, user }) {
  me = user;
  use(base, token);
  return render(root, async () => {
    await loadTexts(document.documentElement.lang);
    const [status, library, ai] = await Promise.all([api('Status'), api('Library'), aiCard().catch(() => '')]);
    let page;
    const fix = correctionsCard(node => page.reveal(node));
    fix.showAll().catch(error => console.warn('NeverFin', error));
    const places = { home: h('div'), people: h('div'), choices: h('div'), settings: h('div') };
    await live(base, status, library, places, () => page, fix.check);
    page = tabs('admin', [
      { id: 'home', title: t('page.tab.home'), content: places.home },
      { id: 'people', title: t('page.tab.people'), content: places.people, isHidden: places.isGuide },
      { id: 'choices', title: t('page.tab.choices'), content: places.choices, isHidden: places.isGuide },
      { id: 'stories', title: t('page.tab.stories'), content: [fix.box, libraryCard(library)] },
      { id: 'more', title: t('page.settings.title'), content: [places.settings, screenCard(status), notesCard(status), ai] }
    ]);
    return [
      h('header', { class: 'nf-head' },
        h('div', { class: 'nf-story', 'aria-hidden': 'true' }, h('span'), h('span')),
        h('h1', {}, t('page.tagline')),
        h('p', { class: 'nf-muted' }, t('page.intro'))),
      page.node,
      footer(status.Version)
    ];
  });
}
