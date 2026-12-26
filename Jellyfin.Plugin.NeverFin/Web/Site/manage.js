/* What only whoever looks after the server sees: a list of parts, each with how things are, opened one at a time. */
import { LINK, PLAIN, act, activityList, api, button, copyBox, explain, explained, field, fill, h, home, messageView, pitch, rich, say, statusLine, t } from './common.js';
import { aiPart } from './ai.js';
import { channelList, nameOf, setupForm } from './channels.js';
import { choicesForm, choicesSummary } from './choices.js';

/** Where Jellyfin finds File Transformation, which is not ours. */
const FILE_TRANSFORMATION = 'https://www.iamparadox.dev/jellyfin/plugins/manifest.json';

const names = list => new Intl.ListFormat(t('page.lang')).format(list);

/**
 * The list. On a wide screen what is open stands beside it, otherwise below its line.
 * @param parts { id, title, build }: build gives the content and gets a function to say how things are
 */
function sections(parts) {
  const all = parts.map(({ id, title, state: [text, look] = [], build }) => {
    const state = h('span', { class: look ?? 'nf-muted' }, text);
    const tell = (text, look = 'nf-muted') => {
      state.textContent = text;
      state.className = look;
    };
    const head = h('button', { type: 'button', id, class: 'nf-line', 'aria-expanded': 'false', 'aria-controls': id + '-panel', onclick: () => open(head.getAttribute('aria-expanded') === 'true' && !isWide() ? undefined : id) },
      h('strong', {}, title), state);
    const panel = h('section', { id: id + '-panel', class: 'nf-card nf-open-part', hidden: true, 'aria-labelledby': id });
    return { id, head, panel, title, tell, build };
  });
  const isWide = () => getComputedStyle(node).getPropertyValue('--nf-wide').trim() === '1';
  const open = async id => {
    for (const part of all) {
      const isOpen = part.id === id;
      part.head.setAttribute('aria-expanded', String(isOpen));
      part.panel.hidden = !isOpen;
      if (!isOpen || !part.build) continue;
      const { build } = part;
      part.build = undefined;
      fill(part.panel, h('h2', {}, part.title), h('p', { class: 'nf-muted' }, t('page.loading')));
      try {
        const content = await build(part.tell);
        fill(part.panel, h('h2', {}, part.title), content);
      } catch (error) {
        console.warn('NeverFin', error);
        part.build = build;
        part.panel.lastChild.replaceWith(h('p', { class: 'nf-bad', role: 'alert' }, explain('request')));
      }
    }
  };
  const node = h('div', { class: 'nf-sections' }, all.map(p => [p.head, p.panel]));
  // On a wide screen the room beside the list is never empty.
  requestAnimationFrame(() => {
    if (node.isConnected && isWide() && !all.some(p => !p.panel.hidden)) open(all[0].id);
  });
  return { node, open };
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

/** The channels of the server, and the address under the messages. */
function channelsPart(setup, ctx, tell) {
  const status = statusLine();
  const box = h('div', { class: 'nf-stack' });
  const again = async () => {
    draw(await api('Setup'));
    await ctx.refresh();
  };
  const draw = now => {
    tell(...channelsState(now));
    fill(box, rows(now.Channels, {
      id: 'nf-setup',
      title: c => nameOf(c.Id),
      detail: c => c.IsReady ? t('page.setup.ready', { service: nameOf(c.Id), name: c.Name }) : pitch(c.Id),
      look: c => c.IsReady ? 'nf-ok' : 'nf-muted',
      label: c => t(c.IsReady ? 'page.setup.change' : 'page.setup'),
      open: c => h('div', { class: 'nf-stack' }, setupForm(c, again), c.IsReady && !c.IsForAdmin && openToAll(c)),
      more: c => {
        const remove = c.IsReady && button(t('page.setup.remove'), () => {
          if (!confirm(t('page.setup.remove.sure', { service: nameOf(c.Id) }))) return;
          act(remove, status, '', async () => {
            await api(`Setup/Channels/${c.Id}/Remove`, {});
            await again();
          });
        }, LINK, { 'aria-label': `${t('page.setup.remove')}: ${nameOf(c.Id)}` });
        return remove;
      }
    }), status, linkForm(now, home()));
  };
  draw(setup);
  return box;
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
  return form;
}

/** Who gets messages, and where. */
function peoplePart(setup, ctx, tell) {
  return [
    h('p', { class: 'nf-muted' }, t('page.people.help')),
    copyBox('nf-address', t('page.people.address'), home()),
    rows(setup.People, {
      id: 'nf-person',
      title: p => p.Name,
      detail: p => p.Connections.length ? p.Connections.map(c => [...new Set([nameOf(c.Channel), c.Name])].join(': ') + (c.Confirmed ? '' : ` (${t('page.people.unproven')})`)).join(', ') : t('page.people.none'),
      look: p => p.Connections.some(c => c.Confirmed) ? 'nf-ok' : 'nf-muted',
      label: () => t('page.people.manage'),
      open: async (p, update) => {
        const path = 'People/' + p.Id;
        const person = await api(path);
        const again = async () => {
          const fresh = await api(path);
          p.Connections = fresh.Channels.filter(c => c.Connection).map(c => c.Connection);
          update();
          tell(...peopleState(setup));
          if (p.Id === ctx.person.Id) await ctx.refresh();
          return fresh;
        };
        return person.Channels.length ? channelList(person, path, again) : h('p', {}, t('page.people.nochannels'));
      }
    })
  ];
}

/**
 * Shows what NeverFin would say about a season, and lets the admin say better.
 * @returns { box, search } the part, and a way to look for a title from outside
 */
function correctionsPart(changed) {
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
      changed();
      await go(item, node === clear);
    });
    const submit = button(t('page.settings.save'));
    const clear = shown.IsCorrected && button(t('page.fix.clear'), () => save(clear, {}), LINK);
    const form = h('form', { class: 'nf-stack', onsubmit: event => {
      event.preventDefault();
      save(submit, { Anime: value('Anime'), Book: value('Book'), Chapter: number('Chapter'), Volume: number('Volume'), About: about && !value('Book') && (value('Chapter') || value('Volume')) ? Number(about.value) : null });
    } }, inputs.Anime, inputs.Book,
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
        h('p', { class: 'nf-muted' }, t('page.fix.help')),
        form)));
  };

  /** Opens a season and goes there. */
  const go = async (item, isCleared) => {
    await open(item, isCleared);
    preview.querySelector('h3').focus();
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
          changed();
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
  field('nf-fix-title', t('page.fix.title.label'), { type: 'search', required: true }, t('page.fix.intro')),
  h('div', { class: 'nf-row' }, search));
  showAll().catch(error => console.warn('NeverFin', error));
  return {
    box: h('div', { class: 'nf-stack' }, form, status, results, preview, all),
    open: go,
    search(title) {
      form.querySelector('input').value = title;
      form.requestSubmit();
    }
  };
}

