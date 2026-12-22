// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../../i18n';

/**
 * The names a repository's survey gives, on its card: the roster's side shown only when the server
 * answered it, "bind as proposed" binding whole-name matches only, and "add to the roster" refused
 * for a name somebody has with the offer to bind them instead. Every name and id is invented.
 */

const get = vi.fn();
const put = vi.fn();
vi.mock('../../../api/client.ts', async (original) => ({
  ...(await original<typeof import('../../../api/client.ts')>()),
  api: { GET: (...args: unknown[]) => get(...args), PUT: (...args: unknown[]) => put(...args) },
}));

const { default: PeopleTab } = await import('./PeopleTab.tsx');

type Row = Record<string, unknown>;

function person(id: string, given: string, surname: string, extra: Row = {}): Row {
  return {
    id,
    given,
    surname,
    sessions: 2,
    firstYear: 2023,
    lastYear: 2024,
    match: null,
    matchRung: null,
    state: 'open',
    present: true,
    proposed: null,
    bound: null,
    boundGone: false,
    updatedAt: '2026-01-01T00:00:00Z',
    ...extra,
  };
}

function page(items: Row[]) {
  return { data: { items, page: 1, pageSize: 50, totalItems: items.length }, response: new Response(null, { status: 200 }) };
}

function ok(data: unknown = {}) {
  return { data, response: new Response(null, { status: 200 }) };
}

function show(canBind = true) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <App>
        <PeopleTab projectId="link-1" canBind={canBind} />
      </App>
    </QueryClientProvider>,
  );
}

beforeEach(async () => {
  get.mockReset();
  put.mockReset();
  await i18n.changeLanguage('en');
});
afterEach(cleanup);

describe("the survey's names on a repository's card", () => {
  it("shows the survey's text, and nothing of the roster when the server answered none", async () => {
    get.mockResolvedValue(page([person('p1', 'Ion', 'A.')]));
    show();

    const row = await screen.findByText('Ion A.');
    const cells = row.closest('tr')!;
    expect(cells.textContent).toContain('2 sessions · 2023–2024');
    expect(cells.textContent).not.toContain('Several people match');
    expect(within(cells).queryByRole('button', { name: 'Bind' })).toBeNull();
  });

  it('shows the proposed person, and the rung when it is a weak one', async () => {
    get.mockResolvedValue(
      page([
        person('p1', 'Ion', 'Invented', { match: 'matched', matchRung: 'fullName', proposed: { id: 'c1', label: 'Ion Invented' } }),
        person('p2', 'Ion', 'I.', { match: 'matched', matchRung: 'givenAndInitial', proposed: { id: 'c1', label: 'Ion Invented' } }),
        person('p3', 'Dan', 'B.', { match: 'ambiguous' }),
      ]),
    );
    show();

    await screen.findByText('Ion I.');
    expect(screen.getByText('Ion I.').closest('tr')!.textContent).toContain('Matched on the first name and an initial only');
    expect(document.querySelector('tr[data-row-key="p1"]')!.textContent).not.toContain('Matched on');
    expect(screen.getByText('Dan B.').closest('tr')!.textContent).toContain('Several people match');
  });

  it('binds as proposed only the whole-name matches of the rows ticked, and says how many it left', async () => {
    get.mockResolvedValue(
      page([
        person('p1', 'Ion', 'Invented', { match: 'matched', matchRung: 'fullName', proposed: { id: 'c1', label: 'Ion Invented' } }),
        person('p2', 'Ion', 'I.', { match: 'matched', matchRung: 'givenAndInitial', proposed: { id: 'c1', label: 'Ion Invented' } }),
      ]),
    );
    put.mockResolvedValue(ok());
    show();

    await screen.findByText('Ion I.');
    for (const box of screen.getAllByRole('checkbox').slice(1)) {
      fireEvent.click(box);
    }
    fireEvent.click(screen.getByRole('button', { name: 'Bind as proposed' }));

    await waitFor(() => expect(document.body.textContent).toContain('1 bound. 1 left for you to look at'));
    expect(put).toHaveBeenCalledTimes(1);
    const [path, init] = put.mock.calls[0] as [string, { params: { path: Record<string, string> }; body: unknown }];
    expect(path).toBe('/api/v1/pipeline-projects/{id}/data/people/{personId}');
    expect(init.params.path).toEqual({ id: 'link-1', personId: 'p1' });
    expect(init.body).toEqual({ action: 'bind', caverId: 'c1', fullName: null });
  });

  it('refuses to add a name somebody has, naming them when the server did, and binds them instead on request', async () => {
    get.mockResolvedValue(page([person('p1', 'Maria', 'Invented')]));
    put
      .mockResolvedValueOnce({
        error: { status: 409, code: 'pipeline_data.person_exists', person: { id: 'c9', label: 'Maria Invented' } },
        response: new Response(null, { status: 409 }),
      })
      .mockResolvedValueOnce(ok());
    show();

    fireEvent.click(await screen.findByRole('button', { name: 'Add to the roster…' }));
    const dialog = screen.getByRole('dialog');
    expect((within(dialog).getByTestId('pipeline-data-add-name') as HTMLInputElement).value).toBe('Maria Invented');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Add and bind' }));

    await waitFor(() => expect(screen.getByTestId('pipeline-data-person-exists').textContent).toContain('Maria Invented is already in the roster'));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Bind to Maria Invented instead' }));

    await waitFor(() => expect(put).toHaveBeenCalledTimes(2));
    expect((put.mock.calls[0] as [string, { body: unknown }])[1].body).toEqual({ action: 'create', fullName: 'Maria Invented', caverId: null });
    expect((put.mock.calls[1] as [string, { body: unknown }])[1].body).toEqual({ action: 'bind', caverId: 'c9', fullName: null });
  });

  it('offers no act to a caller who may not change the repository', async () => {
    get.mockResolvedValue(page([person('p1', 'Ion', 'A.')]));
    show(false);

    await screen.findByText('Ion A.');
    expect(screen.queryByRole('button', { name: 'Not in the roster' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Bind as proposed' })).toBeNull();
  });

  it('speaks Romanian, to the person as tu', async () => {
    await i18n.changeLanguage('ro');
    get.mockResolvedValue(page([person('p1', 'Ion', 'A.')]));
    show();

    expect(await screen.findByRole('button', { name: 'Adaugă în registru…' })).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Nu e în registru' })).toBeTruthy();
  });
});
