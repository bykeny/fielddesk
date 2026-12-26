import type { Message } from '../api/client';
import { formatDateTime } from '../format';
import { Text } from '../Text';
import { sectionName } from './ManualSection';
import styles from './Sheet.module.css';

/** Only the agent's questions have no sources, because it must cite at least one section in an answer. */
export const isQuestion = (message: Message) => message.author === 'Ai' && message.citations.length === 0;

export function messageTitle(message: Message): string {
  const name = isQuestion(message) ? 'question' : 'reply';
  switch (message.status) {
    case 'Draft': return isQuestion(message) ? 'Draft question to the customer' : 'Draft reply';
    case 'Rejected': return `Rejected draft ${name}`;
    default: return name === 'question' ? 'Question sent' : 'Reply sent';
  }
}

/** Who decided on a message, when, and what the AI had written if a person changed it. */
export function MessageRecord({ message }: { message: Message }) {
  if (!message.decidedAt) {
    return null;
  }

  const verb = message.status === 'Rejected' ? 'Rejected' : message.author === 'Agent' ? 'Written and sent' : 'Sent';
  return (
    <>
      <p className="note">
        {verb} by {message.decidedBy}, {formatDateTime(message.decidedAt)}.
        {message.author === 'Ai' && message.status === 'Sent' && (message.aiBody === null
          ? ' The text is as the AI wrote it.'
          : ' The AI’s text was edited before.')}
        {message.status === 'Sent' && ' Sending is simulated, no email left FieldDesk.'}
      </p>
      {message.aiBody !== null && (
        <section className={styles.record}>
          <h2>The AI’s original text</h2>
          <p className={styles.earlier}><Text>{message.aiBody}</Text></p>
        </section>
      )}
    </>
  );
}

/** A draft that is no longer the answer, for the person who took over. */
export function RejectedDraft({ message }: { message: Message }) {
  return (
    <section className={styles.record}>
      <h2>{messageTitle(message)}</h2>
      <p className={styles.earlier}><Text>{message.body}</Text></p>
      {message.citations.length > 0 && <p className="note">It cited: {message.citations.map(sectionName).join(', ')}.</p>}
      <MessageRecord message={message} />
    </section>
  );
}