/** Which series of the library NeverFin knows, and what to do about the others. */
function libraryPart(library, status, tell) {
  const fix = correctionsPart(() => look());
  const muted = () => h('p', { class: 'nf-muted' });
  const [said, checking, paused, byTitle, more, bar, list] = [h('p', {}), muted(), muted(), muted(), h('p', {}), h('span'), h('ul', { class: 'nf-found' })];
  const unknown = h('div', { class: 'nf-wide' }, h('p', {}, t('page.library.unknown')), list, more);
  const put = (node, isShown, text) => {
    node.hidden = !isShown;
    if (text) node.textContent = text;
  };
  let listed = '';
  // It comes again every few seconds while titles are looked for: only what changed is touched, for who is reading or has the focus there.
  const draw = ({ Total, Recognised, Unknown, Checking, ByTitle, IsPaused }) => {
    tell(...libraryState({ Total, Recognised, Checking }));
    const missing = Total - Recognised - Checking;
    said.textContent = !Total ? t('page.library.empty') : t(Recognised < Total ? 'page.library.some' : 'page.library.all', { recognised: Recognised, total: Total });
    bar.style.width = (Total && 100 * Recognised / Total) + '%';
    put(checking, Checking > 0, t('page.library.checking', { count: Checking }));
    put(paused, IsPaused, t('page.library.paused'));
    put(byTitle, ByTitle > 0, t('page.library.bytitle', { count: ByTitle }));
    put(more, missing > Unknown.length, t('page.library.more', { count: missing - Unknown.length }));
    put(unknown, missing > 0);
    if (listed === Unknown.join('\n')) return;
    listed = Unknown.join('\n');
    const held = list.contains(document.activeElement) && document.activeElement.textContent;
    list.replaceChildren(...Unknown.map(title => h('li', {}, button(title, () => fix.search(title), LINK))));
    if (held) [...list.querySelectorAll('button')].find(b => b.textContent === held)?.focus();
  };
  draw(library);
  const box = h('div', { class: 'nf-stack' }, explained(said, t('page.library.help')), h('div', { class: 'nf-meter', 'aria-hidden': 'true' }, bar), checking, paused, byTitle, unknown);
  // The titles are looked for one after the other, without anybody waiting for them. What is done below changes the list too.
  let round = 0;
  const look = async (now, mine = ++round) => {
    try {
      for (let i = 0; i < 200 && mine === round && (!now || now.Checking > 0); i++) {
        if (now) await new Promise(done => setTimeout(done, 3000));
        if (mine !== round || (now && !box.isConnected)) continue;
        now = await api('Library');
        if (mine === round) draw(now);
      }
    } catch (error) {
      console.warn('NeverFin', error); // the list stays as it was
    }
  };
  look(library);
  const result = statusLine();
  return { fix, node: [box,
    explained(switchFor(status, 'TitleSearch', t('page.library.search'), t('page.settings.saved'), t('page.settings.saved'), result, () => look()), t('page.info.titlesearch')), result,
    h('h3', {}, t('page.fix.title')), fix.box] };
}

