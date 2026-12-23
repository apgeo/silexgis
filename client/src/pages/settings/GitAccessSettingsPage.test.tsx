// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { GitAccess, GitToken, GitTokenList } from '../../api/hooks.ts';

/**
 * The page where a person asks for a git account and makes the tokens a git program signs in with.
 *
 * Under test is what the credentials force on the screen: the page is silent where there is no git
 * server; there is no password anywhere, in any state; a token's text is shown once, from the
 * creating answer, and closing it asks once more; a paused account says it comes back by itself;
 * and a refusal is said in the reader's words.
 *
 * Every name, address and token below is invented.
 */

const createAccount = vi.fn();
const closeAccount = vi.fn();
const createToken = vi.fn();
const revokeToken = vi.fn();
let access: GitAccess;
let accessState: { isPending: boolean; isError: boolean; error: unknown };
let tokens: GitTokenList;

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return {
    ...actual,
    useGitAccess: () => ({ data: access, refetch: vi.fn(), ...accessState }),
    useGitTokens: () => ({ data: tokens, isPending: false, isError: false, error: null, refetch: vi.fn() }),
    useCreateGitAccount: () => ({ mutateAsync: createAccount, isPending: false }),
    useCloseGitAccount: () => ({ mutateAsync: closeAccount, isPending: false }),
    useCreateGitToken: () => ({ mutateAsync: createToken, isPending: false }),
    useRevokeGitToken: () => ({ mutateAsync: revokeToken, isPending: false, variables: undefined }),
  };
});

const { default: GitAccessSettingsPage } = await import('./GitAccessSettingsPage.tsx');

const token = (over: Partial<GitToken> = {}): GitToken => ({
  id: 't1',
  name: 'Invented laptop',
  access: 'read',
  lastEight: 'a1b2c3d4',
  createdAt: '2026-12-01T10:00:00Z',
  expiresAt: '2027-12-01T10:00:00Z',
  ...over,
});

const withAccount = (over: Partial<NonNullable<GitAccess['account']>> = {}): GitAccess => ({
  enabled: true,
  reachable: true,
  publicUrl: 'https://git.example.invalid',
  proposedUsername: 'invented-person',
  account: { username: 'invented-person', state: 'active', suspended: false, createdAt: '2026-12-01T10:00:00Z', ...over },
  repositories: [
    { name: 'invented-cave', cloneUrl: 'https://git.example.invalid/silexgis/invented-cave.git', access: 'write', pushableBranches: ['main'] },
    { name: 'other-cave', cloneUrl: 'https://git.example.invalid/silexgis/other-cave.git', access: 'read', pushableBranches: [] },
  ],
});

function show() {
  return render(
    <App>
      <GitAccessSettingsPage />
    </App>,
  );
}

const noPasswordAnywhere = () => {
  expect(document.querySelector('input[type="password"]')).toBeNull();
  expect(screen.queryByText(/password/i)).toBeNull();
};

beforeEach(async () => {
  await i18n.changeLanguage('en');
  createAccount.mockReset().mockResolvedValue({});
  closeAccount.mockReset().mockResolvedValue(undefined);
  createToken.mockReset();
  revokeToken.mockReset().mockResolvedValue(undefined);
  accessState = { isPending: false, isError: false, error: null };
  access = { enabled: true, reachable: true, publicUrl: 'https://git.example.invalid', proposedUsername: 'invented-person', account: null, repositories: [] };
  tokens = { offeredDays: [30, 90, 365], defaultDays: 365, tokens: [] };
});

afterEach(cleanup);

