// SPDX-License-Identifier: AGPL-3.0-or-later
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../client.ts';
import { sharesKeepingVersion } from '../readingVersion.ts';
import type { components } from '../schema';
import {
  invalidateAfterDelete,
  unwrap,
  unwrapVersioned,
  unwrapVoid,
  useInvalidateHistory,
} from './shared.ts';
import type { FeatureChildrenParams, FeatureListParams } from './types.ts';
import { queryKeys } from './queryKeys.ts';

export type FeatureListItem = components['schemas']['FeatureListItemDto'];
export type FeatureDetail = components['schemas']['FeatureDto'];
export type FeatureEnvelope = components['schemas']['FeatureEnvelopeDto'];
export type FeatureCreate = components['schemas']['FeatureCreateRequest'];
export type FeatureUpdate = components['schemas']['FeatureUpdateRequest'];

// Imperative feature calls used by the map edit controller (outside React).
export async function fetchFeature(id: string): Promise<FeatureEnvelope> {
  return unwrap(api.GET('/api/v1/features/{id}', { params: { path: { id } } }));
}

export async function createFeature(body: FeatureCreate): Promise<FeatureDetail> {
  return unwrap(api.POST('/api/v1/features', { body }));
}

/**
 * The version a feature is at now, as the entity tag its read answers with — for a write that has
 * to name the version its change was made against rather than whichever one was read last.
 */
export async function fetchFeatureVersion(id: string): Promise<string | undefined> {
  const call = api.GET('/api/v1/features/{id}', { params: { path: { id } } });
  await unwrap(call);
  return (await call).response.headers.get('ETag') ?? undefined;
}

/**
 * `ifMatch` names the version the caller's values were read at — an edit dialog's, taken when it
 * opened — so a change somebody else saved meanwhile is refused instead of overwritten. Left out,
 * the newest version read is sent, which is right for a write made from what is on screen now.
 */
export async function updateFeature(
  id: string,
  body: FeatureUpdate,
  ifMatch?: string,
): Promise<FeatureDetail> {
  return unwrap(
    api.PUT('/api/v1/features/{id}', {
      params: { path: { id } },
      headers: ifMatch ? { 'If-Match': ifMatch } : undefined,
      body,
    }),
  );
}

export function useFeatures(params: FeatureListParams, enabled = true) {
  return useQuery({
    queryKey: queryKeys.features(params),
    queryFn: () => unwrap(api.GET('/api/v1/features', { params: { query: params } })),
    placeholderData: keepPreviousData,
    // Pickers (parent/link target selects) pass enabled=false until they open.
    enabled,
  });
}

/** Resolves any feature id — generic, cave, entrance or centerline — to its typed envelope. */
export function useFeature(id: string | undefined) {
  return useQuery({ ...featureQuery(id ?? ''), enabled: !!id });
}

/**
 * One feature's read as a query object rather than as a hook.
 *
 * A view being told to show something is told outside React's render — it is a message arriving
 * on the workspace bus — so it cannot call a hook and must not reach for the transport either.
 * Handing out the query lets it go through the same cache under the same key, so a view already
 * showing that feature pays nothing to be told about it again.
 */
export function featureQuery(id: string) {
  return {
    queryKey: queryKeys.feature(id),
    // The edit dialogs are filled from this reading, and save under the version it was answered at.
    queryFn: () => unwrapVersioned(api.GET('/api/v1/features/{id}', { params: { path: { id } } })),
    structuralSharing: sharesKeepingVersion,
  };
}

function useInvalidateFeatures() {
  const queryClient = useQueryClient();
  return () => void queryClient.invalidateQueries({ queryKey: ['features'] });
}

export function useCreateFeature() {
  const invalidate = useInvalidateFeatures();
  return useMutation({
    mutationFn: (body: FeatureCreate) => createFeature(body),
    onSuccess: () => invalidate(),
  });
}

export function useUpdateFeature() {
  const queryClient = useQueryClient();
  const invalidate = useInvalidateFeatures();
  const invalidateHistory = useInvalidateHistory();
  return useMutation({
    mutationFn: ({ id, body, ifMatch }: { id: string; body: FeatureUpdate; ifMatch?: string }) =>
      updateFeature(id, body, ifMatch),
    // The save is finished once the feature has been read again. Until then the cache holds the
    // feature as it was before the save, and a dialog opened on it at once would be filled from
    // that copy.
    onSuccess: (_saved, { id }) => {
      invalidate();
      invalidateHistory();
      return queryClient.invalidateQueries({ queryKey: queryKeys.feature(id), exact: true });
    },
  });
}

/** Soft-deletes the feature and its containment subtree. */
export function useDeleteFeature() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) =>
      unwrapVoid(api.DELETE('/api/v1/features/{id}', { params: { path: { id } } })),
    onSuccess: (_, id) => void invalidateAfterDelete(queryClient, ['features'], id),
  });
}

export type DeletedFeature = components['schemas']['DeletedFeatureDto'];

