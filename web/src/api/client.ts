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

export function getTickets(status: TicketStatus | null, page: number): Promise<TicketList> {
  const query = new URLSearchParams({ page: String(page) });
  if (status) {
    query.set('status', status);
  }

  return request(`/tickets?${query}`);
}

export const getTicket = (id: string): Promise<TicketDetails> => request(`/tickets/${encodeURIComponent(id)}`);

export const getRun = (id: string): Promise<AgentRun> => request(`/agent-runs/${id}`);

/** Answers when the run has finished, which can take minutes. The run also goes on if the connection is lost. */
export const startRun = (ticketId: string): Promise<AgentRun> =>
  request(`/tickets/${ticketId}/agent-runs`, { method: 'POST' });
