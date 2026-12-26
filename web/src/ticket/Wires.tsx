import { useLayoutEffect, useRef, useState } from 'react';
import { Text } from '../Text';
import type { Term } from './terms';
import { useTerms } from './TermContext';
import styles from './Wires.module.css';
import { onSameLine, orderLanes, showsAllWires, spread, type End, type Wire } from './lanes';

interface Props {
  /** The name of each place, for people who cannot see the wires. */
  placeNames: Record<string, string>;
  sectionCount: number;
}

type Side = 'left' | 'right';

interface DrawnWire extends Wire {
  term: string;
  circuit: number;
}

interface Drawing {
  labelTops: Record<string, number>;
  labelEdges: Record<Side, number>;
  wires: { id: string; term: string; circuit: number; path: string; end: End }[];
}

const LABEL_HEIGHT = 22;

const sideOf = (place: string): Side => (place === 'ticket' || place === 'device' ? 'left' : 'right');
const placesOn = (term: Term, side: Side) => term.places.filter(place => sideOf(place) === side);

/** Every second cited section has dark wires, so a wire that crosses the others can still be followed. */
const circuitOf = (place: string) => (sideOf(place) === 'left' ? 0 : Number(place.slice(1)) % 2);

/** The labels of the draft's terms and the wires to the places where the same text was found. */
export function Wires({ placeNames, sectionCount }: Props) {
  const svg = useRef<SVGSVGElement>(null);
  const { terms, selected, point, toggle } = useTerms();
  const [drawing, setDrawing] = useState<Drawing | null>(null);
  const connected = terms.filter(term => term.places.length > 0);
  const countWires = (side: Side) => connected.reduce((sum, term) => sum + placesOn(term, side).length, 0);
  const showsAll = showsAllWires(sectionCount, Math.max(countWires('left'), countWires('right')));

  useLayoutEffect(() => {
    // Not a ref from the parent, because React sets that one only after this effect.
    const element = findBoard(svg.current);
    if (!element) {
      return;
    }

    const draw = () => setDrawing(measure(element, terms, term => showsAll || term.key === selected));
    draw();
    // Also when the font arrives or a column gets another width, because the text then breaks differently.
    const observer = new ResizeObserver(draw);
    observer.observe(element);
    void document.fonts.ready.then(draw);
    return () => observer.disconnect();
  }, [terms, showsAll, selected]);

  const select = (term: Term) => {
    toggle(term.key);
    // On a phone, or with long sections, the place can be outside of the window.
    findBoard(svg.current)?.querySelector(`[data-place="${term.places[0]}"] [data-term="${term.key}"]`)
      ?.scrollIntoView({ block: 'nearest' });
  };

  const label = (term: Term, places: string[]) => (
    <button
      type="button"
      data-circuit={circuitOf(places[0]!)}
      className={term.key === selected ? styles.selected : undefined}
      onClick={() => select(term)}
      onMouseEnter={() => point(term.key)}
      onMouseLeave={() => point(null)}
      onFocus={() => point(term.key)}
      onBlur={() => point(null)}
    >
      <span className={styles.name}>{term.text}</span>
      <span className={styles.places}><Text>{places.map(place => placeNames[place]).join(' and ')}</Text></span>
    </button>
  );

  return (
    <>
      {(['left', 'right'] as const).map(side => (
        <ul key={side} className={styles.labels} aria-label={side === 'left' ? 'Found in the problem' : 'Found in the manual'}>
          {connected.filter(term => placesOn(term, side).length > 0).map(term => (
            <li
              key={term.key}
              data-label={side + term.key}
              className={styles[side]}
              style={{ top: drawing?.labelTops[side + term.key], left: drawing?.labelEdges[side] }}
            >
              {label(term, placesOn(term, side))}
            </li>
          ))}
        </ul>
      ))}

      {/* Instead of the wires on a narrow screen. Only one of the two is ever displayed. */}
      <ul className={styles.list} aria-label="Where the draft's terms were found">
        {connected.map(term => <li key={term.key}>{label(term, term.places)}</li>)}
      </ul>

      <svg ref={svg} className={styles.wires} data-selected={showsAll && selected !== null} aria-hidden="true">
        {drawing?.wires.map(wire => (
          <g key={wire.id} data-circuit={wire.circuit} className={wire.term === selected ? styles.active : undefined}>
            <path className={styles.gap} d={wire.path} />
            <path className={styles.wire} d={wire.path} />
            <circle cx={wire.end.x} cy={wire.end.y} r="4" />
          </g>
        ))}
      </svg>
      {!showsAll && (
        <p className={`note ${styles.hint}`}>
          There are too many connections to show at once. Choose a term to see where it was found.
        </p>
      )}
    </>
  );
}

