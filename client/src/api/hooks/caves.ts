// SPDX-License-Identifier: AGPL-3.0-or-later
import {
  keepPreviousData,
  useMutation,
  useQueries,
  useQuery,
  useQueryClient,
} from '@tanstack/react-query';
import { api } from '../client.ts';
import { sharesKeepingVersion } from '../readingVersion.ts';
import type { components, paths } from '../schema';
import {
  caveDeletionKey,
  invalidateAfterDelete,
  unwrap,
  unwrapVersioned,
  unwrapVoid,
  useInvalidateHistory,
} from './shared.ts';
import type { CaveListParams, CaveWrite, EntranceWrite } from './types.ts';
import { queryKeys } from './queryKeys.ts';

/** What an interchange export was asked for, minus the treatments it has not been given yet. */
export type KarstLinkExportRequest =
  paths['/api/v1/export/caves/karstlink']['post']['requestBody']['content']['application/json'];

/** How many caves an interchange export would hold, and how many need a decision. */
export type KarstLinkExportPreview = components['schemas']['KarstLinkExportPreview'];

/**
 * How large the protected-position decision is, before it is made.
 *
 * Asked of the server rather than counted on the client: whether a cave's position is protected
 * is a fact about the cave that this client is never shown, and it is the same question whoever
 * is asking — an owner and an administrator have to decide too, because the file outlives their
 * right to look. `enabled` is what stops it being asked before somebody opens the chooser.
 */
export function useKarstLinkExportPreview(request: KarstLinkExportRequest, enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.karstLinkExportPreview(request),
    queryFn: () =>
      unwrap(api.POST('/api/v1/export/caves/karstlink/preview', { body: request })),
    enabled,
  });
}

/** One identifier another register knows a cave by. */
export type CaveExternalId = components['schemas']['CaveExternalIdDto'];

/** What grottocenter.org offered for a cave's name, and whether it was asked at all. */
export type GrottocenterLookup = components['schemas']['GrottocenterLookupDto'];

/** The identifiers other registers know this cave by. */
export function useCaveExternalIds(caveId: string | undefined) {
  return useQuery({
    queryKey: queryKeys.caveExternalIds(caveId ?? ''),
    queryFn: () =>
      unwrap(api.GET('/api/v1/caves/{caveId}/external-ids', { params: { path: { caveId: caveId! } } })),
    enabled: !!caveId,
    staleTime: 5 * 60_000,
  });
}

/**
 * The places this cave has named: the depths it has declared the meaning of — each one a station,
 * and a name for the place — and then the stations it names without a depth, as they were declared.
 *
 * <b>Why a cave declares this at all.</b> A depth alone has to be turned into a station by looking
 * for the nearest one, and "nearest" cannot tell which of several stations within a metre of each
 * other is the place people actually mean by that number. A club knows. Declaring it once means
 * every report of that depth — typed, corrected or imported — lands where the club says, and gives
 * the place a name somebody can report by instead of a number. A place named without a depth
 * (`depthM` null) is a name for a station and nothing else: no depth is ever placed by it.
 */
export function useCaveDepthPlaces(caveId: string | undefined) {
  return useQuery({
    queryKey: queryKeys.caveDepthPlaces(caveId ?? ''),
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/caves/{caveId}/depth-places', { params: { path: { caveId: caveId! } } }),
      ),
    enabled: !!caveId,
    staleTime: 5 * 60_000,
  });
}

/**
 * Declares one named place of this cave: what a depth means, replacing the declaration for that
 * depth — or, with no depth, a name for a station, replacing that station's depthless name.
 *
 * The key is the whole point: two answers to "what is at 96 m" is no answer, and the resolution
 * that consults these has to be able to take one; a station named twice without a depth is one
 * place with two names.
 */
export function useWriteCaveDepthPlace(caveId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({
      depthM,
      stationName,
      placeLabel,
      note,
      landmark,
    }: {
      depthM: number | null;
      stationName: string;
      placeLabel: string | null;
      note: string | null;
      landmark: boolean;
    }) =>
      unwrap(
        api.PUT('/api/v1/caves/{caveId}/depth-places', {
          params: { path: { caveId } },
          body: { depthM, stationName, placeLabel, note, landmark },
        }),
      ),
    onSuccess: () =>
      void queryClient.invalidateQueries({ queryKey: queryKeys.caveDepthPlaces(caveId) }),
  });
}

