// SPDX-License-Identifier: AGPL-3.0-or-later
import type { PipelineProject, PipelineProjectRequest } from '../../api/hooks.ts';

/** Where a new link's repository is: made on the installation's own git server, one already there, or an address. */
export type LinkSource = 'hostedNew' | 'hostedExisting' | 'external';

/**
 * A repository name proposed from the link's name as typed: lower case, digits and hyphens, at
 * most sixty. A proposal only — the person edits it, and the server decides what it takes.
 */
export function proposedRepositoryName(linkName: string): string {
  return linkName
    .normalize('NFKD')
    .replace(/[\u0300-\u036f]/g, '')
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-+|-+$/g, '')
    .slice(0, 60)
    .replace(/-+$/g, '');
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
