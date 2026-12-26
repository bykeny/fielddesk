/** One end of a wire. */
export interface End {
  x: number;
  y: number;
}

export interface Wire {
  /** At the draft. */
  from: End;
  /** At the source. */
  to: End;
}

export const maxSections = 2;
export const maxWires = 8;

/** Above either limit, only the wires of the selected term are drawn. Counts the side of the draft with more wires. */
export const showsAllWires = (sections: number, wiresOnOneSide: number) =>
  sections <= maxSections && wiresOnOneSide <= maxWires;

export const onSameLine = (a: End, b: End) => Math.abs(a.y - b.y) < 4;

/** Moves ends down until they are at least `gap` apart. They must be sorted from top to bottom. */
export function spread(ends: End[], gap: number): void {
  ends.forEach((end, i) => {
    const previous = ends[i - 1];
    if (previous) {
      end.y = Math.max(end.y, previous.y + gap);
    }
  });
}

const isBetween = (y: number, a: number, b: number) => y > Math.min(a, b) && y < Math.max(a, b);

/** How often two wires cross if `near` turns closer to the draft than `far`. */
export const countCrossings = (near: Wire, far: Wire) =>
  Number(isBetween(far.from.y, near.from.y, near.to.y)) + Number(isBetween(near.to.y, far.from.y, far.to.y));

/** Orders the wires from the draft outwards. Swaps neighbours for as long as that removes a crossing. */
export function orderLanes<T extends Wire>(wires: T[]): T[] {
  const lanes = [...wires];
  for (let changed = true; changed;) {
    changed = false;
    for (let i = 1; i < lanes.length; i++) {
      const near = lanes[i - 1]!;
      const far = lanes[i]!;
      // Every swap lowers the total number of crossings, so this ends.
      if (countCrossings(far, near) < countCrossings(near, far)) {
        [lanes[i - 1], lanes[i]] = [far, near];
        changed = true;
      }
    }
  }

  return lanes;
}
