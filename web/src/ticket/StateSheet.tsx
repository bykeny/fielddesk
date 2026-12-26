import type { ReactNode } from 'react';
import type { Message } from '../api/client';
import { formatDateTime } from '../format';
import { Notice } from '../Notice';
import { isQuestion, MessageRecord, messageTitle, RejectedDraft } from './MessageRecord';
import { ResetRecord } from './ResetProposal';
import { Text } from '../Text';
import styles from './Sheet.module.css';
import type { TicketView } from './useTicket';

interface Props {
  view: TicketView;
  message: Message | null;
  isStarting: boolean;
  /** What a person fills in: the reset decision, the reply to an escalated ticket, or the edited question. */
  form: ReactNode;
  isEditing: boolean;
}

/** The middle column of a ticket without wires. It always says what is going on. */
export function StateSheet({ view, message, isStarting, form, isEditing }: Props) {
  const { ticket, run } = view;
  const proposal = run?.proposal ?? null;
  const rejected = ticket.messages.filter(m => m.status === 'Rejected');

  switch (ticket.status) {
    case 'New':
      return (
        <>
          <h2>Agent</h2>
          <div className={styles.sheet}>
            <h3>{isStarting ? 'The agent is starting' : run ? 'The agent did not finish' : 'The agent has not worked on this ticket yet'}</h3>
            {run?.status === 'Failed' && !isStarting && (
              <Notice title="The last run stopped with an error.">
                <p>{run.error}</p>
                <p className="note">{formatDateTime(run.finishedAt ?? run.startedAt)}. Nothing was sent. You can run the agent again.</p>
              </Notice>
            )}
            <p>It ends with a draft reply, a question to the customer, a request to reset the tracker, or it hands the ticket to you.</p>
            <p>Nothing is sent or reset until you decide.</p>
          </div>
          <div className={styles.below}>
            <p className="note">The ticket’s text and the tracker’s values go to Google’s Gemini model. The customer’s email address does not.</p>
          </div>
        </>
      );

    case 'Processing':
      return (
        <>
          <h2>Agent</h2>
          <div className={styles.sheet}>
            <h3 role="status">The agent is working on this ticket</h3>
            {run && <p>It started {formatDateTime(run.startedAt)} and stops by itself after a few minutes at most.</p>}
            <p>This page updates every few seconds. You can also leave it, and the agent goes on.</p>
          </div>
          {proposal && <div className={styles.below}><ResetRecord proposal={proposal} /></div>}
        </>
      );

    case 'AwaitingApproval':
      return (
        <>
          <h2>{proposal?.status === 'Executing' ? 'Reset' : 'Reset to decide'}</h2>
          {form}
        </>
      );

    case 'Escalated':
      return (
        <>
          <h2>Why this needs you</h2>
          <div className={styles.sheet}>
            {run?.escalationReason
              ? <p><Text>{run.escalationReason}</Text></p>
              : rejected.map(m => <p key={m.id}>{m.decidedBy} rejected the AI’s draft. The customer has no answer yet.</p>)}
            {run?.error && <p className="note">Error: {run.error}</p>}
          </div>
          <div className={styles.form}>{form}</div>
          <div className={styles.below}>
            {proposal && <ResetRecord proposal={proposal} />}
            {rejected.map(m => <RejectedDraft key={m.id} message={m} />)}
          </div>
        </>
      );

    default:
      // DraftReady, AwaitingCustomer or Resolved, with a message that cites nothing.
      return message && (
        <>
          {isEditing ? form : (
            <>
              <h2>{messageTitle(message)}</h2>
              <div className={styles.sheet}>
                <p className={styles.letter}><Text>{message.body}</Text></p>
              </div>
            </>
          )}
          <div className={styles.below}>
            <MessageRecord message={message} />
            {isQuestion(message) && <p className="note">A question has no sources, because it only asks for something the agent needs to know.</p>}
            {run?.escalationReason && (
              <section className={styles.record}>
                <h2>Why the agent handed it over</h2>
                <p><Text>{run.escalationReason}</Text></p>
              </section>
            )}
            {proposal && <ResetRecord proposal={proposal} />}
            {rejected.map(m => <RejectedDraft key={m.id} message={m} />)}
          </div>
        </>
      );
  }
}
