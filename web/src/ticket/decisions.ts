import { approveReset, rejectMessage, rejectReset, sendMessage, sendReply, startRun, type ApiError } from '../api/client';
import type { TicketView } from './useTicket';

/** Everything that a person can do with a ticket. */
export type Decision =
  | { type: 'start'; ticketId: string; previousRunId: string | null }
  | { type: 'send'; messageId: string; body: string | null }
  | { type: 'rejectDraft'; messageId: string }
  | { type: 'reply'; ticketId: string; body: string }
  | { type: 'approveReset'; proposalId: string }
  | { type: 'rejectReset'; proposalId: string; note: string }
  | { type: 'closeExpired'; proposalId: string };

export interface Settled {
  decision: Decision;
  error: ApiError | null;
  /** When the answer or the error arrived. Only a state that was loaded after this can say what really happened. */
  at: number;
}

export interface Outcome {
  title: string;
  text: string;
  isProblem: boolean;
}

/**
 * Nobody reads this note, because the API refuses to decide on an expired proposal. It only counts if this computer's
 * clock is ahead and the proposal is still open. Then the agent reads it, so it is a safe instruction.
 */
export const EXPIRED_NOTE = 'The time to decide on this reset has run out. Do not propose a reset. Escalate the ticket.';

export function perform(decision: Decision): Promise<unknown> {
  switch (decision.type) {
    case 'start': return startRun(decision.ticketId);
    case 'send': return sendMessage(decision.messageId, decision.body);
    case 'rejectDraft': return rejectMessage(decision.messageId);
    case 'reply': return sendReply(decision.ticketId, decision.body);
    case 'approveReset': return approveReset(decision.proposalId);
    case 'rejectReset': return rejectReset(decision.proposalId, decision.note);
    case 'closeExpired': return rejectReset(decision.proposalId, EXPIRED_NOTE);
  }
}

export const pendingTexts: Record<Decision['type'], string> = {
  start: 'Starting',
  send: 'Sending',
  rejectDraft: 'Rejecting the draft',
  reply: 'Sending',
  approveReset: 'Resetting the tracker. This goes on even if you close the page.',
  rejectReset: 'Rejecting the reset. Then the agent goes on with the ticket.',
  closeExpired: 'Closing the proposal',
};

const failureTitles: Record<Decision['type'], string> = {
  start: 'The agent could not start.',
  send: 'Nothing was sent.',
  rejectDraft: 'The draft was not rejected.',
  reply: 'Nothing was sent.',
  approveReset: 'The reset was not approved.',
  rejectReset: 'The reset was not rejected.',
  closeExpired: 'The proposal was not closed.',
};

/** Without a proper answer, the server may still have done it. The API only answers 503 before it changes anything. */
const isUncertain = (error: ApiError) => error.status === null || (error.status >= 500 && error.status !== 503);

/** How long a lost approval may still be on its way before the screen says that it did not arrive. */
const ARRIVAL_TIME = 15_000;

/**
 * True while an approval without an answer could still arrive: the proposal looks open, and the last load was too early
 * to be sure. A reset is the one decision where "not arrived" must not be said too soon.
 */
export function mayStillArrive({ decision, error, at }: Settled, { run }: TicketView, loadedAt: number): boolean {
  return decision.type === 'approveReset' && error !== null && isUncertain(error)
    && run?.proposal?.id === decision.proposalId && run.proposal.status === 'Pending'
    && loadedAt < at + ARRIVAL_TIME;
}

export const describeCheck = (error: ApiError): Outcome => ({
  title: 'Checking whether your approval arrived.',
  text: `${describeError(error)} The ticket is being loaded again for about 15 seconds. Until then, nothing else can be decided.`,
  isProblem: false,
});

const describeError = (error: ApiError) =>
  error.status === null ? 'The connection was lost before the answer arrived.' : `The server reported an error (${error.status}).`;

/**
 * Describes the result of a decision from the state that was loaded after it, never from what was expected.
 * The view is null as long as that state could not be loaded.
 */
