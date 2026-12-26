import { useMemo, useState, type ReactNode } from 'react';
import { Link } from 'react-router';
import { ApiError, type Message, type TicketDetails } from '../api/client';
import { capitalize, formatDateTime } from '../format';
import { Notice } from '../Notice';
import { StatusLabel } from '../StatusLabel';
import { Text } from '../Text';
import { useNow } from '../useNow';
import { ActionBar } from './ActionBar';
import { AgentSteps } from './AgentSteps';
import { describeCheck, describeOutcome, mayStillArrive } from './decisions';
import { emptyForms, findUnsentTexts, type ChangeForms, type Forms, type UnsentText } from './forms';
import { ManualSection, sectionName } from './ManualSection';
import { isQuestion, MessageRecord, messageTitle } from './MessageRecord';
import { OutcomeNotice } from './OutcomeNotice';
import { ResetRecord, ResetRequest } from './ResetProposal';
import sheet from './Sheet.module.css';
import { StateSheet } from './StateSheet';
import { MarkedText, TermProvider } from './TermContext';
import { findTerms, type Term } from './terms';
import { TEXT_LENGTH, TextField } from './TextField';
import styles from './TicketPage.module.css';
import { deviceValues, Tracker } from './Tracker';
import { useLeaveGuard } from './useLeaveGuard';
import { useDecisions, useTicket, type TicketView } from './useTicket';
import { Wires } from './Wires';

export function TicketPage({ id }: { id: string }) {
  const [forms, setForms] = useState<Forms>(emptyForms);
  const change: ChangeForms = part => setForms(current => ({ ...current, ...part }));
  const { decide, pending, settled } = useDecisions(id, decision => {
    // A new approval needs a new confirmation.
    if (decision.type === 'approveReset') {
      change({ consentFor: null });
    }
  });
  const { data: view, dataUpdatedAt, error, isPending, refetch } = useTicket(id, pending !== null, settled);
  const now = useNow();
  const unsent = view ? findUnsentTexts(forms, view) : [];
  useLeaveGuard(unsent.length > 0);
  const message = view ? currentMessage(view.ticket) : null;
  const isEditing = message?.status === 'Draft' && forms.draft !== null;
  // The wires belong to the AI's text, so they are hidden while a person changes it.
  const terms = useMemo(
    () => (view && message && !isEditing ? termsOf(view.ticket, message) : []), [view, message, isEditing]);

  if (isPending) {
    return <p className={styles.message} role="status">Loading the ticket</p>;
  }

  if (!view) {
    return (
      <div className={styles.message}>
        {error instanceof ApiError && error.status === 404
          ? <Notice title="This ticket does not exist."><Link to="/">Open the inbox</Link></Notice>
          : (
            <Notice title="The ticket could not be loaded.">
              <p>{error?.message}</p>
              <button onClick={() => void refetch()}>Load again</button>
            </Notice>
          )}
      </div>
    );
  }

  const { ticket } = view;
  // Only a state that was loaded after the decision can say what really happened.
  const isCurrent = !settled || dataUpdatedAt >= settled.at;
  const isChecking = isCurrent && settled !== null && mayStillArrive(settled, view, dataUpdatedAt);
  const outcome = settled && (isChecking && settled.error
    ? describeCheck(settled.error)
    : describeOutcome(settled, isCurrent ? view : null));
  const form = (
    <TicketForm
      view={view} message={message} now={now} forms={forms} onChange={change} disabled={pending !== null || isChecking}
    />
  );
  return (
    <TermProvider terms={terms}>
      <title>{`${ticket.subject}, FieldDesk`}</title>
      <div className={styles.head}>
        <h1><MarkedText>{ticket.subject}</MarkedText></h1>
        <div className={styles.facts}>
          <span>{ticket.customerEmail}</span>
          <span>Received {formatDateTime(ticket.createdAt)}</span>
          {ticket.urgency && <span>{capitalize(ticket.urgency)} urgency</span>}
        </div>
        <div className={styles.status}><StatusLabel status={ticket.status} /></div>
      </div>

      {outcome && (
        <div className={styles.message}>
          {/* The key moves the focus to the result again when the real state is known. */}
          <OutcomeNotice key={`${isCurrent} ${isChecking}`} title={outcome.title} isProblem={outcome.isProblem}>
            {outcome.text && <p>{outcome.text}</p>}
            {!isCurrent && <button onClick={() => void refetch()}>Load now</button>}
          </OutcomeNotice>
        </div>
      )}
      {error && isCurrent && (
        <div className={styles.message}>
          <Notice title="The ticket could not be updated. You may see an old state."><p>{error.message}</p></Notice>
        </div>
      )}
      {!pending && unsent.filter(text => !text.hasField).map(text => (
        <LeftoverText
          key={text.field}
          unsent={text}
          onDiscard={() => {
            if (window.confirm('Discard this text? There is no other copy of it.')) {
              change({ [text.field]: emptyForms[text.field] });
            }
          }}
        />
      ))}

      {message && message.citations.length > 0
        ? <WiredBoard view={view} message={message} terms={terms} editor={isEditing ? form : null} />
        : <PlainBoard view={view} message={message} isStarting={pending?.type === 'start'} form={form} isEditing={isEditing} />}

      <ActionBar
        view={view} message={message} now={now} forms={forms} onChange={change}
        decide={decide} pending={pending} canDecide={isCurrent && !isChecking}
      />
    </TermProvider>
  );
}

