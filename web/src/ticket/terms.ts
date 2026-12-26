/** A code, version or number in the draft, and the places where the same text was found. */
export interface Term {
  key: string;
  text: string;
  places: string[];
}

/** A text that the agent could use: a cited section, the customer's message or the tracker's values. */
export interface Source {
  place: string;
  text: string;
}

export interface Segment {
  text: string;
  term?: Term;
}

const units = 'seconds?|minutes?|min|hours?|h|days?|weeks?|months?|years?|records?|km|cm|mm|m|V|A|%';
// Not inside a longer word, number or code. "12" is not in "E-212", and "3.1" is not in "3.1.4".
const start = String.raw`(?<![\p{L}\d]|\d[.,]|\p{L}-)`;
const end = String.raw`(?![\p{L}\d]|[.,]\d)`;
const dash = '[-\u2010-\u2015]';

const code = String.raw`[A-Z][A-Z0-9]*${dash}\d+`;
const version = String.raw`\d+(?:\.\d+)+(?:\.x)?`;
const number = String.raw`\d+(?:[.,]\d+)*(?:${dash}\d+(?:[.,]\d+)*)?`;
const termPattern = new RegExp(`${start}(?:${code}|(?:${version}|${number})(?:\\s?(?:${units}))?)${end}`, 'gu');

const escape = (text: string) => text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

/** The same length, so positions in the text stay valid. */
const hideListNumbers = (text: string) => text.replace(/^[ \t]*\d+[.)](?=\s)/gm, match => ' '.repeat(match.length));

/** Finds a term even if the other text uses another dash, a line break, or a comma in "2,610". */
function patternFor(term: string): RegExp {
  const flexible = escape(term)
    .replace(/\\?[-\u2010-\u2015]/g, dash)
    .replace(/(\d),?(?=\d{3}(?!\d))/g, '$1,?')
    .replace(/(\d)\s?(?=\p{L}|%)/gu, '$1\\s?')
    .replace(/\s+/g, '\\s+');
  return new RegExp(start + flexible + end, 'giu');
}

/** Cuts a text so that every second piece is a code or a value with its unit, which must stay on one line. */
export function splitValues(text: string): string[] {
  const pieces: string[] = [];
  let position = 0;
  for (const match of text.matchAll(termPattern)) {
    pieces.push(text.slice(position, match.index), match[0]);
    position = match.index + match[0].length;
  }

  return [...pieces, text.slice(position)];
}

/** Lists each term of the draft once, in the order of the draft. */
export function findTerms(draft: string, deviceLabel: string | null, sources: Source[]): Term[] {
  const text = hideListNumbers(draft);
  const found: { index: number; text: string }[] = [];
  let rest = text;
  if (deviceLabel) {
    // "Truck 2" is one name. Hide it, so that its "2" is not a term of its own.
    rest = text.replace(patternFor(deviceLabel), (match, index: number) => {
      found.push({ index, text: match });
      return ' '.repeat(match.length);
    });
  }

  for (const match of rest.matchAll(termPattern)) {
    found.push({ index: match.index, text: match[0] });
  }

  found.sort((a, b) => a.index - b.index);
  const terms: Term[] = [];
  for (const { text: name } of found) {
    if (!terms.some(term => name.replace(patternFor(term.text), '') === '')) {
      const places = sources.filter(s => patternFor(name).test(hideListNumbers(s.text))).map(s => s.place);
      terms.push({ key: `t${terms.length}`, text: name, places });
    }
  }

  return terms;
}

/** Cuts a text into pieces, so that the terms in it can be marked. */
export function splitByTerms(text: string, terms: Term[]): Segment[] {
  const searched = hideListNumbers(text);
  const matches = terms
    .flatMap(term => [...searched.matchAll(patternFor(term.text))].map(m => ({ term, from: m.index, to: m.index + m[0].length })))
    // The longer one wins if two terms start at the same place.
    .sort((a, b) => a.from - b.from || b.to - a.to);

  const segments: Segment[] = [];
  let position = 0;
  for (const { term, from, to } of matches) {
    if (from < position) {
      continue;
    }

    if (from > position) {
      segments.push({ text: text.slice(position, from) });
    }

    segments.push({ text: text.slice(from, to), term });
    position = to;
  }

  if (position < text.length) {
    segments.push({ text: text.slice(position) });
  }

  return segments;
}
