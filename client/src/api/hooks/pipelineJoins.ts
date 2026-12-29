// SPDX-License-Identifier: AGPL-3.0-or-later
//
// Joining a survey to the Therion project of a linked repository: what can be joined to what, one
// join as its maker sees it, the stations of its two surveys, and what is done with it. A join is
// its maker's alone, and every route asks the maker's rights again, so any of these can begin to
// answer "not found" while a page is open: that answer ends the asking.
import { useCallback } from 'react';
import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../client.ts';
import type { components } from '../schema';
import { queryKeys } from './queryKeys.ts';
import { retryUnlessRefused, unwrap, unwrapVoid } from './shared.ts';

export type PipelineJoin = components['schemas']['PipelineJoinDto'];
export type PipelineJoinTarget = components['schemas']['PipelineJoinTargetDto'];
export type PipelineJoinUpload = components['schemas']['PipelineJoinUploadDto'];
export type PipelineJoinStation = components['schemas']['PipelineJoinStationDto'];
export type PipelineJoinPlace = components['schemas']['PipelineJoinPlaceDto'];
export type PipelineJoinComparison = components['schemas']['PipelineJoinComparisonDto'];
export type JoinRequest = components['schemas']['JoinRequest'];
export type JoinTie = components['schemas']['JoinTie'];
export type JoinStationRef = components['schemas']['JoinStationRef'];
export type JoinReading = components['schemas']['JoinReading'];
export type JoinCheck = components['schemas']['JoinCheck'];
export type JoinFinding = components['schemas']['JoinFinding'];
export type JoinFigures = components['schemas']['JoinFigures'];
export type JoinLoop = components['schemas']['JoinLoop'];
export type JoinRemark = components['schemas']['JoinRemark'];
export type JoinMapName = components['schemas']['JoinMapName'];

/** The two surveys of a join, as a station names its side. */
export type JoinSide = 'new' | 'project';

/** How often a join is asked again while the server reads or checks for it, in milliseconds. */
export const PIPELINE_JOIN_WORK_POLL_MS = 1500;

/** How often a join is asked again while its trial, or another build of its repository, is under way, in milliseconds. */
export const PIPELINE_JOIN_BUILD_POLL_MS = 3000;

/** The code a trial is withheld with while another build of the repository has not ended. */
export const JOIN_BUSY_CODE = 'pipeline_project.busy';

/** When to ask a join again: soon while something is done for it, never once it stands still. */
export function joinPollInterval(join: PipelineJoin | undefined): number | false {
  if (join === undefined) {
    return false;
  }
  if (join.state === 'preparing' || join.state === 'checking') {
    return PIPELINE_JOIN_WORK_POLL_MS;
  }
  const trying = join.trial?.status === 'queued' || join.trial?.status === 'running';
  return trying || join.cannotTryCode === JOIN_BUSY_CODE ? PIPELINE_JOIN_BUILD_POLL_MS : false;
}

/** The linked repositories an upload's survey may be joined to; an empty list for an upload that holds no Therion survey. */
export function useJoinTargets(uploadId: string, enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.pipelineJoinTargets(uploadId),
    queryFn: () => unwrap(api.GET('/api/v1/survey-uploads/{id}/join-targets', { params: { path: { id: uploadId } } })),
    enabled,
    retry: retryUnlessRefused,
  });
}

/** The surveys of a linked repository's caves that may be joined to its project, the newest first. */
export function useJoinUploads(projectId: string, enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.pipelineJoinUploads(projectId),
    queryFn: () => unwrap(api.GET('/api/v1/pipeline-joins/uploads', { params: { query: { projectId } } })),
    enabled,
    retry: retryUnlessRefused,
  });
}

/** Starts a join, or answers the one the caller has open of the same two already. */
export function useCreatePipelineJoin() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: components['schemas']['CreatePipelineJoinRequest']) => unwrap(api.POST('/api/v1/pipeline-joins', { body })),
    onSuccess: (join) => {
      queryClient.setQueryData(queryKeys.pipelineJoin(join.id), join);
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineJoinTargets(join.uploadId) });
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineJoinUploads(join.projectId) });
    },
  });
}

/** One of the caller's own joins, asked again while the server works for it. */
export function usePipelineJoin(id: string | undefined) {
  return useQuery({
    queryKey: queryKeys.pipelineJoin(id ?? ''),
    queryFn: () => unwrap(api.GET('/api/v1/pipeline-joins/{id}', { params: { path: { id: id! } } })),
    enabled: !!id,
    retry: retryUnlessRefused,
    refetchInterval: (query) => (query.state.status === 'error' ? false : joinPollInterval(query.state.data)),
  });
}

/** What the lists of a join's two surveys were read from: another commit or another main file is another list. */
export const joinReadingKey = (join: Pick<PipelineJoin, 'commit' | 'reading'>) => `${join.commit ?? ''}/${join.reading?.target ?? ''}`;

const stationsPage = (id: string, side: JoinSide, q: string, after: number | null) =>
  unwrap(
    api.GET('/api/v1/pipeline-joins/{id}/stations', {
      params: { path: { id }, query: { side, ...(q === '' ? {} : { q }), ...(after === null ? {} : { after }) } },
    }),
  );

