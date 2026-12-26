import '@testing-library/jest-dom/vitest';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { delay, http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { MemoryRouter } from 'react-router';
import { afterAll, afterEach, beforeAll, expect, it } from 'vitest';
import type { AgentRun, TicketDetails } from '../api/client';
import { TicketPage } from './TicketPage';

const ticket: TicketDetails = {
  id: 't1', subject: 'Van 3 <b>offline</b>', customerEmail: 'marta@northline.example', status: 'New', category: null,
  urgency: null, createdAt: '2026-12-21T06:59:00Z', latestRunId: null, device: null,
  messages: [{
    id: 'm1', author: 'Customer', status: 'Received', body: 'It shows E-204.', aiBody: null,
    createdAt: '2026-12-21T06:59:00Z', decidedBy: null, decidedAt: null, citations: [],
  }],
};
const escalatedRun: AgentRun = {
  id: 'r1', ticketId: 't1', status: 'Escalated', outcome: 'Escalate', category: 'other', urgency: 'normal', steps: 1,
  inputTokens: 1, outputTokens: 1, startedAt: '2026-12-21T07:00:00Z', finishedAt: '2026-12-21T07:01:00Z',
  toolCalls: [{ name: 'Escalate', arguments: null, error: null }], draft: null,
  escalationReason: 'Not in the manual.', proposal: null, error: null,
};

const server = setupServer();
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

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: 0 } } });
  render(
    <QueryClientProvider client={client}>
      <MemoryRouter><TicketPage id="t1" /></MemoryRouter>
    </QueryClientProvider>,
  );
}

it('starts the agent once on a double click, and then shows the result', async () => {
  let current = ticket;
  let requests = 0;
  server.use(
    http.get('*/tickets/t1', () => HttpResponse.json(current)),
    http.get('*/agent-runs/r1', () => HttpResponse.json(escalatedRun)),
    http.post('*/tickets/t1/agent-runs', async () => {
      requests++;
      await delay(50);
      current = { ...ticket, status: 'Escalated', latestRunId: 'r1' };
      return HttpResponse.json(escalatedRun, { status: 201 });
    }),
  );
  show();

  // Directly after each other, before the button can be disabled.
  const button = await screen.findByRole('button', { name: 'Run the agent' });
  fireEvent.click(button);
  fireEvent.click(button);

  expect(await screen.findByText('Not in the manual.')).toBeVisible();
  expect(requests).toBe(1);
  expect(screen.queryByRole('button', { name: 'Run the agent' })).not.toBeInTheDocument();
});

it('shows why the agent could not start, and can try again', async () => {
  server.use(
    http.get('*/tickets/t1', () => HttpResponse.json(ticket)),
    http.post('*/tickets/t1/agent-runs', () =>
      HttpResponse.json({ detail: 'The agent needs a Gemini API key.' }, { status: 503 })),
  );
  show();

  await userEvent.click(await screen.findByRole('button', { name: 'Run the agent' }));

  expect(await screen.findByRole('alert')).toHaveTextContent('The agent needs a Gemini API key.');
  expect(screen.getByRole('button', { name: 'Run the agent' })).toBeEnabled();
});
