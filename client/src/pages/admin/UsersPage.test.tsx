// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { AdminUser, AdminUserDetail } from '../../api/hooks.ts';

const createMutate = vi.fn();
const reinviteMutate = vi.fn();
const lockMutate = vi.fn();
const uploadReviewMutate = vi.fn();
const deleteMutate = vi.fn();
const resetMutate = vi.fn();
let rights = 'read, write, delete, create';
let callerIsFullAdmin = true;
let groupRights = 'read';
type UsersPageAnswer = { items: AdminUser[]; page: number; pageSize: number; totalItems: number };
// What the account list answers for the page asked; null stands for a read that failed.
let usersAnswer: (params: { page: number; pageSize: number }) => UsersPageAnswer | null;
let usersError: unknown = null;
const usersRefetch = vi.fn();
// Every page the register asked for, in order.
const pagesAsked: number[] = [];
let meKnown = true;

function account(overrides: Partial<AdminUser>): AdminUser {
  return {
    id: 'u-1',
    label: 'Ana Pop',
    email: 'ana@example.test',
    emailConfirmed: true,
    isLockedOut: false,
    lockoutEnd: null,
    isFullAdministrator: false,
    hasPassword: true,
    twoFactorEnabled: false,
    caverId: null,
    createdAt: '2026-09-01T10:00:00Z',
    uploadsNeedReview: false,
    ...overrides,
  };
}

const accounts: AdminUser[] = [
  account({
    id: 'me',
    label: 'Operator',
    email: 'op@example.test',
    isFullAdministrator: true,
    twoFactorEnabled: true,
  }),
  account({ id: 'ana', label: 'Ana Pop' }),
  account({ id: 'rev', label: 'Rareș Held', email: 'rares@example.test', uploadsNeedReview: true }),
  account({ id: 'ion', label: 'Ion Blocat', email: 'ion@example.test', isLockedOut: true, hasPassword: false }),
  account({ id: 'dana', label: 'Dana Cheie', email: 'dana@example.test', twoFactorEnabled: true }),
  account({
    id: 'sef',
    label: 'Alt Administrator',
    email: 'sef@example.test',
    isFullAdministrator: true,
    twoFactorEnabled: true,
  }),
];

const danaDetail: AdminUserDetail = {
  ...account({ id: 'dana', label: 'Dana Cheie', email: 'dana@example.test', twoFactorEnabled: true }),
  permissionGroups: [
    { id: 'g-editors', name: 'Editori', direct: true, through: [] },
    { id: 'g-club', name: 'Cartografi', direct: false, through: [{ id: 'c-1', name: 'Clubul A' }] },
  ],
};

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return {
    hasAccessAction: actual.hasAccessAction,
    useCapabilities: () => ({
      data: { domains: { users: rights, permissionGroups: groupRights }, isFullAdmin: callerIsFullAdmin },
    }),
    useAdminUser: () => ({ data: danaDetail, isPending: false, isError: false }),
    useResetAdminUserTwoFactor: () => ({ mutateAsync: resetMutate, isPending: false }),
    useMe: () => ({ data: meKnown ? { id: 'me' } : undefined }),
    useAdminUsers: (params: { page: number; pageSize: number }) => {
      pagesAsked.push(params.page);
      const data = usersAnswer(params);
      return {
        data: data ?? undefined,
        isFetching: false,
        isError: data === null,
        error: data === null ? usersError : null,
        refetch: usersRefetch,
      };
    },
    useCreateAdminUser: () => ({ mutateAsync: createMutate, isPending: false }),
    useReinviteAdminUser: () => ({ mutateAsync: reinviteMutate, isPending: false }),
    useSetAdminUserLocked: () => ({ mutateAsync: lockMutate, isPending: false }),
    useSetAdminUserUploadReview: () => ({ mutateAsync: uploadReviewMutate, isPending: false }),
    useDeleteAdminUser: () => ({ mutateAsync: deleteMutate, isPending: false }),
  };
});

const phone = vi.hoisted(() => ({ on: false }));
vi.mock('../../hooks/useIsMobile.ts', () => ({ useIsMobile: () => phone.on }));

const { default: UsersPage } = await import('./UsersPage.tsx');
const { userAdminProblem } = await import('./userAdminProblems.ts');

