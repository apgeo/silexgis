// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../../i18n';

/**
 * The survey's sessions on a repository's card: the trip a session is bound to, or that it is bound
 * to one the reader cannot see; "find the trip" offering the server's suggestions only, with the
 * sentence on where a cave is added to a trip; and the binding sent. Every name and id is invented.
 */

const get = vi.fn();
const put = vi.fn();
vi.mock('../../../api/client.ts', async (original) => ({
  ...(await original<typeof import('../../../api/client.ts')>()),
  api: { GET: (...args: unknown[]) => get(...args), PUT: (...args: unknown[]) => put(...args) },
}));

// Whether the reader may record a trip anywhere, as the capabilities answer says it.
const door = vi.fn();
vi.mock('../../../api/hooks.ts', () => ({ useCreateDoor: () => door() }));

const { default: SessionsTab } = await import('./SessionsTab.tsx');

function session(id: string, extra: Record<string, unknown> = {}) {
  return {
    id,
    targetId: 'main',
    surveyPath: 'invented.upper',
    surveyTitle: 'Invented upper series',
    title: null,
    topoDate: '2024-08-03',
    exploDate: null,
    lengthM: 15.5,
    surfaceLengthM: null,
    duplicateLengthM: null,
    team: [{ personId: 'p1', role: 'topo', text: 'Ion A.', bound: null }],
    state: 'open',
    present: true,
    trip: null,
    tripHidden: false,
    updatedAt: '2026-01-01T00:00:00Z',
    ...extra,
  };
}

function ok(data: unknown) {
  return { data, response: new Response(null, { status: 200 }) };
}

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <App>
        <SessionsTab projectId="link-1" canBind />
      </App>
    </QueryClientProvider>,
  );
}

beforeEach(async () => {
  get.mockReset();
  put.mockReset();
  door.mockReset().mockReturnValue({ canCreate: true });
  await i18n.changeLanguage('en');
});
afterEach(cleanup);

describe("the survey's sessions on a repository's card", () => {
  it('shows the session, its team, and a trip the reader cannot see as such', async () => {
    get.mockResolvedValue(ok({ items: [session('s1', { state: 'bound', tripHidden: true })], page: 1, pageSize: 50, totalItems: 1 }));
    show();

    const row = (await screen.findByText('Invented upper series')).closest('tr')!;
    expect(row.textContent).toContain('2024-08-03');
    expect(row.textContent).toContain('15.5 m');
    expect(row.textContent).toContain('Ion A.');
    expect(row.textContent).toContain('Bound to a trip you cannot see');
    expect(within(row).getByRole('button', { name: 'Unbind' })).toBeTruthy();
  });

  it('names the whole project for a session outside every named survey, in both languages', async () => {
    get.mockResolvedValue(ok({ items: [session('s1', { surveyPath: '', surveyTitle: null })], page: 1, pageSize: 50, totalItems: 1 }));
    show();
    expect(await screen.findByText('The whole project')).toBeTruthy();

    await i18n.changeLanguage('ro');
    expect(await screen.findByText('Întregul proiect')).toBeTruthy();
  });

  it('offers the trips the server suggests, says where a cave is added to a trip, and binds the one chosen', async () => {
    get.mockImplementation((path: string) =>
      Promise.resolve(
        path.endsWith('/trips')
          ? ok([{ tripLogId: 't1', title: 'Invented trip', date: '2024-08-03', dateEnd: null, peopleInCommon: 2 }])
          : ok({ items: [session('s1')], page: 1, pageSize: 50, totalItems: 1 }),
      ),
    );
    put.mockResolvedValue(ok(session('s1', { state: 'bound' })));
    show();

    fireEvent.click(await screen.findByRole('button', { name: 'Find the trip…' }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog.textContent).toContain('add the cave to that trip first');
    await waitFor(() => expect(dialog.textContent).toContain('2024-08-03 · 2 people in common'));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Bind' }));

    await waitFor(() => expect(put).toHaveBeenCalledTimes(1));
    const [path, init] = put.mock.calls[0] as [string, { params: { path: Record<string, string> }; body: unknown }];
    expect(path).toBe('/api/v1/pipeline-projects/{id}/data/sessions/{sessionId}');
    expect(init.params.path).toEqual({ id: 'link-1', sessionId: 's1' });
    expect(init.body).toEqual({ action: 'bind', tripLogId: 't1' });
  });

  it("says the server's refusal in the reader's words", async () => {
    get.mockImplementation((path: string) =>
      Promise.resolve(
        path.endsWith('/trips')
          ? ok([{ tripLogId: 't1', title: 'Invented trip', date: '2024-08-03', dateEnd: null, peopleInCommon: 0 }])
          : ok({ items: [session('s1')], page: 1, pageSize: 50, totalItems: 1 }),
      ),
    );
    put.mockResolvedValue({ error: { status: 409, code: 'pipeline_data.trip_not_of_cave' }, response: new Response(null, { status: 409 }) });
    show();

    fireEvent.click(await screen.findByRole('button', { name: 'Find the trip…' }));
    const dialog = await screen.findByRole('dialog');
    await waitFor(() => expect(within(dialog).getByRole('button', { name: 'Bind' })).toBeTruthy());
    fireEvent.click(within(dialog).getByRole('button', { name: 'Bind' }));

    await waitFor(() => expect(document.body.textContent).toContain(i18n.t('pipelineData.codes.trip_not_of_cave')));
  });

  it('offers a new trip for an open session only, and not to somebody who may record none', async () => {
    get.mockResolvedValue(ok({ items: [session('s1'), session('s2', { state: 'bound', tripHidden: true })], page: 1, pageSize: 50, totalItems: 2 }));
    show();
    expect(await screen.findAllByRole('button', { name: 'Create a trip…' })).toHaveLength(1);
    expect(screen.getByRole('button', { name: 'Create a trip…' })).toBeEnabled();

    cleanup();
    door.mockReturnValue({ canCreate: false });
    show();
    expect(await screen.findByRole('button', { name: 'Create a trip…' })).toBeDisabled();
  });
});
