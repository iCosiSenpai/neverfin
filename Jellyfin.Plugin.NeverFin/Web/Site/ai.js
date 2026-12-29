/* The texts written by an AI. They are optional, and only an administrator sees this card. */
import { LINK, PLAIN, act, api, button, explain, explained, field, fill, h, instructions, pitch, say, statusLine, swap, t } from './common.js';

const name = id => t(`page.${id}.name`);
const read = () => api('Setup/Ai?language=' + encodeURIComponent(t('page.lang')));

/** The first step: which service, and its key. Nothing is saved until the service answers. */
function serviceStep(ai, next) {
  const body = h('div', { class: 'nf-wide' });
  const show = provider => {
    const status = statusLine();
    const submit = button(t('page.setup.check'));
    const form = h('form', { class: 'nf-stack', onsubmit: event => {
      event.preventDefault();
      const inputs = [...form.querySelectorAll('[name]')];
      act(submit, status, t('page.setup.checking', { service: name(provider.Id) }), async () => {
        const { Problem, Models } = await api('Setup/Ai/Connect/' + provider.Id, { Values: Object.fromEntries(inputs.map(i => [i.name, i.value.trim()])) });
        if (Problem) {
          inputs[0]?.focus();
          return Problem;
        }
        await next(Models);
      }, provider.Id);
    } },
    instructions(`page.${provider.Id}.setup`),
    provider.Fields.map(f => field('nf-ai-' + f.Name, t(`page.ai.field.${f.Name}`), {
      name: f.Name, type: f.Type, value: f.Value, spellcheck: 'false', required: f.IsRequired && !f.IsSaved,
      ...(f.IsSecret && { autocomplete: 'new-password' }), ...(f.IsSaved && { placeholder: t('page.setup.saved') })
    }, f.IsSecret ? t('page.setup.secret') : undefined)),
    h('div', { class: 'nf-row' }, submit),
    status);
    fill(body, form);
  };
  const chosen = ai.Providers.find(p => p.Id === ai.Provider) ?? ai.Providers[0];
  show(chosen);
  return h('div', { class: 'nf-stack' },
    h('fieldset', { class: 'nf-choices' }, h('legend', {}, t('page.ai.choose')),
      ai.Providers.map(p => h('label', { class: 'nf-choice' },
        h('input', { type: 'radio', name: 'nf-ai-provider', value: p.Id, checked: p === chosen, onchange: () => show(p) }),
        h('span', {}, h('strong', {}, name(p.Id)), pitch(p.Id))))),
    body);
}

/** The second step: which model. It is used only after it has written an example that passes the check. */
function modelStep(ai, models, next) {
  const status = statusLine();
  const result = h('div', { class: 'nf-wide' });
  const submit = button(t('page.ai.try'));
  const list = models.length > 0 && h('datalist', { id: 'nf-ai-models' }, models.map(m => h('option', { value: m })));
  const form = h('form', { class: 'nf-stack', onsubmit: event => {
    event.preventDefault();
    act(submit, status, t('page.ai.trying'), async () => {
      fill(result);
      let answer = await api('Setup/Ai/Model?language=' + encodeURIComponent(t('page.lang')), { Value: form.elements.model.value });
      while (!answer.Problem && !answer.Text && form.isConnected) {
        say(status, t('page.ai.trying.long'));
        answer = await api('Setup/Ai/Model');
      }
      if (answer.Problem || !answer.Text) return answer.Problem;
      say(status, t('page.ai.works'), 'nf-ok');
      fill(result, h('div', { class: 'nf-stack' }, exampleView(answer.Text), button(t('page.ai.finish'), next, PLAIN)));
      result.querySelector('button').focus();
    }, ai.Provider);
  } },
  field('nf-ai-model', t('page.ai.model'), { type: 'text', name: 'model', value: ai.Model ?? '', required: true, spellcheck: 'false', ...(list && { list: 'nf-ai-models' }) },
    t(list ? 'page.ai.model.help' : 'page.ai.model.unknown')),
  list,
  h('div', { class: 'nf-row' }, submit),
  status, result);
  return form;
}

function exampleView({ Brief, Full }) {
  return h('div', { class: 'nf-message' },
    h('p', { class: 'nf-muted nf-small' }, t('page.ai.example.phone')), Full.split('\n').map(line => h('p', {}, line)),
    Brief && [h('p', { class: 'nf-muted nf-small' }, t('page.ai.example.screen')), h('p', {}, Brief)]);
}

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

/** The part about the AI: where things are, and what it gets. `told` hears which service is in use. */
export async function aiPart(told) {
  const box = h('div', { class: 'nf-stack' });
  const tell = ai => told(ai.Model ? name(ai.Provider) : '', Boolean(ai.Model && ai.Choices.IsOn));
  /** Shows a step, or where things are when none is asked for. Without a list of models it is read again. */
  const go = async (wanted, models) => {
    const ai = await read();
    tell(ai);
    const step = wanted ?? (ai.Model ? 'ready' : ai.Provider ? 'service' : 'none');
    if (step === 'model' && !models) {
      const answer = await api('Setup/Ai/Connect/' + ai.Provider, { Values: Object.fromEntries(ai.Providers.find(p => p.Id === ai.Provider).Fields.filter(f => !f.IsSecret).map(f => [f.Name, f.Value])) });
      if (answer.Problem) return answer.Problem;
      models = answer.Models;
    }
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
    const isDone = step === 'model';
    const steps = [
      { title: t('page.ai.step.1'), body: step === 'service' && serviceStep(ai, found => go('model', found)), done: isDone && name(ai.Provider) },
      { title: t('page.ai.step.2'), body: step === 'model' && modelStep(ai, models, () => go()) }
    ];
    fill(box, step === 'none' ? [h('div', { class: 'nf-row' }, button(t('page.setup'), () => go('service'), PLAIN, { 'aria-label': `${t('page.setup')}: ${t('page.ai.title')}` }))]
      : step === 'ready' ? [readyPart(ai, go, changed)]
        : [h('ol', { class: 'nf-steps nf-wide' }, steps.map(({ title, body, done }) => h('li', { class: 'nf-step nf-step--' + (body ? 'now' : done ? 'done' : 'later'), 'aria-current': body && 'step' },
          h('h3', { tabindex: body && '-1' }, title),
          body,
          done && h('div', { class: 'nf-row' }, h('p', { class: 'nf-ok' }, done), button(t('page.setup.change'), () => go('service'), LINK, { 'aria-label': `${t('page.setup.change')}: ${title}` }))))),
        ai.Model && button(t('page.ai.back'), () => go(), LINK)].filter(Boolean),
    given);
    if (isShown) (box.querySelector('[aria-current] h3') ?? box.querySelector('button'))?.focus();
  };
  let isShown = false;
  await go();
  isShown = true;
  return h('div', { class: 'nf-stack' }, h('p', { class: 'nf-muted' }, t('page.ai.help')), box);
}
