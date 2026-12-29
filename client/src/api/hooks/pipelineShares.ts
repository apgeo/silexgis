// SPDX-License-Identifier: AGPL-3.0-or-later
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../client.ts';
import type { components } from '../schema';
import { queryKeys } from './queryKeys.ts';
import { retryUnlessRefused, unwrap, unwrapVoid } from './shared.ts';

export type PipelineShares = components['schemas']['PipelineSharesDto'];
export type PipelineShare = components['schemas']['PipelineShareDto'];
export type PipelineShareItem = components['schemas']['PipelineShareItemDto'];
export type PipelineShareRequest = components['schemas']['PipelineShareRequest'];
export type PipelineShareOpenRequest = components['schemas']['PipelineShareOpenRequest'];
export type PipelineShareOptions = components['schemas']['PipelineShareOptionsDto'];
export type PipelineShareOption = components['schemas']['PipelineShareOptionDto'];
export type PipelineShareVersion = components['schemas']['PipelineShareVersionDto'];
export type PipelineShareProtection = components['schemas']['PipelineShareProtectionDto'];
export type PipelineShareAdminList = components['schemas']['PipelineShareAdminListDto'];
export type PipelineShareAdminItem = components['schemas']['PipelineShareAdminItemDto'];
export type PublicBuildShare = components['schemas']['PublicBuildShareDto'];
export type PublicBuildShareItem = components['schemas']['PublicBuildShareItemDto'];

/** The states a share can be in, by the steps the public read takes. */
export type PipelineShareState =
  | 'open'
  | 'waitingForAdministrator'
  | 'withdrawn'
  | 'ended'
  | 'closedProtected'
  | 'closedConfirmationLapsed'
  | 'closedCaveGone'
  | 'closedCavesChanged'
  | 'closedAutomatic'
  | 'closed'
  | 'switchedOff'
  | 'empty';

/** The closed states a share leaves by being confirmed again, over its caves as they are now. */
export const CONFIRMABLE_SHARE_STATES: ReadonlySet<string> = new Set([
  'closedCavesChanged',
  'closedCaveGone',
  'closedProtected',
  'closedConfirmationLapsed',
  'closed',
]);

/** The shares' own keys; under the pipelines' head so that a sweep of every pipeline answer reaches them too. */
export const pipelineShareKeys = {
  list: (projectId: string) => ['pipelines', 'shares', projectId] as const,
  options: (projectId: string, publication: number | null = null) => ['pipelines', 'shares', projectId, 'options', publication] as const,
  admin: ['pipelines', 'admin', 'shares'] as const,
  public: (token: string) => ['public-build-share', token] as const,
};

/** A link's shares, or only how many there are for somebody who may not manage them. */
export function usePipelineShares(projectId: string | undefined, enabled = true) {
  return useQuery({
    queryKey: pipelineShareKeys.list(projectId ?? ''),
    queryFn: () =>
      unwrap(api.GET('/api/v1/pipeline-projects/{projectId}/shares', { params: { path: { projectId: projectId! } } })),
    enabled: Boolean(projectId) && enabled,
    retry: retryUnlessRefused,
  });
}

/**
 * What the share dialog offers: the files that may be shared, of the newest version or of one
 * publication, the versions a share can be fixed to, the caves the link covers now, those of the
 * files' caves whose location is protected, those the files were made over and the link covers no more,
 * the longest life. While another version is asked for,
 * the last answer stays on the screen, marked as a placeholder: nothing may be confirmed over it.
 */
export function usePipelineShareOptions(projectId: string, enabled: boolean, publication: number | null = null) {
  return useQuery({
    queryKey: pipelineShareKeys.options(projectId, publication),
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/pipeline-projects/{projectId}/shares/options', {
          params: { path: { projectId }, query: publication === null ? {} : { publication } },
        }),
      ),
    placeholderData: keepPreviousData,
    enabled,
    retry: retryUnlessRefused,
    // The caves are what the person confirms: always the server's word as the dialog opens.
    staleTime: 0,
  });
}

/** Asks again what the card shows of a link's sharing: its shares, and the link's own counts and flags. */
function refreshShares(queryClient: ReturnType<typeof useQueryClient>, caveId: string, projectId: string) {
  void queryClient.invalidateQueries({ queryKey: pipelineShareKeys.list(projectId) });
  void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) });
}

/** Makes a share; the answer carries its address. */
export function useMakePipelineShare(caveId: string, projectId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: PipelineShareRequest) =>
      unwrap(api.POST('/api/v1/pipeline-projects/{projectId}/shares', { params: { path: { projectId } }, body })),
    onSettled: () => refreshShares(queryClient, caveId, projectId),
  });
}

/** Changes a share and confirms it again over the link's caves now. */
export function useChangePipelineShare(caveId: string, projectId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ shareId, body }: { shareId: string; body: PipelineShareRequest }) =>
      unwrap(
        api.PUT('/api/v1/pipeline-projects/{projectId}/shares/{shareId}', { params: { path: { projectId, shareId } }, body }),
      ),
    onSettled: () => refreshShares(queryClient, caveId, projectId),
  });
}

/** Withdraws a share for good. */
export function useWithdrawPipelineShare(caveId: string, projectId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (shareId: string) =>
      unwrapVoid(api.DELETE('/api/v1/pipeline-projects/{projectId}/shares/{shareId}', { params: { path: { projectId, shareId } } })),
    onSettled: () => refreshShares(queryClient, caveId, projectId),
  });
}

/** Every share of the installation that is neither withdrawn nor ended, for a full administrator. */
export function usePipelineSharesAdmin() {
  return useQuery({
    queryKey: pipelineShareKeys.admin,
    queryFn: () => unwrap(api.GET('/api/v1/admin/pipelines/shares')),
    retry: retryUnlessRefused,
  });
}

/** Whether an open share changed after a full administrator last looked at it: a file published since, or its words. */
export function shareIsMarked(share: Pick<PipelineShare, 'publishedSinceOpenedAt' | 'changedSinceOpenedAt'>): boolean {
  return Boolean(share.publishedSinceOpenedAt || share.changedSinceOpenedAt);
}

/**
 * What a full administrator was shown of a share, sent with its opening: the server refuses the
 * opening when the share or one of its files changed since, rather than open what nobody saw.
 */
export function seenOf(share: PipelineShare): PipelineShareOpenRequest {
  return { updatedAt: share.updatedAt, items: share.items.map((i) => ({ slug: i.slug, sha256: i.sha256 ?? null })) };
}

/** Opens a share to the public, or records a second look at an open one, naming what the administrator was shown. */
export function useOpenPipelineShare() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (share: PipelineShare) =>
      unwrap(
        api.POST('/api/v1/admin/pipelines/shares/{shareId}/open', { params: { path: { shareId: share.id } }, body: seenOf(share) }),
      ),
    onSettled: () => void queryClient.invalidateQueries({ queryKey: ['pipelines'] }),
  });
}

/** Withdraws every share of the installation at once. */
export function useRevokeAllPipelineShares() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => unwrap(api.POST('/api/v1/admin/pipelines/shares/revoke-all')),
    onSettled: () => void queryClient.invalidateQueries({ queryKey: ['pipelines'] }),
  });
}

/** The public page of a share, read with no session needed. Every refusal is the one not-found. */
export function usePublicBuildShare(token: string | undefined) {
  return useQuery({
    queryKey: pipelineShareKeys.public(token ?? ''),
    queryFn: () => unwrap(api.GET('/api/v1/public/builds/{token}', { params: { path: { token: token! } } })),
    enabled: Boolean(token),
    retry: retryUnlessRefused,
  });
}
