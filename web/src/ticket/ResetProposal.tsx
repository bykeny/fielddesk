import type { Proposal } from '../api/client';
import { formatDateTime, formatDuration, formatRecordNumbers, formatRecords } from '../format';
import { Text } from '../Text';
import type { ChangeForms, Forms } from './forms';
import styles from './Sheet.module.css';
import { TextField } from './TextField';

export const NOTE_LENGTH = 1000;

/** "2,610 records", or words that are still true if the tracker did not report the number. */
export const recordsToDelete = (proposal: Proposal) =>
  proposal.unsentRecords === null ? 'all unsent records' : formatRecords(proposal.unsentRecords);

export const isExpired = (proposal: Proposal, now: number) => Date.parse(proposal.expiresAt) <= now;

export const unmetRules = (proposal: Proposal) => proposal.rules.filter(rule => !rule.isMet);

/** The consent is for this proposal and this number of records. If the number changes, the box is empty again. */
export const consentKey = (proposal: Proposal) => `${proposal.id} ${proposal.unsentRecords}`;

interface RequestProps {
  proposal: Proposal;
  now: number;
  forms: Forms;
  onChange: ChangeForms;
  disabled: boolean;
}

/** A reset that is still open: what it would delete, why the agent asks for it, and what the decision depends on. */
export function ResetRequest({ proposal, now, forms, onChange, disabled }: RequestProps) {
  if (proposal.status === 'Executing') {
    return (
      <div className={styles.sheet}>
        <h3>{proposal.deviceLabel} is being reset</h3>
        <p>{proposal.decidedBy} approved the reset. This page updates by itself.</p>
      </div>
    );
  }

  const hasExpired = isExpired(proposal, now);
  const isPossible = unmetRules(proposal).length === 0;
  return (
    <>
      <div className={styles.sheet}>
        <h3>{isPossible ? `The agent asks to reset ${proposal.deviceLabel}` : `${proposal.deviceLabel} can’t be reset now`}</h3>
        {isPossible
          ? (
            <p>
              A reset restores the factory settings and permanently deletes{' '}
              <strong className={styles.deleted}>{recordsToDelete(proposal)}</strong> that{' '}
              {proposal.unsentRecords === 1 ? 'was' : 'were'} not uploaded yet.
            </p>
          )
          : (
            <p>
              The agent asked for a reset, but the tracker has changed since then and does not meet every rule any more.
              {!hasExpired && ' Reject the reset with a note that tells the agent what to do instead.'}
            </p>
          )}
        <dl className={styles.facts}>
          <dt>Tracker</dt><dd>{proposal.deviceLabel}, <span className="nowrap">{proposal.deviceSerial}</span></dd>
          <dt>Agent’s reason when it asked</dt><dd><Text>{proposal.reason}</Text></dd>
          <dt>Decide by</dt>
          <dd>
            {formatDateTime(proposal.expiresAt)},{' '}
            {hasExpired
              ? 'this time has passed'
              : <span className="nowrap">{formatDuration(Date.parse(proposal.expiresAt) - now)} left</span>}
          </dd>
        </dl>
        {hasExpired
          ? <p>The reset can no longer be approved. Close the proposal, and the ticket is handed to you.</p>
          : (
            <>
              <h4 id="reset-rules">Rules for a reset, with the tracker’s current values</h4>
              <ul className={styles.rules} aria-labelledby="reset-rules">
                {proposal.rules.map(rule => (
                  <li key={rule.sentence}>
                    <span><Text>{rule.sentence}</Text><span className={styles.colon}>: </span></span>
                    <span className={rule.isMet ? undefined : styles.unmet}>
                      {rule.isMet ? 'Met' : 'Not met'}, {rule.actual ?? 'not reported'}
                    </span>
                  </li>
                ))}
                {isPossible && (
                  <li>
                    {forms.isRejectingReset
                      ? <span>The customer accepted losing {recordsToDelete(proposal)}<span className={styles.colon}>: </span></span>
                      : (
                        <label className={styles.consent}>
                          <input
                            type="checkbox"
                            checked={forms.consentFor === consentKey(proposal)}
                            disabled={disabled}
                            onChange={event => onChange({ consentFor: event.target.checked ? consentKey(proposal) : null })}
                          />
                          <span>The customer accepted losing {recordsToDelete(proposal)}</span>
                        </label>
                      )}
                    <span>You confirm this</span>
                  </li>
                )}
              </ul>
            </>
          )}
      </div>
      {forms.isRejectingReset && !hasExpired && (
        <div className={styles.below}>
          <TextField
            label="What should the agent do instead?"
            value={forms.note}
            onChange={note => onChange({ note })}
            maxLength={NOTE_LENGTH}
            disabled={disabled}
            autoFocus
            hint="Write an instruction, for example: “Ask the customer whether the trips were exported.” The agent reads this note, so it is sent to Google. The customer does not see it."
          />
        </div>
      )}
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
        {proposal.result && <> <Text>{formatRecordNumbers(proposal.result)}</Text></>}
      </p>
      {proposal.decisionNote && <p>Note: “<Text>{proposal.decisionNote}</Text>”</p>}
    </section>
  );
}
