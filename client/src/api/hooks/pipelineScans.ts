// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../client.ts';
import type { components } from '../schema';
import { retryUnlessRefused, unwrap } from './shared.ts';

export type PipelineScans = components['schemas']['PipelineScansDto'];
export type PipelineScan = components['schemas']['PipelineScanDto'];
export type PipelineScanSource = components['schemas']['PipelineScanSourceDto'];
export type PipelineScanRequest = components['schemas']['PipelineScanRequest'];
export type PipelineReleaseScan = components['schemas']['PipelineReleaseScanDto'];

/** How often a release's scans are asked about while one of them is being measured, in milliseconds. */
export const RELEASE_SCANS_POLL_MS = 4000;

export const pipelineScansKey = (projectId: string) => ['pipelines', 'scans', projectId] as const;

/** Under the releases' own key, so that whatever makes them out of date makes these so too. */
export const releaseScansKey = (projectId: string, number: number) =>
  ['pipelines', 'releases', projectId, number, 'scans'] as const;

const ALL_RELEASES = (projectId: string) => ['pipelines', 'releases', projectId] as const;

/** The scans a repository's surveys are measured against, and those that can be added by who may. */
export function usePipelineScans(projectId: string) {
  return useQuery({
    queryKey: pipelineScansKey(projectId),
    queryFn: () => unwrap(api.GET('/api/v1/pipeline-projects/{projectId}/scans', { params: { path: { projectId } } })),
    retry: retryUnlessRefused,
  });
}

/** Names a scan for a repository's releases, or takes one off. The answer is the list as it is then. */
export function useChangePipelineScans(projectId: string) {
  const queryClient = useQueryClient();
  const settled = (answer: PipelineScans) => {
    queryClient.setQueryData(pipelineScansKey(projectId), answer);
    void queryClient.invalidateQueries({ queryKey: ALL_RELEASES(projectId) });
  };
  const add = useMutation({
    mutationFn: (body: PipelineScanRequest) =>
      unwrap(api.POST('/api/v1/pipeline-projects/{projectId}/scans', { params: { path: { projectId } }, body })),
    onSuccess: settled,
  });
  const remove = useMutation({
    mutationFn: (id: string) =>
      unwrap(api.DELETE('/api/v1/pipeline-projects/{projectId}/scans/{id}', { params: { path: { projectId, id } } })),
    onSuccess: settled,
  });
  return { add, remove };
}

/** How far a release's surveys are from the scans its repository names; asked again while one is being measured. */
export function useReleaseScans(projectId: string, number: number | null) {
  return useQuery({
    queryKey: releaseScansKey(projectId, number ?? 0),
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/pipeline-projects/{projectId}/releases/{number}/scans', {
          params: { path: { projectId, number: number! } },
        }),
      ),
    enabled: number != null,
    retry: retryUnlessRefused,
    refetchInterval: (query) =>
      query.state.status !== 'error' && query.state.data?.some((line) => line.status === 'pending' || line.status === 'running')
        ? RELEASE_SCANS_POLL_MS
        : false,
  });
}

/** Has a release's survey measured against a scan, or measured again; the scan is prepared first where it is not. */
export function useCompareReleaseScan(projectId: string, number: number) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ scanModelId, target }: { scanModelId: string; target: string }) =>
      unwrap(
        api.POST('/api/v1/pipeline-projects/{projectId}/releases/{number}/scans/{scanModelId}/comparison', {
          params: { path: { projectId, number, scanModelId }, query: { Target: target } },
        }),
      ),
    onSettled: () => queryClient.invalidateQueries({ queryKey: releaseScansKey(projectId, number) }),
  });
}