/**
 * The deletions of caves, entrances and surface features this caller may undo, most recent
 * first: one row for each deletion, with a count of what went with it. Which those are is decided
 * on the server row by row — the right that deletes is the right that restores — so an account
 * that may delete nothing is answered with an empty list rather than refused.
 */
export function useDeletedFeatures(page = 1, enabled = true) {
  return useQuery({
    queryKey: queryKeys.deletedFeatures(page),
    queryFn: () =>
      unwrap(api.GET('/api/v1/features/deleted', { params: { query: { page, pageSize: 50 } } })),
    placeholderData: keepPreviousData,
    enabled,
  });
}

/**
 * What this installation does with a deleted cave, entrance or surface feature: how many days it
 * can still be put back, or null when it is kept until somebody says otherwise. It changes only
 * when an operator changes it, so it is held for a long while.
 */
export function useFeatureConfig() {
  return useQuery({
    queryKey: queryKeys.featureConfig,
    queryFn: () => unwrap(api.GET('/api/v1/features/config')),
    staleTime: 30 * 60_000,
  });
}

/**
 * Puts a deleted cave, entrance or surface feature back, with everything deleted along with it.
 *
 * The answer is the feature as its own address now answers it, so it is taken as that reading.
 * Everything else that can show a feature is read again: the lists it returns to and the deleted
 * list it has just left, a cave's entrances, the trips that name it — a trip stops naming a
 * deleted cave and names it again once it is back — and an import's own page, which says which
 * of the objects it created are deleted.
 *
 * A refusal is news about the list the button was on — somebody else put it back, or what
 * contains it was deleted meanwhile — so the deleted list is read again then as well, rather
 * than left offering a row that can only be refused a second time.
 */
export function useRestoreFeature() {
  const queryClient = useQueryClient();
  const invalidateHistory = useInvalidateHistory();
  return useMutation({
    mutationFn: (id: string) =>
      unwrapVersioned(api.POST('/api/v1/features/{id}/restore', { params: { path: { id } } })),
    onSuccess: (envelope, id) => {
      queryClient.setQueryData(queryKeys.feature(id), envelope);
      void queryClient.invalidateQueries({
        queryKey: ['features'],
        // The feature itself was just taken from the answer.
        predicate: ({ queryKey }) => !(queryKey[1] === 'detail' && queryKey[2] === id),
      });
      for (const scope of ['caves', 'entrances', 'trip-logs', 'import-batches']) {
        void queryClient.invalidateQueries({ queryKey: [scope] });
      }
      invalidateHistory();
    },
    onError: () => void queryClient.invalidateQueries({ queryKey: ['features', 'deleted'] }),
  });
}

export type FeatureParent = components['schemas']['FeatureParentDto'];
export type ParentEdgeWrite = components['schemas']['ParentEdgeRequest'];
export type FeatureChild = components['schemas']['FeatureChildDto'];

export function useFeatureParents(id: string | undefined) {
  return useQuery({
    queryKey: queryKeys.featureParents(id ?? ''),
    queryFn: () =>
      unwrap(api.GET('/api/v1/features/{id}/parents', { params: { path: { id: id! } } })),
    enabled: !!id,
  });
}

/** Replaces the feature's parent edges (the DAG requires exactly one primary edge). */
export function useSetFeatureParents() {
  const invalidate = useInvalidateFeatures();
  const invalidateHistory = useInvalidateHistory();
  return useMutation({
    mutationFn: ({ id, parents }: { id: string; parents: ParentEdgeWrite[] }) =>
      unwrap(api.PUT('/api/v1/features/{id}/parents', { params: { path: { id } }, body: { parents } })),
    onSuccess: () => {
      invalidate();
      invalidateHistory();
    },
  });
}

export function useFeatureChildren(id: string | undefined, params: FeatureChildrenParams = {}) {
  return useQuery({
    queryKey: queryKeys.featureChildren(id ?? '', params),
    queryFn: () =>
      unwrap(api.GET('/api/v1/features/{id}/children', {
        params: { path: { id: id! }, query: params },
      })),
    enabled: !!id,
    placeholderData: keepPreviousData,
  });
}

export type FeatureLink = components['schemas']['FeatureLinkDto'];
export type FeatureLinkWrite = components['schemas']['FeatureLinkWriteRequest'];

/** Links in both directions; protected far endpoints arrive redacted. */
export function useFeatureLinks(id: string | undefined) {
  return useQuery({
    queryKey: queryKeys.featureLinks(id ?? ''),
    queryFn: () =>
      unwrap(api.GET('/api/v1/features/{id}/links', { params: { path: { id: id! } } })),
    enabled: !!id,
  });
}

/** Replaces the feature's outgoing links; incoming ones belong to the other feature. */
export function useSetFeatureLinks() {
  const invalidate = useInvalidateFeatures();
  const invalidateHistory = useInvalidateHistory();
  return useMutation({
    mutationFn: ({ id, links }: { id: string; links: FeatureLinkWrite[] }) =>
      unwrap(api.PUT('/api/v1/features/{id}/links', { params: { path: { id } }, body: { links } })),
    onSuccess: () => {
      invalidate();
      invalidateHistory();
    },
  });
}