interface FormProps {
  view: TicketView;
  message: Message | null;
  now: number;
  forms: Forms;
  onChange: ChangeForms;
  disabled: boolean;
}

/** What a person fills in before the decision. The buttons are in the bar at the bottom. */
function TicketForm({ view: { ticket, run }, message, now, forms, onChange, disabled }: FormProps) {
  if (ticket.status === 'AwaitingApproval') {
    return run?.proposal
      ? <ResetRequest proposal={run.proposal} now={now} forms={forms} onChange={onChange} disabled={disabled} />
      : <p>The request could not be found. Load the page again.</p>;
  }

  if (ticket.status === 'Escalated') {
    return (
      <TextField
        label="Your reply to the customer"
        value={forms.reply}
        onChange={reply => onChange({ reply })}
        maxLength={TEXT_LENGTH}
        disabled={disabled}
      />
    );
  }

  return message && (
    <TextField
      label={isQuestion(message) ? 'Edit the draft question' : 'Edit the draft reply'}
      value={forms.draft ?? message.body}
      onChange={draft => onChange({ draft })}
      maxLength={TEXT_LENGTH}
      disabled={disabled}
      autoFocus
      hint={message.citations.length > 0 && 'The connections to the sources belong to the AI’s text. They are hidden while you edit.'}
    />
  );
}

/** A text whose field is gone, because somebody else decided first. It stays here to be copied. */
function LeftoverText({ unsent, onDiscard }: { unsent: UnsentText; onDiscard: () => void }) {
  return (
    <section className={styles.message}>
      <h2>Your text, which was not sent</h2>
      <p className={`${sheet.earlier} ${styles.leftover}`}><Text>{unsent.text}</Text></p>
      <button className={styles.discard} onClick={onDiscard}>Discard this text</button>
    </section>
  );
}

/** The latest message to the customer. An escalated ticket has none: its rejected draft is no longer the answer. */
function currentMessage(ticket: TicketDetails): Message | null {
  return ticket.messages.findLast(m => m.status === 'Draft' || m.status === 'Sent') ?? null;
}

function termsOf(ticket: TicketDetails, message: Message): Term[] {
  if (message.citations.length === 0) {
    return [];
  }

  return findTerms(message.body, ticket.device?.label ?? null, [
    ...message.citations.map((c, i) => ({ place: `s${i}`, text: `${sectionName(c)}\n${c.quotedText}` })),
    { place: 'ticket', text: `${ticket.subject}\n${customerText(ticket)}` },
    ...(ticket.device
      ? [{ place: 'device', text: [ticket.device.label, ...deviceValues(ticket.device).map(([, value]) => value)].join('\n') }]
      : []),
  ]);
}

