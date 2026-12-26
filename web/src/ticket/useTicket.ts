import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { getRun, getTicket, type AgentRun, type ApiError, type TicketDetails } from '../api/client';
import { mayStillArrive, perform, type Decision, type Settled } from './decisions';

export interface TicketView {
  ticket: TicketDetails;
  run: AgentRun | null;
}

/** During a reset the ticket still waits for approval, but its proposal is already being carried out. */
const isChanging = ({ ticket, run }: TicketView) =>
  ticket.status === 'Processing' || run?.proposal?.status === 'Executing';

/**
 * Loads the ticket with its latest run. Both are one query, so the screen never mixes an old run with a new ticket.
 * As long as the state can't say what became of the last decision, it is loaded again and again. Only reading is repeated,
 * never a decision.
 */
export function useTicket(id: string, isDeciding: boolean, settled: Settled | null) {
  return useQuery({
    queryKey: ['ticket', id],
    queryFn: async (): Promise<TicketView> => {
      const ticket = await getTicket(id);
      return { ticket, run: ticket.latestRunId ? await getRun(ticket.latestRunId) : null };
    },
    refetchInterval: query => {
      const { data, dataUpdatedAt } = query.state;
      if (data && settled && mayStillArrive(settled, data, dataUpdatedAt)) {
        return 1000;
      }

      if (data && (isChanging(data) || (settled && dataUpdatedAt < settled.at))) {
        return 3000;
      }

      // A run or a reset has started, but its first change is not visible yet.
      return isDeciding ? 1000 : false;
    },
  });
}

/**
 * Sends one decision at a time. Pending until the ticket was loaded again, so a result is always shown with the state
 * after it. A decision is never repeated automatically.
 */
export function useDecisions(ticketId: string, onFailed: (decision: Decision) => void) {
  const queryClient = useQueryClient();
  // A button is only disabled after the next render. Until then, a double click would send a second request.
  const isSending = useRef(false);
  const [settled, setSettled] = useState<Settled | null>(null);
  const { mutate, isPending, variables } = useMutation({
    mutationFn: perform,
    onSettled: async (_, error, decision) => {
      const at = Date.now();
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['ticket', ticketId] }),
        queryClient.invalidateQueries({ queryKey: ['tickets'] }),
      ]);
      if (error) {
        onFailed(decision);
      }

      isSending.current = false;
      setSettled({ decision, error: error as ApiError | null, at });
    },
  });
  const decide = (decision: Decision) => {
    if (!isSending.current) {
      isSending.current = true;
      setSettled(null);
      mutate(decision);
    }
  };
  return { decide, pending: isPending ? variables : null, settled };
}