/**
 * A setting that is saved as soon as it is changed.
 * @param on what to say once it is on
 * @param off what to say once it is off
 * @param changed what to do then
 */
function switchFor(status, name, label, on, off, result, changed) {
  const box = h('input', { type: 'checkbox', checked: status[name], onchange: () => act(box, result, t('page.settings.saving'), async () => {
    try {
      await api('Settings', { [name]: box.checked });
    } catch (error) {
      box.checked = !box.checked;
      throw error;
    }
    status[name] = box.checked;
    say(result, box.checked ? on : off, 'nf-ok');
    changed?.();
  }) });
  return h('label', { class: 'nf-check' }, box, h('span', {}, label));
}

/** What NeverFin shows inside Jellyfin itself. */
function screenPart(status) {
  const [popup, notes] = [statusLine(), statusLine()];
  return [
    h('h3', {}, t('page.screen.title')), h('p', { class: 'nf-muted' }, t('page.screen.help')),
    status.HasWebPopup
      ? switchFor(status, 'WebPopup', t('page.screen.on'), t('page.screen.reload'), t('page.screen.reload'), popup)
      : h('details', { class: 'nf-wide' }, h('summary', {}, t('page.screen.how')), h('div', { class: 'nf-stack' }, h('p', {}, t('page.screen.missing')), h('ol', { class: 'nf-todo' },
        h('li', {}, h('p', {}, rich(t('page.screen.setup.1'))), copyBox('nf-catalog', t('page.screen.catalog'), FILE_TRANSFORMATION)),
        ['page.screen.setup.2', 'page.screen.setup.3'].map(key => h('li', {}, t(key)))))),
    popup,
    h('h3', {}, t('page.notes.title')), h('p', { class: 'nf-muted' }, t('page.notes.help')),
    explained(switchFor(status, 'SeasonNotes', t('page.notes.on'), t('page.notes.saved'), t('page.notes.off'), notes), t('page.notes.edit')), notes
  ];
}

/** What is told to those who have not chosen. */
function defaultsPart(setup, { path }, tell) {
  return [
    h('p', { class: 'nf-muted' }, t('page.choices.admin.help')),
    choicesForm('nf-default', setup.Defaults, {
      profiles: setup.Profiles,
      channels: setup.Channels.filter(c => c.IsReady).map(c => c.Id),
      zones: setup.Zones,
      preview: value => api(`${path}/Preview?language=${encodeURIComponent(t('page.lang'))}`, { Choices: value }),
      save: async value => {
        const { Problem } = await api('Setup/Defaults', value);
        if (!Problem) tell(choicesSummary(value));
        return Problem;
      }
    }).node
  ];
}

