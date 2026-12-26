import '@testing-library/jest-dom/vitest';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, render } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { afterAll, afterEach, beforeAll } from 'vitest';
import type { AgentRun, Message, Proposal, TicketDetails } from '../api/client';
import { TicketPage } from './TicketPage';

// jsdom has no layout, so it lacks what the wires use to measure it. The wires themselves are checked in a browser.
globalThis.ResizeObserver ??= class {
  observe() {}
  unobserve() {}
  disconnect() {}
};
Object.defineProperty(document, 'fonts', { value: { ready: Promise.resolve() } });

/** Only for tests: a mocked API and the ticket page on top of it. */
export const server = setupServer();

export function useFakeApi() {
  // Node's fetch needs a full address. In the browser, the paths are relative to the page.
  const originalFetch = globalThis.fetch;
  beforeAll(() => {
    server.listen({ onUnhandledFrame: 'error' });
    const mocked = globalThis.fetch;
    globalThis.fetch = (input, init) => mocked(new URL(String(input), location.href), init);
  });
  afterEach(() => {
    cleanup();
    server.resetHandlers();
  });
  afterAll(() => {
    server.close();
    globalThis.fetch = originalFetch;
  });
}

export function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: 0 } } });
  const router = createMemoryRouter([
    { path: '/', element: <p>The inbox</p> },
    { path: '/inbox/t1', element: <TicketPage id="t1" /> },
  ], { initialEntries: ['/inbox/t1'] });
  render(<QueryClientProvider client={client}><RouterProvider router={router} /></QueryClientProvider>);
  return router;
}

/** Two clicks before React can render again. With two calls of fireEvent, the second one could find a disabled button. */
export const doubleClick = (button: HTMLElement) => act(() => {
  button.click();
  button.click();
});

export interface State {
  ticket: TicketDetails;
  run: AgentRun | null;
}

type Answer = (state: State) => Response | Promise<Response>;

/** Serves a state, records every change that is requested, and lets the test answer it. */
export function serve(state: State, answer: Answer = () => HttpResponse.json({ detail: 'Not expected.' }, { status: 500 })) {
  const posts: { path: string; body: string }[] = [];
  server.use(
    http.get('*/tickets/t1', () => HttpResponse.json(state.ticket)),
    http.get('*/agent-runs/r1', () => HttpResponse.json(state.run)),
    http.post('*', async ({ request }) => {
      posts.push({ path: new URL(request.url).pathname, body: await request.text() });
      return answer(state);
    }),
  );
  return posts;
}

const customerMessage: Message = {
  id: 'm1', author: 'Customer', status: 'Received', body: 'It shows E-512.', aiBody: null,
  createdAt: '2026-12-21T06:59:00Z', decidedBy: null, decidedAt: null, citations: [],
};

export const draft: Message = {
  id: 'm2', author: 'Ai', status: 'Draft', body: 'Restart the tracker.', aiBody: null,
  createdAt: '2026-12-21T07:01:00Z', decidedBy: null, decidedAt: null,
  citations: [{ sourceKey: 'trackpro-x2/manual#restart', heading: 'Restart', quotedText: 'Restart: remove the fuse.' }],
};

export const question: Message = { ...draft, body: 'Which vehicle is it?', citations: [] };

export const proposal: Proposal = {
  id: 'p1', toolName: 'ResetDevice', reason: 'The upload queue is stuck.', status: 'Pending', expiresAt: '2099-01-01T00:00:00Z',
  deviceSerial: 'TPX2-00345', deviceLabel: 'Truck 9', unsentRecords: 2610,
  rules: [
    { sentence: 'The last error is E-512', isMet: true, actual: 'E-512' },
    { sentence: 'At least 2 syncs have failed', isMet: true, actual: '2' },
  ],
  decidedBy: null, decidedAt: null, decisionNote: null, result: null,
};

/** A ticket with a run, in any status. */
export function makeState(
  status: TicketDetails['status'], { message, proposal: reset }: { message?: Message; proposal?: Proposal } = {},
): State {
  const hasRun = status !== 'New';
  return {
    ticket: {
      id: 't1', subject: 'Truck 9', customerEmail: 'marta@northline.example', status, category: null, urgency: null,
      createdAt: '2026-12-21T06:59:00Z', latestRunId: hasRun ? 'r1' : null, device: null,
      messages: message ? [customerMessage, message] : [customerMessage],
    },
    run: hasRun ? {
      id: 'r1', ticketId: 't1', status: 'Completed', outcome: null, category: null, urgency: null, steps: 1,
      inputTokens: 1, outputTokens: 1, startedAt: '2026-12-21T07:00:00Z', finishedAt: null, toolCalls: [], draft: null,
      escalationReason: status === 'Escalated' ? 'Not in the manual.' : null, proposal: reset ?? null, error: null,
    } : null,
  };
}

/** Changes the state as the API does when a message was sent. */
export function markSent(state: State, body: string, status: TicketDetails['status'] = 'Resolved') {
  const messages = state.ticket.messages.map(m => (m.id !== 'm2' ? m : {
    ...m, status: 'Sent' as const, body, aiBody: body === m.body ? null : m.body, decidedBy: 'Support agent', decidedAt: '2026-12-21T07:05:00Z',
  }));
  state.ticket = { ...state.ticket, status, messages };
}
