import { createContext, use, useMemo, useState, type ReactNode } from 'react';
import { Text } from '../Text';
import { splitByTerms, type Term } from './terms';
import styles from './TermContext.module.css';

interface TermSelection {
  terms: Term[];
  /** The key of the term whose wires stand out. */
  selected: string | null;
  /** Selects a term while the pointer or the keyboard is on it. */
  point: (key: string | null) => void;
  /** Keeps a term selected after a click or a tap, until it is clicked again. */
  toggle: (key: string) => void;
}

const TermContext = createContext<TermSelection>({ terms: [], selected: null, point: () => {}, toggle: () => {} });

export const useTerms = () => use(TermContext);

export function TermProvider({ terms, children }: { terms: Term[]; children: ReactNode }) {
  const [pointed, setPointed] = useState<string | null>(null);
  const [kept, setKept] = useState<string | null>(null);
  const value = useMemo<TermSelection>(() => ({
    terms,
    selected: pointed ?? kept,
    point: setPointed,
    toggle: key => setKept(current => (current === key ? null : key)),
  }), [terms, pointed, kept]);
  return <TermContext value={value}>{children}</TermContext>;
}

/** Shows a text exactly as it is and marks the terms in it. React escapes it, so HTML in it stays text. */
export function MarkedText({ children }: { children: string }) {
  const { terms, selected, point, toggle } = useTerms();
  return splitByTerms(children, terms).map(({ text, term }, i) => {
    if (!term) {
      return <Text key={i}>{text}</Text>;
    }

    if (term.places.length === 0) {
      return <span key={i} className={styles.missing}>{text}</span>;
    }

    // Only for the pointer. With the keyboard, the same terms are selected by their labels next to the draft.
    return (
      <mark
        key={i}
        data-term={term.key}
        className={term.key === selected ? `${styles.term} ${styles.selected}` : styles.term}
        onMouseEnter={() => point(term.key)}
        onMouseLeave={() => point(null)}
        onClick={() => toggle(term.key)}
      >
        {text}
      </mark>
    );
  });
}