describe('the git access page', () => {
  it('shows nothing of the git server where the installation has none', () => {
    access = { ...access, enabled: false };
    show();
    expect(screen.getByTestId('git-access-off')).toHaveTextContent('This installation has no git server.');
    expect(screen.queryByTestId('git-access-page')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Create git account' })).toBeNull();
  });

  it('without an account: says what one is for, proposes a name that can be edited, and makes the account under the name typed', async () => {
    show();
    expect(screen.getByText(/A git account lets you clone the repositories you may read here/)).toBeInTheDocument();
    expect(screen.getByText('This name cannot be changed later.')).toBeInTheDocument();
    const name = screen.getByTestId('git-account-username') as HTMLInputElement;
    expect(name.value).toBe('invented-person');
    noPasswordAnywhere();

    fireEvent.change(name, { target: { value: '  my-own-name ' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create git account' }));
    await waitFor(() => expect(createAccount).toHaveBeenCalledWith('my-own-name'));
  });

  it('says a taken name in words, not as a general failure', async () => {
    createAccount.mockRejectedValue(new ApiError(409, 'git_account.name_taken', 'x'));
    show();
    fireEvent.click(screen.getByRole('button', { name: 'Create git account' }));
    expect(await screen.findByText('That name is taken. Choose another.')).toBeInTheDocument();
  });

  it('says when the git server cannot be reached, and offers no account it could not make', () => {
    access = { ...access, reachable: false };
    show();
    expect(screen.getByTestId('git-access-unreachable')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Create git account' })).toBeDisabled();
  });

  it('with an account: its name, the server, each repository with its clone address and access, and the branches it may push', () => {
    access = withAccount();
    tokens = { ...tokens, tokens: [token(), token({ id: 't2', name: 'Invented desktop', access: 'write', lastEight: 'zzzz9999' })] };
    show();
    expect(screen.getByTestId('git-account-name')).toHaveTextContent('invented-person');
    expect(screen.getByText('https://git.example.invalid')).toBeInTheDocument();
    const [first, second] = screen.getAllByTestId('git-repository-row');
    expect(first).toHaveTextContent('https://git.example.invalid/silexgis/invented-cave.git');
    expect(within(first!).getByTestId('git-repository-access')).toHaveTextContent('read and write');
    expect(within(first!).getByTestId('git-repository-push-direct')).toHaveTextContent('You can push main directly');
    expect(within(second!).getByTestId('git-repository-access')).toHaveTextContent('read');
    expect(within(second!).queryByTestId('git-repository-push-direct')).toBeNull();

    const rows = screen.getAllByTestId('git-token-row');
    expect(rows).toHaveLength(2);
    expect(rows[0]).toHaveTextContent('…a1b2c3d4');
    expect(rows[1]).toHaveTextContent('read and write');
    expect(screen.getByText('The git server has no pages to sign in to. Use a git program to read history.')).toBeInTheDocument();
    noPasswordAnywhere();
  });

  it('while the account is locked for a time, says git access is paused and comes back with the same tokens', () => {
    access = withAccount({ suspended: true });
    tokens = { ...tokens, tokens: [token()] };
    show();
    expect(screen.getByTestId('git-account-suspended')).toHaveTextContent(
      'Git access is paused while your account is locked. It comes back by itself, with the same tokens.',
    );
    expect(screen.getAllByTestId('git-token-row')).toHaveLength(1);
  });

  it('while the account is being made, says so and offers no tokens yet', () => {
    access = withAccount({ state: 'pending' });
    show();
    expect(screen.getByTestId('git-account-state')).toHaveTextContent('Being made');
    expect(screen.queryByTestId('git-token-new')).toBeNull();
    noPasswordAnywhere();
  });

  it('makes a token with the label, access and lifetime chosen, shows its text once, and asks before the dialog closes', async () => {
    access = withAccount();
    createToken.mockResolvedValue({ token: token({ id: 't9', name: 'Invented phone', access: 'write' }), secret: 'invented-secret-0123456789' });
    show();
    fireEvent.click(screen.getByTestId('git-token-new'));
    const dialog = await screen.findByRole('dialog');
    // The sentence of what a clone is is said before anything is made.
    expect(dialog).toHaveTextContent('Taking access away later does not take that copy back.');
    fireEvent.change(within(dialog).getByTestId('git-token-name'), { target: { value: ' Invented phone ' } });
    fireEvent.click(within(dialog).getByRole('radio', { name: 'read and write' }));
    fireEvent.click(within(dialog).getByTestId('git-token-make'));

    await waitFor(() => expect(createToken).toHaveBeenCalledWith({ name: 'Invented phone', access: 'write', expiresInDays: 365 }));
    const secret = (await screen.findByTestId('git-token-secret')) as HTMLTextAreaElement;
    expect(secret.value).toBe('invented-secret-0123456789');
    expect(screen.getByTestId('git-token-created')).toHaveTextContent('Copy this token now. You will not see it again.');
    expect(screen.getByTestId('git-token-clone-line')).toHaveTextContent('git clone https://git.example.invalid/silexgis/invented-cave.git');
    // The text is shown, never put into the address the clone line gives.
    expect(screen.getByTestId('git-token-clone-line').textContent).not.toContain('invented-secret');

    fireEvent.click(screen.getByTestId('git-token-done'));
    expect(await screen.findByText('You will not see this token again.')).toBeInTheDocument();
    expect(screen.getByTestId('git-token-secret')).toBeInTheDocument();
  });

  it('offers the lifetimes the server offers, and starts on its default', async () => {
    access = withAccount();
    tokens = { offeredDays: [365, 30, 90, 30], defaultDays: 90, tokens: [] };
    show();
    fireEvent.click(screen.getByTestId('git-token-new'));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('90 days')).toBeInTheDocument();
  });

  it('revokes a token after asking, naming it', async () => {
    access = withAccount();
    tokens = { ...tokens, tokens: [token()] };
    show();
    fireEvent.click(screen.getByTestId('git-token-revoke'));
    expect(await screen.findByText('Revoke the token Invented laptop? Git programs that use it will be refused.')).toBeInTheDocument();
    fireEvent.click(screen.getAllByRole('button', { name: 'Revoke' }).at(-1)!);
    await waitFor(() => expect(revokeToken).toHaveBeenCalledWith('t1'));
  });

  it('closes the account after asking', async () => {
    access = withAccount();
    show();
    fireEvent.click(screen.getByTestId('git-account-close'));
    fireEvent.click((await screen.findAllByRole('button', { name: 'Close git account' })).at(-1)!);
    await waitFor(() => expect(closeAccount).toHaveBeenCalled());
  });
});
