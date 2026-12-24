// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { GitServerAdmin, GitServerRepository } from '../../api/hooks.ts';
import { ageText, repositoryDeletable } from '../../components/gitAccess/gitServerAdmin.ts';

/**
 * The administrators' page of the installation's own git server: what it says when the server is
 * somebody else's, when access on it is late, what the last run found that SilexGIS did not make,
 * and the two acts behind a typed name — deleting a repository, and opening one to people who may
 * not see a cave it once held. Every name below is invented.
 */

const sync = vi.fn();
const deleteRepository = vi.fn();
const releaseCave = vi.fn();
const resume = vi.fn();
let state: GitServerAdmin | undefined;
let readError: unknown = null;

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return {
    ...actual,
    useGitServerAdmin: () => ({
      data: state,
      isPending: state === undefined && readError === null,
      isError: readError !== null,
      error: readError,
      refetch: vi.fn(),
    }),
    useSyncGitServer: () => ({ mutateAsync: sync, isPending: false }),
    useDeleteGitHostedRepository: () => ({ mutateAsync: deleteRepository, isPending: false }),
    useRemoveGitHostedRepositoryCave: () => ({ mutateAsync: releaseCave, isPending: false }),
    useReleaseGitHostedRepository: () => ({ mutateAsync: resume, isPending: false }),
  };
});

const { default: GitServerPage } = await import('./GitServerPage.tsx');

const repository = (over: Partial<GitServerRepository> = {}): GitServerRepository => ({
  name: 'invented-cave',
  state: 'active',
  collaborators: 3,
  sizeBytes: 2048,
  overFetchLimit: false,
  links: [{ projectId: 'p1', name: 'Invented link', caveId: 'c1', branch: 'main', protectBranch: false }],
  hiddenLinks: 0,
  caves: [{ caveId: 'c1', name: 'Invented Cave', linked: true, exists: true }],
  hiddenCaves: 0,
  queuedDraftBuilds: 0,
  heldAt: null,
  ...over,
});

const healthy = (over: Partial<GitServerAdmin> = {}): GitServerAdmin => ({
  enabled: true,
  reachable: true,
  inUseByOthers: false,
  version: '15.0.14+gitea-1.22.0',
  versionTested: true,
  publicUrl: 'https://git.example.invalid',
  lastSyncAt: new Date(Date.now() - 60_000).toISOString(),
  lastSyncOkAt: new Date(Date.now() - 60_000).toISOString(),
  stale: false,
  lastSyncError: null,
  accounts: 4,
  unknownAccounts: [],
  unownedRepositories: [],
  tokensRemovedWithoutRow: 0,
  quotaBytes: 1024 * 1024 * 1024,
  repositories: [repository()],
  ...over,
});

function show() {
  return render(
    <App>
      <GitServerPage />
    </App>,
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  sync.mockReset().mockResolvedValue(undefined);
  deleteRepository.mockReset().mockResolvedValue(undefined);
  releaseCave.mockReset().mockResolvedValue(undefined);
  resume.mockReset().mockResolvedValue(undefined);
  state = healthy();
  readError = null;
});

afterEach(cleanup);