const findBoard = (element: Element | null) => element?.closest<HTMLElement>('[data-part="board"]') ?? null;

/** Reads the positions of the text from the page and works out where the labels and wires go. */
function measure(board: HTMLElement, terms: Term[], isVisible: (term: Term) => boolean): Drawing | null {
  const origin = board.getBoundingClientRect();
  const find = (selector: string) => board.querySelector<HTMLElement>(selector);
  const centre = (element: Element): End => {
    // The first line, if the text breaks over two.
    const box = element.getClientRects()[0] ?? element.getBoundingClientRect();
    return { x: box.left - origin.left, y: (box.top + box.bottom) / 2 - origin.top };
  };
  const sheet = find('[data-part="sheet"]');
  const problem = find('[data-part="problem"]');
  const manual = find('[data-part="manual"]');
  if (!sheet || !problem || !manual) {
    return null;
  }

  const sheetBox = sheet.getBoundingClientRect();
  const drawing: Drawing = {
    labelTops: {},
    labelEdges: { left: sheetBox.left - origin.left, right: sheetBox.right - origin.left },
    wires: [],
  };

  for (const side of ['left', 'right'] as const) {
    const labels = terms.flatMap(term => {
      const element = find(`[data-label="${side}${term.key}"]`);
      const mark = sheet.querySelector(`[data-term="${term.key}"]`);
      return element && mark ? [{ term, width: element.offsetWidth, at: centre(mark) }] : [];
    });
    labels.sort((a, b) => (onSameLine(a.at, b.at) ? a.at.x - b.at.x : a.at.y - b.at.y));
    spread(labels.map(label => label.at), LABEL_HEIGHT + 4);

    const direction = side === 'left' ? -1 : 1;
    const edge = drawing.labelEdges[side];
    const wires: DrawnWire[] = [];
    for (const { term, width, at } of labels) {
      drawing.labelTops[side + term.key] = at.y - LABEL_HEIGHT / 2;
      if (!isVisible(term)) {
        continue;
      }

      const places = placesOn(term, side);
      places.forEach((place, i) => {
        // The text of a section says more than its heading. The last choice is for a term from the ticket's subject.
        const target = find(`[data-place="${place}"] :is(p, li, td, dd) [data-term="${term.key}"]`)
          ?? find(`[data-place="${place}"] [data-term="${term.key}"]`)
          ?? find(`[data-place="${place}"] h2`);
        if (target) {
          wires.push({
            term: term.key,
            circuit: circuitOf(place),
            // Several wires of one label leave it next to each other.
            from: { x: edge + direction * width, y: at.y + (i - (places.length - 1) / 2) * 6 },
            to: centre(target),
          });
        }
      });
    }

    // Ends on one line take the order of the draft, so that their wires don't cross.
    const byEnd = [...wires].sort((a, b) => (onSameLine(a.to, b.to) ? a.from.y - b.from.y : a.to.y - b.to.y));
    spread(byEnd.map(wire => wire.to), 9);

    // The wires end at the line of the column.
    const end = (side === 'left' ? problem.getBoundingClientRect().right : manual.getBoundingClientRect().left) - origin.left;
    const widest = Math.max(0, ...labels.map(label => label.width));
    const inner = edge + direction * widest;
    orderLanes(wires).forEach((wire, i) => {
      const lane = inner + ((end - inner) * (i + 1)) / (wires.length + 1);
      drawing.wires.push({
        id: `${side}-${wire.term}-${i}`,
        term: wire.term,
        circuit: wire.circuit,
        path: `M${wire.from.x} ${wire.from.y}H${lane}V${wire.to.y}H${end}`,
        end: { x: end, y: wire.to.y },
      });
    });
  }

  return drawing;
}
