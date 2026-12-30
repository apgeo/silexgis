// SPDX-License-Identifier: AGPL-3.0-or-later
import { keepPreviousData, useMutation, useQuery, useQueryClient, type QueryClient } from '@tanstack/react-query';
import { api, lastReadETag } from '../client.ts';
import { uploadWithProgress, type UploadProgress } from '../uploadWithProgress.ts';
import type { components } from '../schema';
import { retryUnlessRefused, unwrap, unwrapVoid } from './shared.ts';
import type { EntranceFeatureCollection, GeofileListParams, RasterMapListParams } from './types.ts';
import { queryKeys } from './queryKeys.ts';
import type { GeofileSourceOptions } from './imports.ts';

export type GeofileInfo = components['schemas']['GeofileDto'];
export type GeofileUpdate = components['schemas']['GeofileUpdateRequest'];

export function useGeofiles(params: GeofileListParams, pollWhileImporting = false) {
  return useQuery({
    queryKey: queryKeys.geofiles(params),
    queryFn: () => unwrap(api.GET('/api/v1/geofiles', { params: { query: params } })),
    placeholderData: keepPreviousData,
    // Imports run in a background job — keep the table live until they settle.
    refetchInterval: pollWhileImporting
      ? (query) =>
          query.state.data?.items.some(
            (g) => g.importStatus === 'uploaded' || g.importStatus === 'importing' || g.replacementPending,
          )
            ? 2000
            : false
      : false,
  });
}

/**
 * Reads the lists under a key again after a write, including one whose first read is still on its
 * way. Invalidating alone does not do that: a query that has no answer yet keeps the request
 * already running instead of starting another, and that request may have been answered by the
 * server before the write landed — so a file dropped while its tab was still loading never
 * appeared in the list. Cancelling first makes the next read start after the write.
 */
async function refreshAfterWrite(queryClient: QueryClient, queryKey: readonly unknown[]): Promise<void> {
  await queryClient.cancelQueries({ queryKey });
  await queryClient.invalidateQueries({ queryKey });
}

function useInvalidateGeofiles() {
  const queryClient = useQueryClient();
  return () => void refreshAfterWrite(queryClient, ['geofiles']);
}

/** A file to send, and who to tell how much of it has gone up. */
export interface FileUpload {
  file: File;
  onProgress?: (progress: UploadProgress) => void;
}

export function useUploadGeofile() {
  const invalidate = useInvalidateGeofiles();
  return useMutation({
    mutationFn: async ({ file, onProgress }: FileUpload): Promise<GeofileInfo> => {
      const form = new FormData();
      form.append('file', file, file.name);
      return uploadWithProgress<GeofileInfo>('/api/v1/geofiles', form, { onProgress });
    },
    onSuccess: () => invalidate(),
  });
}

/**
 * Reads a layer from another file of the same format in place: its id, style, audience and cave stay.
 * `version` is the one the person was shown when they agreed to it; a layer changed since is refused.
 */
export function useReplaceGeofileFile() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, file, version }: { id: string; file: File; version?: string }): Promise<GeofileInfo> => {
      const form = new FormData();
      form.append('file', file, file.name);
      return uploadWithProgress<GeofileInfo>(`/api/v1/geofiles/${encodeURIComponent(id)}/file`, form, { ifMatch: version });
    },
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['geofiles'] });
      void queryClient.invalidateQueries({ queryKey: ['import-preview'] });
      void queryClient.invalidateQueries({ queryKey: ['geofile-columns'] });
    },
  });
}

/**
 * A record read afresh for an edit form, with the version the form's save has to carry.
 *
 * The update replaces every field, so the form must start from what the server holds now rather
 * than from a list row read minutes ago, and it must send the version it started from — not
 * whatever a later read filed — so a change made by somebody else meanwhile is refused instead of
 * written over.
 */
export interface ReadForEdit<T> {
  value: T;
  version: string | undefined;
}

/**
 * The geofile an edit form opens on. Kept out of the geofile list's cache family so a list
 * refresh under an open form does not read it again, and dropped as soon as the form closes so
 * the next opening reads again.
 */