beforeEach(async () => {
  await i18n.changeLanguage('en');
  rights = 'read, write, delete, create';
  callerIsFullAdmin = true;
  groupRights = 'read';
  resetMutate.mockReset().mockResolvedValue({});
  createMutate.mockReset();
  reinviteMutate.mockReset();
  lockMutate.mockReset().mockResolvedValue({});
  uploadReviewMutate.mockReset().mockResolvedValue({});
  deleteMutate.mockReset().mockResolvedValue(undefined);
  usersAnswer = () => ({ items: accounts, page: 1, pageSize: 25, totalItems: accounts.length });
  usersError = null;
  usersRefetch.mockReset();
  pagesAsked.length = 0;
  meKnown = true;
  phone.on = false;
});
afterEach(cleanup);

function show() {
  return render(
    <MemoryRouter>
      <App>
        <UsersPage />
      </App>
    </MemoryRouter>,
  );
}

function row(name: string) {
  return screen.getByText(name).closest('tr') as HTMLElement;
}

/** Opens an account row's actions menu and returns what it offers; none when the row has no menu. */
async function menuItemsOf(name: string): Promise<HTMLElement[]> {
  const more = within(row(name)).queryByRole('button', { name: /More actions/ });
  if (!more) {
    return [];
  }
  fireEvent.click(more);
  const menu = (await screen.findAllByRole('menu')).at(-1)!;
  return within(menu).getAllByRole('menuitem');
}

async function labelsOf(name: string): Promise<string[]> {
  const items = (await menuItemsOf(name)).map((item) => item.textContent ?? '');
  // Close it again so the next row's menu is the last one opened.
  fireEvent.keyDown(document.activeElement ?? document.body, { key: 'Escape' });
  return items;
}

async function chooseFromMenu(name: string, item: RegExp) {
  const found = (await menuItemsOf(name)).find((entry) => item.test(entry.textContent ?? ''));
  if (!found) {
    throw new Error(`no ${item} in the menu of ${name}`);
  }
  fireEvent.click(found);
}

