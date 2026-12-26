import { Link, Route, Routes, useParams } from 'react-router';
import styles from './App.module.css';
import { InboxPage } from './inbox/InboxPage';
import { TicketPage } from './ticket/TicketPage';

export function App() {
  return (
    <>
      <header className={styles.bar}>
        <strong>FieldDesk</strong>
        <Link to="/">Inbox</Link>
      </header>
      <main>
        <Routes>
          <Route path="/" element={<InboxPage />} />
          <Route path="/inbox/:ticketId" element={<TicketRoute />} />
          <Route path="*" element={<p className={styles.unknown}>There is no page at this address. <Link to="/">Open the inbox</Link></p>} />
        </Routes>
      </main>
    </>
  );
}

/** The key gives each ticket its own page state, such as the selected term. */
function TicketRoute() {
  const { ticketId } = useParams<'ticketId'>();
  return <TicketPage key={ticketId} id={ticketId!} />;
}
