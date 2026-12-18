// SPDX-License-Identifier: AGPL-3.0-or-later
import { useRef } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError, api } from '../client.ts';
import type { components } from '../schema';
import { queryKeys } from './queryKeys.ts';
import { unwrap, unwrapVoid } from './shared.ts';

export type PipelineStatus = components['schemas']['PipelineStatusDto'];
export type PipelineProject = components['schemas']['PipelineProjectDto'];
export type PipelineProjectRequest = components['schemas']['PipelineProjectRequest'];
export type PipelineRun = components['schemas']['PipelineRunDto'];
export type PipelineStep = components['schemas']['PipelineStepDto'];
export type PipelineRunStatus = components['schemas']['PipelineStatus'];
export type PipelineProblem = components['schemas']['PipelineProblemDto'];
export type PipelineStepLogPiece = components['schemas']['PipelineStepLogDto'];

/** How often a repository's builds are asked about while one of them has not ended, in milliseconds. */
export const PIPELINE_RUN_POLL_MS = 3000;

/** How often a step's log is asked for more while the step has not ended, in milliseconds. */
export const PIPELINE_LOG_POLL_MS = 2000;

/** At most how many pieces of a log one look asks for, one after another, before waiting for the next. */
const LOG_PIECES_PER_LOOK = 16;

const unfinished = (status: PipelineRunStatus) => status === 'queued' || status === 'running';

/**
 * Whether the last look was refused. The query library keeps asking on its interval after an
 * error, and its last good answer — a build not yet ended, a log not yet whole — would keep the
 * asking going for good: a build pruned, a repository unlinked or a right taken away answers the
 * same refusal every time.
 */
const refused = (query: { state: { status: string } }) => query.state.status === 'error';

/** Whether this installation builds surveys from git repositories. Asked once per page load. */
export function usePipelineStatus() {
  return useQuery({
    queryKey: queryKeys.pipelineStatus,
    queryFn: () => unwrap(api.GET('/api/v1/pipelines/status')),
    staleTime: Infinity,
  });
}

/**
 * The repositories linked to a cave; null where the caller may not see the cave's survey, which
 * the server answers as not-found, as it does for a cave that is not there. Asked only where the
 * installation offers repository builds.
 */
export function usePipelineProjects(caveId: string, enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.pipelineProjects(caveId),
    queryFn: async () => {
      try {
        return await unwrap(api.GET('/api/v1/caves/{caveId}/pipeline-projects', { params: { path: { caveId } } }));
      } catch (error) {
        if (error instanceof ApiError && error.status === 404) {
          return null;
        }
        throw error;
      }
    },
    enabled,
  });
}

/** A repository's builds, newest first, asked again while one of them has not ended. */
export function usePipelineRuns(projectId: string, enabled = true) {
  return useQuery({
    queryKey: queryKeys.pipelineRuns(projectId),
    queryFn: () =>
      unwrap(api.GET('/api/v1/pipeline-projects/{id}/runs', { params: { path: { id: projectId }, query: { limit: 10 } } })),
    refetchInterval: (query) =>
      !refused(query) && query.state.data?.some((run) => unfinished(run.status)) ? PIPELINE_RUN_POLL_MS : false,
    enabled,
  });
}

export function useSavePipelineProject(caveId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, body }: { id?: string; body: PipelineProjectRequest }) =>
      id
        ? unwrap(api.PUT('/api/v1/pipeline-projects/{id}', { params: { path: { id } }, body }))
        : unwrap(api.POST('/api/v1/caves/{caveId}/pipeline-projects', { params: { path: { caveId } }, body })),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) }),
  });
}

export function useDeletePipelineProject(caveId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => unwrapVoid(api.DELETE('/api/v1/pipeline-projects/{id}', { params: { path: { id } } })),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) }),
  });
}

/** Starts a build of the branch's head; the builds list is asked again so the queued one shows. */
export function useBuildPipelineProject(caveId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) =>
      unwrap(api.POST('/api/v1/pipeline-projects/{id}/builds', { params: { path: { id } } })),
    onSuccess: (_, id) => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineRuns(id) });
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) });
      // A build becomes a version of the cave's survey; the surveys card lists it once it exists.
      void queryClient.invalidateQueries({ queryKey: queryKeys.caveSurveys(caveId) });
    },
  });
}

/** One build, with its steps, asked again while it has not ended. */
export function usePipelineRun(runId: string) {
  return useQuery({
    queryKey: queryKeys.pipelineRun(runId),
    queryFn: () => unwrap(api.GET('/api/v1/pipeline-runs/{runId}', { params: { path: { runId } } })),
    refetchInterval: (query) =>
      !refused(query) && query.state.data && unfinished(query.state.data.status) ? PIPELINE_RUN_POLL_MS : false,
  });
}

/** A step's log as read so far: its text from the start, and whether the step has ended and the log is whole. */
export interface PipelineStepLog {
  text: string;
  nextOffset: number;
  complete: boolean;
  truncated: boolean;
}

/**
 * A step's log, read piece by piece by byte offset: each look asks only for what comes after the
 * offset already read and appends it, so a long log is never read again from its start. Looked at
 * again every two seconds until the server says the step has ended and the log is whole.
 */
export function usePipelineStepLog(runId: string, stepId: string, { enabled }: { enabled: boolean }) {
  // What has been read lives beside the query rather than in it: a look starts where the last one
  // ended, which a query function asked again from scratch would not know.
  const read = useRef<{ key: string; log: PipelineStepLog } | null>(null);
  const key = `${runId}/${stepId}`;
  return useQuery({
    queryKey: queryKeys.pipelineStepLog(runId, stepId),
    queryFn: async () => {
      let log = read.current?.key === key ? read.current.log : { text: '', nextOffset: 0, complete: false, truncated: false };
      for (let look = 0; look < LOG_PIECES_PER_LOOK && !log.complete; look++) {
        const piece = await unwrap(
          api.GET('/api/v1/pipeline-runs/{runId}/steps/{stepId}/log', {
            params: { path: { runId, stepId }, query: { offset: log.nextOffset } },
          }),
        );
        const grew = piece.nextOffset > log.nextOffset;
        log = {
          text: grew ? log.text + piece.text : log.text,
          nextOffset: Math.max(piece.nextOffset, log.nextOffset),
          complete: piece.complete,
          truncated: piece.truncated,
        };
        read.current = { key, log };
        if (!grew) break;
      }
      return log;
    },
    enabled,
    gcTime: 0,
    refetchInterval: (query) => (refused(query) || query.state.data?.complete ? false : PIPELINE_LOG_POLL_MS),
  });
}

/** Asks a build to stop; its project's builds and the build itself are asked again. */
export function useCancelPipelineRun(projectId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (runId: string) =>
      unwrap(api.POST('/api/v1/pipeline-runs/{runId}/cancel', { params: { path: { runId } } })),
    onSuccess: (run) => {
      queryClient.setQueryData(queryKeys.pipelineRun(run.id), run);
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineRuns(projectId) });
    },
  });
}

/**
 * Runs an ended build again as a new build: from the named step, or with none from the step that
 * failed or was stopped. The project's builds are asked again so the new one shows.
 */
export function useRetryPipelineRun(projectId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ runId, fromStep }: { runId: string; fromStep?: string | null }) =>
      unwrap(
        api.POST('/api/v1/pipeline-runs/{runId}/retry', {
          params: { path: { runId } },
          body: { fromStep: fromStep ?? null },
        }),
      ),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineRuns(projectId) }),
  });
}
