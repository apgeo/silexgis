// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { readEndpointLists, writeEndpointLists, type EndpointLists } from './pipelineWebhookSteps.ts';

/**
 * "Other systems" in a repository's settings: the addresses that admit it offered by the kind of
 * event each takes; one named that is not available here struck through and removable; nothing at
 * all when nothing admits it and nothing is named; and, when the repository's file decides, the
 * lists read-only with Allow for an address the file asks for. Every key and name is invented.
 */

const get = vi.fn();
const post = vi.fn();
vi.mock('../../api/client.ts', async (original) => ({
  ...(await original<typeof import('../../api/client.ts')>()),
  api: {
    GET: (...args: unknown[]) => get(...args),
    POST: (...args: unknown[]) => post(...args),
    DELETE: (...args: unknown[]) => post(...args),
  },
}));

const { default: PipelineWebhooksField } = await import('./PipelineWebhooksField.tsx');

const ok = (data: unknown) => ({ data, response: new Response(null, { status: 200 }) });

const available = [
  { key: 'club-site', name: 'Invented club site', events: ['release.published'] },
  { key: 'build-relay', name: 'Invented relay', events: ['run.finished', 'release.published'] },
];

function show(value: EndpointLists, onChange: (next: EndpointLists) => void = () => {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <App>
        <PipelineWebhooksField projectId="link-1" value={value} onChange={onChange} />
      </App>
    </QueryClientProvider>,
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  get.mockReset();
  post.mockReset();
});

afterEach(cleanup);

describe('the settings field of outside addresses', () => {
  it('shows nothing when no address admits the repository and none is named', async () => {
    get.mockResolvedValue(ok({ available: [], named: [], fromRepository: false }));
    show({ afterBuild: [], afterPublish: [] });
    await waitFor(() => expect(get).toHaveBeenCalled());
    // Given time to answer, it still renders nothing.
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(screen.queryByTestId('pipeline-webhooks-field')).toBeNull();
  });

  it('offers each address for the events it takes, and keeps one not available here struck through until removed', async () => {
    get.mockResolvedValue(ok({
      available,
      named: [{ kind: 'publish', key: 'gone-site', state: 'unavailable' }],
      fromRepository: false,
    }));
    const onChange = vi.fn();
    show({ afterBuild: [], afterPublish: ['club-site', 'gone-site'] }, onChange);

    const field = await screen.findByTestId('pipeline-webhooks-field');
    expect(field.textContent).toContain('After every build, tell');
    expect(field.textContent).toContain('After every publication, tell');
    const gone = screen.getByTestId('pipeline-webhook-tag-gone-site');
    expect(gone.textContent).toContain('Not available on this server');
    expect(gone.querySelector('del')).not.toBeNull();
    expect(screen.getByTestId('pipeline-webhook-tag-club-site').textContent).toBe('Invented club site');

    fireEvent.click(gone.querySelector('.ant-tag-close-icon')!);
    expect(onChange).toHaveBeenLastCalledWith({ afterBuild: [], afterPublish: ['club-site'] });

    // The build list offers the relay and not the address that takes publications only.
    fireEvent.mouseDown(screen.getByRole('combobox', { name: 'After every build, tell' }));
    await screen.findByText('Invented relay');
    expect(screen.queryAllByText('Invented club site').length).toBe(1);
  });

  it("shows the repository's own lists read-only, and allows an address its file asks for", async () => {
    get.mockResolvedValue(ok({
      available,
      named: [
        { kind: 'build', key: 'build-relay', state: 'asked' },
        { kind: 'publish', key: 'club-site', state: 'ok' },
      ],
      fromRepository: true,
    }));
    post.mockResolvedValue(ok({
      available,
      named: [
        { kind: 'build', key: 'build-relay', state: 'ok' },
        { kind: 'publish', key: 'club-site', state: 'ok' },
      ],
      fromRepository: true,
    }));
    const onChange = vi.fn();
    show({ afterBuild: [], afterPublish: [] }, onChange);

    const field = await screen.findByTestId('pipeline-webhooks-field');
    expect(field.textContent).toContain("Set in the repository's file");
    expect(screen.queryByTestId('pipeline-webhooks-build')).toBeNull();
    const asked = screen.getByTestId('pipeline-webhook-named-build-relay');
    expect(asked.textContent).toContain("Asked for by the repository's file");

    fireEvent.click(screen.getByRole('button', { name: 'Allow' }));
    await waitFor(() => expect(post).toHaveBeenCalledTimes(1));
    expect(post.mock.calls[0]![0]).toBe('/api/v1/pipeline-projects/{id}/webhooks/{key}/allow');
    expect(post.mock.calls[0]![1]).toEqual({ params: { path: { id: 'link-1', key: 'build-relay' }, query: { event: 'build' } } });
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Allow' })).toBeNull());
    expect(onChange).not.toHaveBeenCalled();
  });

  it('says that nothing is sent while the repository covers a protected cave', async () => {
    get.mockResolvedValue(ok({ available, named: [{ kind: 'publish', key: 'club-site', state: 'protectedCave' }], fromRepository: false }));
    show({ afterBuild: [], afterPublish: ['club-site'] });
    expect((await screen.findByTestId('pipeline-webhooks-protected')).textContent).toBe(
      "Nothing is sent: a cave's location is protected",
    );
  });

  it('is in Romanian too', async () => {
    await i18n.changeLanguage('ro');
    get.mockResolvedValue(ok({ available, named: [], fromRepository: false }));
    show({ afterBuild: [], afterPublish: [] });
    expect((await screen.findByTestId('pipeline-webhooks-field')).textContent).toContain('După fiecare publicare, anunță');
  });
});

describe("a definition's two lists of addresses", () => {
  it('reads the steps it names and writes them back, leaving out a list that names nobody', () => {
    const definition = { version: 1, kind: 'therion-project', inputs: { thconfig: 'thconfig' } };
    const written = writeEndpointLists(definition, { afterBuild: [], afterPublish: ['club-site', 'build-relay'] });
    expect(written).toEqual({
      ...definition,
      'after-publish': [
        { uses: 'webhook', with: { endpoint: 'club-site' } },
        { uses: 'webhook', with: { endpoint: 'build-relay' } },
      ],
    });
    expect('after-build' in written).toBe(false);
    expect(readEndpointLists(written)).toEqual({ afterBuild: [], afterPublish: ['club-site', 'build-relay'] });
    expect(writeEndpointLists(written, { afterBuild: [], afterPublish: [] })).toEqual(definition);
    expect(readEndpointLists({ 'after-build': [{ uses: 'notify.watchers' }, 'webhook'] })).toEqual({ afterBuild: [], afterPublish: [] });
  });
});
