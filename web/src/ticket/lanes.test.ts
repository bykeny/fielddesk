import { expect, it } from 'vitest';
import { countCrossings, orderLanes, showsAllWires, spread, type Wire } from './lanes';

const wire = (from: number, to: number): Wire => ({ from: { x: 0, y: from }, to: { x: 0, y: to } });
const total = (lanes: Wire[]) =>
  lanes.reduce((sum, near, i) => sum + lanes.slice(i + 1).reduce((s, far) => s + countCrossings(near, far), 0), 0);

it('shows all wires up to 2 sections and 8 wires', () => {
  expect(showsAllWires(2, 8)).toBe(true);
  expect(showsAllWires(3, 8)).toBe(false);
  expect(showsAllWires(2, 9)).toBe(false);
});

it.each([
  ['all go down', [wire(10, 100), wire(20, 110), wire(30, 120)]],
  ['all go up', [wire(100, 10), wire(110, 20), wire(120, 30)]],
  ['some go up, some go down', [wire(10, 5), wire(40, 20), wire(60, 200), wire(80, 210)]],
])('has no crossing if the order is the same at both ends: %s', (_, wires) => {
  expect(total(orderLanes(wires))).toBe(0);
});

it('crosses only where it cannot be avoided', () => {
  // The last term belongs to the first section, so its wire must cross the three others once each.
  const lanes = orderLanes([wire(250, 490), wire(280, 500), wire(305, 540), wire(337, 316)]);
  expect(total(lanes)).toBe(3);
});

it('keeps ends apart', () => {
  const ends = [{ x: 0, y: 10 }, { x: 0, y: 12 }, { x: 0, y: 60 }];
  spread(ends, 26);
  expect(ends.map(e => e.y)).toEqual([10, 36, 62]);
});
