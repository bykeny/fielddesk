import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { delay, http, HttpResponse } from 'msw';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { EXPIRED_NOTE } from './decisions';
import { doubleClick, draft, makeState, markSent, proposal, question, serve, server, show, useFakeApi, type State } from './fakeApi';

useFakeApi();
afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
});

const button = (name: string | RegExp) => screen.findByRole('button', { name });
// A number and its unit are joined by a non-breaking space.
const APPROVE = 'Reset Truck 9 and delete 2,610\u00a0records';
const CONSENT = 'The customer accepted losing 2,610\u00a0records';
const refuse = (status: number, detail: string) => () => HttpResponse.json({ detail }, { status });
const setProposal = (state: State, change: Partial<typeof proposal>) => {
  state.run = { ...state.run!, proposal: { ...state.run!.proposal!, ...change } };
};

describe('every status shows the right actions, and only those', () => {
  const sent = { ...draft, status: 'Sent' as const, decidedBy: 'Support agent', decidedAt: '2026-12-21T07:05:00Z' };
  it.each([
    ['New', makeState('New'), ['Run the agent']],
    ['Processing', makeState('Processing'), []],
    ['DraftReady with a reply', makeState('DraftReady', { message: draft }), ['Send reply', 'Edit', 'Reject draft']],
    ['DraftReady with a question', makeState('DraftReady', { message: question }), ['Send question', 'Edit', 'Reject draft']],
    ['AwaitingApproval', makeState('AwaitingApproval', { proposal }), [APPROVE, 'Reject with a note']],
    ['AwaitingApproval, expired', makeState('AwaitingApproval', { proposal: { ...proposal, expiresAt: '2020-01-01T00:00:00Z' } }), ['Close expired proposal']],
    ['AwaitingApproval, during the reset', makeState('AwaitingApproval', { proposal: { ...proposal, status: 'Executing', rules: [] } }), []],
    ['Escalated', makeState('Escalated'), ['Send reply']],
    ['AwaitingCustomer', makeState('AwaitingCustomer', { message: { ...sent, citations: [] } }), []],
    ['Resolved', makeState('Resolved', { message: sent }), []],
  ])('%s', async (_, state, names) => {
    serve(state);
    show();

    await screen.findByRole('heading', { name: 'Truck 9', level: 1 });
    expect(screen.queryAllByRole('button').map(b => b.textContent)).toEqual(names);
    expect(screen.queryAllByRole('textbox')).toHaveLength(state.ticket.status === 'Escalated' ? 1 : 0);
  });
});

