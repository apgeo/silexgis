// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../client.ts';
import type { components } from '../schema';
import { unwrap, unwrapVoid } from './shared.ts';
import { queryKeys } from './queryKeys.ts';

export type TerrainFlowResultInfo = components['schemas']['TerrainFlowResultDto'];
export type TerrainFlowPicture = components['schemas']['TerrainFlowPictureDto'];
export type TerrainFlowProduct = components['schemas']['TerrainFlowProduct'];
export type TerrainFlowAvailability = components['schemas']['TerrainFlowAvailabilityDto'];
export type TerrainFlowRunRequest = components['schemas']['TerrainFlowRunRequest'];
export type TerrainCatchmentInfo = components['schemas']['TerrainCatchmentDto'];

/** A place whose catchment is asked for: a position on the map, or a recorded feature. */
export type CatchmentQuestion = { longitude: number; latitude: number } | { featureId: string };

/** How long a picture's address stays usable, less a margin to re-read it in. */
const FLOW_REFRESH_MS = 8 * 60_000;

/** A run that is still being computed, or waiting its turn to be. */
export function flowUnsettled(status: TerrainFlowResultInfo['status']): boolean {
  return status === 'queued' || status === 'computing';
}

/**
 * How often the list of runs is re-read: closely while one is still being computed, slowly the
 * rest of the time, and never not at all, because the address of each picture carries a signature
 * that expires after ten minutes.
 */
export function flowPollInterval(items: { status: TerrainFlowResultInfo['status'] }[] | undefined): number {
  return (items ?? []).some((result) => flowUnsettled(result.status)) ? 2000 : FLOW_REFRESH_MS;
}

/** Whether a run can be asked for on this installation, and within what limits. */
export function useTerrainFlowAvailability(enabled = true) {
  return useQuery({
    queryKey: queryKeys.terrainFlowAvailability,
    queryFn: () => unwrap(api.GET('/api/v1/terrain/flow/availability')),
    enabled,
  });
}

/** The water-flow runs this reader may read, newest first. */
export function useTerrainFlowResults(enabled = true) {
  return useQuery({
    queryKey: queryKeys.terrainFlowResults,
    queryFn: () => unwrap(api.GET('/api/v1/terrain/flow/results')),
    enabled,
    refetchInterval: (query) => flowPollInterval(query.state.data),
  });
}

/** Asks for water to be followed over an area. */
export function useRunTerrainFlow() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: TerrainFlowRunRequest) =>
      unwrap(api.POST('/api/v1/terrain/flow/results', { body: request })),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.terrainFlowResults });
    },
  });
}

/** Removes a run and everything it left on disk. */
export function useDeleteTerrainFlow() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) =>
      unwrapVoid(api.DELETE('/api/v1/terrain/flow/results/{id}', { params: { path: { id } } })),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.terrainFlowResults });
    },
  });
}

/** The ground whose surface water runs to a place. Asked as a request each time; nothing is stored. */
export function useTerrainCatchment() {
  return useMutation({
    mutationFn: (question: CatchmentQuestion) =>
      unwrap(
        api.POST('/api/v1/terrain/flow/catchment', {
          body: {
            resultId: null,
            longitude: 'featureId' in question ? null : question.longitude,
            latitude: 'featureId' in question ? null : question.latitude,
            featureId: 'featureId' in question ? question.featureId : null,
            snapMeters: null,
          },
        }),
      ),
  });
}
