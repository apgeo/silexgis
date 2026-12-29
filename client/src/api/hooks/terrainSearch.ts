// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMutation, useQuery, useQueryClient, type QueryClient } from '@tanstack/react-query';
import { api } from '../client.ts';
import type { components } from '../schema';
import { queryKeys } from './queryKeys.ts';
import { unwrap, unwrapVoid } from './shared.ts';

export type TerrainSearchInfo = components['schemas']['TerrainSearchDto'];
export type TerrainSearchKind = components['schemas']['TerrainSearchKind'];
export type TerrainSearchOptions = components['schemas']['TerrainSearchOptionsDto'];
export type TerrainSearchParameters = components['schemas']['TerrainSearchParameters'];
export type TerrainSearchRequest = components['schemas']['TerrainSearchRequest'];
export type TerrainCandidate = components['schemas']['TerrainCandidateDto'];
export type TerrainCandidateList = components['schemas']['TerrainCandidateListDto'];
export type TerrainCandidateState = components['schemas']['TerrainCandidateState'];
export type TerrainDecisionResult = components['schemas']['TerrainDecisionResultDto'];
export type TerrainAcceptRequest = components['schemas']['TerrainAcceptRequest'];

function unsettled(search: Pick<TerrainSearchInfo, 'status'> | undefined): boolean {
  return search?.status === 'queued' || search?.status === 'computing';
}

/** The searches this reader asked for, newest first; re-read closely while one is being made. */
export function useTerrainSearches(enabled = true) {
  return useQuery({
    queryKey: queryKeys.terrainSearches,
    queryFn: () => unwrap(api.GET('/api/v1/terrain-searches')),
    enabled,
    refetchInterval: (query) => ((query.state.data ?? []).some(unsettled) ? 2000 : false),
  });
}

export function useTerrainSearch(id: string, enabled = true) {
  return useQuery({
    queryKey: queryKeys.terrainSearch(id),
    queryFn: () => unwrap(api.GET('/api/v1/terrain-searches/{id}', { params: { path: { id } } })),
    enabled,
    refetchInterval: (query) => (unsettled(query.state.data) ? 2000 : false),
  });
}

/** What elevation there is over an area, and the settings a search would start from. */
export function useTerrainSearchOptions(areaFeatureId: string | null) {
  return useQuery({
    queryKey: queryKeys.terrainSearchOptions(areaFeatureId ?? ''),
    queryFn: () => unwrap(api.GET('/api/v1/terrain-searches/options', { params: { query: { areaFeatureId: areaFeatureId! } } })),
    enabled: areaFeatureId !== null,
    retry: false,
  });
}

/**
 * The candidates of a search. What is already recorded at each is worked out by the server for this
 * reader, from what they may place, so nothing here needs hiding.
 */
export function useTerrainCandidates(id: string, enabled = true) {
  return useQuery({
    queryKey: queryKeys.terrainSearchCandidates(id),
    queryFn: () => unwrap(api.GET('/api/v1/terrain-searches/{id}/candidates', { params: { path: { id } } })),
    enabled,
  });
}

export function useRunTerrainSearch() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: TerrainSearchRequest) => unwrap(api.POST('/api/v1/terrain-searches', { body: request })),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.terrainSearches });
    },
  });
}

/** Deletes a search and its candidates. What was accepted from it stays. */
export function useDeleteTerrainSearch() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) =>
      unwrapVoid(api.DELETE('/api/v1/terrain-searches/{id}', { params: { path: { id } } })),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.terrainSearches });
    },
  });
}

/**
 * Writes a decision's answer over the lists on screen. The list can hold two thousand outlines, and
 * reading it again after every key pressed would make going through it a matter of waiting.
 */
export function applyDecision(list: TerrainCandidateList, result: TerrainDecisionResult): TerrainCandidateList {
  const decided = new Map(result.candidates.map((candidate) => [candidate.id, candidate]));
  return {
    ...list,
    candidates: list.candidates.map((candidate) => {
      const now = decided.get(candidate.id);
      return now
        ? { ...candidate, state: now.state, decidedAt: now.decidedAt, featureId: now.featureId }
        : candidate;
    }),
  };
}

function store(queryClient: QueryClient, id: string, result: TerrainDecisionResult) {
  queryClient.setQueryData<TerrainCandidateList>(queryKeys.terrainSearchCandidates(id), (list) =>
    list ? applyDecision(list, result) : list,
  );
  queryClient.setQueryData(queryKeys.terrainSearch(id), result.search);
  void queryClient.invalidateQueries({ queryKey: queryKeys.terrainSearches });
}

/** Marks candidates rejected, unsure or new again. */
export function useReviewTerrainCandidates(id: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: { candidateIds: string[]; state: Exclude<TerrainCandidateState, 'accepted'> }) =>
      unwrap(api.POST('/api/v1/terrain-searches/{id}/review', { params: { path: { id } }, body: request })),
    onSuccess: (result) => store(queryClient, id, result),
  });
}

/** Makes ordinary features of candidates. */
export function useAcceptTerrainCandidates(id: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: TerrainAcceptRequest) =>
      unwrap(api.POST('/api/v1/terrain-searches/{id}/accept', { params: { path: { id } }, body: request })),
    onSuccess: (result) => {
      store(queryClient, id, result);
      void queryClient.invalidateQueries({ queryKey: ['features'] });
      void queryClient.invalidateQueries({ queryKey: ['import-batches'] });
    },
  });
}

/** Takes back what was made from candidates, or from the whole search when none are named. */
export function useUndoTerrainCandidates(id: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (candidateIds: string[] | null) =>
      unwrap(api.POST('/api/v1/terrain-searches/{id}/undo', { params: { path: { id } }, body: { candidateIds } })),
    onSuccess: (result) => {
      store(queryClient, id, result);
      void queryClient.invalidateQueries({ queryKey: ['features'] });
      void queryClient.invalidateQueries({ queryKey: ['import-batches'] });
    },
  });
}
