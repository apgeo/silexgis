// SPDX-License-Identifier: AGPL-3.0-or-later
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

/** How often a repository's builds are asked about while one of them has not ended, in milliseconds. */
export const PIPELINE_RUN_POLL_MS = 3000;

const unfinished = (status: PipelineRunStatus) => status === 'queued' || status === 'running';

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
export function usePipelineRuns(projectId: string) {
  return useQuery({
    queryKey: queryKeys.pipelineRuns(projectId),
    queryFn: () =>
      unwrap(api.GET('/api/v1/pipeline-projects/{id}/runs', { params: { path: { id: projectId }, query: { limit: 10 } } })),
    refetchInterval: (query) =>
      query.state.data?.some((run) => unfinished(run.status)) ? PIPELINE_RUN_POLL_MS : false,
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
