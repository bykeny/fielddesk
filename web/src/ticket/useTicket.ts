import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useRef } from 'react';
import { getRun, getTicket, startRun, type AgentRun, type TicketDetails } from '../api/client';

export interface TicketView {
  ticket: TicketDetails;
  run: AgentRun | null;
}

/** During a reset the ticket still waits for approval, but its proposal is already being carried out. */
const isChanging = ({ ticket, run }: TicketView) =>
  ticket.status === 'Processing' || run?.proposal?.status === 'Executing';

/** Loads the ticket with its latest run. Both are one query, so the screen never mixes an old run with a new ticket. */
export function useTicket(id: string, isStarting: boolean) {
  return useQuery({
    queryKey: ['ticket', id],
    queryFn: async (): Promise<TicketView> => {
      const ticket = await getTicket(id);
      return { ticket, run: ticket.latestRunId ? await getRun(ticket.latestRunId) : null };
    },
    refetchInterval: query => {
      if (query.state.data && isChanging(query.state.data)) {
        return 3000;
      }

      return isStarting ? 1000 : false;
    },
  });
}

/** Pending until the run has finished and the ticket was loaded again, so an error is shown with the current state. */
export function useStartRun(ticketId: string) {
  const queryClient = useQueryClient();
  // The button is only disabled after the next render. Until then, a double click would send a second request.
  const isSending = useRef(false);
  const { mutate, isPending, error } = useMutation({
    mutationFn: () => startRun(ticketId),
    onSettled: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['ticket', ticketId] }),
        queryClient.invalidateQueries({ queryKey: ['tickets'] }),
      ]);
      isSending.current = false;
    },
  });
  const start = () => {
    if (!isSending.current) {
      isSending.current = true;
      mutate();
    }
  };
  return { start, isPending, error };
}