describe('a reset', () => {
  it('cannot be approved without the checkbox, and a double click approves it once', async () => {
    const posts = serve(makeState('AwaitingApproval', { proposal }), async state => {
      await delay(50);
      setProposal(state, { status: 'Succeeded', rules: [], result: 'Reset done. 2610 unsent records were deleted.' });
      state.ticket = { ...state.ticket, status: 'DraftReady', messages: [...state.ticket.messages, draft] };
      return HttpResponse.json(state.run);
    });
    show();

    const approve = await button(APPROVE);
    const consent = screen.getByRole('checkbox', { name: CONSENT });
    expect(consent).not.toBeChecked();
    expect(approve).toBeDisabled();
    fireEvent.click(approve);
    expect(posts).toEqual([]);

    await userEvent.click(consent);
    doubleClick(approve);

    const result = await screen.findByText('Truck 9 was reset.');
    expect(result.parentElement).toHaveFocus();
    expect(result.parentElement).toHaveAttribute('role', 'status');
    expect(posts).toEqual([{ path: '/proposed-actions/p1/approve', body: '{"customerAcceptedDataLoss":true}' }]);
  });

  it('that is not possible any more shows why, and offers no approval', async () => {
    const rules = [proposal.rules[0]!, { sentence: 'At least 2 syncs have failed', isMet: false, actual: '0' }, { sentence: 'The tracker runs on main power', isMet: false, actual: null }];
    serve(makeState('AwaitingApproval', { proposal: { ...proposal, rules } }));
    show();

    const list = await screen.findByRole('list', { name: /^Rules for a reset/ });
    expect(within(list).getAllByRole('listitem').map(item => item.textContent)).toEqual([
      'The last error is E-512: Met, E-512',
      'At least 2 syncs have failed: Not met, 0',
      'The tracker runs on main power: Not met, not reported',
    ]);
    expect(screen.getByRole('heading', { name: 'Truck 9 can’t be reset now' })).toBeVisible();
    expect(screen.getByText(/the tracker has changed since then/)).toBeVisible();
    expect(screen.queryByText(/records/)).not.toBeInTheDocument();
    expect(screen.queryByRole('checkbox')).not.toBeInTheDocument();
    expect(screen.getAllByRole('button').map(b => b.textContent)).toEqual(['Reject with a note']);
  });

  it('needs a new confirmation if the number of records changes', async () => {
    const state = makeState('AwaitingApproval', { proposal });
    serve(state);
    show();
    await userEvent.click(await screen.findByRole('checkbox', { name: CONSENT }));

    // The person comes back to the tab, and the ticket is loaded again.
    setProposal(state, { unsentRecords: 2700 });
    act(() => { window.dispatchEvent(new Event('visibilitychange')); });

    expect(await screen.findByRole('checkbox', { name: 'The customer accepted losing 2,700\u00a0records' })).not.toBeChecked();
    expect(await button('Reset Truck 9 and delete 2,700\u00a0records')).toBeDisabled();
  });

  it.each([
    ['Executing', 'Truck 9 is being reset.'],
    ['Failed', 'Truck 9 was not reset.'],
    ['Unknown', 'It is not known whether Truck 9 was reset.'],
  ] as const)('after a lost connection, shows that it is really %s and does not send it again', async (status, title) => {
    const posts = serve(makeState('AwaitingApproval', { proposal }), state => {
      setProposal(state, { status, rules: [], decidedBy: 'Support agent', result: 'The result.' });
      if (status !== 'Executing') {
        state.ticket = { ...state.ticket, status: 'Escalated' };
      }

      return HttpResponse.error();
    });
    show();

    await userEvent.click(await screen.findByRole('checkbox', { name: CONSENT }));
    await userEvent.click(await button(APPROVE));

    expect((await screen.findByText(title)).parentElement).toHaveTextContent('The connection was lost before the answer arrived.');
    expect(screen.queryByRole('button', { name: APPROVE })).not.toBeInTheDocument();
    expect(posts).toHaveLength(1);
  });

  it('is checked for about 15 seconds after a lost approval, before the screen says that it did not arrive', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const posts = serve(makeState('AwaitingApproval', { proposal }), () => HttpResponse.error());
    show();
    fireEvent.click(await screen.findByRole('checkbox', { name: CONSENT }));
    fireEvent.click(await button(APPROVE));

    expect((await screen.findByText('Checking whether your approval arrived.')).parentElement).toHaveFocus();
    await act(() => vi.advanceTimersByTimeAsync(12_000));
    expect(screen.getByText('Checking whether your approval arrived.')).toBeVisible();
    expect(await button(APPROVE)).toBeDisabled();
    expect(await button('Reject with a note')).toBeDisabled();
    expect(screen.getByRole('checkbox')).toBeDisabled();
    expect(screen.queryByText(/first confirm/)).not.toBeInTheDocument();

    await act(() => vi.advanceTimersByTimeAsync(5000));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(/The reset was not approved.*You can decide again/);
    expect(alert).toHaveFocus();
    // A second approval needs a second confirmation.
    expect(screen.getByRole('checkbox')).not.toBeChecked();
    expect(await button(APPROVE)).toBeDisabled();
    fireEvent.click(screen.getByRole('checkbox'));
    expect(await button(APPROVE)).toBeEnabled();
    expect(posts).toHaveLength(1);
  });

  it('that arrives late is found while checking, and is not sent again', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const state = makeState('AwaitingApproval', { proposal });
    const posts = serve(state, () => HttpResponse.error());
    show();
    fireEvent.click(await screen.findByRole('checkbox', { name: CONSENT }));
    fireEvent.click(await button(APPROVE));
    await screen.findByText('Checking whether your approval arrived.');
    await act(() => vi.advanceTimersByTimeAsync(6000));
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();

    // Only now does the server get to the request.
    setProposal(state, { status: 'Executing', rules: [], decidedBy: 'Support agent' });
    await act(() => vi.advanceTimersByTimeAsync(2000));
    expect((await screen.findByText('Truck 9 is being reset.')).parentElement).toHaveTextContent('the decision did arrive');
    expect(screen.queryByRole('button', { name: APPROVE })).not.toBeInTheDocument();

    setProposal(state, { status: 'Succeeded', result: 'Reset done. 2610 unsent records were deleted.' });
    state.ticket = { ...state.ticket, status: 'DraftReady', messages: [...state.ticket.messages, draft] };
    await act(() => vi.advanceTimersByTimeAsync(4000));
    expect(await screen.findByText('Truck 9 was reset.')).toBeVisible();
    // The same format as everywhere else, although the API's text has a plain number.
    expect(document.body).toHaveTextContent('2,610 unsent records were deleted.');
    expect(posts).toHaveLength(1);
  });

  it('allows no decision until the current state could be loaded', async () => {
    const state = makeState('AwaitingApproval', { proposal });
    const posts = serve(state, () => {
      // The next load fails too.
      server.use(http.get('*/tickets/t1', () => HttpResponse.error(), { once: true }));
      return HttpResponse.error();
    });
    show();

    await userEvent.click(await screen.findByRole('checkbox', { name: CONSENT }));
    await userEvent.click(await button(APPROVE));

    expect(await screen.findByRole('alert')).toHaveTextContent('It is not known whether your decision arrived.');
    expect(await button(APPROVE)).toBeDisabled();
    expect(await button('Reject with a note')).toBeDisabled();

    setProposal(state, { status: 'Failed', rules: [], result: 'The reset failed.' });
    state.ticket = { ...state.ticket, status: 'Escalated' };
    await userEvent.click(await button('Load now'));

    expect(await screen.findByText('Truck 9 was not reset.')).toBeVisible();
    expect(posts).toHaveLength(1);
  });

  it('is rejected with a note', async () => {
    const posts = serve(makeState('AwaitingApproval', { proposal }), state => {
      setProposal(state, { status: 'Rejected', rules: [], decisionNote: 'Ask about the trips.' });
      state.ticket = { ...state.ticket, status: 'Escalated' };
      return HttpResponse.json(state.run);
    });
    show();

    await userEvent.click(await button('Reject with a note'));
    const note = screen.getByRole('textbox', { name: 'What should the agent do instead?' });
    expect(note).toHaveFocus();
    expect(note).toHaveAccessibleDescription(/instruction.*sent to Google/);
    expect(await button('Reject reset')).toBeDisabled();
    await userEvent.type(note, 'Ask about the trips.');
    await userEvent.click(await button('Reject reset'));

    expect(await screen.findByText('Reset rejected.')).toBeVisible();
    expect(posts).toEqual([{ path: '/proposed-actions/p1/reject', body: '{"note":"Ask about the trips."}' }]);
  });

  it('that has expired is closed without a note, and the 409 is the expected answer', async () => {
    const posts = serve(makeState('AwaitingApproval', { proposal: { ...proposal, expiresAt: '2020-01-01T00:00:00Z' } }), state => {
      setProposal(state, { status: 'Expired', rules: [] });
      state.ticket = { ...state.ticket, status: 'Escalated' };
      return refuse(409, 'The proposal has expired. The ticket was escalated.')();
    });
    show();

    await userEvent.click(await button('Close expired proposal'));

    expect(await screen.findByText('Expired proposal closed.')).toBeVisible();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Your reply to the customer' })).toBeEnabled();
    expect(posts).toEqual([{ path: '/proposed-actions/p1/reject', body: JSON.stringify({ note: EXPIRED_NOTE }) }]);
  });
});

