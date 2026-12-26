import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { Link, useSearchParams } from 'react-router';
import { getTickets, type TicketListItem, type TicketStatus } from '../api/client';
import { capitalize, formatAge, formatDateTime } from '../format';
import { Notice } from '../Notice';
import { allStatuses, statusNames, waitsForPerson } from '../status';
import { StatusLabel } from '../StatusLabel';
import styles from './InboxPage.module.css';

/** The filter and the page are in the URL, so a view can be reloaded, bookmarked and shared. */
function inboxUrl(status: TicketStatus | null, page = 1): string {
  const query = new URLSearchParams();
  if (status) {
    query.set('status', status);
  }

  if (page > 1) {
    query.set('page', String(page));
  }

  return query.size > 0 ? `/?${query}` : '/';
}

export function InboxPage() {
  const [query] = useSearchParams();
  // Anything else in the URL means "all tickets" and "page 1".
  const status = allStatuses.find(s => s === query.get('status')) ?? null;
  const page = /^[1-9]\d{0,5}$/.test(query.get('page') ?? '') ? Number(query.get('page')) : 1;
  const tickets = useQuery({
    queryKey: ['tickets', status, page],
    queryFn: () => getTickets(status, page),
    // Keep the old rows on the screen while the next page loads.
    placeholderData: keepPreviousData,
    refetchInterval: q => (q.state.data?.items.some(t => t.status === 'Processing') ? 3000 : false),
  });

  return (
    <div className={styles.inbox}>
      <title>Inbox, FieldDesk</title>
      <h1>Inbox</h1>
      <nav className={styles.filter} aria-label="Filter by status">
        {[null, ...allStatuses].map(s => (
          <Link key={s ?? 'all'} to={inboxUrl(s)} aria-current={s === status ? 'page' : undefined}>
            {s ? statusNames[s] : 'All'}
          </Link>
        ))}
      </nav>

      {tickets.isError && (
        <Notice title={tickets.data ? 'The list could not be updated.' : 'The tickets could not be loaded.'}>
          <p>{tickets.error.message}</p>
          <button onClick={() => void tickets.refetch()}>Load again</button>
        </Notice>
      )}
      {tickets.isPending && <p role="status">Loading tickets</p>}
      {tickets.data && (
        <TicketTable
          tickets={tickets.data.items}
          status={status}
          page={page}
          pageCount={Math.max(1, Math.ceil(tickets.data.totalCount / tickets.data.pageSize))}
          totalCount={tickets.data.totalCount}
        />
      )}
    </div>
  );
}

interface TableProps {
  tickets: TicketListItem[];
  status: TicketStatus | null;
  page: number;
  pageCount: number;
  totalCount: number;
}

function TicketTable({ tickets, status, page, pageCount, totalCount }: TableProps) {
  if (totalCount === 0) {
    return status
      ? <p>No ticket has the status “{statusNames[status]}”. <Link to="/">Show all tickets</Link></p>
      : <p>There are no tickets yet. Load the sample tickets with the seed command from the README.</p>;
  }

  if (tickets.length === 0) {
    return <p>This page is empty. <Link to={inboxUrl(status)}>Go to the first page</Link></p>;
  }

  const now = Date.now();
  return (
    <>
      {/* The roles keep it a table for screen readers when the phone layout changes the display of its rows. */}
      <table className={styles.table} role="table">
        <thead role="rowgroup">
          <tr role="row">
            {['Status', 'Subject', 'Vehicle', 'Customer', 'Urgency', 'Age'].map(name => (
              <th key={name} role="columnheader" scope="col">{name}</th>
            ))}
          </tr>
        </thead>
        <tbody role="rowgroup">
          {tickets.map(ticket => (
            <tr key={ticket.id} role="row" className={waitsForPerson(ticket.status) ? styles.waiting : undefined}>
              <td role="cell" className={styles.status}><StatusLabel status={ticket.status} /></td>
              <td role="cell" className={styles.subject}><Link to={`/inbox/${ticket.id}`}>{ticket.subject}</Link></td>
              <td role="cell" className={styles.short}>
                {ticket.deviceLabel ?? <span className={styles.none}><span className={styles.phone}>Vehicle: </span>Not known</span>}
              </td>
              <td role="cell" className={styles.customer}>{ticket.customerEmail}</td>
              <td role="cell" className={styles.short}>
                {ticket.urgency
                  ? <>{capitalize(ticket.urgency)}<span className={styles.phone}> urgency</span></>
                  : <span className={styles.none}><span className={styles.phone}>Urgency: </span>Not set</span>}
              </td>
              <td role="cell" className={styles.short}>
                <time dateTime={ticket.createdAt} title={formatDateTime(ticket.createdAt)}>{formatAge(ticket.createdAt, now)}</time>
                <span className={styles.phone}> old</span>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      <div className={styles.paging}>
        <span>{totalCount} {totalCount === 1 ? 'ticket' : 'tickets'}, page {page} of {pageCount}</span>
        {page > 1 && <Link to={inboxUrl(status, page - 1)}>Previous page</Link>}
        {page < pageCount && <Link to={inboxUrl(status, page + 1)}>Next page</Link>}
      </div>
    </>
  );
}
