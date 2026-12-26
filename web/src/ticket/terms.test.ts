import { describe, expect, it } from 'vitest';
import { findTerms, splitByTerms, splitValues, type Source } from './terms';

const names = (draft: string, label: string | null = null) => findTerms(draft, label, []).map(t => t.text);
const placesOf = (term: string, source: string) =>
  findTerms(term, null, [{ place: 'here', text: source }])[0]!.places;

describe('findTerms', () => {
  it('finds codes, versions, numbers with units and the vehicle, each once', () => {
    const draft = 'Truck 2 runs 3.1.4. E-212 is known. Hold it for 10 seconds, remove the 3 A fuse. E-212 returns at 12.5 V.';
    expect(names(draft, 'Truck 2')).toEqual(['Truck 2', '3.1.4', 'E-212', '10 seconds', '3 A', '12.5 V']);
  });

  it('ignores list numbers', () => {
    expect(names('1. Restart the tracker.\n2) Wait 30 seconds.')).toEqual(['30 seconds']);
  });

  it('does not take a longer term for a repetition', () => {
    expect(names('Press 10 times and wait 10 minutes, then 10 min.')).toEqual(['10', '10 minutes', '10 min']);
  });

  it('says in which places a term was found', () => {
    const sources: Source[] = [
      { place: 's0', text: 'Versions 3.1.0 to 3.1.4 can stay offline.' },
      { place: 'ticket', text: 'truck 2 is offline' },
      { place: 'device', text: '3.1.4\nTruck 2' },
    ];
    const terms = findTerms('Truck 2 runs 3.1.4 for 15 minutes', 'Truck 2', sources);
    expect(terms.map(t => [t.text, t.places])).toEqual([
      ['Truck 2', ['ticket', 'device']],
      ['3.1.4', ['s0', 'device']],
      ['15 minutes', []],
    ]);
  });

  it.each([
    ['9\u201332 V', 'Supply 9-32 V DC'],
    ['E\u2011204', 'E-204: SIM not detected'],
    ['2610 records', 'It holds 2,610\u00a0records'],
    ['2,610 records', 'It holds 2610 records'],
    ['25.4V', 'Main, 25.4 V'],
    ['10 seconds', 'for 10\nseconds until'],
  ])('finds %j in %j', (term, source) => expect(placesOf(term, source)).toEqual(['here']));

  it.each([
    ['3.1', 'firmware 3.1.4'],
    ['E-21', 'E-212'],
    ['12', 'E-12'],
    ['2 days', '12 days'],
    ['6 hours', 'six hours'],
    ['3', '3. Move the vehicle'],
  ])('does not find %j in %j', (term, source) => expect(placesOf(term, source)).toEqual([]));
});

it('splitValues keeps codes and values in one piece', () => {
  expect(splitValues('see E-212 (within 5 minutes)')).toEqual(['see ', 'E-212', ' (within ', '5 minutes', ')']);
});

describe('splitByTerms', () => {
  it('marks every place and keeps the text unchanged', () => {
    const text = '3. Versions 3.1.0 to 3.1.4, E-212.\nThen 3 A.';
    const segments = splitByTerms(text, findTerms('3.1.4 E-212 3 A', null, []));
    expect(segments.map(s => s.text).join('')).toBe(text);
    expect(segments.filter(s => s.term).map(s => s.text)).toEqual(['3.1.4', 'E-212', '3 A']);
  });

  it('marks the longer term if two overlap', () => {
    const segments = splitByTerms('wait 10 minutes', findTerms('10 minutes, or 10', null, []));
    expect(segments.filter(s => s.term).map(s => s.text)).toEqual(['10 minutes']);
  });
});
