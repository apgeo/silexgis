// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import type { AdminSettings } from '../../api/hooks.ts';

/**
 * The limits on repository builds, from the admin screen: the stored bytes are shown as
 * gigabytes, typed gigabytes go back as bytes, 0 stays "no limit", and the section is sent whole.
 */

const put = vi.fn();

// Only the transport is replaced: the refusal type the wording is chosen by stays the real one.
vi.mock('../../api/client.ts', async (original) => ({
  ...(await original<typeof import('../../api/client.ts')>()),
  api: { PUT: (...args: unknown[]) => put(...args) },
}));

const { default: RepositoryBuildLimitsForm } = await import('./RepositoryBuildLimitsForm.tsx');

const GIB = 1024 * 1024 * 1024;
const onSaved = vi.fn();

function show(limits = { keepRuns: 50, keepNewestRuns: 3, projectStoreMaxBytes: 5 * GIB, storeMaxBytes: 20 * GIB }) {
  const settings = { repositoryBuildLimits: limits, versions: { repositoryBuildLimits: 'v1' } } as unknown as AdminSettings;
  return render(
    <App>
      <RepositoryBuildLimitsForm settings={settings} onSaved={onSaved} />
    </App>,
  );
}

function field(testId: string): HTMLInputElement {
  const host = screen.getByTestId(testId);
  return (host.tagName === 'INPUT' ? host : host.querySelector('input')) as HTMLInputElement;
}

beforeEach(() => {
  onSaved.mockReset();
  put.mockReset().mockResolvedValue({ data: { repositoryBuildLimits: {} }, error: undefined });
});
afterEach(cleanup);

describe('RepositoryBuildLimitsForm', () => {
  it('shows the stored limits in gigabytes and saves typed gigabytes as bytes', async () => {
    show();
    await waitFor(() => expect(field('admin-build-limits-store-max').value).toBe('20.00'));
    expect(field('admin-build-limits-project-max').value).toBe('5.00');
    expect(field('admin-build-limits-keep-runs').value).toBe('50');
    expect(field('admin-build-limits-keep-newest').value).toBe('3');

    fireEvent.change(field('admin-build-limits-project-max'), { target: { value: '2.5' } });
    fireEvent.change(field('admin-build-limits-store-max'), { target: { value: '0' } });
    fireEvent.change(field('admin-build-limits-keep-newest'), { target: { value: '5' } });
    fireEvent.click(screen.getByTestId('admin-build-limits-save'));

    await waitFor(() =>
      expect(put).toHaveBeenCalledWith('/api/v1/admin/settings/repository-build-limits', {
        headers: { 'If-Match': '"v1"' },
        body: { keepRuns: 50, keepNewestRuns: 5, projectStoreMaxBytes: 2.5 * GIB, storeMaxBytes: 0 },
      }),
    );
    await waitFor(() => expect(onSaved).toHaveBeenCalledTimes(1));
  });

  it('says why a refused save did not go through, and does not report it saved', async () => {
    put.mockResolvedValue({ data: undefined, error: { code: 'access.forbidden' } });
    show();

    fireEvent.click(screen.getByTestId('admin-build-limits-save'));

    expect(await screen.findByText(i18n.t('admin.settingsProblems.forbidden'))).toBeInTheDocument();
    expect(onSaved).not.toHaveBeenCalled();
  });

  it('names every field in both languages', () => {
    for (const lng of ['en', 'ro']) {
      for (const key of [
        'buildLimitsIntro',
        'buildLimitsKeepRuns',
        'buildLimitsKeepNewest',
        'buildLimitsProjectMax',
        'buildLimitsStoreMax',
      ]) {
        expect(i18n.exists(`admin.messaging.${key}`, { lng })).toBe(true);
      }
    }
  });
});
