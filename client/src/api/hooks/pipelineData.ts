// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../client.ts';
import type { components } from '../schema';
import { unwrap } from './shared.ts';

export type PipelineData = components['schemas']['PipelineDataDto'];
export type TargetData = components['schemas']['TargetDataDto'];
export type SurveyPerson = components['schemas']['SurveyPersonDto'];
export type SurveySession = components['schemas']['SurveySessionDto'];
export type TripSuggestion = components['schemas']['TripSuggestionDto'];
export type NewTripDraft = components['schemas']['NewTripDraftDto'];
export type SurveyStation = components['schemas']['StationEvidenceDto'];
export type EntranceMove = components['schemas']['EntranceMoveDto'];

/** The states an evidence list is filtered by; all of them when none is chosen. */
export type EvidenceFilter = 'open' | 'bound' | 'ignored' | 'gone';

/** What an act on a name sends. */
export type PersonAct =
  | { action: 'bind'; caverId: string }
  | { action: 'create'; fullName: string }
  | { action: 'ignore' }
  | { action: 'reopen' };

/** What an act on a session sends. */
export type SessionAct = { action: 'bind'; tripLogId: string } | { action: 'unbind' } | { action: 'ignore' } | { action: 'reopen' };

/** The two kinds of flagged station a survey gives. */
export type StationKind = 'entrance' | 'lead';

/** What an act on a station sends. */
export type StationAct =
  | { action: 'bind'; featureId: string }
  | { action: 'create'; name: string; confirmFar: boolean }
  | { action: 'unbind' }
  | { action: 'ignore' }
  | { action: 'reopen' };

const PAGE_SIZE = 50;

/** Everything a repository's data panel asks, under one key, so an act asks all of it again. */
const dataKey = (projectId: string) => ['pipelines', 'data', projectId] as const;

/** Every cave's list of repositories: the card's badge counts what waits for a person. */
const EVERY_CAVE_LIST = ['pipelines', 'cave'] as const;

function useInvalidateData(projectId: string) {
  const queryClient = useQueryClient();
  return () =>
    Promise.all([
      queryClient.invalidateQueries({ queryKey: dataKey(projectId) }),
      queryClient.invalidateQueries({ queryKey: EVERY_CAVE_LIST }),
    ]);
}

/** What the reading of a repository's survey data stands at, per target. */
export function usePipelineData(projectId: string, enabled = true) {
  return useQuery({
    queryKey: [...dataKey(projectId), 'state'],
    queryFn: () => unwrap(api.GET('/api/v1/pipeline-projects/{id}/data', { params: { path: { id: projectId } } })),
    enabled,
  });
}

/** Allows the reading of one target's survey data that the repository's file asks for. */
export function useAllowPipelineData(projectId: string) {
  const invalidate = useInvalidateData(projectId);
  return useMutation({
    mutationFn: (target: string) =>
      unwrap(api.POST('/api/v1/pipeline-projects/{id}/data/allow', { params: { path: { id: projectId } }, body: { target } })),
    onSuccess: invalidate,
  });
}

/** Reads every allowed target's survey data again from its live publication. */
export function useReadPipelineDataAgain(projectId: string) {
  const invalidate = useInvalidateData(projectId);
  return useMutation({
    mutationFn: () => unwrap(api.POST('/api/v1/pipeline-projects/{id}/data/read', { params: { path: { id: projectId } } })),
    onSuccess: invalidate,
  });
}

/** A page of the names the survey gives. */
export function usePipelineDataPeople(projectId: string, state: EvidenceFilter | undefined, page: number) {
  return useQuery({
    queryKey: [...dataKey(projectId), 'people', state ?? 'all', page],
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/pipeline-projects/{id}/data/people', {
          params: { path: { id: projectId }, query: { state, page, pageSize: PAGE_SIZE } },
        }),
      ),
  });
}

/** Binds, adds to the roster, ignores or reopens one name of the survey. */
export function useActOnPipelineDataPerson(projectId: string) {
  const invalidate = useInvalidateData(projectId);
  return useMutation({
    mutationFn: ({ personId, act }: { personId: string; act: PersonAct }) =>
      unwrap(
        api.PUT('/api/v1/pipeline-projects/{id}/data/people/{personId}', {
          params: { path: { id: projectId, personId } },
          body: { caverId: null, fullName: null, ...act },
        }),
      ),
    onSuccess: invalidate,
  });
}

/** A page of the survey's sessions. */
export function usePipelineDataSessions(projectId: string, state: EvidenceFilter | undefined, page: number) {
  return useQuery({
    queryKey: [...dataKey(projectId), 'sessions', state ?? 'all', page],
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/pipeline-projects/{id}/data/sessions', {
          params: { path: { id: projectId }, query: { state, page, pageSize: PAGE_SIZE } },
        }),
      ),
  });
}

