import type { AgentRun, ToolCall } from '../api/client';
import { explainRefusal } from './refusals';
import styles from './AgentSteps.module.css';

/** Plain words for a tool call: what was done, and what was tried if the call was refused. */
function describe(call: ToolCall): [done: string, tried: string] {
  // The model chose the arguments, so nothing about them is certain.
  const query = (call.arguments as Record<string, unknown> | null)?.query;
  const search = typeof query === 'string' ? ` for “${query}”` : '';
  switch (call.name) {
    case 'GetDeviceStatus': return ['Checked the tracker', 'Tried to check the tracker'];
    case 'SearchManuals': return [`Searched the manual${search}`, `Tried to search the manual${search}`];
    case 'SubmitDraft': return ['Wrote a draft reply', 'Tried to save a draft reply'];
    case 'AskCustomer': return ['Wrote a question to the customer', 'Tried to save a question to the customer'];
    case 'ResetDevice': return ['Asked for permission to reset the tracker', 'Tried to ask for a reset of the tracker'];
    case 'Escalate': return ['Handed the ticket to a person', 'Tried to hand the ticket to a person'];
    default: return ['Took an unknown step', 'Tried an unknown step'];
  }
}

export function AgentSteps({ run, hasDevice }: { run: AgentRun; hasDevice: boolean }) {
  return (
    <section className={styles.steps}>
      <h2>{run.finishedAt || run.status === 'AwaitingApproval' ? 'What the agent did' : 'What the agent has done so far'}</h2>
      <ol>
        {/* Every run starts with this, but it is not a tool call. Without a tracker the search may be skipped. */}
        {run.steps > 0 && <li>{hasDevice ? 'Read the ticket and searched the manual for it' : 'Read the ticket'}</li>}
        {run.toolCalls.map((call, i) => {
          const [done, tried] = describe(call);
          return call.error === null
            ? <li key={i}>{done}</li>
            : (
              <li key={i}>
                {tried}. <strong>Refused.</strong> {explainRefusal(call, hasDevice)}
                <details className={styles.technical}>
                  <summary>Technical reason</summary>
                  <p>{call.error}</p>
                </details>
              </li>
            );
        })}
      </ol>
      {run.steps === 0 && <p>{run.finishedAt ? 'It stopped before the first step.' : 'It is reading the ticket.'}</p>}
    </section>
  );
}
