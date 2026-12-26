import type { ReactNode } from 'react';
import styles from './Notice.module.css';

/** Says what went wrong and what to do. Not red, because red only means that data is deleted. */
export function Notice({ title, children }: { title: string; children: ReactNode }) {
  return (
    <div className={styles.notice} role="alert">
      <strong>{title}</strong>
      <div>{children}</div>
    </div>
  );
}
