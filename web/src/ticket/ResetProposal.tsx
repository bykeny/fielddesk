import type { Proposal } from '../api/client';
import { formatDateTime, formatDuration, formatRecords } from '../format';
import { Text } from '../Text';
import styles from './Sheet.module.css';

/** A reset that is still open: what it would delete, why the agent asks for it, and until when it can be decided. */
export function ResetRequest({ proposal }: { proposal: Proposal }) {
  if (proposal.status === 'Executing') {
    return (
      <>
        <h3>{proposal.deviceLabel} is being reset</h3>
        <p role="status">{proposal.decidedBy} approved the reset. This page updates by itself.</p>
      </>
    );
  }

  const timeLeft = Date.parse(proposal.expiresAt) - Date.now();
  return (
    <>
      <h3>The agent asks to reset {proposal.deviceLabel}</h3>
      <p>
        A reset restores the factory settings and permanently deletes{' '}
        {proposal.unsentRecords === null
          ? 'all records that were not uploaded yet.'
          : <><strong className={styles.deleted}>{formatRecords(proposal.unsentRecords)}</strong> that were not uploaded yet.</>}
      </p>
      <dl className={styles.facts}>
        <dt>Vehicle</dt><dd>{proposal.deviceLabel}</dd>
        <dt>Tracker</dt><dd>{proposal.deviceSerial}</dd>
        <dt>Agent’s reason</dt><dd><Text>{proposal.reason}</Text></dd>
        <dt>Decide by</dt>
        <dd>
          {formatDateTime(proposal.expiresAt)},{' '}
          {timeLeft > 0
            ? <span className="nowrap">{formatDuration(timeLeft)} left</span>
            : 'this time has passed, so the reset can no longer be approved'}
        </dd>
      </dl>
    </>
  );
}

const outcomes: Record<Proposal['status'], (proposal: Proposal) => string> = {
  Pending: p => `The reset of ${p.deviceLabel} was never decided`,
  Executing: p => `${p.deviceLabel} is being reset`,
  Rejected: p => `${p.decidedBy} rejected the reset of ${p.deviceLabel}`,
  Expired: p => `Nobody decided on the reset of ${p.deviceLabel} in time`,
  Succeeded: p => `${p.decidedBy} approved the reset of ${p.deviceLabel}, and it was done`,
  Failed: p => `${p.decidedBy} approved the reset of ${p.deviceLabel}, but it failed`,
  Unknown: p => `${p.decidedBy} approved the reset of ${p.deviceLabel}, but its result is not known`,
};

/** What became of a reset. Needed on every later screen, because a reset cannot be undone. */
export function ResetRecord({ proposal }: { proposal: Proposal }) {
  return (
    <section className={styles.record}>
      <h2>Reset</h2>
      <p>
        {outcomes[proposal.status](proposal)}{proposal.decidedAt && <>, {formatDateTime(proposal.decidedAt)}</>}.
        {proposal.result && <> <Text>{proposal.result}</Text></>}
      </p>
      {proposal.decisionNote && <p>Note: “<Text>{proposal.decisionNote}</Text>”</p>}
    </section>
  );
}