export function useGeofileForEdit(id: string | undefined) {
  return useQuery({
    queryKey: ['geofile-edit', id ?? ''] as const,
    queryFn: async (): Promise<ReadForEdit<GeofileInfo>> => {
      const value = await unwrap(api.GET('/api/v1/geofiles/{id}', { params: { path: { id: id! } } }));
      return { value, version: lastReadETag(`/api/v1/geofiles/${id}`) };
    },
    enabled: Boolean(id),
    gcTime: 0,
    refetchOnWindowFocus: false,
    retry: retryUnlessRefused,
  });
}

export function useUpdateGeofile() {
  const invalidate = useInvalidateGeofiles();
  return useMutation({
    mutationFn: ({ id, body, version }: { id: string; body: GeofileUpdate; version?: string }) =>
      unwrap(
        api.PUT('/api/v1/geofiles/{id}', {
          params: { path: { id } },
          body,
          headers: version ? { 'If-Match': version } : undefined,
        }),
      ),
    onSuccess: () => invalidate(),
  });
}

export function useDeleteGeofile() {
  const invalidate = useInvalidateGeofiles();
  return useMutation({
    // Through the shared reader of refusals, so the code travels with the failure and the page
    // can say why a delete was refused rather than that it failed.
    mutationFn: (id: string) => unwrapVoid(api.DELETE('/api/v1/geofiles/{id}', { params: { path: { id } } })),
    onSuccess: () => invalidate(),
  });
}

export type WithheldLayer = components['schemas']['WithheldLayerDto'];

/** The signed-in account's own layers and maps that are tied to a cave it may not see. */
export function useWithheldLayers() {
  return useQuery({
    queryKey: queryKeys.withheldLayers,
    queryFn: () => unwrap(api.GET('/api/v1/me/withheld-layers')),
  });
}

export function useDeleteWithheldLayer() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) =>
      unwrapVoid(api.DELETE('/api/v1/me/withheld-layers/{id}', { params: { path: { id } } })),
    // Refused or done, the list is read again: a line whose cave was opened meanwhile is no longer here.
    onSettled: () => refreshAfterWrite(queryClient, queryKeys.withheldLayers),
  });
}

/** Imperative fetch used by the OpenLayers geofile-layer loader (not a hook). */
export async function fetchGeofileFeatureCollection(id: string, bbox: string): Promise<EntranceFeatureCollection> {
  return unwrap(api.GET('/api/v1/map/geofiles/{id}/features', { params: { path: { id }, query: { bbox } } }));
}

export type RasterMapInfo = components['schemas']['GeoreferencedMapDto'];
export type RasterMapUpdate = components['schemas']['GeoreferencedMapUpdateRequest'];

export function useRasterMaps(params: RasterMapListParams, pollWhileProcessing = false) {
  return useQuery({
    queryKey: queryKeys.rasterMaps(params),
    queryFn: () => unwrap(api.GET('/api/v1/georeferenced-maps', { params: { query: params } })),
    placeholderData: keepPreviousData,
    // COG normalization runs in a background job; the signed CogUrl also has a
    // 10-minute lifetime, so refresh periodically either way.
    refetchInterval: pollWhileProcessing
      ? (query) =>
          query.state.data?.items.some(
            (m) => m.status === 'uploaded' || m.status === 'processing',
          )
            ? 2000
            : 8 * 60_000
      : 8 * 60_000,
  });
}

function useInvalidateRasterMaps() {
  const queryClient = useQueryClient();
  return () => void refreshAfterWrite(queryClient, ['raster-maps']);
}

export function useUploadRasterMap() {
  const invalidate = useInvalidateRasterMaps();
  return useMutation({
    mutationFn: async ({ file, onProgress }: FileUpload): Promise<RasterMapInfo> => {
      const form = new FormData();
      form.append('file', file, file.name);
      return uploadWithProgress<RasterMapInfo>('/api/v1/georeferenced-maps', form, { onProgress });
    },
    onSuccess: () => invalidate(),
  });
}

