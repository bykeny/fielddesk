import type { ReactNode } from 'react';
import type { Message } from '../api/client';
import { pendingTexts, type Decision } from './decisions';
import type { ChangeForms, Forms } from './forms';
import { isQuestion } from './MessageRecord';
import { consentKey, isExpired, NOTE_LENGTH, recordsToDelete, unmetRules } from './ResetProposal';
import { findProblem, TEXT_LENGTH } from './TextField';
import styles from './TicketPage.module.css';
import type { TicketView } from './useTicket';

const SIMULATED = 'Sending is simulated. No email leaves FieldDesk.';

interface Props {
  view: TicketView;
  message: Message | null;
  now: number;
  forms: Forms;
  onChange: ChangeForms;
  decide: (decision: Decision) => void;
  pending: Decision | null;
  /** False until the state after the last decision is known. */
  canDecide: boolean;
}

/** What a person can do now. A ticket that needs nobody has no bar. */
export function ActionBar(props: Props) {
  const actions = findActions(props);
  if (!actions && !props.pending) {
    return null;
  }

  return (
    <div className={styles.actions}>
      {actions?.buttons}
      <span className="note" role="status">{props.pending && pendingTexts[props.pending.type]}</span>
      {!props.pending && props.canDecide && actions && <span className="note">{actions.hint}</span>}
    </div>
  );
}

function findActions(props: Props): { buttons: ReactNode; hint: string } | null {
  const { view: { ticket }, forms, decide, pending, canDecide } = props;
  const disabled = pending !== null || !canDecide;
  switch (ticket.status) {
    case 'New':
      return {
        buttons: (
          <button
            className="main"
            disabled={disabled}
            onClick={() => decide({ type: 'start', ticketId: ticket.id, previousRunId: ticket.latestRunId })}
          >
            Run the agent
          </button>
        ),
        hint: 'This can take a minute.',
      };
    case 'DraftReady':
      return findDraftActions(props, disabled);
    case 'AwaitingApproval':
      return findResetActions(props, disabled);
    case 'Escalated': {
      const problem = findProblem(forms.reply, TEXT_LENGTH);
      return {
        buttons: (
          <button
            className="main"
            disabled={disabled || problem !== null}
            onClick={() => decide({ type: 'reply', ticketId: ticket.id, body: forms.reply })}
          >
            Send reply
          </button>
        ),
        hint: problem ?? SIMULATED,
      };
    }
    default:
      return null;
  }
}

function findDraftActions({ message, forms, onChange, decide }: Props, disabled: boolean) {
  if (!message) {
    return null;
  }

  const name = isQuestion(message) ? 'question' : 'reply';
  if (forms.draft === null) {
    return {
      buttons: (
        <>
          <button className="main" disabled={disabled} onClick={() => decide({ type: 'send', messageId: message.id, body: null })}>
            Send {name}
          </button>
          <button disabled={disabled} onClick={() => onChange({ draft: message.body })}>Edit</button>
          <button disabled={disabled} onClick={() => decide({ type: 'rejectDraft', messageId: message.id })}>Reject draft</button>
        </>
      ),
      hint: `${SIMULATED} After a rejection, you write the reply yourself.`,
    };
  }

  const text = forms.draft;
  const isChanged = text !== message.body;
  const problem = findProblem(text, TEXT_LENGTH);
  return {
    buttons: (
      <>
        <button
          className="main"
          disabled={disabled || problem !== null}
          onClick={() => decide({ type: 'send', messageId: message.id, body: isChanged ? text : null })}
        >
          Send {isChanged && 'edited '}{name}
        </button>
        <button
          disabled={disabled}
          onClick={() => {
            if (!isChanged || window.confirm('Discard your changes and go back to the AI’s text?')) {
              onChange({ draft: null });
            }
          }}
        >
          {isChanged ? 'Discard changes' : 'Stop editing'}
        </button>
      </>
    ),
    hint: problem ?? SIMULATED,
  };
}

function findResetActions({ view: { run }, now, forms, onChange, decide }: Props, disabled: boolean) {
  const proposal = run?.proposal;
  if (proposal?.status !== 'Pending') {
    return null;
  }

  const proposalId = proposal.id;
  if (isExpired(proposal, now)) {
    return {
      buttons: (
        <button className="main" disabled={disabled} onClick={() => decide({ type: 'closeExpired', proposalId })}>
          Close expired proposal
        </button>
      ),
      hint: 'The tracker will not be reset.',
    };
  }

  if (forms.isRejectingReset) {
    const problem = findProblem(forms.note, NOTE_LENGTH);
    return {
      buttons: (
        <>
          <button
            className="main"
            disabled={disabled || problem !== null}
            onClick={() => decide({ type: 'rejectReset', proposalId, note: forms.note })}
          >
            Reject reset
          </button>
          <button disabled={disabled} onClick={() => onChange({ isRejectingReset: false })}>Back</button>
        </>
      ),
      hint: problem ?? 'The tracker keeps its records, and the agent goes on with your note.',
    };
  }

  const reject = <button disabled={disabled} onClick={() => onChange({ isRejectingReset: true })}>Reject with a note</button>;
  if (unmetRules(proposal).length > 0) {
    return { buttons: reject, hint: 'A reset is not possible now.' };
  }

  const hasConsent = forms.consentFor === consentKey(proposal);
  return {
    buttons: (
      <>
        <button
          className="delete"
          disabled={disabled || !hasConsent}
          onClick={() => decide({ type: 'approveReset', proposalId })}
        >
          Reset {proposal.deviceLabel} and delete {recordsToDelete(proposal)}
        </button>
        {reject}
      </>
    ),
    hint: hasConsent ? 'This cannot be undone.' : 'To reset, first confirm that the customer accepted the loss.',
  };
}