/** Withdraws one declaration. Reports already recorded under it keep the station they were given. */
export function useDeleteCaveDepthPlace(caveId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id }: { id: string }) =>
      unwrapVoid(
        api.DELETE('/api/v1/caves/{caveId}/depth-places/{id}', {
          params: { path: { caveId, id } },
        }),
      ),
    onSuccess: () =>
      void queryClient.invalidateQueries({ queryKey: queryKeys.caveDepthPlaces(caveId) }),
  });
}

/** Records one register's identifier for a cave, or clears it when the value is empty. */
export function useSetCaveExternalId(caveId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ system, value }: { system: string; value: string | null }) =>
      unwrap(
        api.PUT('/api/v1/caves/{caveId}/external-ids/{system}', {
          params: { path: { caveId, system } },
          body: { value },
        }),
      ),
    onSuccess: () =>
      void queryClient.invalidateQueries({ queryKey: queryKeys.caveExternalIds(caveId) }),
  });
}

/**
 * Asks grottocenter.org which of its caves match this one's name.
 *
 * A mutation although it reads: it is an errand that leaves the installation, and it happens
 * because somebody pressed a button rather than because a screen was opened. Cached as a query
 * it would be repeated on a remount, sending a cave's name outward again for nobody.
 */
export function useGrottocenterLookup(caveId: string) {
  return useMutation({
    mutationFn: () =>
      unwrap(
        api.POST('/api/v1/caves/{caveId}/external-ids/grottocenter/lookup', {
          params: { path: { caveId } },
        }),
      ),
  });
}

export function useCaves(params: CaveListParams) {
  return useQuery({
    queryKey: queryKeys.caves(params),
    queryFn: () => unwrap(api.GET('/api/v1/caves', { params: { query: params } })),
    placeholderData: keepPreviousData,
  });
}

/**
 * One cave's read as a query object rather than as a hook, for code that is told about a cave
 * outside React's render and still has to go through the same cache under the same key.
 */
export function caveQuery(id: string) {
  return {
    queryKey: queryKeys.cave(id),
    // The cave form is filled from this reading, and saves under the version it was answered at.
    queryFn: () => unwrapVersioned(api.GET('/api/v1/caves/{id}', { params: { path: { id } } })),
    structuralSharing: sharesKeepingVersion,
  };
}

export function useCave(id: string | undefined) {
  return useQuery({ ...caveQuery(id ?? ''), enabled: !!id });
}

/**
 * Names for caves known only by id — the ones a stored selection points at that a paged, searched
 * list did not happen to return.
 *
 * Worth its own hook because the alternative is worse than untidy: falling back to "a cave you can
 * no longer read" for anything simply absent from the current page tells a caver their access was
 * revoked when nothing of the kind happened. Asking for each id by name distinguishes the two —
 * what comes back is named, and what genuinely cannot be read stays unnamed. A failure is not
 * retried, because the expected failure here is a definite "you cannot read this".
 */
export function useCaveNames(ids: readonly string[]) {
  return useQueries({
    queries: ids.map((id) => ({
      ...caveQuery(id),
      staleTime: 300_000,
      retry: false,
    })),
    combine: (results) =>
      new Map(
        results.flatMap((result) =>
          result.data ? ([[result.data.id, result.data.name]] as [string, string][]) : [],
        ),
      ),
  });
}

export type CaveSummary = components['schemas']['CaveSummaryDto'];

/** Cave header block: related-record counts, main entrance and the caller's capabilities. */
export function useCaveSummary(id: string | undefined) {
  return useQuery({
    queryKey: queryKeys.caveSummary(id ?? ''),
    queryFn: () => unwrap(api.GET('/api/v1/caves/{id}/summary', { params: { path: { id: id! } } })),
    enabled: !!id,
  });
}

export function useEntrances(caveId: string | undefined) {
  return useQuery({
    queryKey: queryKeys.entrances(caveId ?? ''),
    queryFn: () =>
      unwrap(api.GET('/api/v1/caves/{caveId}/entrances', { params: { path: { caveId: caveId! } } })),
    enabled: !!caveId,
  });
}