/** The stations of one of the two surveys whose name holds <code>q</code>, fifty at a time, the suggested ones first. */
export function useJoinStations(id: string, side: JoinSide, q: string, readingKey: string, enabled: boolean) {
  const list = [...queryKeys.pipelineJoinStations(id, readingKey), side];
  return useInfiniteQuery({
    queryKey: [...list, q],
    queryFn: ({ pageParam }) => stationsPage(id, side, q, pageParam),
    initialPageParam: null as number | null,
    getNextPageParam: (page) => page.next,
    enabled,
    retry: retryUnlessRefused,
    staleTime: Infinity,
    // The rows of the text before, until those of this one come: only of the same list, never of another commit's.
    placeholderData: (before, query) => (query !== undefined && list.every((part, at) => query.queryKey[at] === part) ? before : undefined),
  });
}

/** At most how many pages of stations are looked through for one path. */
const LOOKUP_PAGES = 6;

/**
 * The stations of one survey whose path in a compiled model is exactly <code>path</code>. The list is searched
 * by a part of the name, so the ones that only contain it are left out here.
 */
export async function joinStationsAtPath(id: string, side: JoinSide, path: string): Promise<PipelineJoinStation[]> {
  const found: PipelineJoinStation[] = [];
  let after: number | null = null;
  for (let page = 0; page < LOOKUP_PAGES; page++) {
    const answer: components['schemas']['PipelineJoinStationsDto'] = await stationsPage(id, side, path, after);
    found.push(...answer.items.filter((station) => station.path === path));
    if (answer.next === null) {
      break;
    }
    after = answer.next;
  }
  return found;
}

/** Where the new survey can be read from, for the request last checked. */
export function useJoinPlaces(join: PipelineJoin, enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.pipelineJoinPlaces(join.id, join.check?.revision ?? 0),
    queryFn: () => unwrap(api.GET('/api/v1/pipeline-joins/{id}/places', { params: { path: { id: join.id } } })),
    enabled,
    retry: retryUnlessRefused,
  });
}

/** Replaces what a join asks for. The answer is the join as it stands after it, being checked. */
export function useChangePipelineJoin(id: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: components['schemas']['ChangePipelineJoinRequest']) =>
      unwrap(api.PUT('/api/v1/pipeline-joins/{id}/request', { params: { path: { id } }, body })),
    // A look at the join under way would answer with the revision before this one.
    onMutate: () => queryClient.cancelQueries({ queryKey: queryKeys.pipelineJoin(id) }),
    onSuccess: (join) => queryClient.setQueryData(queryKeys.pipelineJoin(id), join),
  });
}

/** Reads the branch's newest commit again, keeping what the join asks for; with a target, begins at that one. */
export function useRefreshPipelineJoin(id: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (targetId?: string) =>
      unwrap(api.POST('/api/v1/pipeline-joins/{id}/refresh', { params: { path: { id } }, body: { targetId: targetId ?? null } })),
    onMutate: () => queryClient.cancelQueries({ queryKey: queryKeys.pipelineJoin(id) }),
    onSuccess: (join) => queryClient.setQueryData(queryKeys.pipelineJoin(id), join),
  });
}

/**
 * The lines a join changes. They are text of the repository and may hold a position, so they are asked for
 * only when somebody opens them and are forgotten when closed.
 */
export function usePipelineJoinDiff(id: string, revision: number, enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.pipelineJoinDiff(id, revision),
    queryFn: () => unwrap(api.GET('/api/v1/pipeline-joins/{id}/diff', { params: { path: { id } } })),
    enabled,
    retry: retryUnlessRefused,
    gcTime: 0,
  });
}

/** Builds the project once with the survey in it; the join is asked again, so its trial shows. */
export function useTryPipelineJoin(id: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => unwrap(api.POST('/api/v1/pipeline-joins/{id}/trial', { params: { path: { id } } })),
    onSettled: () => queryClient.invalidateQueries({ queryKey: queryKeys.pipelineJoin(id), exact: true }),
  });
}

/** The project, the new survey and the two joined, in figures; asked once the trial named has ended well. */
export function usePipelineJoinComparison(id: string, trialRunId: string | null, beforeRunId: string | null) {
  return useQuery({
    queryKey: queryKeys.pipelineJoinComparison(id, trialRunId ?? '', beforeRunId),
    queryFn: () => unwrap(api.GET('/api/v1/pipeline-joins/{id}/comparison', { params: { path: { id } } })),
    enabled: trialRunId !== null,
    retry: retryUnlessRefused,
    gcTime: 0,
  });
}

/** Asks a join again, for an answer that says it is not what the page shows any more. */
export function useLookAgainAtJoin(id: string) {
  const queryClient = useQueryClient();
  return useCallback(() => void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineJoin(id), exact: true }), [queryClient, id]);
}

/** Removes a join with its files and its trial builds. */
export function useDeletePipelineJoin(join: Pick<PipelineJoin, 'id' | 'uploadId' | 'projectId'>) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => unwrapVoid(api.DELETE('/api/v1/pipeline-joins/{id}', { params: { path: { id: join.id } } })),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineJoinTargets(join.uploadId) });
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineJoinUploads(join.projectId) });
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineRuns(join.projectId) });
    },
  });
}
