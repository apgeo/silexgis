// SPDX-License-Identifier: AGPL-3.0-or-later
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { api } from '../client.ts';
import type { components, paths } from '../schema';
import { unwrap } from './shared.ts';
import { queryKeys } from './queryKeys.ts';

/** Caves, trips and surveyed passage by year, over what the caller may read. */
export type RegistryTimeline = components['schemas']['RegistryTimeline'];

/** A run of years holding no cave, or at least as many as the registry will publish. */
export type RegistryYearPeriod = components['schemas']['YearPeriod'];

/** The one thing a timeline can be about: an area, a cave or a caving group. None is the registry. */
export type RegistryTimelineParams = NonNullable<
  paths['/api/v1/stats/registry/timeline']['get']['parameters']['query']
>;

/** Not asked while `enabled` is false: an area, cave or group still to be chosen is no question yet. */
export function useRegistryTimeline(params: RegistryTimelineParams, enabled = true) {
  return useQuery({
    enabled,
    queryKey: queryKeys.registryTimeline(params),
    queryFn: () => unwrap(api.GET('/api/v1/stats/registry/timeline', { params: { query: params } })),
    placeholderData: keepPreviousData,
    // Years move slowly, and the dashboard and the page beside it ask the same question.
    staleTime: 60_000,
  });
}