const customerText = (ticket: TicketDetails) =>
  ticket.messages.filter(m => m.author === 'Customer').map(m => m.body).join('\n\n');

function Problem({ ticket }: { ticket: TicketDetails }) {
  return (
    <div className={styles.problem} data-part="problem">
      <section data-place="ticket" className={styles.customer}>
        <h2>Customer’s message</h2>
        <p><MarkedText>{customerText(ticket)}</MarkedText></p>
      </section>
      <div className={styles.tracker}><Tracker device={ticket.device} /></div>
    </div>
  );
}

/** A message with sources: problem, draft and manual, joined by wires. */
function WiredBoard({ view: { ticket, run }, message, terms, editor }: {
  view: TicketView; message: Message; terms: Term[]; editor: ReactNode;
}) {
  const missing = terms.filter(term => term.places.length === 0);
  const placeNames = {
    ticket: 'Customer’s message',
    device: 'Tracker values',
    ...Object.fromEntries(message.citations.map((c, i) => [`s${i}`, sectionName(c)])),
  };
  return (
    <div className={`${styles.board} ${styles.wired}`} data-part="board">
      <Problem ticket={ticket} />
      <div className={styles.middle}>
        <div className={styles.sheetArea}>
          {editor ?? (
            <>
              <h2>{messageTitle(message)}</h2>
              <div className={sheet.sheet} data-part="sheet">
                <p className={sheet.letter}><MarkedText>{message.body}</MarkedText></p>
              </div>
              <Wires placeNames={placeNames} sectionCount={message.citations.length} />
            </>
          )}
          <div className={sheet.below}>
            {missing.length > 0 && <p>Not found in the sources: <Listed>{missing.map(term => term.text)}</Listed></p>}
            {terms.length > missing.length && (
              <p className="note">Connected terms appear in both places. That does not prove the reply is right.</p>
            )}
            <MessageRecord message={message} />
            {run?.proposal && <ResetRecord proposal={run.proposal} />}
          </div>
        </div>
        {run && <div className={styles.steps}><AgentSteps run={run} hasDevice={ticket.device !== null} /></div>}
      </div>
      <div className={styles.manual} data-part="manual">
        <h2>Manual sections cited by the {message.status === 'Draft' ? 'draft' : 'reply'}</h2>
        {message.citations.map((citation, i) => <ManualSection key={i} citation={citation} place={`s${i}`} />)}
      </div>
    </div>
  );
}

function Listed({ children }: { children: string[] }): ReactNode {
  return children.map((text, i) => <span key={text}>{i > 0 && ', '}<span className="nowrap">{text}</span></span>);
}

/** Every other state. The columns are the same, so nothing jumps when the status changes. */
function PlainBoard({ view, message, isStarting, form, isEditing }: {
  view: TicketView; message: Message | null; isStarting: boolean; form: ReactNode; isEditing: boolean;
}) {
  const { ticket, run } = view;
  // A new ticket has nothing to look back on, except the steps of a failed run.
  const showsPlan = ticket.status === 'New' && (!run || run.steps === 0);
  return (
    <div className={styles.board}>
      <Problem ticket={ticket} />
      <div className={styles.middle}>
        <div className={styles.sheetArea}>
          <StateSheet view={view} message={message} isStarting={isStarting} form={form} isEditing={isEditing} />
        </div>
      </div>
      <div className={`${styles.side} ${styles.steps}`}>
        {showsPlan || !run ? <Plan hasDevice={ticket.device !== null} /> : <AgentSteps run={run} hasDevice={ticket.device !== null} />}
      </div>
    </div>
  );
}

function Plan({ hasDevice }: { hasDevice: boolean }) {
  return (
    <section>
      <h2>What the agent will do</h2>
      <ol className={styles.plan}>
        <li>Read the ticket</li>
        {hasDevice && <li>Check the tracker if the answer depends on it</li>}
        <li>{hasDevice ? 'Search the manual' : 'Search the manual, if the message names the model'}</li>
        <li>Leave the decision to you</li>
      </ol>
    </section>
  );
}
