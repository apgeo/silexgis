// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import type { AdminSettings } from '../../api/hooks.ts';

/**
 * The installation's switch for repository builds, from the admin screen: it shows what the
 * server stored and sends the section back whole, in both directions.
 */

const put = vi.fn();

// Only the transport is replaced: the refusal type the wording is chosen by stays the real one.
vi.mock('../../api/client.ts', async (original) => ({
  ...(await original<typeof import('../../api/client.ts')>()),
  api: { PUT: (...args: unknown[]) => put(...args) },
}));

const { default: RepositoryBuildsSettingsForm } = await import('./RepositoryBuildsSettingsForm.tsx');

const onSaved = vi.fn();

function show(compileEveryCommit: boolean) {
  const settings = { repositoryBuilds: { compileEveryCommit } } as unknown as AdminSettings;
  return render(
    <App>
      <RepositoryBuildsSettingsForm settings={settings} onSaved={onSaved} />
    </App>,
  );
}

beforeEach(() => {
  onSaved.mockReset();
  put.mockReset().mockResolvedValue({ data: { repositoryBuilds: { compileEveryCommit: true } }, error: undefined });
});
afterEach(cleanup);

describe('RepositoryBuildsSettingsForm', () => {
  it.each([
    [false, true],
    [true, false],
  ])('shows the stored switch (%s) and saves it turned to %s', async (stored, saved) => {
    show(stored);
    const every = await screen.findByRole('switch', { name: i18n.t('admin.messaging.compileEveryCommit') });
    await waitFor(() => expect((every as HTMLButtonElement).getAttribute('aria-checked')).toBe(String(stored)));

    fireEvent.click(every);
    fireEvent.click(screen.getByTestId('admin-repository-builds-save'));

    await waitFor(() =>
      expect(put).toHaveBeenCalledWith('/api/v1/admin/settings/repository-builds', {
        body: { compileEveryCommit: saved },
      }),
    );
    await waitFor(() => expect(onSaved).toHaveBeenCalledTimes(1));
  });

  it('says why a refused save did not go through, and does not report it saved', async () => {
    put.mockResolvedValue({ data: undefined, error: { code: 'access.forbidden' } });
    show(false);

    fireEvent.click(screen.getByTestId('admin-repository-builds-save'));

    expect(await screen.findByText(i18n.t('admin.settingsProblems.forbidden'))).toBeInTheDocument();
    expect(onSaved).not.toHaveBeenCalled();
  });
});