/** The trips a session may be bound to: those that already list the cave, on the session's day. */
export function usePipelineDataSessionTrips(projectId: string, sessionId: string | null) {
  return useQuery({
    queryKey: [...dataKey(projectId), 'trips', sessionId],
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/pipeline-projects/{id}/data/sessions/{sessionId}/trips', {
          params: { path: { id: projectId, sessionId: sessionId ?? '' } },
        }),
      ),
    enabled: sessionId !== null,
  });
}

/**
 * What the form for a new trip is filled in with from an open session: its day, cave and people, and
 * the other open sessions of that day. Asked afresh each time the form is opened, and once: a form
 * somebody is filling in is not to change under them.
 */
export function usePipelineDataSessionNewTrip(projectId: string, sessionId: string) {
  return useQuery({
    queryKey: [...dataKey(projectId), 'new-trip', sessionId],
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/pipeline-projects/{id}/data/sessions/{sessionId}/new-trip', {
          params: { path: { id: projectId, sessionId } },
        }),
      ),
    staleTime: Infinity,
    gcTime: 0,
    refetchOnWindowFocus: false,
  });
}

/** Binds, unbinds, ignores or reopens one session of the survey. */
export function useActOnPipelineDataSession(projectId: string) {
  const invalidate = useInvalidateData(projectId);
  return useMutation({
    mutationFn: ({ sessionId, act }: { sessionId: string; act: SessionAct }) =>
      unwrap(
        api.PUT('/api/v1/pipeline-projects/{id}/data/sessions/{sessionId}', {
          params: { path: { id: projectId, sessionId } },
          body: { tripLogId: null, ...act },
        }),
      ),
    onSuccess: invalidate,
  });
}

/** A page of the survey's entrance or continuation stations, with what is near each. */
export function usePipelineDataStations(projectId: string, kind: StationKind, state: EvidenceFilter | undefined, page: number) {
  return useQuery({
    queryKey: [...dataKey(projectId), 'stations', kind, state ?? 'all', page],
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/pipeline-projects/{id}/data/stations', {
          params: { path: { id: projectId }, query: { kind, state, page, pageSize: PAGE_SIZE } },
        }),
      ),
  });
}

/** Binds, adds as an entrance or a lead, unbinds, ignores or reopens one station of the survey. */
export function useActOnPipelineDataStation(projectId: string) {
  const invalidate = useInvalidateData(projectId);
  return useMutation({
    mutationFn: ({ bindingId, act }: { bindingId: string; act: StationAct }) =>
      unwrap(
        api.PUT('/api/v1/pipeline-projects/{id}/data/stations/{bindingId}', {
          params: { path: { id: projectId, bindingId } },
          body: { featureId: null, name: null, confirmFar: null, ...act },
        }),
      ),
    onSuccess: invalidate,
  });
}

const moveKey = (projectId: string, bindingId: string) => [...dataKey(projectId), 'move', bindingId];

/**
 * Where the entrance a station is bound to is, and where the survey has it. Asked for each time the
 * dialog opens and kept no longer: it is the one answer here with a position.
 */
export function usePipelineDataEntranceMove(projectId: string, bindingId: string) {
  return useQuery({
    queryKey: moveKey(projectId, bindingId),
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/pipeline-projects/{id}/data/stations/{bindingId}/move', {
          params: { path: { id: projectId, bindingId } },
        }),
      ),
    staleTime: Infinity,
    gcTime: 0,
    refetchOnWindowFocus: false,
  });
}

/**
 * Moves the entrance to the survey's place. `seen` names the two places the person was shown; when
 * either changed since, the move is refused and the places are asked for again.
 */
export function useMovePipelineDataEntrance(projectId: string, bindingId: string) {
  const queryClient = useQueryClient();
  const invalidate = useInvalidateData(projectId);
  return useMutation({
    mutationFn: (body: { seen: string; confirmFar: boolean }) =>
      unwrap(
        api.PUT('/api/v1/pipeline-projects/{id}/data/stations/{bindingId}/move', {
          params: { path: { id: projectId, bindingId } },
          body,
        }),
      ),
    onSuccess: () => {
      // An edit of the entrance, and of the cave's own point when it is the main one.
      for (const key of ['entrances', 'features', 'caves', 'history']) {
        void queryClient.invalidateQueries({ queryKey: [key] });
      }

      return invalidate();
    },
    onError: () => queryClient.invalidateQueries({ queryKey: moveKey(projectId, bindingId) }),
  });
}

/**
 * Takes a target's station evidence from another of its published models, or with `preview`
 * answers how many bound stations that model does not have and changes nothing.
 */
export function useTakePipelineDataStationsFrom(projectId: string) {
  const invalidate = useInvalidateData(projectId);
  return useMutation({
    mutationFn: ({ target, output, preview }: { target: string; output: string; preview: boolean }) =>
      unwrap(
        api.POST('/api/v1/pipeline-projects/{id}/data/stations/source', {
          params: { path: { id: projectId } },
          body: { target, output, preview },
        }),
      ),
    onSuccess: (_, { preview }) => (preview ? undefined : invalidate()),
  });
}
