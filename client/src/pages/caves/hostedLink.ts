// SPDX-License-Identifier: AGPL-3.0-or-later
import type { PipelineProject, PipelineProjectRequest } from '../../api/hooks.ts';

/** Where a new link's repository is: made on the installation's own git server, one already there, or an address. */
export type LinkSource = 'hostedNew' | 'hostedExisting' | 'external';

/**
 * The address a repository on the installation's own git server is cloned from: what the server
 * says every one of them starts with, the name, and `.git` — the address the link will build, so a
 * person sees before saving exactly what they will clone. Nothing for a name not typed yet.
 */
export function hostedCloneAddress(cloneUrlPrefix: string, name: string | undefined): string | null {
  const trimmed = (name ?? '').trim();
  return trimmed === '' ? null : `${cloneUrlPrefix}${encodeURIComponent(trimmed)}.git`;
}

/**
 * The request's source half: a hosted repository in place of an address, never both. A hosted
 * link being changed names its own repository again, which keeps it where it is; its address,
 * user name and token are never sent, because they are the installation's to set.
 */
export function sourceRequest(
  source: LinkSource,
  values: {
    hostedName?: string;
    hostedExisting?: string;
    repositoryUrl: string;
    username?: string;
    token?: string;
    clearToken: boolean;
  },
  hostedProject: string | null,
): Pick<PipelineProjectRequest, 'repositoryUrl' | 'username' | 'token' | 'clearToken' | 'hosted'> {
  const hosted =
    hostedProject !== null
      ? { name: hostedProject, existing: true }
      : source === 'hostedNew'
        ? { name: (values.hostedName ?? '').trim(), existing: false }
        : source === 'hostedExisting'
          ? { name: values.hostedExisting ?? '', existing: true }
          : null;
  if (hosted) {
    return { repositoryUrl: '', username: null, token: null, clearToken: false, hosted };
  }
  return {
    repositoryUrl: values.repositoryUrl.trim(),
    username: values.username?.trim() || null,
    token: values.token?.trim() || null,
    clearToken: values.clearToken,
  };
}

/**
 * What a hosted link's last look failed with, where the general sentence would send the reader the
 * wrong way: a hosted link has no user name or token of its own to correct — SilexGIS signs in to
 * the installation's own server — so a refused sign-in is for an administrator to look into.
 */
export const HOSTED_POLL_ERROR_KEYS: Readonly<Record<string, string>> = {
  'pipeline.git_auth': 'pipelines.link.pollErrors.gitAuth',
};

/** How an empty repository answers a look at its branch: there is no branch there. */
const BRANCH_MISSING_CODE = 'pipeline.branch_missing';

/**
 * Whether a hosted repository looks empty: nothing seen on its branch, and the last look found no
 * branch there — which is how an empty repository answers — or has not been taken yet. A repository
 * somebody pushed to answers with a commit at the next look.
 */
export function hostedLooksEmpty(project: Pick<PipelineProject, 'hosted' | 'lastSeenCommit' | 'pollErrorCode'>): boolean {
  return (
    project.hosted != null &&
    project.lastSeenCommit == null &&
    (project.pollErrorCode == null || project.pollErrorCode === BRANCH_MISSING_CODE)
  );
}
