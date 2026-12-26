import { Link, Outlet, useParams, type RouteObject } from 'react-router';
import styles from './App.module.css';
import { InboxPage } from './inbox/InboxPage';
import { TicketPage } from './ticket/TicketPage';

export const routes: RouteObject[] = [{
  element: <Layout />,
  children: [
    { path: '/', element: <InboxPage /> },
    { path: '/inbox/:ticketId', element: <TicketRoute /> },
    { path: '*', element: <p className={styles.unknown}>There is no page at this address. <Link to="/">Open the inbox</Link></p> },
  ],
}];

function Layout() {
  return (
    <>
      <header className={styles.bar}>
        <strong>FieldDesk</strong>
        <Link to="/">Inbox</Link>
      </header>
      <main>
        <Outlet />
      </main>
    </>
  );
}

/** The key gives each ticket its own page state, such as an edited draft. */
function TicketRoute() {
  const { ticketId } = useParams<'ticketId'>();
  return <TicketPage key={ticketId} id={ticketId!} />;
}