function useInvalidateCaves() {
  const queryClient = useQueryClient();
  return (caveId?: string) => {
    void queryClient.invalidateQueries({ queryKey: ['caves'] });
    if (caveId) {
      void queryClient.invalidateQueries({ queryKey: queryKeys.entrances(caveId) });
    }
  };
}

export function useCreateCave() {
  const invalidate = useInvalidateCaves();
  return useMutation({
    mutationFn: (body: CaveWrite) => unwrap(api.POST('/api/v1/caves', { body })),
    onSuccess: () => invalidate(),
  });
}

export function useUpdateCave(id: string) {
  const queryClient = useQueryClient();
  const invalidate = useInvalidateCaves();
  const invalidateHistory = useInvalidateHistory();
  return useMutation({
    // `ifMatch` names the version the form was filled from, so a change somebody else saved
    // meanwhile is refused instead of overwritten. Left out, the newest version read is sent.
    mutationFn: ({ body, ifMatch }: { body: CaveWrite; ifMatch?: string }) =>
      unwrap(
        api.PUT('/api/v1/caves/{id}', {
          params: { path: { id } },
          headers: ifMatch ? { 'If-Match': ifMatch } : undefined,
          body,
        }),
      ),
    // The save is finished once the cave has been read again. Until then the cache holds the cave
    // as it was before the save, and a form opened on it at once would be filled from that copy.
    onSuccess: () => {
      invalidate(id);
      invalidateHistory();
      return queryClient.invalidateQueries({ queryKey: queryKeys.cave(id), exact: true });
    },
  });
}

export function useDeleteCave() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: caveDeletionKey,
    mutationFn: (id: string) => unwrapVoid(api.DELETE('/api/v1/caves/{id}', { params: { path: { id } } })),
    onSuccess: (_, id) => void invalidateAfterDelete(queryClient, ['caves'], id),
  });
}

/** Non-hook variant for flows where the cave id is only known at submit time. */
export async function createEntranceFor(caveId: string, body: EntranceWrite) {
  return unwrap(api.POST('/api/v1/caves/{caveId}/entrances', { params: { path: { caveId } }, body }));
}

export function useCreateEntrance(caveId: string) {
  const invalidate = useInvalidateCaves();
  const invalidateHistory = useInvalidateHistory();
  return useMutation({
    mutationFn: (body: EntranceWrite) =>
      unwrap(api.POST('/api/v1/caves/{caveId}/entrances', { params: { path: { caveId } }, body })),
    onSuccess: () => {
      invalidate(caveId);
      invalidateHistory();
    },
  });
}

export function useUpdateEntrance(caveId: string) {
  const invalidate = useInvalidateCaves();
  const invalidateHistory = useInvalidateHistory();
  return useMutation({
    // `ifMatch` is the version of the listing row the editing form was filled from (each row of a
    // cave's entrance listing carries one). Nothing else supplies it: the version an entrance
    // write answers with is filed under the feature's own address, not this route's — so without
    // it the save overwrites whatever somebody else saved since the row was read.
    mutationFn: ({ id, body, ifMatch }: { id: string; body: EntranceWrite; ifMatch?: string }) =>
      unwrap(
        api.PUT('/api/v1/cave-entrances/{id}', {
          params: { path: { id } },
          headers: ifMatch ? { 'If-Match': ifMatch } : undefined,
          body,
        }),
      ),
    onSuccess: () => {
      invalidate(caveId);
      invalidateHistory();
    },
  });
}

export function useDeleteEntrance(caveId: string) {
  const invalidate = useInvalidateCaves();
  const invalidateHistory = useInvalidateHistory();
  return useMutation({
    // `ifMatch` is the version of the listing row the delete was decided on, so an entrance
    // somebody changed since is refused rather than deleted unseen. The refusal keeps its status
    // and code, which is what lets a stale delete reach the shared conflict prompt.
    mutationFn: ({ id, ifMatch }: { id: string; ifMatch?: string }) =>
      unwrapVoid(
        api.DELETE('/api/v1/cave-entrances/{id}', {
          params: { path: { id } },
          headers: ifMatch ? { 'If-Match': ifMatch } : undefined,
        }),
      ),
    onSuccess: () => {
      invalidate(caveId);
      invalidateHistory();
    },
  });
}
export type CaveDepthPlace = components['schemas']['CaveDepthPlaceDto'];
