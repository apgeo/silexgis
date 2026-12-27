// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { lateRouter } from '../../testLateRouter.ts';

/**
 * The activity log page: what it lists, how a click in a row narrows the list, what a summary row
 * opens, and a read the server refused. Every act below is invented.
 */

const t = i18n.getFixedT('en');
const get = vi.fn();

vi.mock('../../api/client.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/client.ts')>('../../api/client.ts');
  return { ...actual, api: { GET: (...args: unknown[]) => get(...args) } };
});

vi.mock('../../hooks/useIsMobile.ts', () => ({ useIsMobile: () => false }));

const { default: ActivityLogPage } = await import('./ActivityLogPage.tsx');

const act = {
  id: 7,
  at: '2026-12-14T10:00:00Z',
  kind: 'action',
  operation: 'cavesUpdate',
  targetType: 'Cave',
  targetId: '22222222-2222-2222-2222-222222222222',
  targetKey: null,
  status: 200,
  problemCode: null,
  durationMs: 31,
  traceId: '0af7651916cd43dd8448eb211c80319c',
  changeSetId: null,
  sessionId: 5,
  tab: 1,
  userId: '11111111-1111-1111-1111-111111111111',
  userName: 'ana.invented',
  visitorKey: null,
  signInSession: null,
  context: {
    client: 'web',
    ip: null,
    browser: 'Firefox',
    browserVersion: '153',
    os: 'Linux',
    deviceClass: 'desktop',
    clientVersion: null,
    language: 'en',
  },
  data: null,
};

const answered = (data: unknown) => ({ data, error: undefined, response: new Response(null, { status: 200 }) });
const page = (items: unknown[]) => answered({ page: 1, pageSize: 50, totalItems: items.length, items });

function show(address = '/admin/activity') {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter initialEntries={[address]}>
        <App>
          <ActivityLogPage />
        </App>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

const lastQuery = (path: string) =>
  [...get.mock.calls].reverse().find(([p]) => p === path)?.[1]?.params?.query as Record<string, unknown> | undefined;

beforeEach(() => {
  get.mockReset();
  get.mockImplementation((path: string) =>
    path === '/api/v1/admin/activity/summary'
      ? answered([{ key: 'export', label: null, count: 3, lastAt: '2026-12-14T09:00:00Z' }])
      : page([act]),
  );
});

afterEach(cleanup);

describe('ActivityLogPage', () => {
  it('lists acts with who did them, of what kind, and how they ended', async () => {
    show();

    expect(await screen.findByText('ana.invented')).toBeTruthy();
    expect(screen.getByText(t('activityLog.kinds.action'))).toBeTruthy();
    expect(screen.getByText('cavesUpdate')).toBeTruthy();
    expect(screen.getByText('200')).toBeTruthy();
    expect(lastQuery('/api/v1/admin/activity')).toMatchObject({ sort: 'newest', page: 1, pageSize: 50 });
  });

  it('narrows the list to one account when its name is clicked, and can widen it again', async () => {
    show();

    fireEvent.click(await screen.findByText('ana.invented'));
    await waitFor(() => expect(lastQuery('/api/v1/admin/activity')?.User).toBe(act.userId));
    expect(screen.getByText(t('activityLog.chips.user', { name: 'ana.invented' }))).toBeTruthy();

    fireEvent.click(screen.getByText(t('activityLog.clearFilters')));
    await waitFor(() => expect(lastQuery('/api/v1/admin/activity')?.User).toBeUndefined());
  });

  it('reads the filters from the address, so a view can be sent as a link', async () => {
    show('/admin/activity?reference=0af76519&kind=failed,browserError');

    await screen.findByText('ana.invented');
    expect(lastQuery('/api/v1/admin/activity')).toMatchObject({ Reference: '0af76519', Kind: 'failed,browserError' });
  });

  it('counts acts by kind and opens a group as its list', async () => {
    show('/admin/activity?by=kind');

    const group = await screen.findByText(t('activityLog.kinds.export'));
    expect(lastQuery('/api/v1/admin/activity/summary')).toMatchObject({ by: 'kind' });
    expect(get.mock.calls.some(([p]) => p === '/api/v1/admin/activity')).toBe(false);

    fireEvent.click(group);
    await waitFor(() => expect(lastQuery('/api/v1/admin/activity')?.Kind).toBe('export'));
  });

  it('shows where an act came from when it is opened', async () => {
    show();

    await screen.findByText('ana.invented');
    fireEvent.click(screen.getByRole('button', { name: /expand row/i }));

    const details = await screen.findByTestId('activity-details');
    expect(details.textContent).toContain('0af76519');
    expect(details.textContent).toContain('Firefox 153');
    expect(details.textContent).toContain(t('activityLog.devices.desktop'));
  });

  it('says so when the server refuses the read', async () => {
    get.mockResolvedValue({ data: undefined, error: { code: 'access.forbidden' }, response: new Response(null, { status: 403 }) });
    show();

    expect(await screen.findByTestId('activity-load-failed')).toBeTruthy();
  });
});

describe('ActivityLogPage while the router is late', () => {
  it('keeps the reference asked for, and the characters typed since, when another filter is set', async () => {
    const { LateRouter, written, arrive } = lateRouter('/admin/activity');
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <LateRouter>
          <App>
            <ActivityLogPage />
          </App>
        </LateRouter>
      </QueryClientProvider>,
    );
    await screen.findByText('ana.invented');
    const reference = () => screen.getByPlaceholderText(t('activityLog.referencePlaceholder'));

    fireEvent.change(reference(), { target: { value: '0af7' } });
    fireEvent.keyDown(reference(), { key: 'Enter', code: 'Enter', keyCode: 13 });
    expect(written).toEqual(['/admin/activity?reference=0af7']);
    fireEvent.click(screen.getByText(t('activityLog.visitorsOnly')));
    expect(written.at(-1)).toContain('reference=0af7');
    expect(written.at(-1)).toContain('visitors=');

    fireEvent.change(reference(), { target: { value: '0af76519' } });
    arrive();
    expect(reference()).toHaveValue('0af76519');
  });
});
