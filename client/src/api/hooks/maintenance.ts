// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError, api } from '../client.ts';
import type { components } from '../schema';
import { jobUnsettled, type ProcessingJob } from './imports.ts';
import { queryKeys } from './queryKeys.ts';
import { unwrap } from './shared.ts';

// The maintenance sweeps an operator starts after an upgrade: which there are, how the last run of
// each went, how much the survey-dates one has left to do, and starting one.

export type MaintenanceSweep = components['schemas']['MaintenanceSweepDto'];
export type SurveyReaderStatus = components['schemas']['SurveyReaderStatusDto'];
export type KarstnetSurvey = components['schemas']['KarstnetSurveyDto'];

/** The sweeps, by the job kind the server names each with — also the last part of its route. */
export const MAINTENANCE_SWEEP_KINDS = [
  'text-extraction-backfill',
  'document-conversion-backfill',
  'photo-geo-backfill',
  'survey-reading-backfill',
  'survey-leg-dates-backfill',
  'karst-reference-backfill',
] as const;

export type MaintenanceSweepKind = (typeof MAINTENANCE_SWEEP_KINDS)[number];

export function isMaintenanceSweepKind(kind: string): kind is MaintenanceSweepKind {
  return (MAINTENANCE_SWEEP_KINDS as readonly string[]).includes(kind);
}

/** The refusal of a sweep started while one of its kind is still queued or running. */
export const SWEEP_IN_PROGRESS_CODE = 'job.sweep_in_progress';

/**
 * The job a refused start collided with: the run under way, which the refusal names so the page
 * can follow it. Undefined for any other failure.
 */
export function sweepInProgressJobId(error: unknown): number | undefined {
  if (!(error instanceof ApiError) || error.code !== SWEEP_IN_PROGRESS_CODE) {
    return undefined;
  }
  // A number, not a string, so it is read off the problem rather than through `member`.
  const id = error.problem?.jobId;
  return typeof id === 'number' ? id : undefined;
}

/** How often the list is asked again while a sweep it shows is queued or running. */
export const MAINTENANCE_SWEEP_POLL_MS = 3000;

/**
 * The sweeps and the latest job of each. Asked again while one of them is still queued or
 * running, and no longer once every one has settled.
 */
export function useMaintenanceSweeps(enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.maintenanceSweeps,
    queryFn: () => unwrap(api.GET('/api/v1/jobs/sweeps')),
    enabled,
    refetchInterval: (query) =>
      query.state.data?.some((sweep) => jobUnsettled(sweep.latest?.status)) ? MAINTENANCE_SWEEP_POLL_MS : false,
  });
}

/** How many surveys an older version of the reader read: what the survey-dates sweep would take. */
export function useSurveyReaderStatus(enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.surveyReaderStatus,
    queryFn: () => unwrap(api.GET('/api/v1/jobs/survey-leg-dates-backfill/due')),
    enabled,
    // While readings the sweep queued are still waiting, the count goes down as they finish.
    refetchInterval: (query) => ((query.state.data?.readingQueued ?? 0) > 0 ? MAINTENANCE_SWEEP_POLL_MS : false),
  });
}

/** How the karstnet worker stands and which surveys' network figures it does not confirm. */
export function useKarstnetStatus(enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.karstnetStatus,
    queryFn: () => unwrap(api.GET('/api/v1/admin/karstnet')),
    enabled,
    // While checks are waiting, the counts move as they finish.
    refetchInterval: (query) => ((query.state.data?.waiting ?? 0) > 0 ? MAINTENANCE_SWEEP_POLL_MS : false),
  });
}

// One route per sweep, each a literal path in the contract, so each is called by its own name.
const START: Record<MaintenanceSweepKind, () => Promise<ProcessingJob>> = {
  'text-extraction-backfill': () => unwrap(api.POST('/api/v1/jobs/text-extraction-backfill')),
  'document-conversion-backfill': () => unwrap(api.POST('/api/v1/jobs/document-conversion-backfill')),
  'photo-geo-backfill': () => unwrap(api.POST('/api/v1/jobs/photo-geo-backfill')),
  'survey-reading-backfill': () => unwrap(api.POST('/api/v1/jobs/survey-reading-backfill')),
  'survey-leg-dates-backfill': () => unwrap(api.POST('/api/v1/jobs/survey-leg-dates-backfill')),
  'karst-reference-backfill': () => unwrap(api.POST('/api/v1/jobs/karst-reference-backfill')),
};

/**
 * Starts a sweep. Whether it was started, refused as already under way, or refused outright, the
 * list is read again: in every case it is what says which run is the one to watch.
 */
export function useStartMaintenanceSweep() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (kind: MaintenanceSweepKind) => START[kind](),
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.maintenanceSweeps });
      void queryClient.invalidateQueries({ queryKey: queryKeys.surveyReaderStatus });
      void queryClient.invalidateQueries({ queryKey: queryKeys.karstnetStatus });
    },
  });
}
