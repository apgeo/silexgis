// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../client.ts';
import type { components } from '../schema';
import { unwrap, unwrapVoid } from './shared.ts';
import { queryKeys } from './queryKeys.ts';

export type PipelineWorkers = components['schemas']['PipelineWorkersDto'];
export type PipelineWorker = components['schemas']['PipelineWorkerDto'];
export type PipelineWorkerPerson = components['schemas']['PipelineWorkerPersonDto'];
export type PipelineWorkerToken = components['schemas']['PipelineWorkerTokenDto'];
export type PipelineWorkerIssue = components['schemas']['PipelineWorkerIssueRequest'];
export type PipelineWorkerChange = components['schemas']['PipelineWorkerChangeRequest'];

/** How often the list is asked again while the page is shown: a worker calls in every few seconds. */
const PIPELINE_WORKERS_POLL_MS = 15_000;

/** The build workers, the withdrawn ones last. Asked again while the page is shown, and not after a refusal. */
export function usePipelineWorkers(enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.pipelineWorkers,
    queryFn: () => unwrap(api.GET('/api/v1/admin/pipeline-workers')),
    refetchInterval: (query) => (query.state.status === 'error' ? false : PIPELINE_WORKERS_POLL_MS),
    refetchIntervalInBackground: false,
    enabled,
  });
}

/**
 * The acts on a build worker. Issuing one and giving it a new token are the only answers that hold a
 * token: it goes back to the caller to be shown once, is never put in the query cache, and the
 * mutation that carried it forgets it when the caller resets it. The list has no member for one.
 */
export function usePipelineWorkerActions() {
  const queryClient = useQueryClient();
  const refresh = () => void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineWorkers });
  const issue = useMutation({
    mutationFn: (body: PipelineWorkerIssue) => unwrap(api.POST('/api/v1/admin/pipeline-workers', { body })),
    onSuccess: refresh,
    gcTime: 0,
  });
  const renew = useMutation({
    mutationFn: (id: string) =>
      unwrap(api.POST('/api/v1/admin/pipeline-workers/{id}/token', { params: { path: { id } } })),
    onSuccess: refresh,
    gcTime: 0,
  });
  const change = useMutation({
    mutationFn: ({ id, body }: { id: string; body: PipelineWorkerChange }) =>
      unwrap(api.PATCH('/api/v1/admin/pipeline-workers/{id}', { params: { path: { id } }, body })),
    // The answer is the row as it now is, shown at once: what a change opened is read off the row.
    onSuccess: (changed) => {
      queryClient.setQueryData<PipelineWorkers>(queryKeys.pipelineWorkers, (held) =>
        held && { ...held, workers: held.workers.map((worker) => (worker.id === changed.id ? changed : worker)) },
      );
      refresh();
    },
  });
  const withdraw = useMutation({
    mutationFn: ({ id, stopReuse }: { id: string; stopReuse: boolean }) =>
      unwrapVoid(api.DELETE('/api/v1/admin/pipeline-workers/{id}', { params: { path: { id }, query: { stopReuse } } })),
    onSuccess: refresh,
  });
  return { issue, renew, change, withdraw };
}
