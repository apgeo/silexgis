// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../client.ts';
import type { components } from '../schema';
import { queryKeys } from './queryKeys.ts';
import { unwrap, unwrapVoid } from './shared.ts';

export type GitAccess = components['schemas']['GitAccessDto'];
export type GitAccount = components['schemas']['GitAccountDto'];
export type GitAccountState = components['schemas']['GitAccountState'];
export type GitRepositoryAccess = components['schemas']['GitRepositoryAccessDto'];
export type GitCollaboration = components['schemas']['GitCollaboration'];
export type GitToken = components['schemas']['GitTokenDto'];
export type GitTokenList = components['schemas']['GitTokenListDto'];
export type GitTokenCreated = components['schemas']['GitTokenCreatedDto'];
export type GitTokenAccess = components['schemas']['GitTokenAccess'];
export type GitTokenCreateRequest = components['schemas']['GitTokenCreateRequest'];
export type GitServerAdmin = components['schemas']['GitServerAdminDto'];
export type GitServerRepository = components['schemas']['GitServerRepositoryDto'];
export type GitServerCave = components['schemas']['GitServerCaveDto'];
export type GitHostedRepositoryState = components['schemas']['GitHostedRepositoryState'];

/**
 * The caller's place on the installation's own git server: whether there is one, the caller's
 * account there, and the repositories the reconciliation would let that account read.
 *
 * Every signed-in account may ask, and an installation without a git server answers
 * `enabled: false` — which is how every surface of it knows to show nothing.
 */
export function useGitAccess(enabled = true) {
  return useQuery({
    queryKey: queryKeys.gitAccess,
    queryFn: () => unwrap(api.GET('/api/v1/me/git-account')),
    enabled,
    // Whether there is a git server cannot change without a restart; the account and its
    // repositories change through this client's own writes, which ask again.
    staleTime: 60_000,
  });
}

/**
 * Whether anything of the git server is offered here. One home for the rule, so the settings
 * menu, the administrators' rail and the pages themselves cannot disagree.
 */
export function useGitServerShown(enabled = true): boolean {
  const { data } = useGitAccess(enabled);
  return enabled && data?.enabled === true;
}

/** Makes the caller an account on the git server under the name they chose; fixed from then on. */
export function useCreateGitAccount() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (username: string) => unwrap(api.POST('/api/v1/me/git-account', { body: { username } })),
    onSuccess: (answer) => {
      queryClient.setQueryData(queryKeys.gitAccess, answer);
      void queryClient.invalidateQueries({ queryKey: queryKeys.gitAll });
    },
  });
}

/** Closes the caller's git account; every token of it is revoked with it. */
export function useCloseGitAccount() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => unwrapVoid(api.DELETE('/api/v1/me/git-account')),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: queryKeys.gitAll }),
  });
}

/** The caller's git tokens — descriptions only — and the lifetimes a new one may be given. */
export function useGitTokens(enabled = true) {
  return useQuery({
    queryKey: queryKeys.gitTokens,
    queryFn: () => unwrap(api.GET('/api/v1/me/git-tokens')),
    enabled,
  });
}

/**
 * The lifetimes a new token may be given, shortest first, and the one the form starts on: the
 * server's default where it offers it, the longest offered otherwise.
 */
export function gitTokenLifetimeChoices(list: Pick<GitTokenList, 'offeredDays' | 'defaultDays'>): {
  days: number[];
  initial: number | undefined;
} {
  const days = [...new Set(list.offeredDays)].filter((d) => d > 0).sort((a, b) => a - b);
  const initial = days.includes(list.defaultDays) ? list.defaultDays : days[days.length - 1];
  return { days, initial };
}

/**
 * Makes a token. The answer carries the secret, the only time it exists anywhere the browser can
 * read it, so it is handed back to the caller to show once and is deliberately not put in the
 * query cache: the list is asked for again and answers descriptions only. Nor is it kept as the
 * mutation's last answer once the dialog that made it is gone (`gcTime: 0`).
 */
export function useCreateGitToken() {
  const queryClient = useQueryClient();
  return useMutation({
    gcTime: 0,
    mutationFn: (body: GitTokenCreateRequest) => unwrap(api.POST('/api/v1/me/git-tokens', { body })),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: queryKeys.gitTokens }),
  });
}

/** Revokes one of the caller's tokens; a git client holding it is refused from then on. */
export function useRevokeGitToken() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => unwrapVoid(api.DELETE('/api/v1/me/git-tokens/{id}', { params: { path: { id } } })),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: queryKeys.gitTokens }),
  });
}

/** How the git server stands, for a full administrator. */
export function useGitServerAdmin(enabled = true) {
  return useQuery({
    queryKey: queryKeys.gitServerAdmin,
    queryFn: () => unwrap(api.GET('/api/v1/admin/git-server')),
    enabled,
  });
}

/** Queues a reconciliation now; the page reads the state again so a quick run is seen. */
export function useSyncGitServer() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => unwrapVoid(api.POST('/api/v1/admin/git-server/sync')),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: queryKeys.gitServerAdmin }),
  });
}

/** Deletes an archived hosted repository no link uses; its name, typed, is the confirmation. */
export function useDeleteGitHostedRepository() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ name, confirm }: { name: string; confirm: string }) =>
      unwrapVoid(
        api.DELETE('/api/v1/admin/git-server/repositories/{name}', { params: { path: { name } }, body: { confirm } }),
      ),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: queryKeys.gitServerAdmin }),
  });
}

/**
 * Takes a cave out of the set a hosted repository is held to, which opens the repository to people
 * who may not see that cave; the repository's name, typed, is the confirmation.
 */
export function useRemoveGitHostedRepositoryCave() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ name, caveId, confirm }: { name: string; caveId: string; confirm: string }) =>
      unwrapVoid(
        api.POST('/api/v1/admin/git-server/repositories/{name}/caves/{caveId}/remove', {
          params: { path: { name, caveId } },
          body: { confirm },
        }),
      ),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: queryKeys.gitServerAdmin }),
  });
}

/**
 * Releases a repository held because the git server's data was found newer than the database: from
 * then on access to it follows the database again. The repository's name, typed, is the confirmation.
 */
export function useReleaseGitHostedRepository() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ name, confirm }: { name: string; confirm: string }) =>
      unwrapVoid(
        api.POST('/api/v1/admin/git-server/repositories/{name}/release', { params: { path: { name } }, body: { confirm } }),
      ),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: queryKeys.gitServerAdmin }),
  });
}
