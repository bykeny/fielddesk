import type { TicketStatus } from './api/client';
import { statusNames, waitsForPerson } from './status';
import styles from './StatusLabel.module.css';

export function StatusLabel({ status }: { status: TicketStatus }) {
  return <span className={waitsForPerson(status) ? styles.waiting : styles.status}>{statusNames[status]}</span>;
}