describe('the git server page', () => {
  it('says the installation has no git server, and nothing else, where it has none', () => {
    state = healthy({ enabled: false });
    show();
    expect(screen.getByTestId('git-server-off')).toBeInTheDocument();
    expect(screen.queryByTestId('git-server-check-now')).toBeNull();
  });

  it('says a server in use by others is refused, in place of everything else', () => {
    state = healthy({ inUseByOthers: true });
    show();
    expect(screen.getByTestId('git-server-in-use')).toHaveTextContent(
      'This git server is already in use. SilexGIS needs a git server of its own.',
    );
    expect(screen.queryByTestId('git-server-repository')).toBeNull();
    expect(screen.queryByTestId('git-server-check-now')).toBeNull();
    expect(screen.queryByTestId('git-server-found')).toBeNull();
  });

  it('says a refusal to somebody who is not a full administrator', () => {
    state = undefined;
    readError = new ApiError(403, 'acl.forbidden', 'x');
    show();
    expect(screen.getByText('You need administrator rights to see this page.')).toBeInTheDocument();
  });

  it('shows how long ago access was last brought in line, in red once that is late', () => {
    show();
    expect(screen.getByTestId('git-server-age')).toHaveTextContent('Access on the git server was last updated 60 seconds ago.');
    expect(screen.getByTestId('git-server-age')).toHaveAttribute('data-stale', 'false');
    cleanup();

    state = healthy({ stale: true, lastSyncOkAt: new Date(Date.now() - 3 * 3600_000).toISOString(), lastSyncError: 'git_server.sync_incomplete' });
    show();
    expect(screen.getByTestId('git-server-age')).toHaveAttribute('data-stale', 'true');
    expect(screen.getByTestId('git-server-age').className).toContain('danger');
    expect(screen.getByTestId('git-server-last-error')).toHaveTextContent('could not remove');
  });

  it('says a version SilexGIS was not tested with, and a server that does not answer', () => {
    state = healthy({ versionTested: false, reachable: false });
    show();
    expect(screen.getByTestId('git-server-version-untested')).toBeInTheDocument();
    expect(screen.getByTestId('git-server-reachable')).toHaveTextContent('Not answering');
  });

  it('queues a check when asked', async () => {
    show();
    fireEvent.click(screen.getByTestId('git-server-check-now'));
    await waitFor(() => expect(sync).toHaveBeenCalled());
    expect(await screen.findByText('A check is queued.')).toBeInTheDocument();
  });

  it('lists what the last run found that SilexGIS did not make, and says foreign repositories are closed, not deleted', () => {
    state = healthy({ unknownAccounts: ['stranger'], unownedRepositories: ['stranger/side-project'], tokensRemovedWithoutRow: 2 });
    show();
    expect(screen.getByTestId('git-server-unknown-accounts')).toHaveTextContent('stranger');
    expect(screen.getByTestId('git-server-unowned')).toHaveTextContent(
      'Repositories SilexGIS did not create. They have been closed; remove them on the git server.',
    );
    expect(screen.getByTestId('git-server-tokens-removed')).toHaveTextContent('2 tokens were removed');
  });

  it('lists each repository with its links, its size, and the caves it is held to — those that cannot be seen only counted', () => {
    state = healthy({
      repositories: [
        repository({
          overFetchLimit: true,
          hiddenLinks: 1,
          hiddenCaves: 2,
          caves: [
            { caveId: 'c1', name: 'Invented Cave', linked: true, exists: true },
            { caveId: 'c2', name: 'Former Cave', linked: false, exists: true },
          ],
        }),
      ],
    });
    show();
    const row = screen.getByTestId('git-server-repository');
    expect(row).toHaveTextContent('Invented link');
    expect(row).toHaveTextContent('and 1 you may not see');
    expect(row).toHaveTextContent('and 2 you may not see');
    expect(within(row).getByTestId('git-server-over-limit')).toBeInTheDocument();
    const [linked, former] = within(row).getAllByTestId('git-server-cave');
    expect(linked).not.toHaveTextContent('Kept for the history');
    expect(within(linked!).queryByTestId('git-server-release-cave')).toBeNull();
    expect(former).toHaveTextContent('Kept for the history');
    // Only an archived repository no link uses can go.
    expect(within(row).queryByTestId('git-server-delete')).toBeNull();
  });

  it('opens a repository to people who may not see a cave only after saying so and the repository name typed', async () => {
    state = healthy({ repositories: [repository({ caves: [{ caveId: 'c2', name: 'Former Cave', linked: false, exists: true }] })] });
    show();
    fireEvent.click(screen.getByTestId('git-server-release-cave'));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByTestId('git-server-confirm-sentence')).toHaveTextContent(
      'People who may not see Former Cave will be able to clone this repository, with everything its history holds about that cave.',
    );
    const confirm = within(dialog).getByRole('button', { name: 'Stop holding it' });
    expect(confirm).toBeDisabled();
    fireEvent.change(within(dialog).getByTestId('git-server-confirm-name'), { target: { value: 'invented-cav' } });
    expect(confirm).toBeDisabled();
    fireEvent.change(within(dialog).getByTestId('git-server-confirm-name'), { target: { value: 'invented-cave' } });
    expect(confirm).toBeEnabled();
    fireEvent.click(confirm);
    await waitFor(() => expect(releaseCave).toHaveBeenCalledWith({ name: 'invented-cave', caveId: 'c2', confirm: 'invented-cave' }));
  });

  it('marks a repository held for data newer than the database, and releases it only with its name typed', async () => {
    show();
    expect(screen.queryByTestId('git-server-held')).toBeNull();
    expect(screen.queryByTestId('git-server-resume')).toBeNull();
    cleanup();

    resume.mockRejectedValueOnce(new ApiError(409, 'git_server.repository_not_held', 'x'));
    state = healthy({ repositories: [repository({ heldAt: new Date(Date.now() - 60_000).toISOString() })] });
    show();
    expect(screen.getByTestId('git-server-held')).toHaveTextContent("Held: the git server's data is newer than the database");
    fireEvent.click(screen.getByTestId('git-server-resume'));
    const dialog = await screen.findByRole('dialog');
    const confirm = within(dialog).getByRole('button', { name: 'Release it' });
    expect(confirm).toBeDisabled();
    fireEvent.change(within(dialog).getByTestId('git-server-confirm-name'), { target: { value: 'invented-cave' } });
    fireEvent.click(confirm);
    await waitFor(() => expect(resume).toHaveBeenCalledWith({ name: 'invented-cave', confirm: 'invented-cave' }));
    expect(await screen.findByText('This repository is not held.')).toBeInTheDocument();
  });

  it('deletes an archived repository no link uses, after its name is typed, and says a refusal in words', async () => {
    deleteRepository.mockRejectedValue(new ApiError(409, 'git_server.repository_in_use', 'x'));
    state = healthy({ repositories: [repository({ state: 'archived', links: [], caves: [] })] });
    show();
    fireEvent.click(screen.getByTestId('git-server-delete'));
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent("Type the repository's name to delete it for good.");
    fireEvent.change(within(dialog).getByTestId('git-server-confirm-name'), { target: { value: 'invented-cave' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(deleteRepository).toHaveBeenCalledWith({ name: 'invented-cave', confirm: 'invented-cave' }));
    expect(await screen.findByText('A link still uses this repository.')).toBeInTheDocument();
  });
});

describe('repositoryDeletable', () => {
  it('holds only for an archived repository that no link uses, seen or not', () => {
    expect(repositoryDeletable(repository({ state: 'archived', links: [] }))).toBe(true);
    expect(repositoryDeletable(repository({ state: 'archived', links: [], hiddenLinks: 1 }))).toBe(false);
    expect(repositoryDeletable(repository({ state: 'active', links: [] }))).toBe(false);
    expect(repositoryDeletable(repository({ state: 'archived' }))).toBe(false);
  });

  it('holds as well for a repository gone from the git server that no link uses', () => {
    expect(repositoryDeletable(repository({ state: 'missing', links: [] }))).toBe(true);
    expect(repositoryDeletable(repository({ state: 'missing', links: [], hiddenLinks: 1 }))).toBe(false);
    expect(repositoryDeletable(repository({ state: 'missing' }))).toBe(false);
  });
});

describe('ageText', () => {
  it('says an age in the largest unit that reads naturally, in the language asked for', () => {
    expect(ageText(45, 'en')).toBe('45 seconds');
    expect(ageText(600, 'en')).toBe('10 minutes');
    expect(ageText(3 * 3600, 'en')).toBe('3 hours');
    expect(ageText(3 * 86_400, 'en')).toBe('3 days');
    expect(ageText(600, 'ro')).toContain('10');
  });
});
