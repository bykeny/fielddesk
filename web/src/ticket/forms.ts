import type { TicketView } from './useTicket';

/** Everything that a person has filled in on this page and not sent yet. */
export interface Forms {
  /** The edited draft. Null while it is not being edited. */
  draft: string | null;
  /** The reply to an escalated ticket. */
  reply: string;
  /** What the person confirmed that the customer accepts to lose. See consentKey. */
  consentFor: string | null;
  isRejectingReset: boolean;
  note: string;
}

export const emptyForms: Forms = { draft: null, reply: '', consentFor: null, isRejectingReset: false, note: '' };

export type ChangeForms = (change: Partial<Forms>) => void;

export interface UnsentText {
  /** The field that holds the text. */
  field: 'draft' | 'reply' | 'note';
  text: string;
  /** False if another decision took away the field in which the text was written. */
  hasField: boolean;
}

/**
 * The typed texts that the ticket does not contain. This looks at the loaded ticket and not at the result of a request,
 * so a text is neither lost after a refusal nor offered again after a lost connection.
 */
export function findUnsentTexts({ draft, reply, isRejectingReset, note }: Forms, { ticket, run }: TicketView): UnsentText[] {
  const unsent: UnsentText[] = [];
  if (draft !== null && !ticket.messages.some(m => m.author === 'Ai' && (m.body === draft || m.aiBody === draft))) {
    unsent.push({ field: 'draft', text: draft, hasField: ticket.status === 'DraftReady' });
  }

  if (reply.trim() !== '' && !ticket.messages.some(m => m.author === 'Agent' && m.body === reply)) {
    unsent.push({ field: 'reply', text: reply, hasField: ticket.status === 'Escalated' });
  }

  if (isRejectingReset && note.trim() !== '' && run?.proposal?.decisionNote !== note) {
    unsent.push({ field: 'note', text: note, hasField: ticket.status === 'AwaitingApproval' });
  }

  return unsent;
}
