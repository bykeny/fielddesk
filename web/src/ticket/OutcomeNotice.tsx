import { useEffect, useRef, type ReactNode } from 'react';
import styles from '../Notice.module.css';

/**
 * The result of a decision. It takes the keyboard focus, because the button that was pressed is usually gone, and its
 * role makes screen readers announce it, also when its text changes later.
 */
export function OutcomeNotice({ title, isProblem, children }: { title: string; isProblem: boolean; children?: ReactNode }) {
  const element = useRef<HTMLDivElement>(null);
  useEffect(() => element.current?.focus(), []);
  return (
    <div ref={element} tabIndex={-1} className={styles.notice} role={isProblem ? 'alert' : 'status'}>
      <strong>{title}</strong>
      <div>{children}</div>
    </div>
  );
}