describe('a draft', () => {
  it('is sent without a body if it was not changed, and only once', async () => {
    const posts = serve(makeState('DraftReady', { message: draft }), async state => {
      await delay(50);
      markSent(state, draft.body);
      return HttpResponse.json(state.ticket);
    });
    show();

    // Opening the editor changes nothing.
    await userEvent.click(await button('Edit'));
    const send = await button('Send reply');
    doubleClick(send);

    expect((await screen.findByText('Reply sent.')).parentElement).toHaveFocus();
    expect(posts).toEqual([{ path: '/messages/m2/send', body: '' }]);
  });

  it('is sent with the edited text', async () => {
    const posts = serve(makeState('DraftReady', { message: question }), state => {
      markSent(state, 'Which truck?', 'AwaitingCustomer');
      return HttpResponse.json(state.ticket);
    });
    show();

    await userEvent.click(await button('Edit'));
    const field = screen.getByRole('textbox', { name: 'Edit the draft question' });
    expect(field).toHaveFocus();
    await userEvent.clear(field);
    expect(await button(/^Send/)).toBeDisabled();
    await userEvent.type(field, 'Which truck?');
    await userEvent.click(await button('Send edited question'));

    expect(await screen.findByText('Question sent.')).toBeVisible();
    expect(posts).toEqual([{ path: '/messages/m2/send', body: '{"body":"Which truck?"}' }]);
    expect(screen.getByText('The AI’s original text')).toBeVisible();
  });

  it('keeps the edited text if somebody else decided first, and shows the message of the 409', async () => {
    serve(makeState('DraftReady', { message: draft }), state => {
      markSent(state, draft.body);
      return refuse(409, 'Only an open AI draft can be sent or rejected. The status of this ticket is Resolved.')();
    });
    show();

    await userEvent.click(await button('Edit'));
    await userEvent.type(screen.getByRole('textbox'), ' Then wait.');
    await userEvent.click(await button('Send edited reply'));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Nothing was sent.');
    expect(alert).toHaveTextContent('The status of this ticket is Resolved.');
    expect(alert).toHaveFocus();
    expect(screen.getByText('Restart the tracker. Then wait.')).toBeVisible();
  });

  it('is rejected, and then the person writes the reply', async () => {
    const posts = serve(makeState('DraftReady', { message: draft }), state => {
      if (state.ticket.status === 'DraftReady') {
        const rejected = { ...draft, status: 'Rejected' as const, decidedBy: 'Support agent', decidedAt: '2026-12-21T07:05:00Z' };
        state.ticket = { ...state.ticket, status: 'Escalated', messages: [state.ticket.messages[0]!, rejected] };
      } else {
        const own = { ...draft, id: 'm3', author: 'Agent' as const, status: 'Sent' as const, body: 'We call you.', citations: [], decidedBy: 'Support agent', decidedAt: '2026-12-21T07:06:00Z' };
        state.ticket = { ...state.ticket, status: 'Resolved', messages: [...state.ticket.messages, own] };
      }

      return HttpResponse.json(state.ticket);
    });
    show();

    await userEvent.click(await button('Reject draft'));
    expect(await screen.findByText('Draft rejected.')).toBeVisible();
    await userEvent.type(screen.getByRole('textbox', { name: 'Your reply to the customer' }), 'We call you.');
    await userEvent.click(await button('Send reply'));

    expect(await screen.findByText('Reply sent.')).toBeVisible();
    expect(posts).toEqual([
      { path: '/messages/m2/reject', body: '' },
      { path: '/tickets/t1/replies', body: '{"body":"We call you."}' },
    ]);
  });

  it('keeps the focus on the buttons when editing stops', async () => {
    serve(makeState('DraftReady', { message: draft }));
    show();

    await userEvent.click(await button('Edit'));
    await userEvent.click(await button('Stop editing'));

    expect(await button('Edit')).toHaveFocus();
  });

  it('asks before the page is left with an edited text', async () => {
    serve(makeState('DraftReady', { message: draft }));
    const router = show();
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false);
    const leavesTab = () => window.dispatchEvent(new Event('beforeunload', { cancelable: true }));

    await userEvent.click(await button('Edit'));
    expect(leavesTab()).toBe(true);
    await userEvent.type(screen.getByRole('textbox'), ' More.');
    expect(leavesTab()).toBe(false);

    void router.navigate('/');
    await waitFor(() => expect(confirm).toHaveBeenCalledOnce());
    expect(screen.getByRole('textbox')).toHaveValue('Restart the tracker. More.');

    confirm.mockReturnValue(true);
    void router.navigate('/');
    expect(await screen.findByText('The inbox')).toBeVisible();
  });
});

it('shows the message of a 503', async () => {
  serve(makeState('AwaitingApproval', { proposal }), refuse(503, 'The agent needs a Gemini API key.'));
  show();

  await userEvent.click(await screen.findByRole('checkbox', { name: CONSENT }));
  await userEvent.click(await button(APPROVE));

  expect(await screen.findByRole('alert')).toHaveTextContent('The agent needs a Gemini API key.');
  expect(screen.getByRole('checkbox')).not.toBeChecked();
  expect(await button(APPROVE)).toBeDisabled();
});

it('shows HTML in a ticket as text', async () => {
  const html = '<img src=x onerror=alert(1)><b>bold</b>';
  const state = makeState('DraftReady', { message: { ...draft, body: html } });
  state.ticket = { ...state.ticket, subject: html };
  state.ticket.messages[0] = { ...state.ticket.messages[0]!, body: html };
  serve(state);
  show();

  expect(await screen.findByRole('heading', { level: 1 })).toHaveTextContent(html);
  // The subject, the customer's message and the draft.
  expect(document.body.textContent?.split(html)).toHaveLength(4);
  expect(document.querySelectorAll('img, b')).toHaveLength(0);
});
