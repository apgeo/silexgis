// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';

/** A person's own activity, under Settings: what it lists and a read that did not land. Invented acts. */

const t = i18n.getFixedT('en');
const get = vi.fn();

vi.mock('../../api/client.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/client.ts')>('../../api/client.ts');
  return { ...actual, api: { GET: (...args: unknown[]) => get(...args) } };
});
vi.mock('../../hooks/useIsMobile.ts', () => ({ useIsMobile: () => false }));

const { default: ActivitySettingsPage } = await import('./ActivitySettingsPage.tsx');

const act = {
  id: 1,
  at: '2026-12-14T10:00:00Z',
  kind: 'signedIn',
  operation: 'connectToken',
  targetType: null,
  targetId: null,
  targetKey: null,
  status: 200,
  problemCode: null,
  durationMs: 12,
  traceId: null,
  changeSetId: null,
  sessionId: 2,
  tab: null,
  userId: null,
  userName: null,
  visitorKey: null,
  signInSession: null,
  context: { client: 'web', ip: '192.0.2.7', browser: 'Firefox', browserVersion: '153', os: 'Linux', deviceClass: 'desktop', clientVersion: null, language: 'en' },
  data: null,
};

function show() {
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <App>
        <ActivitySettingsPage />
      </App>
    </QueryClientProvider>,
  );
}

beforeEach(() => get.mockReset());
afterEach(cleanup);

describe('ActivitySettingsPage', () => {
  it('lists the reader’s own acts from their own route', async () => {
    get.mockResolvedValue({ data: { page: 1, pageSize: 25, totalItems: 1, items: [act] }, error: undefined, response: new Response(null, { status: 200 }) });
    show();

    expect(await screen.findByText(t('activityLog.kinds.signedIn'))).toBeTruthy();
    expect(screen.getByText('192.0.2.7')).toBeTruthy();
    expect(screen.getByText('Firefox · Linux')).toBeTruthy();
    await waitFor(() => expect(get).toHaveBeenCalledWith('/api/v1/me/activity', { params: { query: { kind: undefined, page: 1, pageSize: 25 } } }));
  });

  it('says so when the list cannot be read', async () => {
    get.mockResolvedValue({ data: undefined, error: { code: 'x' }, response: new Response(null, { status: 500 }) });
    show();

    expect(await screen.findByTestId('my-activity-load-failed')).toBeTruthy();
  });
});