describe('UsersPage', () => {
  it('draws each account as a card of its own on a phone, every value named, and a table on a wide screen', () => {
    phone.on = true;
    show();
    const ana = screen.getByText('Ana Pop');
    expect(ana.closest('.table-stacked-on-phone')).not.toBeNull();
    expect(within(row('Ana Pop')).getByText('Can sign in').closest('td')).toHaveAttribute('data-label', 'Status');
    cleanup();

    phone.on = false;
    show();
    expect(screen.getByText('Ana Pop').closest('.table-stacked-on-phone')).toBeNull();
  });

  it('says of each account whether it can sign in, and offers nothing that would act on the caller', async () => {
    show();

    expect(within(row('Ion Blocat')).getByText('Locked')).toBeInTheDocument();
    expect(within(row('Ion Blocat')).getByText('No password yet')).toBeInTheDocument();
    expect(within(row('Ana Pop')).getByText('Can sign in')).toBeInTheDocument();
    expect(within(row('Operator')).getByText('Full administrator')).toBeInTheDocument();

    // The server refuses both on the caller's own account, so neither is offered there.
    const own = row('Operator');
    expect(within(own).getByText('you')).toBeInTheDocument();
    expect(within(own).queryByRole('button', { name: /Lock/ })).toBeNull();
    expect(await labelsOf('Operator')).not.toContain('Delete');

    expect(within(row('Ion Blocat')).getByRole('button', { name: /Unlock/ })).toBeInTheDocument();
    expect(await labelsOf('Ion Blocat')).toContain('Send the invitation again');
    expect(await labelsOf('Ana Pop')).not.toContain('Send the invitation again');
  });

  it('keeps Lock on the row and puts the other account actions in one menu, Delete last', async () => {
    show();

    const ana = row('Ana Pop');
    expect(within(ana).getByRole('button', { name: /Lock/ })).toBeInTheDocument();
    // In Romanian the wide buttons pushed Delete off the screen; the row now holds one short button
    // and a menu whatever the language.
    expect(within(ana).queryByRole('button', { name: /Delete/ })).toBeNull();
    expect(within(ana).queryByRole('button', { name: /Hold uploads for review/ })).toBeNull();

    const items = await menuItemsOf('Ana Pop');
    expect(items.map((item) => item.textContent)).toEqual(['Hold uploads for review', 'Delete']);
    // The browser specs find the mark's switch by this id inside the menu.
    expect(items[0]).toHaveAttribute('data-testid', 'user-upload-review-toggle');
  });

  it('marks an account for upload review and clears the mark', async () => {
    show();

    // The mark is said on the account that has it and on no other.
    expect(within(row('Rareș Held')).getByText('Uploads need review')).toBeTruthy();
    expect(within(row('Ana Pop')).queryByText('Uploads need review')).toBeNull();

    await chooseFromMenu('Ana Pop', /Hold uploads for review/);
    await waitFor(() => expect(uploadReviewMutate).toHaveBeenCalledWith({ id: 'ana', uploadsNeedReview: true }));

    await chooseFromMenu('Rareș Held', /Stop holding uploads/);
    await waitFor(() => expect(uploadReviewMutate).toHaveBeenCalledWith({ id: 'rev', uploadsNeedReview: false }));
  });

  it('offers the upload-review mark only with the right to write accounts, and not above the caller', async () => {
    rights = 'read';
    show();
    expect(await labelsOf('Ana Pop')).not.toContain('Hold uploads for review');

    rights = 'read, write';
    callerIsFullAdmin = false;
    cleanup();
    show();
    // A full administrator's account is out of reach of a caller who is not one.
    expect(await labelsOf('Alt Administrator')).not.toContain('Hold uploads for review');
    expect(await labelsOf('Ana Pop')).toContain('Hold uploads for review');
  });

  it('offers only the controls the caller holds the right for', async () => {
    rights = 'read';
    show();

    expect(screen.queryByRole('button', { name: /Invite someone/ })).toBeNull();
    expect(within(row('Ana Pop')).queryByRole('button', { name: /Lock/ })).toBeNull();
    expect(await labelsOf('Ana Pop')).toEqual([]);
  });

  it('locks an account and lets a locked one back in', async () => {
    show();

    fireEvent.click(within(row('Ana Pop')).getByRole('button', { name: /Lock/ }));
    await waitFor(() => expect(lockMutate).toHaveBeenCalledWith({ id: 'ana', locked: true }));

    fireEvent.click(within(row('Ion Blocat')).getByRole('button', { name: /Unlock/ }));
    await waitFor(() => expect(lockMutate).toHaveBeenCalledWith({ id: 'ion', locked: false }));
  });

  it('names the account in the delete confirmation, and says why the last administrator stays', async () => {
    deleteMutate.mockRejectedValue(new ApiError(409, 'permission_group.last_full_admin'));
    show();

    await chooseFromMenu('Ana Pop', /Delete/);
    expect((await screen.findAllByText('Delete the account of Ana Pop?')).length).toBeGreaterThan(0);

    const confirm = screen.getAllByRole('button', { name: 'Delete' }).at(-1)!;
    fireEvent.click(confirm);

    await waitFor(() => expect(deleteMutate).toHaveBeenCalledWith('ana'));
    expect(await screen.findByText(/This is the last full administrator who can sign in/)).toBeInTheDocument();
  });

  it('offers a second-factor reset only where there is one to reset and the caller may', async () => {
    show();

    const reset = 'Reset second factor';
    expect(within(row('Dana Cheie')).getByText('Second factor on')).toBeInTheDocument();
    expect(await labelsOf('Dana Cheie')).toContain(reset);
    expect(await labelsOf('Alt Administrator')).toContain(reset);
    expect(await labelsOf('Ana Pop')).not.toContain(reset);
    expect(await labelsOf('Operator')).not.toContain(reset);
  });

  it('keeps a full administrator\'s second factor to full administrators, and needs the write right', async () => {
    callerIsFullAdmin = false;
    const { unmount } = show();
    expect(await labelsOf('Dana Cheie')).toContain('Reset second factor');
    expect(await labelsOf('Alt Administrator')).not.toContain('Reset second factor');
    // Lock and delete stop at the same seat.
    expect(within(row('Alt Administrator')).queryByRole('button', { name: /Lock/ })).toBeNull();
    expect(await labelsOf('Alt Administrator')).not.toContain('Delete');
    expect(within(row('Ana Pop')).getByRole('button', { name: /Lock/ })).toBeInTheDocument();
    expect(await labelsOf('Ana Pop')).toContain('Delete');
    unmount();

    rights = 'read';
    show();
    expect(await labelsOf('Dana Cheie')).not.toContain('Reset second factor');
  });

  it('says in the confirmation what a reset does, and resets on confirming', async () => {
    show();

    await chooseFromMenu('Dana Cheie', /Reset second factor/);
    expect((await screen.findAllByText('Reset the second factor of Dana Cheie?')).length).toBeGreaterThan(0);
    expect(screen.getByText(/signed out on every device and are told by email/)).toBeInTheDocument();

    fireEvent.click(screen.getAllByRole('button', { name: 'Reset second factor' }).at(-1)!);
    await waitFor(() => expect(resetMutate).toHaveBeenCalledWith('dana'));
    expect(await screen.findByText('The second factor of Dana Cheie was reset.')).toBeInTheDocument();
  });

  it('puts a refused reset into words', async () => {
    resetMutate.mockRejectedValue(new ApiError(403, 'access_entry.exceeds_own_rights'));
    show();

    await chooseFromMenu('Alt Administrator', /Reset second factor/);
    fireEvent.click((await screen.findAllByRole('button', { name: 'Reset second factor' })).at(-1)!);

    expect(
      await screen.findByText(/Only a full administrator can lock, unlock, delete or reset the second factor/),
    ).toBeInTheDocument();
  });

  it('lists the permission groups of an opened account, each linking to where membership is edited', async () => {
    show();

    fireEvent.click(within(row('Dana Cheie')).getByRole('button', { name: /expand/i }));
    const groups = await screen.findByTestId('account-groups-dana');

    expect(within(groups).getByRole('link', { name: 'Editori' })).toHaveAttribute(
      'href',
      '/admin/permission-groups?group=g-editors',
    );
    expect(within(groups).getByText('member')).toBeInTheDocument();
    expect(within(groups).getByRole('link', { name: 'Cartografi' })).toBeInTheDocument();
    expect(within(groups).getByText('through Clubul A')).toBeInTheDocument();
  });

  it('names the groups without links for a caller who cannot open the permission-groups page', async () => {
    groupRights = '';
    show();

    fireEvent.click(within(row('Dana Cheie')).getByRole('button', { name: /expand/i }));
    const groups = await screen.findByTestId('account-groups-dana');
    expect(within(groups).getByText('Editori')).toBeInTheDocument();
    expect(within(groups).queryByRole('link')).toBeNull();
  });

  it('hands the set-password link over when the invitation could not be mailed', async () => {
    createMutate.mockResolvedValue({
      user: account({ id: 'new', label: 'Maria Noua', email: 'maria@example.test', hasPassword: false }),
      invitationSent: false,
      setPasswordUrl: 'https://club.example.test/reset-password?email=maria&token=abc&invite=1',
      expiresHours: 24,
    });
    show();

    fireEvent.click(screen.getByRole('button', { name: /Invite someone/ }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: '  Maria Noua ' } });
    fireEvent.change(within(dialog).getByLabelText('Email address'), { target: { value: 'maria@example.test' } });
    fireEvent.click(within(dialog).getByRole('button', { name: /Open the account/ }));

    await waitFor(() =>
      expect(createMutate).toHaveBeenCalledWith({ email: 'maria@example.test', displayName: 'Maria Noua' }),
    );
    expect(await screen.findByText('Hand this link over')).toBeInTheDocument();
    expect(screen.getByTestId('hand-over-link')).toHaveTextContent(
      'https://club.example.test/reset-password?email=maria&token=abc&invite=1',
    );
    expect(screen.getByText(/it is shown only this once/)).toBeInTheDocument();
  });

  it('says a mailed invitation went, and shows no link', async () => {
    createMutate.mockResolvedValue({
      user: account({ id: 'new', label: 'Maria Noua', email: 'maria@example.test', hasPassword: false }),
      invitationSent: true,
      setPasswordUrl: null,
      expiresHours: 24,
    });
    show();

    fireEvent.click(screen.getByRole('button', { name: /Invite someone/ }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'Maria Noua' } });
    fireEvent.change(within(dialog).getByLabelText('Email address'), { target: { value: 'maria@example.test' } });
    fireEvent.click(within(dialog).getByRole('button', { name: /Open the account/ }));

    expect(await screen.findByText('An invitation was sent to maria@example.test.')).toBeInTheDocument();
    expect(screen.queryByText('Hand this link over')).toBeNull();
  });

  it('puts a taken address on the address field', async () => {
    createMutate.mockRejectedValue(new ApiError(409, 'user.email_taken'));
    show();

    fireEvent.click(screen.getByRole('button', { name: /Invite someone/ }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'Ana' } });
    fireEvent.change(within(dialog).getByLabelText('Email address'), { target: { value: 'ana@example.test' } });
    fireEvent.click(within(dialog).getByRole('button', { name: /Open the account/ }));

    expect(await within(dialog).findByText('An account with this address already exists.')).toBeInTheDocument();
  });

  it('says which kinds of record keep an account from being deleted, with their counts, in both languages', () => {
    const refusal = new ApiError(409, 'user.delete_blocked', undefined, {
      code: 'user.delete_blocked',
      blocking: [{ kind: 'trips', count: 3 }, { kind: 'albums', count: 1 }],
    });
    expect(userAdminProblem(refusal, i18n.getFixedT('en'))).toContain('trips (3), photo albums (1)');
    expect(userAdminProblem(refusal, i18n.getFixedT('ro'))).toContain('ture (3), albume foto (1)');
    expect(userAdminProblem(refusal, i18n.getFixedT('en'))).not.toContain(i18n.getFixedT('en')('admin.users.problems.deleteBlockedTiedGeodata'));
    // Layers and maps tied to a protected cave are not listed to everyone who reads the count.
    const geodata = new ApiError(409, 'user.delete_blocked', undefined, {
      code: 'user.delete_blocked',
      blocking: [{ kind: 'georeferenced_maps', count: 2 }],
    });
    for (const language of ['en', 'ro']) {
      const t = i18n.getFixedT(language);
      expect(userAdminProblem(geodata, t)).toContain(t('admin.users.problems.deleteBlockedTiedGeodata'));
      expect(t('admin.users.problems.deleteBlockedTiedGeodata')).not.toMatch(/^admin\./);
    }
    // Without the list the refusal is still a refusal, not a blank.
    const bare = new ApiError(409, 'user.delete_blocked');
    expect(userAdminProblem(bare, i18n.getFixedT('en'))).toBe(i18n.getFixedT('en')('common.saveFailed'));
  });

  it('has words for every refusal it names, in both languages', async () => {
    const t = i18n.getFixedT('ro');
    const codes = [
      'permission_group.last_full_admin', 'user.cannot_lock_self', 'user.cannot_delete_self',
      'user.email_taken', 'user.already_enterable', 'user.not_found', 'validation.failed',
      'access.create_forbidden', 'user.cannot_reset_own_two_factor', 'user.two_factor_not_enabled',
      'access_entry.exceeds_own_rights', 'user.cannot_change_own_review_mark',
    ];
    const generic = t('common.saveFailed');
    for (const code of codes) {
      const words = userAdminProblem(new ApiError(400, code), t);
      expect(words, code).not.toBe(generic);
      expect(words, code).not.toMatch(/^admin\./);
    }
  });
});

