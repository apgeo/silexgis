// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import type { ActivityLogSettings, AdminSettings } from '../../api/hooks.ts';

/**
 * What the activity log records, from the admin screen: a named profile hides the switches and is
 * sent whole, a custom one opens them, and a refused save is said in words.
 */

const t = i18n.getFixedT('en');
const put = vi.fn();

vi.mock('../../api/client.ts', async (original) => ({
  ...(await original<typeof import('../../api/client.ts')>()),
  api: { PUT: (...args: unknown[]) => put(...args) },
}));

const { default: ActivityLogSettingsForm } = await import('./ActivityLogSettingsForm.tsx');

const stored: ActivityLogSettings = {
  profile: 'basic',
  signIns: true,
  changingActions: true,
  exports: true,
  refusedAttempts: true,
  backgroundJobs: false,
  browserErrors: false,
  pagesOpened: false,
  sensitiveReads: false,
  anonymousVisits: false,
  searchWords: false,
  networkAddress: false,
  browserDetails: false,
  appVersion: true,
  sendToCollector: false,
  keepSignInsDays: 365,
  keepActionsDays: 365,
  keepExportsDays: 365,
  keepJobsDays: 365,
  keepErrorsDays: 365,
  keepPagesDays: 365,
  keepVisitsDays: 365,
};

const onSaved = vi.fn();

function show() {
  const settings = { activityLog: stored, versions: { activityLog: 'v1' } } as unknown as AdminSettings;
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter>
        <App>
          <ActivityLogSettingsForm settings={settings} onSaved={onSaved} />
        </App>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  onSaved.mockReset();
  put.mockReset().mockResolvedValue({ data: { activityLog: stored }, error: undefined });
});
afterEach(cleanup);

describe('ActivityLogSettingsForm', () => {
  it('keeps the switches out of sight under a named profile', async () => {
    show();

    await waitFor(() => expect(screen.getByRole('radio', { name: new RegExp(`^${t('activityLog.settings.profiles.basic')}`) })).toHaveProperty('checked', true));
    expect(screen.getByTestId('activity-switches').hidden).toBe(true);
  });

  it('opens the switches for a custom profile, starting from what was saved, and sends them', async () => {
    show();

    fireEvent.click(await screen.findByRole('radio', { name: new RegExp(`^${t('activityLog.settings.profiles.custom')}`) }));
    await waitFor(() => expect(screen.getByTestId('activity-switches').hidden).toBe(false));
    expect(screen.getByTestId('activity-switch-signIns').getAttribute('aria-checked')).toBe('true');

    fireEvent.click(screen.getByTestId('activity-switch-pagesOpened'));
    fireEvent.click(screen.getByTestId('activity-settings-save'));

    await waitFor(() =>
      expect(put).toHaveBeenCalledWith('/api/v1/admin/settings/activity-log', {
        headers: { 'If-Match': '"v1"' },
        body: { ...stored, profile: 'custom', pagesOpened: true },
      }),
    );
    await waitFor(() => expect(onSaved).toHaveBeenCalledTimes(1));
  });

  it('lets every switch of a custom profile be set', async () => {
    show();

    fireEvent.click(await screen.findByRole('radio', { name: new RegExp(`^${t('activityLog.settings.profiles.custom')}`) }));
    for (const name of ['searchWords', 'backgroundJobs']) {
      expect(screen.getByTestId(`activity-switch-${name}`).hasAttribute('disabled')).toBe(false);
    }
  });

  it('says why a save was refused and does not report it saved', async () => {
    put.mockResolvedValue({ data: undefined, error: { code: 'validation.failed' } });
    show();

    await screen.findByTestId('activity-settings-save');
    fireEvent.click(screen.getByTestId('activity-settings-save'));

    expect(await screen.findByText(t('admin.settingsProblems.invalid'))).toBeTruthy();
    expect(onSaved).not.toHaveBeenCalled();
  });
});