/** What happened on the server, with a way to settle what was not clear. */
function activityPart(setup, check) {
  return [setup.Waiting > 0 && h('p', {}, t('page.activity.count', { count: setup.Waiting })), activityList(setup.Activity, false, check)];
}

function dataPart(status, { show }) {
  const result = statusLine();
  const forget = button(t('page.forget'), () => {
    if (!confirm(t('page.forget.sure'))) return;
    act(forget, result, '', async () => {
      await api('Setup/Forget', {});
      await show();
    });
  }, PLAIN);
  return [h('p', {}, t('page.data.about')), h('div', { class: 'nf-row' }, forget), result, h('p', { class: 'nf-muted nf-small' }, t('page.data.version', { version: status.Version, server: status.Server }))];
}

const channelsState = ({ Channels }) => {
  const ready = Channels.filter(c => c.IsReady).map(c => nameOf(c.Id));
  return ready.length ? [names(ready), 'nf-ok'] : [t('page.home.none')];
};
const peopleState = ({ People }) => [t('page.home.people', { count: People.filter(p => p.Connections.some(c => c.Confirmed)).length, total: People.length })];
const libraryState = ({ Total, Recognised, Checking }) => Checking > 0 ? [t('page.library.busy')] : [t('page.home.library', { count: Recognised, total: Total }), Recognised === Total ? 'nf-ok' : 'nf-muted'];
const aiState = ai => ai.Model ? [t(ai.Choices.IsOn ? 'page.state.on' : 'page.state.off')] : [t('page.state.off')];

export async function manage(ctx) {
  const [setup, status, library, ai] = await Promise.all([api('Setup'), api('Status'), api('Library'), api('Setup/Ai')]);
  /** What other parts changed meanwhile is read again when a part opens. */
  const fresh = () => api('Setup');
  let fix;
  const parts = sections([
    { id: 'nf-manage-channels', title: t('page.channels.title'), state: channelsState(setup), build: async tell => channelsPart(await fresh(), ctx, tell) },
    { id: 'nf-manage-people', title: t('page.people.title'), state: peopleState(setup), build: async tell => peoplePart(await fresh(), ctx, tell) },
    { id: 'nf-manage-library', title: t('page.library.title'), state: libraryState(library), build: tell => {
      const part = libraryPart(library, status, tell);
      fix = part.fix;
      return part.node;
    } },
    { id: 'nf-manage-ai', title: t('page.ai.title'), state: aiState(ai), build: tell => aiPart((service, isOn) => tell(...isOn ? [service, 'nf-ok'] : [t('page.state.off')])) },
    { id: 'nf-manage-screen', title: t('page.screen.part'), state: [t(status.HasWebPopup && status.WebPopup ? 'page.state.on' : 'page.screen.short')], build: () => screenPart(status) },
    { id: 'nf-manage-defaults', title: t('page.choices.admin'), state: [choicesSummary(setup.Defaults)], build: async tell => defaultsPart(await fresh(), ctx, tell) },
    { id: 'nf-manage-activity', title: t('page.activity.title'), state: [setup.Waiting > 0 ? t('page.activity.count', { count: setup.Waiting }) : ''], build: async () => activityPart(await fresh(), check) },
    { id: 'nf-manage-data', title: t('page.data.title'), state: [''], build: () => dataPart(status, ctx) }
  ]);
  /** A button next to what happened, for a season that was not clear. */
  const check = ({ ItemId, Title }) => {
    const told = statusLine();
    const look = button(t('page.fix.check'), () => act(look, told, t('page.fix.looking'), async () => {
      await parts.open('nf-manage-library');
      await fix.open({ Id: ItemId });
    }), PLAIN, { 'aria-label': `${t('page.fix.check')}: ${Title}` });
    return h('div', {}, look, told);
  };
  ctx.manage = parts;
  return [parts.node];
}
