/*
 * The texts written by an AI: what they add, which service writes them, its guide. Then NeverFin chooses a model by itself,
 * tries it and shows what came out. They are optional, and only an administrator sees this.
 */
import { LINK, PLAIN, act, add, api, button, explain, explained, field, fill, h, icon, lostOf, say, statusLine, swap, t } from './common.js';
import { chooser, guide, over } from './guide.js';

/** The services that nearly everybody looks for. The others are one press away. */
const COMMON = ['deepseek', 'claude', 'openai', 'ollama'];

/** How the keys begin where that is known: what has another shape is not sent by itself. */
const KEYS = { deepseek: /^sk-(?!ant-)\S{16,}$/, openai: /^sk-(?!ant-)\S{16,}$/, claude: /^sk-ant-\S{16,}$/ };

/** What goes wrong with one model only: another one may still work. */
const OF_THE_MODEL = ['model', 'answer', 'other'];

const name = id => t(`page.${id}.name`);
const language = () => 'language=' + encodeURIComponent(t('page.lang'));
const read = () => api('Setup/Ai?' + language());

/** The difference it makes, on a series that does not exist. */
const sample = () => h('figure', { class: 'nf-sample' },
  h('div', { class: 'nf-message' },
    h('p', {}, h('strong', {}, t('page.ai.sample.title'))),
    h('p', { class: 'nf-lively' }, icon('spark'), h('span', {}, t('page.ai.sample.text'))),
    h('p', {}, t('page.ai.sample.facts'))),
  h('figcaption', { class: 'nf-muted nf-small' }, t('page.ai.sample.about')));

/** The guide of a service and its key. Nothing is saved until the service answers. */
function connectForm(provider, next) {
  const status = statusLine();
  const submit = button(t('page.ai.connect'));
  const form = h('form', { class: 'nf-stack', onsubmit: event => {
    event.preventDefault();
    const inputs = [...form.querySelectorAll('[name]')];
    act(submit, status, t('page.setup.checking', { service: name(provider.Id) }), async () => {
      const { Problem, ...found } = await api('Setup/Ai/Connect/' + provider.Id, { Values: Object.fromEntries(inputs.map(i => [i.name, i.value.trim()])) });
      if (Problem) {
        inputs[0]?.focus();
        return Problem;
      }
      await next(found);
    }, provider.Id);
  }, onpaste: event => {
    // A key that is pasted is whole: there is nothing left to press.
    const pasted = event.clipboardData.getData('text').trim();
    if (!KEYS[provider.Id]?.test(pasted)) return;
    event.preventDefault();
    event.target.value = pasted;
    form.requestSubmit();
  } },
  guide(`page.${provider.Id}.setup`, { isDone: provider.Fields.some(f => f.IsSaved) },
    provider.Fields.map(f => field('nf-ai-' + f.Name, t(`page.ai.field.${f.Name}`), {
      name: f.Name, type: f.Type, value: f.Value, spellcheck: 'false', required: f.IsRequired && !f.IsSaved,
      ...(f.IsSecret && { autocomplete: 'new-password' }), ...(f.IsSaved && { placeholder: t('page.setup.saved') })
    }, f.IsSecret ? t('page.setup.secret') : undefined)),
    h('div', { class: 'nf-row' }, submit),
    status));
  return form;
}

/** Has an example written by a model, which is used from now on if the example passes the check. */
async function write(model, status, isHere) {
  let answer = await api('Setup/Ai/Model?' + language(), { Value: model });
  while (!answer.Problem && !answer.Text && isHere()) {
    say(status, t('page.ai.trying.long', { model }));
    answer = await api('Setup/Ai/Model');
  }
  return answer;
}

/**
 * The model: NeverFin tries the ones it suggests, and shows what the first good one writes. Whoever wants another one chooses it.
 * @param isAuto tries by itself; otherwise it starts from the choice
 * @param works hears that there is one in use
 * @param end what follows the example, if anything
 */
