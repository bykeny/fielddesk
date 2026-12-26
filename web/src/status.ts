import type { TicketStatus } from './api/client';

/** In the order in which a ticket passes through them. */
export const statusNames: Record<TicketStatus, string> = {
  New: 'Not started',
  Processing: 'Agent is working',
  DraftReady: 'Draft ready',
  AwaitingApproval: 'Reset to decide',
  Escalated: 'Handed to you',
  AwaitingCustomer: 'Waiting for the customer',
  Resolved: 'Resolved',
};

export const allStatuses = Object.keys(statusNames) as TicketStatus[];

export const statusesForPerson: TicketStatus[] = ['DraftReady', 'AwaitingApproval', 'Escalated'];

export const waitsForPerson = (status: TicketStatus) => statusesForPerson.includes(status);
