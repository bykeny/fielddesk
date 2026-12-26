import { Children, type JSX, type ReactNode } from 'react';
import Markdown, { type Components } from 'react-markdown';
import remarkGfm from 'remark-gfm';
import type { Citation } from '../api/client';
import styles from './ManualSection.module.css';
import { MarkedText } from './TermContext';

const markTerms = (children: ReactNode) =>
  Children.map(children, child => (typeof child === 'string' ? <MarkedText>{child}</MarkedText> : child));

/** The elements that can hold text directly. Each one marks the terms in its own text. */
const components: Components = Object.fromEntries(
  (['p', 'li', 'strong', 'em', 'code', 'th', 'td'] as const).map((Tag: keyof JSX.IntrinsicElements) => [
    Tag,
    ({ children }: { children?: ReactNode }) => <Tag>{markTerms(children)}</Tag>,
  ]));

/** The copy of the section that was saved with the draft. react-markdown shows HTML in it as text. */
export function ManualSection({ citation, place }: { citation: Citation; place: string }) {
  return (
    <section data-place={place} className={styles.section}>
      <h3><MarkedText>{sectionName(citation)}</MarkedText></h3>
      <Markdown remarkPlugins={[remarkGfm]} components={components}>{citation.quotedText}</Markdown>
    </section>
  );
}

/** The heading is lost when the manual is seeded again. The key is always there. */
export const sectionName = (citation: Citation) => citation.heading ?? citation.sourceKey;