export type FeatureShare = components['schemas']['FeatureShareDto'];
export type FeatureShareCreate = components['schemas']['FeatureShareCreateRequest'];
export type FeatureShareCreated = components['schemas']['FeatureShareCreatedDto'];
export type SharedFeatureEnvelope = components['schemas']['SharedFeatureEnvelopeDto'];

/** Share-link metadata only — tokens are shown once at mint time and never again. */
export function useFeatureShares(id: string | undefined, enabled = true) {
  return useQuery({
    queryKey: queryKeys.featureShares(id ?? ''),
    queryFn: () =>
      unwrap(api.GET('/api/v1/features/{id}/shares', { params: { path: { id: id! } } })),
    enabled: !!id && enabled,
    // Requires Share permission; a 403 is a settled answer, not worth retrying.
    retry: false,
  });
}

function useInvalidateFeatureShares() {
  const queryClient = useQueryClient();
  return (id: string) =>
    void queryClient.invalidateQueries({ queryKey: queryKeys.featureShares(id) });
}

/** Mints a share link; the response carries the one-time token. */
export function useCreateFeatureShare() {
  const invalidate = useInvalidateFeatureShares();
  return useMutation({
    mutationFn: ({ id, body }: { id: string; body: FeatureShareCreate }) =>
      unwrap(api.POST('/api/v1/features/{id}/shares', { params: { path: { id } }, body })),
    onSuccess: (_, { id }) => invalidate(id),
  });
}

export function useRevokeFeatureShare() {
  const invalidate = useInvalidateFeatureShares();
  return useMutation({
    mutationFn: ({ id, shareId }: { id: string; shareId: string }) =>
      unwrapVoid(api.DELETE('/api/v1/features/{id}/shares/{shareId}', {
        params: { path: { id, shareId } },
      })),
    onSuccess: (_, { id }) => invalidate(id),
  });
}

/**
 * The record a share link names, for the page that link opens. Read without a sign-in for a public
 * link; a link that needs an account answers 401 until the reader signs in, and then the same read
 * carries their bearer and their own access decides it. A wrong or withdrawn link answers 404; the
 * shared retry rule leaves both alone and tries again only after an answer that may change.
 */
export function useSharedFeature(token: string | undefined) {
  return useQuery({
    queryKey: queryKeys.sharedFeature(token ?? ''),
    queryFn: (): Promise<SharedFeatureEnvelope> =>
      unwrap(api.GET('/api/v1/shared/features/{token}', { params: { path: { token: token! } } })),
    enabled: !!token,
  });
}

export type CaveQrPublication = components['schemas']['CaveQrPublicationDto'];
export type PublicQr = components['schemas']['PublicQrDto'];

/**
 * Whether a cave's printed codes resolve for a visitor with no account, and the record of the
 * decision that last governed it. Not published is an answer rather than an absence, so this
 * always resolves to a document for a caller allowed to ask at all.
 */
export function useCaveQrPublication(id: string | undefined, enabled = true) {
  return useQuery({
    queryKey: queryKeys.caveQrPublication(id ?? ''),
    queryFn: () =>
      unwrap(api.GET('/api/v1/caves/{id}/qr-publication', { params: { path: { id: id! } } })),
    enabled: !!id && enabled,
    // Requires the right to share the cave; a 403 is a settled answer, not worth retrying.
    retry: false,
  });
}

function useInvalidateCaveQrPublication() {
  const queryClient = useQueryClient();
  return (id: string) =>
    void queryClient.invalidateQueries({ queryKey: queryKeys.caveQrPublication(id) });
}

/** Lets the cave's printed codes resolve for anyone. Publishing an already-published cave is the state asked for. */
export function usePublishCaveQr() {
  const invalidate = useInvalidateCaveQrPublication();
  return useMutation({
    mutationFn: (id: string) =>
      unwrap(api.POST('/api/v1/caves/{id}/qr-publication', { params: { path: { id } } })),
    onSuccess: (_, id) => invalidate(id),
  });
}

/** Stops them resolving. Withdrawing a cave nobody published is the state asked for, not an error. */
export function useRevokeCaveQr() {
  const invalidate = useInvalidateCaveQrPublication();
  return useMutation({
    mutationFn: (id: string) =>
      unwrapVoid(api.DELETE('/api/v1/caves/{id}/qr-publication', { params: { path: { id } } })),
    onSuccess: (_, id) => invalidate(id),
  });
}

/**
 * Imperative fetch for the anonymous printed-code landing page. No account is involved: a person
 * holding a phone at a cave entrance has none, which is the entire reason the route exists.
 */
export async function fetchPublicQr(code: string): Promise<PublicQr> {
  return unwrap(api.GET('/api/v1/public/qr/{code}', { params: { path: { code } } }));
}
