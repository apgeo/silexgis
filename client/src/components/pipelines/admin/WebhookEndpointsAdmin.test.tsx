// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../../i18n';

/**
 * The administrators' outside addresses: a reader of the settings sees the host and the sentence
 * that the rest is kept from them, and no act; somebody who may change them sees the whole address
 * and the acts; the secret is shown once and is in no query cache afterwards; a delivery withheld
 * from a reader who may not see its repository says "not sent" and names nothing. Every address,
 * key and secret is invented.
 */

const get = vi.fn();
const post = vi.fn();
vi.mock('../../../api/client.ts', async (original) => ({
  ...(await original<typeof import('../../../api/client.ts')>()),
  api: {
    GET: (...args: unknown[]) => get(...args),
    POST: (...args: unknown[]) => post(...args),
    PUT: (...args: unknown[]) => post(...args),
    DELETE: (...args: unknown[]) => post(...args),
  },
}));

const { default: WebhookEndpointsAdmin } = await import('./WebhookEndpointsAdmin.tsx');

const ok = (data: unknown) => ({ data, response: new Response(null, { status: 200 }) });

const SECRET = 'sgwh_invented-secret-shown-once';

const endpoint = (url: string | null) => ({
  id: 'endpoint-1',
  key: 'club-site',
  name: 'Invented club site',
  host: '203.0.113.10',
  hasPath: true,
  hasQuery: false,
  url,
  events: ['release.published'],
  scope: 'installation',
  cavingGroupId: null,
  cavingGroupName: null,
  active: true,
  pausedCode: url ? 'pipeline_webhook.gone' : null,
  pausedSince: url ? '2026-12-22T10:00:00Z' : null,
  consecutiveFailures: 0,
  lastSuccessAt: null,
  lastFailureAt: null,
  previousSecretInUse: false,
  updatedAt: '2026-12-22T10:00:00Z',
});

function show(canWrite: boolean, client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })) {
  render(
    <QueryClientProvider client={client}>
      <App>
        <WebhookEndpointsAdmin canWrite={canWrite} canExecute={canWrite} />
      </App>
    </QueryClientProvider>,
  );
  return client;
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  get.mockReset();
  post.mockReset();
});

afterEach(cleanup);

describe('the administrators’ outside addresses', () => {
  it('shows a reader of the settings the host and that the rest is kept, and no act', async () => {
    get.mockResolvedValue(ok([endpoint(null)]));
    show(false);
    expect(await screen.findByTestId('webhook-host-club-site')).toHaveTextContent('203.0.113.10');
    expect(screen.getByText(i18n.t('admin.pipelines.webhooks.addressHidden'))).toBeInTheDocument();
    expect(screen.queryByTestId('webhook-add')).toBeNull();
    expect(screen.queryByTestId('webhook-edit-club-site')).toBeNull();
    expect(screen.queryByTestId('webhook-test-club-site')).toBeNull();
    expect(screen.queryByTestId('webhook-delete-club-site')).toBeNull();
  });

  it('shows somebody who may change it the whole address, its pause and the acts', async () => {
    get.mockResolvedValue(ok([endpoint('https://203.0.113.10/hook/invented')]));
    show(true);
    expect(await screen.findByTestId('webhook-url-club-site')).toHaveTextContent('https://203.0.113.10/hook/invented');
    expect(screen.getByTestId('webhook-health-club-site')).toHaveTextContent(
      i18n.t('admin.pipelines.webhooks.reasons.gone'),
    );
    expect(screen.getByTestId('webhook-resume-club-site')).toBeInTheDocument();
    expect(screen.getByTestId('webhook-edit-club-site')).toBeInTheDocument();
  });

  it('shows a new secret once and keeps it in no query cache', async () => {
    get.mockResolvedValue(ok([endpoint('https://203.0.113.10/hook/invented')]));
    post.mockResolvedValue(ok({ secret: SECRET }));
    const client = show(true);
    fireEvent.click(await screen.findByTestId('webhook-renew-club-site'));
    const renew = await screen.findByRole('dialog');
    fireEvent.click(within(renew).getByRole('button', { name: i18n.t('admin.pipelines.webhooks.newSecret') }));

    expect(await screen.findByTestId('webhook-secret')).toHaveTextContent(SECRET);
    expect(screen.getByText(i18n.t('admin.pipelines.webhooks.secretOnce'))).toBeInTheDocument();
    expect(JSON.stringify(client.getQueryCache().getAll().map((q) => q.state.data))).not.toContain(SECRET);

    fireEvent.click(screen.getByTestId('webhook-secret-close'));
    await waitFor(() => expect(screen.queryByTestId('webhook-secret')).toBeNull());
    expect(JSON.stringify(client.getQueryCache().getAll().map((q) => q.state.data))).not.toContain(SECRET);
    await waitFor(() =>
      expect(JSON.stringify(client.getMutationCache().getAll().map((m) => m.state.data))).not.toContain(SECRET),
    );
  });

  it('says "not sent" and names no repository for a delivery withheld from the reader', async () => {
    get.mockImplementation((path: string) =>
      Promise.resolve(
        path.endsWith('/deliveries')
          ? ok({
              items: [
                {
                  id: 'delivery-1',
                  eventType: 'release.published',
                  createdAt: '2026-12-22T10:00:00Z',
                  status: 'withheld',
                  attempts: 0,
                  nextAttemptAt: null,
                  responseStatus: null,
                  errorCode: null,
                  projectId: null,
                  projectName: null,
                },
              ],
              page: 1,
              pageSize: 20,
              totalItems: 1,
            })
          : ok([endpoint(null)]),
      ),
    );
    show(false);
    fireEvent.click(await screen.findByTestId('webhook-deliveries-club-site'));
    expect(await screen.findByText(i18n.t('admin.pipelines.webhooks.notSent'))).toBeInTheDocument();
    expect(screen.getByText(i18n.t('admin.pipelines.webhooks.hiddenProject'))).toBeInTheDocument();
  });
});
