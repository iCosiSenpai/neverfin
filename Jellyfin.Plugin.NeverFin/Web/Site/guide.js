/* Instructions and choices, one thing at a time: the same for the channels, the mail providers and the AI. */
import { LINK, PLAIN, button, copyBox, fill, h, has, instructions, kept, rich, t } from './common.js';

/** The step that was open in each guide and the choice that was made, for when the phone loads the page again while its owner is in another app. */
const reached = kept('neverfin.guide.');
const picked = kept('neverfin.picked.');

/** What was being done is done: the next time the choice is open again, and the guide starts from its first step. */
export function over(name, prefix) {
  picked.set(name);
  reached.set(prefix);
}

/** So that every step has an ID of its own. */
let guides = 0;

/**
 * Instructions one at a time: every title is in sight, and only what is to be done now is open. The keys are prefix.1 with
 * prefix.1.title, prefix.2 and so on; prefix.1.copy is something to copy. A text that ends with a link gives it as a button,
 * and pressing it opens the next step: whoever comes back finds it there. Without titles they are plain instructions.
 * @param values what fills the {placeholders}
 * @param isDone somebody did it already: the last step is open
 * @param last what goes in the last step, such as what to fill in
 */
export function guide(prefix, { values = {}, isDone = false } = {}, ...last) {
  if (!has(`${prefix}.1.title`)) return [instructions(prefix, values), ...last];
  let count = 1;
  while (has(`${prefix}.${count + 1}.title`)) count++;
  const steps = Array.from({ length: count }, (_, i) => {
    const key = `${prefix}.${i + 1}`;
    const [, text, label, address] = /^(.*?)(?:\s*\[([^\]]+)\]\((https:[^)\s]+)\))?$/s.exec(t(key));
    const isLast = i === count - 1;
    const body = h('div', { id: 'nf-guide-' + ++guides, class: 'nf-stack' },
      text && h('p', {}, rich(text, values)),
      has(key + '.copy') && copyBox(`nf-guide-copy-${guides}`, t('page.guide.copy'), t(key + '.copy', values)),
      !isLast && h('div', { class: 'nf-row' },
        address && h('a', { class: 'nf-btn', href: address, target: '_blank', rel: 'noopener', onclick: event => setTimeout(() => open(i + 1, document.activeElement === event.target), 600) }, label),
        button(t(address ? 'page.guide.already' : 'page.guide.done'), () => open(i + 1, true), address ? LINK : PLAIN)),
      isLast && address && h('a', { class: PLAIN, href: address, target: '_blank', rel: 'noopener' }, label),
      isLast && last);
    const title = button(t(key + '.title'), () => open(i, true), 'nf-step-title', { 'aria-controls': body.id });
    return { title, body, node: h('li', {}, h('h3', {}, title), body) };
  });
  const open = (now, isPressed) => {
    steps.forEach(({ title, body, node }, i) => {
      body.hidden = i !== now;
      title.setAttribute('aria-expanded', String(i === now));
      node.className = 'nf-step nf-step--' + (i < now ? 'done' : i > now ? 'later' : 'now');
      if (i === now) node.setAttribute('aria-current', 'step');
      else node.removeAttribute('aria-current');
    });
    reached.set(prefix, now ? String(now) : '');
    if (isPressed) steps[now].title.focus();
  };
  open(isDone ? count - 1 : Math.min(Number(reached.get(prefix)) || 0, count - 1));
  return [h('ol', { class: 'nf-steps nf-wide' }, steps.map(s => s.node))];
}

/**
 * One choice among some, then what to do with it. Once it is made the others go away: what is in front is only what is to be done.
 * @param options each is { id, title, about, isBest, isLess }; the last ones, isLess, stay behind "others"
 * @param chosen the one already made, if any
 * @param name what to remember the choice by, if it is to be remembered
 * @param change the text that goes back to the list
 * @param intro what comes before the list, if anything
 * @param outro what comes after it, if anything
 * @param build gives what to do with the choice
 */
export function chooser(options, chosen, { name, change, label, intro, outro, build }) {
  const box = h('div', { class: 'nf-stack nf-wide' });
  const list = focus => {
    if (name) picked.set(name);
    const line = ({ id, title, about, isBest }) => h('li', {}, button([h('span', {}, h('strong', {}, title, isBest && h('em', { class: 'nf-best-of' }, t('page.guide.best'))), h('span', { class: 'nf-muted' }, about))],
      () => show(id, true), 'nf-pick', { 'data-id': id }));
    const less = options.filter(o => o.isLess);
    fill(box, intro, h('ul', { class: 'nf-picks', 'aria-label': label }, options.filter(o => !o.isLess).map(line)),
      less.length > 0 && h('details', { class: 'nf-wide' }, h('summary', {}, t('page.guide.others')), h('ul', { class: 'nf-picks', 'aria-label': label }, less.map(line))), outro);
    if (focus) box.querySelector(`[data-id="${focus}"]`)?.focus();
  };
  const show = (id, isPressed) => {
    if (name && isPressed) picked.set(name, id);
    const title = h('h3', { tabindex: '-1' }, options.find(o => o.id === id).title);
    fill(box, h('div', { class: 'nf-row nf-count nf-wide' }, title, options.length > 1 && button(change, () => list(id), LINK)), build(id));
    if (isPressed) title.focus();
  };
  const last = name && options.find(o => o.id === picked.get(name))?.id;
  if (last ?? chosen) show(last ?? chosen);
  else list();
  return box;
}