/** The raster map an edit form opens on, read afresh for the reasons the geofile one is. */
export function useRasterMapForEdit(id: string | undefined) {
  return useQuery({
    queryKey: ['raster-map-edit', id ?? ''] as const,
    queryFn: async (): Promise<ReadForEdit<RasterMapInfo>> => {
      const value = await unwrap(api.GET('/api/v1/georeferenced-maps/{id}', { params: { path: { id: id! } } }));
      return { value, version: lastReadETag(`/api/v1/georeferenced-maps/${id}`) };
    },
    enabled: Boolean(id),
    gcTime: 0,
    refetchOnWindowFocus: false,
    retry: retryUnlessRefused,
  });
}

export function useUpdateRasterMap() {
  const invalidate = useInvalidateRasterMaps();
  return useMutation({
    mutationFn: ({ id, body, version }: { id: string; body: RasterMapUpdate; version?: string }) =>
      unwrap(
        api.PUT('/api/v1/georeferenced-maps/{id}', {
          params: { path: { id } },
          body,
          headers: version ? { 'If-Match': version } : undefined,
        }),
      ),
    onSuccess: () => invalidate(),
  });
}

export function useDeleteRasterMap() {
  const invalidate = useInvalidateRasterMaps();
  return useMutation({
    mutationFn: (id: string) =>
      unwrapVoid(api.DELETE('/api/v1/georeferenced-maps/{id}', { params: { path: { id } } })),
    onSuccess: () => invalidate(),
  });
}

export type RasterMapPlacement = components['schemas']['MapPlacementDto'];
export type RasterMapPlacementPreview = components['schemas']['MapPlacementPreviewDto'];
export type RasterMapRenderRequest = components['schemas']['MapSheetRenderRequest'];

/** Draws a map sheet's document again: another page, other layers or another resolution. */
export function useRenderRasterMap() {
  const invalidate = useInvalidateRasterMaps();
  return useMutation({
    mutationFn: ({ id, body }: { id: string; body: RasterMapRenderRequest }) =>
      unwrap(api.POST('/api/v1/georeferenced-maps/{id}/render', { params: { path: { id } }, body })),
    onSuccess: () => invalidate(),
  });
}

/**
 * Replaces a sheet's file in place — a PDF with a PDF, a picture with a picture. The sheet keeps its
 * name, its cave and, on the same page, its hand placement; the server draws it again in the background.
 */
export function useReplaceRasterSource() {
  const invalidate = useInvalidateRasterMaps();
  return useMutation({
    mutationFn: ({ id, file }: { id: string; file: File }): Promise<RasterMapInfo> => {
      const form = new FormData();
      form.append('file', file, file.name);
      return uploadWithProgress<RasterMapInfo>(`/api/v1/georeferenced-maps/${encodeURIComponent(id)}/source`, form);
    },
    onSuccess: () => invalidate(),
  });
}

/** Sets where a drawn sheet lies; the server then publishes it in the background. */
export function useSaveRasterPlacement() {
  const invalidate = useInvalidateRasterMaps();
  return useMutation({
    mutationFn: ({ id, body }: { id: string; body: RasterMapPlacement }) =>
      unwrap(api.PUT('/api/v1/georeferenced-maps/{id}/placement', { params: { path: { id } }, body })),
    onSuccess: () => invalidate(),
  });
}

/** Removes a hand placement; a document that carries its own place goes back to it. */
export function useClearRasterPlacement() {
  const invalidate = useInvalidateRasterMaps();
  return useMutation({
    mutationFn: (id: string) =>
      unwrap(api.DELETE('/api/v1/georeferenced-maps/{id}/placement', { params: { path: { id } } })),
    onSuccess: () => invalidate(),
  });
}

/**
 * Tries a placement on the sheet's small picture without keeping it. Nothing is cached: every
 * answer belongs to one arrangement of the points, and the caller passes a signal so a newer
 * arrangement can abort the request it supersedes.
 */
export function usePreviewRasterPlacement() {
  return useMutation({
    mutationFn: ({ id, body, signal }: { id: string; body: RasterMapPlacement; signal?: AbortSignal }) =>
      unwrap(
        api.POST('/api/v1/georeferenced-maps/{id}/placement/preview', {
          params: { path: { id } },
          body,
          signal,
        }),
      ),
  });
}

