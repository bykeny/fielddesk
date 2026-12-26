import { useMemo, type ReactNode } from 'react';
import { Link } from 'react-router';
import { ApiError, type Message, type TicketDetails } from '../api/client';
import { capitalize, formatDateTime } from '../format';
import { Notice } from '../Notice';
import { StatusLabel } from '../StatusLabel';
import { AgentSteps } from './AgentSteps';
import { ManualSection, sectionName } from './ManualSection';
import { MessageRecord, messageTitle } from './MessageRecord';
import { ResetRecord } from './ResetProposal';
import sheet from './Sheet.module.css';
import { StateSheet } from './StateSheet';
import { MarkedText, TermProvider } from './TermContext';
import { findTerms, type Term } from './terms';
import styles from './TicketPage.module.css';
import { deviceValues, Tracker } from './Tracker';
import { useStartRun, useTicket, type TicketView } from './useTicket';
import { Wires } from './Wires';

export function TicketPage({ id }: { id: string }) {
  const agent = useStartRun(id);
  const { data: view, error, isPending, refetch } = useTicket(id, agent.isPending);
  const message = view ? currentMessage(view.ticket) : null;
  const terms = useMemo(() => (view && message ? termsOf(view.ticket, message) : []), [view, message]);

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
  // If the connection was lost but the agent did start, the ticket itself already shows it.
  const startError = agent.error && (ticket.status === 'New' || (agent.error as ApiError).status === 409) ? agent.error : null;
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

      {(error || (startError && !agent.isPending)) && (
        <div className={styles.message}>
          {startError
            ? <Notice title="The agent could not start."><p>{startError.message}</p></Notice>
            : <Notice title="The ticket could not be updated. You may see an old state."><p>{error?.message}</p></Notice>}
        </div>
      )}

      {message && message.citations.length > 0
        ? <WiredBoard view={view} message={message} terms={terms} />
        : <PlainBoard view={view} message={message} isStarting={agent.isPending} />}

      {ticket.status === 'New' && (
        <div className={styles.actions}>
          <button className="main" disabled={agent.isPending} onClick={agent.start}>Run the agent</button>
          <span className="note" role="status">{agent.isPending ? 'Starting' : 'This can take a minute.'}</span>
        </div>
      )}
    </TermProvider>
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
function WiredBoard({ view: { ticket, run }, message, terms }: { view: TicketView; message: Message; terms: Term[] }) {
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
          <h2>{messageTitle(message)}</h2>
          <div className={sheet.sheet} data-part="sheet">
            <p className={sheet.letter}><MarkedText>{message.body}</MarkedText></p>
          </div>
          <Wires placeNames={placeNames} sectionCount={message.citations.length} />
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
function PlainBoard({ view, message, isStarting }: { view: TicketView; message: Message | null; isStarting: boolean }) {
  const { ticket, run } = view;
  // A new ticket has nothing to look back on, except the steps of a failed run.
  const showsPlan = ticket.status === 'New' && (!run || run.steps === 0);
  return (
    <div className={styles.board}>
      <Problem ticket={ticket} />
      <div className={styles.middle}>
        <div className={styles.sheetArea}>
          <StateSheet view={view} message={message} isStarting={isStarting} />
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