describe('UsersPage when the register cannot be shown as asked', () => {
  // A failure that is not a refusal must not look like an installation without accounts.
  it('says the accounts could not be loaded and offers to load them again', () => {
    usersError = new ApiError(500, 'internal');
    usersAnswer = () => null;
    show();

    expect(screen.getByText('The accounts could not be loaded.')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(usersRefetch).toHaveBeenCalledTimes(1);
  });

  // Deleting the only account on the last page leaves that page empty: the register steps back
  // to the last page that still has rows rather than showing an empty one.
  it('steps back to the last page with accounts when the page shown comes back empty', async () => {
    const many = Array.from({ length: 30 }, (_, i) => account({ id: `a-${i}`, label: `Account ${i}` }));
    let total = 30;
    usersAnswer = ({ page, pageSize }) => ({
      items: many.slice((page - 1) * pageSize, Math.min(total, page * pageSize)),
      page,
      pageSize,
      totalItems: total,
    });
    const view = show();
    fireEvent.click(screen.getByTitle('2'));
    expect(pagesAsked.at(-1)).toBe(2);

    // The five accounts of page two are deleted elsewhere; the list is read again.
    total = 25;
    view.rerender(
      <MemoryRouter>
        <App>
          <UsersPage />
        </App>
      </MemoryRouter>,
    );
    await waitFor(() => expect(pagesAsked.at(-1)).toBe(1));
  });

  // Until the caller's own account is known no row can be told apart from it, and the server
  // refuses locking or deleting oneself; nothing is offered that may turn out to be that.
  it('offers no action on any row before the caller\'s own account is known', () => {
    meKnown = false;
    show();

    expect(within(row('Operator')).queryByRole('button', { name: /Lock/ })).toBeNull();
    expect(within(row('Operator')).queryByRole('button', { name: /Delete/ })).toBeNull();
  });
});