export type PlacementSystem = components['schemas']['PlacementSystemDto'];
export type SheetStationPoint = components['schemas']['SheetStationPointDto'];

/**
 * One map, watched while its publishing runs: asked again every two seconds until it settles.
 * Kept under the list's key, so every write that refreshes the list refreshes this too.
 */
export function useRasterMap(id: string | undefined, watch = false) {
  return useQuery({
    queryKey: ['raster-maps', 'detail', id ?? ''] as const,
    queryFn: () => unwrap(api.GET('/api/v1/georeferenced-maps/{id}', { params: { path: { id: id! } } })),
    enabled: Boolean(id) && watch,
    refetchInterval: (query) =>
      query.state.data?.status === 'uploaded' || query.state.data?.status === 'processing' ? 2000 : false,
  });
}

/** The coordinate systems control points may be typed in on this installation. */
export function usePlacementSystems() {
  return useQuery({
    queryKey: ['raster-maps', 'placement-systems'] as const,
    queryFn: () => unwrap(api.GET('/api/v1/georeferenced-maps/placement-systems')),
    staleTime: 30 * 60_000,
  });
}

/** Survey stations pinned on a sheet's picture, with where the survey puts them. */
export function useSheetStationPoints(id: string | undefined, enabled = true) {
  return useQuery({
    queryKey: ['raster-maps', 'station-points', id ?? ''] as const,
    queryFn: () =>
      unwrap(api.GET('/api/v1/georeferenced-maps/{id}/station-points', { params: { path: { id: id! } } })),
    enabled: Boolean(id) && enabled,
    retry: false,
  });
}

/** The sheet's placement as a IIIF Georeference Annotation, for saving to a file (not a hook). */
export async function fetchRasterAnnotation(id: string): Promise<unknown> {
  return unwrap(api.GET('/api/v1/georeferenced-maps/{id}/placement/annotation', { params: { path: { id } } }));
}

/** Places a sheet from a Georeference Annotation made here or in another editor. */
export function useImportRasterAnnotation() {
  const invalidate = useInvalidateRasterMaps();
  return useMutation({
    mutationFn: ({ id, annotation }: { id: string; annotation: unknown }) =>
      unwrap(
        api.PUT('/api/v1/georeferenced-maps/{id}/placement/annotation', {
          params: { path: { id } },
          body: annotation as never,
        }),
      ),
    onSuccess: () => invalidate(),
  });
}

/**
 * One imported file's description as a query object rather than as a hook, for code that asks
 * about a file outside React's render and still goes through the same cache under the same key.
 */
export function geofileQuery(id: string) {
  return {
    queryKey: queryKeys.geofile(id),
    queryFn: () => unwrap(api.GET('/api/v1/geofiles/{id}', { params: { path: { id } } })),
  };
}

export function useGeofile(id: string | undefined) {
  return useQuery({ ...geofileQuery(id ?? ''), enabled: Boolean(id) });
}

/**
 * The header of a delimited upload, so a wrong coordinate-column guess can be corrected.
 * Only a delimited upload has one — callers must not ask about anything else, because the
 * refusal is a browser console error on every review of a GPX.
 */
export function useGeofileColumns(geofileId: string | undefined, enabled = true) {
  return useQuery({
    queryKey: queryKeys.geofileColumns(geofileId ?? ''),
    queryFn: () =>
      unwrap(api.GET('/api/v1/geofiles/{id}/columns', { params: { path: { id: geofileId! } } })),
    enabled: Boolean(geofileId) && enabled,
    retry: false,
  });
}

export function useReimportGeofile() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, sourceOptions }: { id: string; sourceOptions?: GeofileSourceOptions }) =>
      unwrap(
        api.POST('/api/v1/geofiles/{id}/reimport', {
          params: { path: { id } },
          body: { sourceOptions: sourceOptions ?? null },
        }),
      ),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['geofiles'] });
      void queryClient.invalidateQueries({ queryKey: ['import-preview'] });
      void queryClient.invalidateQueries({ queryKey: ['geofile-columns'] });
    },
  });
}