function modelPart(provider, { Models, Suggested }, model, isAuto, works, end) {
  const box = h('div', { class: 'nf-stack' });
  const status = statusLine();
  status.tabIndex = -1; // what was pressed is gone: whoever uses the keyboard goes on from here
  const result = h('div', { class: 'nf-wide' });
  const isHere = () => box.isConnected;
  const good = async (used, { Text }) => {
    say(status, t('page.ai.works', { model: used }), 'nf-ok');
    fill(result, h('div', { class: 'nf-stack' }, exampleView(Text), end?.(), button(t('page.ai.change.model'), () => choose(used), LINK)));
    status.focus();
    over('ai', `page.${provider.Id}.setup`);
    await works();
  };
  const choose = (now, problem) => {
    const submit = button(t('page.ai.try'));
    const input = Models.length
      ? field('nf-ai-model', t('page.ai.model'), { type: 'select', name: 'model', value: now, options: now && !Models.includes(now) ? [now, ...Models] : Models }, t('page.ai.model.help'))
      : field('nf-ai-model', t('page.ai.model'), { type: 'text', name: 'model', value: now ?? '', required: true, spellcheck: 'false' }, t('page.ai.model.unknown'));
    const form = h('form', { class: 'nf-stack', onsubmit: event => {
      event.preventDefault();
      const wanted = form.elements.model.value.trim();
      fill(result);
      act(submit, status, t('page.ai.trying', { model: wanted }), async () => {
        const answer = await write(wanted, status, isHere);
        if (answer.Problem || !answer.Text) return answer.Problem;
        form.remove();
        await good(wanted, answer);
      }, provider.Id);
    } }, input, h('div', { class: 'nf-row' }, submit));
    fill(box, form, status, result);
    fill(result);
    say(status, problem ? explain(problem, provider.Id) : '', problem ? 'nf-bad' : undefined);
    form.elements.model.focus();
  };
  const tryAll = async () => {
    let problem;
    status.focus();
    for (const suggested of Suggested) {
      say(status, t('page.ai.trying', { model: suggested }));
      const answer = await write(suggested, status, isHere);
      if (!isHere()) return;
      if (answer.Text) return good(suggested, answer);
      problem = answer.Problem;
      if (!OF_THE_MODEL.includes(problem)) break; // the account has something wrong: with another model it would be the same
    }
    choose(Suggested[0], problem);
  };
  fill(box, status, result);
  // After it is on the page: until then nobody is there to wait for it.
  setTimeout(() => isAuto && Suggested.length
    ? tryAll().catch(error => {
      console.warn('NeverFin', error);
      if (isHere()) choose(Suggested[0], lostOf(error));
    })
    : choose(model ?? Suggested[0]));
  return box;
}

const exampleView = ({ Brief, Full }) => h('div', { class: 'nf-message' },
  h('p', { class: 'nf-muted nf-small' }, t('page.ai.example.phone')), Full.split('\n').map(line => h('p', {}, line)),
  Brief && [h('p', { class: 'nf-muted nf-small' }, t('page.ai.example.screen')), h('p', {}, Brief)]);

/** How it writes, once it works. */
function choicesPart(ai, changed) {
  const status = statusLine();
  const submit = button(t('page.settings.save'));
  const { IsOn, Tone, Extra, MaxPerDay } = ai.Choices;
  const form = h('form', { class: 'nf-stack', onsubmit: event => {
    event.preventDefault();
    const { on, tone, extra, max } = form.elements;
    act(submit, status, t('page.settings.saving'), async () => {
      await api('Setup/Ai/Choices', { IsOn: on.checked, Tone: tone.value, Extra: extra.value.trim(), MaxPerDay: Number(max.value) });
      say(status, t('page.settings.saved'), 'nf-ok');
      await changed();
    });
  } },
  explained(h('label', { class: 'nf-check' }, h('input', { type: 'checkbox', name: 'on', checked: IsOn }), h('span', {}, t('page.ai.on'))), t('page.info.ai.on')),
  field('nf-ai-tone', t('page.ai.tone'), { type: 'select', name: 'tone', value: Tone, options: ai.Tones.map(tone => [tone, t('page.ai.tone.' + tone)]) }, t('page.info.ai.tone')),
  field('nf-ai-extra', t('page.ai.extra'), { type: 'textarea', name: 'extra', value: Extra, maxlength: '1000' }, t('page.ai.extra.help')),
  field('nf-ai-max', t('page.ai.max'), { type: 'number', name: 'max', value: MaxPerDay, min: '1', max: '1000', required: true }, t('page.ai.max.help')),
  h('div', { class: 'nf-row' }, submit, status));
  return form;
}

