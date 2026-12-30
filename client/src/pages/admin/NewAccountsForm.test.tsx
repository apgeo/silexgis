// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import type { AdminSettings } from '../../api/hooks.ts';

/**
 * Which permission groups new accounts join, from the screen an administrator uses: the groups
 * offered, the whole list sent on a save with the version it was read at, a refusal said in words
 * from its code, and nothing to change for somebody who may not read the groups.
 */

const put = vi.fn();
const get = vi.fn();
let rights: string | undefined;

vi.mock('../../api/client.ts', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../api/client.ts')>()),
  api: {
    GET: (...args: unknown[]) => get(...args),
    PUT: (...args: unknown[]) => put(...args),
  },
}));

vi.mock('../../api/hooks.ts', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../api/hooks.ts')>()),
  useCapabilities: () => ({ data: { domains: { settings: 'read, write', permissionGroups: rights } } }),
}));

const { default: NewAccountsForm } = await import('./NewAccountsForm.tsx');

const t = i18n.getFixedT('en');
const onSaved = vi.fn();
const group = (slug: string, name: string) => ({ id: slug, slug, name, isProtected: false });

function show(slugs: string[]) {
  const settings = { newAccounts: { defaultPermissionGroups: slugs }, versions: { newAccounts: 'v7' } };
  render(
    <QueryClientProvider client={new QueryClient()}>
      <App>
        <NewAccountsForm settings={settings as unknown as AdminSettings} onSaved={onSaved} />
      </App>
    </QueryClientProvider>,
  );
  return screen.getByRole('combobox', { name: t('admin.messaging.newAccountsGroups') });
}

beforeEach(() => {
  rights = 'read, write';
  put.mockReset();
  onSaved.mockReset();
  get.mockReset().mockResolvedValue({
    data: [
      group('full-administrators', 'Full Administrators'),
      group('all-users', 'All Users'),
      group('diggers', 'Diggers of the club'),
      group('mappers', 'Mappers of the club'),
    ],
    error: undefined,
    response: new Response(null, { status: 200 }),
  });
});
afterEach(cleanup);

describe('NewAccountsForm', () => {
  it('offers the groups an account can be put in, and saves the whole list at the version read', async () => {
    const saved = { newAccounts: { defaultPermissionGroups: ['diggers', 'mappers'] } };
    put.mockResolvedValue({ data: saved, error: undefined });
    const field = show(['diggers']);
    expect(await screen.findByText('Diggers of the club')).toBeInTheDocument();

    fireEvent.mouseDown(field);
    const offered = await screen.findByTitle('Mappers of the club');
    expect(screen.queryByTitle(t('builtIn.permissionGroups.full-administrators'))).toBeNull();
    expect(screen.queryByTitle(t('builtIn.permissionGroups.all-users'))).toBeNull();

    fireEvent.click(offered);
    fireEvent.click(screen.getByRole('button', { name: t('common.save') }));
    await waitFor(() => expect(onSaved).toHaveBeenCalledWith(saved));
    expect(put).toHaveBeenCalledWith('/api/v1/admin/settings/new-accounts', {
      headers: { 'If-Match': '"v7"' },
      body: { defaultPermissionGroups: ['diggers', 'mappers'] },
    });
  });

  it('shows a name that belongs to no group as it is written, so that it can be taken off', async () => {
    show(['gone-group']);
    expect(await screen.findByText('gone-group')).toBeInTheDocument();
  });

  it.each([
    ['access_entry.exceeds_own_rights', 'admin.settingsProblems.defaultGroupExceedsOwnRights'],
    ['access_entry.removal_exceeds_own_rights', 'admin.settingsProblems.defaultGroupRemovalExceedsOwnRights'],
    ['settings.default_group_not_yours', 'admin.settingsProblems.defaultGroupNotYours'],
    ['settings.default_group_unknown', 'admin.settingsProblems.defaultGroupUnknown'],
    ['settings.default_group_full_administrators', 'admin.settingsProblems.defaultGroupFullAdministrators'],
  ])('says %s in words', async (code, key) => {
    put.mockResolvedValue({ data: undefined, error: { code } });
    show(['diggers']);
    fireEvent.click(screen.getByRole('button', { name: t('common.save') }));
    expect(await screen.findByText(t(key as 'common.save'))).toBeInTheDocument();
    expect(onSaved).not.toHaveBeenCalled();
  });

  it('shows what stands and nothing to change to somebody who may not read the groups', () => {
    rights = undefined;
    const field = show(['diggers']);
    expect(field).toBeDisabled();
    expect(screen.getByText('diggers')).toBeInTheDocument();
    expect(screen.getByText(t('admin.messaging.newAccountsReadOnly'))).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: t('common.save') })).toBeNull();
    expect(get).not.toHaveBeenCalled();
  });
});