export function describeOutcome({ decision, error }: Settled, view: TicketView | null): Outcome {
  if (!view) {
    const reload = 'The ticket could not be loaded again, so this page shows an old state. It keeps trying to load the ticket.';
    if (!error) {
      return { title: 'Your decision was saved.', text: reload, isProblem: true };
    }

    return isUncertain(error)
      ? { title: 'It is not known whether your decision arrived.', text: `${describeError(error)} ${reload}`, isProblem: true }
      : { title: failureTitles[decision.type], text: `${error.message} ${reload}`, isProblem: true };
  }

  if (!error) {
    return { ...describeSuccess(decision, view), isProblem: false };
  }

  if (decision.type === 'closeExpired' && error.status === 409 && view.run?.proposal?.status === 'Expired') {
    // The expected answer: the API refuses the decision and escalates the ticket.
    return { ...describeSuccess(decision, view), isProblem: false };
  }

  if (!isUncertain(error)) {
    return { title: failureTitles[decision.type], text: error.message, isProblem: true };
  }

  const reason = describeError(error);
  if (wasCarriedOut(decision, view)) {
    const { title, text } = describeSuccess(decision, view);
    return { title, text: `${reason} The ticket was loaded again, and the decision did arrive. ${text}`, isProblem: false };
  }

  return {
    title: failureTitles[decision.type],
    text: `${reason} The ticket was loaded again, and it has not changed because of your decision. You can decide again.`,
    isProblem: true,
  };
}

/** Compares the loaded state with the decision. Another person could have decided differently at the same moment. */
function wasCarriedOut(decision: Decision, { ticket, run }: TicketView): boolean {
  const proposal = run?.proposal;
  switch (decision.type) {
    case 'start':
      // After a run that failed, the ticket is new again.
      return ticket.status !== 'New' || ticket.latestRunId !== decision.previousRunId;
    case 'send':
      return ticket.messages.some(m => m.id === decision.messageId && m.status === 'Sent'
        && (decision.body === null ? m.aiBody === null : m.body === decision.body));
    case 'rejectDraft':
      return ticket.messages.some(m => m.id === decision.messageId && m.status === 'Rejected');
    case 'reply':
      return ticket.messages.some(m => m.author === 'Agent' && m.body === decision.body);
    case 'approveReset':
      return proposal?.id === decision.proposalId && ['Executing', 'Succeeded', 'Failed', 'Unknown'].includes(proposal.status);
    case 'rejectReset':
      return proposal?.id === decision.proposalId && proposal.status === 'Rejected' && proposal.decisionNote === decision.note;
    case 'closeExpired':
      return proposal?.id === decision.proposalId && proposal.status !== 'Pending';
  }
}

function describeSuccess(decision: Decision, view: TicketView): { title: string; text: string } {
  const { ticket, run } = view;
  const proposal = run?.proposal;
  switch (decision.type) {
    case 'start':
      return { title: describeAgent(view), text: '' };
    case 'send': {
      const isQuestion = ticket.messages.some(m => m.id === decision.messageId && m.citations.length === 0);
      return isQuestion
        ? { title: 'Question sent.', text: 'The ticket now waits for the customer.' }
        : { title: 'Reply sent.', text: 'The ticket is resolved.' };
    }
    case 'rejectDraft':
      return { title: 'Draft rejected.', text: 'The ticket is handed to you. Write the reply yourself.' };
    case 'reply':
      return { title: 'Reply sent.', text: 'The ticket is resolved.' };
    case 'approveReset':
      switch (proposal?.status) {
        case 'Succeeded': return { title: `${proposal.deviceLabel} was reset.`, text: describeAgent(view) };
        case 'Failed': return { title: `${proposal.deviceLabel} was not reset.`, text: 'The ticket is handed to you. The reason is below.' };
        case 'Unknown': return {
          title: `It is not known whether ${proposal.deviceLabel} was reset.`,
          text: 'Check the tracker before anything else. The ticket is handed to you.',
        };
        default: return { title: `${proposal?.deviceLabel ?? 'The tracker'} is being reset.`, text: 'This page updates by itself.' };
      }
    case 'rejectReset':
    case 'closeExpired':
      if (proposal?.status === 'Expired') {
        return { title: 'Expired proposal closed.', text: 'The tracker was not reset. The ticket is handed to you.' };
      }

      return { title: 'Reset rejected.', text: `The tracker was not reset. ${describeAgent(view)}` };
  }
}

/** What the agent left behind. */
function describeAgent({ ticket, run }: TicketView): string {
  switch (ticket.status) {
    case 'New': return 'The agent stopped with an error.';
    case 'Processing': return 'The agent is working on the ticket.';
    case 'AwaitingApproval': return 'The agent asks for a reset.';
    case 'Escalated': return 'The agent handed the ticket to you.';
    default: return run?.outcome === 'Clarify' ? 'The agent wrote a question to the customer.' : 'The agent wrote a draft reply.';
  }
}