function readyPart(ai, go, changed) {
  const status = statusLine();
  const when = new Intl.DateTimeFormat(t('page.lang'), { dateStyle: 'medium', timeStyle: 'short' });
  const model = button(t('page.ai.change.model'), () => act(model, status, t('page.setup.checking', { service: name(ai.Provider) }), () => go('model'), ai.Provider), LINK);
  const remove = button(t('page.setup.remove'), () => {
    if (!confirm(t('page.ai.remove.sure', { service: name(ai.Provider) }))) return;
    act(remove, status, '', async () => {
      await api('Setup/Ai/Remove', {});
      await go();
    });
  }, LINK, { 'aria-label': `${t('page.setup.remove')}: ${name(ai.Provider)}` });
  return h('div', { class: 'nf-stack' },
    h('p', { class: 'nf-ok' }, t('page.ai.ready', { service: name(ai.Provider), model: ai.Model })),
    h('p', {}, t('page.ai.used', { count: ai.UsedToday, max: ai.Choices.MaxPerDay })),
    ai.Problem && h('div', {}, h('p', { class: 'nf-bad' }, t('page.ai.problem', { time: when.format(new Date(ai.ProblemTime)) })), h('p', {}, explain(ai.Problem, ai.Provider))),
    h('div', { class: 'nf-row' }, model, button(t('page.ai.change.service'), () => go('service'), LINK), remove),
    status,
    h('details', { class: 'nf-wide' }, h('summary', {}, t('page.ai.how')), choicesPart(ai, changed)));
}

/** Everything that leaves the server for a text, in plain sight. */
function whatItGets(ai) {
  const text = (title, content) => h('div', { class: 'nf-group' }, h('h3', {}, title), h('pre', { class: 'nf-text', tabindex: '0' }, content));
  return h('details', { class: 'nf-wide' }, h('summary', {}, t('page.ai.sent')),
    h('div', { class: 'nf-group' },
      h('p', { class: 'nf-muted' }, t('page.ai.sent.help')),
      text(t('page.ai.sent.instructions'), ai.Instructions),
      text(t('page.ai.sent.data'), ai.Example)));
}

/**
 * The part about the AI: where things are, or how to have one.
 * @param told hears which service is in use, whenever that changes
 * @param isSetup it is a step of the setup, which has its own way to go on
 */
export async function aiPart(told, isSetup = false) {
  const box = h('div', { class: 'nf-stack' });
  let isShown = false;
  const tell = ai => told(ai.Model ? name(ai.Provider) : '', Boolean(ai.Model && ai.Choices.IsOn));
  const connect = (provider, values) => api('Setup/Ai/Connect/' + provider.Id, { Values: values });
  /** Shows where things are, or a step when one is asked for. */
  const go = async wanted => {
    const ai = await read();
    tell(ai);
    const mine = ai.Providers.find(p => p.Id === ai.Provider);
    let given = whatItGets(ai);
    /** The instructions follow the choices, and so does what is said beside the title. */
    const changed = async () => {
      const fresh = await read();
      tell(fresh);
      const now = whatItGets(fresh);
      now.open = given.open;
      swap(given, now);
      given = now;
    };
    const modelOf = (provider, found, isAuto) => modelPart(provider, found, provider === mine ? ai.Model : undefined, isAuto, async () => tell(await read()), isSetup ? undefined : () => button(t('page.ai.finish'), () => go(), PLAIN));
    const back = ai.Model && wanted && button(t('page.ai.back'), () => go(), LINK);
    if (wanted === 'model') {
      const { Problem, ...found } = await connect(mine, Object.fromEntries(mine.Fields.filter(f => !f.IsSecret).map(f => [f.Name, f.Value])));
      if (Problem) return Problem;
      fill(box, h('h3', { tabindex: '-1' }, name(mine.Id)), modelOf(mine, found, false), back);
    } else if (ai.Model && !wanted) fill(box, readyPart(ai, go, changed), given);
    else {
      const options = [...ai.Providers].sort((a, b) => COMMON.includes(b.Id) - COMMON.includes(a.Id))
        .map(({ Id }) => ({ id: Id, title: name(Id), about: t(`page.${Id}.about`), isBest: Id === COMMON[0], isLess: !COMMON.includes(Id) }));
      fill(box, chooser(options, wanted ? undefined : ai.Provider, { name: wanted ? undefined : 'ai', change: t('page.ai.other'), label: t('page.ai.choose'), intro: [sample(), h('h3', {}, t('page.ai.choose'))], outro: given, build: id => {
        const provider = ai.Providers.find(p => p.Id === id);
        const place = h('div', { class: 'nf-stack' }, h('p', { class: 'nf-muted' }, t(`page.${id}.best`)));
        // A model that was chosen comes before those suggested: with a new key it has to be tried again.
        const used = provider === mine && ai.Model;
        return add(place, connectForm(provider, found => fill(place, modelOf(provider, used ? { ...found, Suggested: [used, ...found.Suggested.filter(m => m !== used)] } : found, true))), given);
      } }), back);
    }
    if (isShown) box.querySelector('h3[tabindex], button')?.focus();
  };
  await go();
  isShown = true;
  return box;
}
