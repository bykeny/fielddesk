import type { components } from './schema';

type Schemas = components['schemas'];
export type TicketStatus = Schemas['TicketStatus'];
export type TicketList = Schemas['TicketListResponse'];
export type TicketListItem = Schemas['TicketListItem'];
export type TicketDetails = Schemas['TicketDetails'];
export type Device = Schemas['DeviceSummary'];
export type Message = Schemas['TicketMessageDto'];
export type Citation = Schemas['CitationDto'];
export type AgentRun = Schemas['AgentRunDetails'];
export type ToolCall = Schemas['ToolCall'];
export type Proposal = Schemas['ProposalDto'];
export type RuleResult = Schemas['ResetRuleResult'];

/** An error with a message that can be shown to a person. The status is null if no answer arrived. */
export class ApiError extends Error {
  readonly status: number | null;

  constructor(message: string, status: number | null) {
    super(message);
    this.status = status;
  }
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  let response: Response;
  try {
    response = await fetch(path, init);
  } catch {
    throw new ApiError('FieldDesk cannot reach its server. Check your connection and that the API is running.', null);
  }

  if (!response.ok) {
    throw new ApiError(await describeProblem(response), response.status);
  }

  return (await response.json()) as T;
}

/** The API answers errors with ProblemDetails. A proxy in between may answer with something else. */
async function describeProblem(response: Response): Promise<string> {
  const problem = (await response.json().catch(() => null)) as Schemas['HttpValidationProblemDetails'] | null;
  const fieldErrors = Object.values(problem?.errors ?? {}).flat().join(' ');
  return fieldErrors || problem?.detail || `The server could not answer (error ${response.status}). Try again in a moment.`;
}

const post = <T>(path: string, body?: object): Promise<T> => request(path, {
  method: 'POST',
  ...(body && { headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }),
});

/** No status means every status. */
export function getTickets(statuses: TicketStatus[], page: number): Promise<TicketList> {
  const query = new URLSearchParams({ page: String(page) });
  statuses.forEach(status => query.append('status', status));

  return request(`/tickets?${query}`);
}

export const getTicket = (id: string): Promise<TicketDetails> => request(`/tickets/${encodeURIComponent(id)}`);

export const getRun = (id: string): Promise<AgentRun> => request(`/agent-runs/${id}`);

/** Answers when the run has finished, which can take minutes. The run also goes on if the connection is lost. */
export const startRun = (ticketId: string): Promise<AgentRun> =>
  post(`/tickets/${ticketId}/agent-runs`);

/** Without a text, the draft is sent as the AI wrote it. */
export const sendMessage = (messageId: string, body: string | null): Promise<TicketDetails> =>
  post(`/messages/${messageId}/send`, body === null ? undefined : { body });

export const rejectMessage = (messageId: string): Promise<TicketDetails> => post(`/messages/${messageId}/reject`);

export const sendReply = (ticketId: string, body: string): Promise<TicketDetails> =>
  post(`/tickets/${ticketId}/replies`, { body });

/** Only after the person ticked that the customer accepted the data loss. */
export const approveReset = (proposalId: string): Promise<AgentRun> =>
  post(`/proposed-actions/${proposalId}/approve`, { customerAcceptedDataLoss: true });

export const rejectReset = (proposalId: string, note: string): Promise<AgentRun> =>
  post(`/proposed-actions/${proposalId}/reject`, { note });
