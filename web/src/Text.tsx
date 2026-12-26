import { splitValues } from './ticket/terms';

/** A text exactly as it is, but codes such as "E-212" and values such as "5 minutes" don't break over two lines. */
export function Text({ children }: { children: string }) {
  return splitValues(children).map((piece, i) => (i % 2 === 1 ? <span key={i} className="nowrap">{piece}</span> : piece));
}
