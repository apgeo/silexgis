// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../../i18n';

/**
 * The entrance and continuation stations of a repository's survey, on its card: what is near each in
 * words and distances only, binding to it, adding one at the survey's place behind a confirm that a
 * far one asks twice, and taking the stations from another model after saying what it costs. Every
 * name and id is invented.
 */

const get = vi.fn();
const put = vi.fn();
const post = vi.fn();
vi.mock('../../../api/client.ts', async (original) => ({
  ...(await original<typeof import('../../../api/client.ts')>()),
  api: {
    GET: (...args: unknown[]) => get(...args),
    PUT: (...args: unknown[]) => put(...args),
    POST: (...args: unknown[]) => post(...args),
  },
}));

const { default: StationsTab } = await import('./StationsTab.tsx');

type Row = Record<string, unknown>;

function station(id: string, name: string, extra: Row = {}): Row {
  return {
    id,
    targetId: 'main',
    kind: 'entrance',
    source: 'station',
    text: null,
    exploredM: null,
    stationName: name,
    surveyPath: 'invented.main',
    present: true,
    state: 'open',
    verdict: 'new',
    nearest: null,
    distanceM: null,
    caveDistanceM: 120,
    bound: null,
    boundGone: false,
    move: null,
    updatedAt: '2026-01-01T00:00:00Z',
    ...extra,
  };
}

function target(extra: Row = {}): Row {
  return {
    targetId: 'main',
    asked: false,
    allowed: true,
    kinds: ['persons', 'sessions', 'entrances', 'leads'],
    exportStatus: 'ready',
    errorCode: null,
    publicationNumber: 1,
    readAt: null,
    surveys: 1,
    sessions: 1,
    people: 1,
    hasModel: true,
    stationsFromOutput: 'lox',
    stationsModelGone: false,
    stationsOtherOutputs: [],
    unnamedStations: 0,
    stationsReadAt: null,
    refreshing: false,
    georeferenced: true,
    mayIncludeOtherSurveys: false,
    leftOut: 0,
    drawnLeads: 'read',
    drawnLeadsError: null,
    drawnLeadsUnreadable: 0,
    ...extra,
  };
}

function ok(data: unknown = {}) {
  return { data, response: new Response(null, { status: 200 }) };
}

function answer(rows: Row[], state: Row = target()) {
  get.mockImplementation((path: string) =>
    Promise.resolve(
      path.endsWith('/data/stations')
        ? ok({ items: rows, page: 1, pageSize: 50, totalItems: rows.length })
        : ok({ targets: [state] }),
    ),
  );
}

function show(canBind = true, kind: 'entrance' | 'lead' = 'entrance') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <App>
        <StationsTab projectId="link-1" kind={kind} canBind={canBind} />
      </App>
    </QueryClientProvider>,
  );
}

beforeEach(async () => {
  get.mockReset();
  put.mockReset();
  post.mockReset();
  await i18n.changeLanguage('en');
});
afterEach(cleanup);

describe("the survey's stations on a repository's card", () => {
  it('says what is near in words and binds to it', async () => {
    answer([station('s1', 'ent.1', { verdict: 'near', nearest: { id: 'e1', name: 'Invented entrance' }, distanceM: 111 })]);
    put.mockResolvedValue(ok(station('s1', 'ent.1', { state: 'bound' })));
    show();

    const row = (await screen.findByText('ent.1')).closest('tr')!;
    expect(row.textContent).toContain('111 m from Invented entrance');
    fireEvent.click(within(row).getByRole('button', { name: 'Bind to it' }));

    await waitFor(() => expect(put).toHaveBeenCalledTimes(1));
    const [path, init] = put.mock.calls[0] as [string, { params: { path: Record<string, string> }; body: unknown }];
    expect(path).toBe('/api/v1/pipeline-projects/{id}/data/stations/{bindingId}');
    expect(init.params.path).toEqual({ id: 'link-1', bindingId: 's1' });
    expect(init.body).toEqual({ action: 'bind', featureId: 'e1', name: null, confirmFar: null });
  });

  it("adds a new entrance behind a confirm that says how far from the cave's point the survey places it", async () => {
    answer([station('s1', 'ent.1', { caveDistanceM: 1110 })]);
    put.mockResolvedValue(ok(station('s1', 'ent.1', { state: 'bound' })));
    show();

    fireEvent.click(await screen.findByRole('button', { name: 'Add as a new entrance…' }));
    const dialog = screen.getByRole('dialog');
    expect(dialog.textContent).toContain("The survey places it 1110 m from the cave's own point.");
    expect(dialog.textContent).toContain('in your name');
    expect((within(dialog).getByLabelText('Name') as HTMLInputElement).value).toBe('ent.1');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Add and bind' }));

    await waitFor(() => expect(put).toHaveBeenCalledTimes(1));
    expect((put.mock.calls[0] as [string, { body: unknown }])[1].body).toEqual({
      action: 'create',
      name: 'ent.1',
      confirmFar: false,
      featureId: null,
    });
  });

  it('asks a second, explicit time before adding a station kilometres from the cave', async () => {
    answer([station('s1', 'ent.1', { verdict: 'far', caveDistanceM: 11100 })]);
    put.mockResolvedValue(ok(station('s1', 'ent.1', { state: 'bound' })));
    show();

    const row = (await screen.findByText('ent.1')).closest('tr')!;
    expect(row.textContent).toContain("11.1 km from the cave — check the survey's coordinate system");
    fireEvent.click(within(row).getByRole('button', { name: 'Add as a new entrance…' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Add and bind' }));

    expect(await screen.findByText('The survey places this 11.1 km from the cave. Add it there anyway?')).toBeTruthy();
    expect(put).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Add it there' }));

    await waitFor(() => expect(put).toHaveBeenCalledTimes(1));
    expect((put.mock.calls[0] as [string, { body: { confirmFar: boolean } }])[1].body.confirmFar).toBe(true);
  });

  it('counts the unnamed stations and, when their model is gone, takes them from another after saying what it costs', async () => {
    answer([], target({ unnamedStations: 2, stationsModelGone: true, stationsFromOutput: null, stationsOtherOutputs: ['3d'] }));
    post.mockResolvedValueOnce(ok({ boundMissing: 3, data: null })).mockResolvedValueOnce(ok({ boundMissing: 3, data: { targets: [] } }));
    show();

    expect(await screen.findByText('2 flagged stations have no name of their own and were left out.')).toBeTruthy();
    expect(screen.getByText('The model these stations came from is no longer published.')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Take them from 3d…' }));

    expect(await screen.findByText(/3 bound stations are not in that model/)).toBeTruthy();
    expect(post).toHaveBeenCalledTimes(1);
    expect((post.mock.calls[0] as [string, { body: unknown }])[1].body).toEqual({ target: 'main', output: '3d', preview: true });
    fireEvent.click(screen.getByRole('button', { name: 'Take them' }));

    await waitFor(() => expect(post).toHaveBeenCalledTimes(2));
    expect((post.mock.calls[1] as [string, { body: unknown }])[1].body).toEqual({ target: 'main', output: '3d', preview: false });
  });

  it('offers nothing to place for a survey with no coordinate system, and no act to a caller who may not change the repository', async () => {
    answer([station('s1', 'lead.1', { kind: 'lead', verdict: null, caveDistanceM: null })], target({ georeferenced: false }));
    show(true, 'lead');

    expect(await screen.findByText('The survey has no coordinate system, so nothing can be placed from it.')).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Add as a lead…' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Ignore' })).toBeTruthy();
    cleanup();

    show(false, 'lead');
    await screen.findByText('lead.1');
    expect(screen.queryByRole('button', { name: 'Ignore' })).toBeNull();
  });

  it('lists a way on drawn on a map by its text, and adds it at its nearest station after saying the place is approximate', async () => {
    answer([station('d1', 'main.7', { kind: 'lead', source: 'drawing', text: 'Invented low crawl', exploredM: 12, verdict: 'new' })]);
    put.mockResolvedValue(ok(station('d1', 'main.7', { kind: 'lead', source: 'drawing', state: 'bound' })));
    show(true, 'lead');

    const row = (await screen.findByText('Invented low crawl')).closest('tr')!;
    expect(row.textContent).toContain('Drawn on a map, near station main.7: the place is approximate');
    expect(row.textContent).toContain('Explored for 12 m, not surveyed');
    fireEvent.click(within(row).getByRole('button', { name: 'Add as a lead…' }));
    const dialog = screen.getByRole('dialog');
    expect(dialog.textContent).toContain('It will be placed at station main.7, the nearest one');
    expect((within(dialog).getByLabelText('Name') as HTMLInputElement).value).toBe('Invented low crawl');
    expect(put).not.toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Add and bind' }));

    await waitFor(() => expect(put).toHaveBeenCalledTimes(1));
    expect((put.mock.calls[0] as [string, { body: unknown }])[1].body).toEqual({
      action: 'create',
      name: 'Invented low crawl',
      confirmFar: false,
      featureId: null,
    });
  });

  it('offers no adding for a drawn way on with no station near it', async () => {
    answer([station('d2', '', { kind: 'lead', source: 'drawing', text: 'Invented pit', verdict: null, caveDistanceM: null })]);
    show(true, 'lead');

    const row = (await screen.findByText('Invented pit')).closest('tr')!;
    expect(row.textContent).toContain('no station of the survey is known near it');
    expect(within(row).queryByRole('button', { name: 'Add as a lead…' })).toBeNull();
    expect(within(row).getByRole('button', { name: 'Ignore' })).toBeTruthy();
  });

  it.each([
    [{ drawnLeads: 'none' }, /add the output “List of continuations \(HTML\)” to the pipeline file/],
    [{ drawnLeads: 'waiting' }, /are read once the survey's model has been read/],
    [{ drawnLeads: 'failed', drawnLeadsError: 'pipeline_data.drawn_too_large' }, /could not be read, so the ones from before are shown. The list is too large to read./],
    [{ drawnLeadsUnreadable: 1 }, /1 line of the list of ways on could not be read/],
  ])('says above the leads where the drawn ones stand: %j', async (state, said) => {
    answer([], target(state));
    show(true, 'lead');
    expect(await screen.findByText(said)).toBeTruthy();
    cleanup();

    // The entrances' list has nothing to say about them.
    show(true, 'entrance');
    await screen.findByRole('table');
    expect(screen.queryByText(said)).toBeNull();
  });

  it("offers a bound entrance the survey's position, saying how far apart they are, and opens the dialog that shows both", async () => {
    answer([station('s1', 'ent.1', { state: 'bound', bound: { id: 'e1', name: 'Invented entrance' }, distanceM: 111, move: 'available' })]);
    show();

    const row = (await screen.findByText('ent.1')).closest('tr')!;
    expect(row.textContent).toContain("111 m from the survey's position");
    fireEvent.click(within(row).getByRole('button', { name: "Move to the survey's position…" }));

    expect(await screen.findByText("Move “Invented entrance” to the survey's position")).toBeTruthy();
    expect(put).not.toHaveBeenCalled();
  });

  it.each([
    ['no_right', 'You may not move this entrance.'],
    ['not_georeferenced', 'It cannot be moved from here: the survey has no coordinate system.'],
    ['station_gone', 'It cannot be moved from here: the station is not in the published survey.'],
  ])('says why a bound entrance is not offered the move: %s', async (move, said) => {
    answer([station('s1', 'ent.1', { state: 'bound', bound: { id: 'e1', name: 'Invented entrance' }, move })]);
    show();

    expect(await screen.findByText(said)).toBeTruthy();
    expect(screen.queryByRole('button', { name: "Move to the survey's position…" })).toBeNull();
    cleanup();

    // Somebody who may change nothing here is told no reason either.
    show(false);
    await screen.findByText('ent.1');
    expect(screen.queryByText(said)).toBeNull();
  });

  it("offers no move to an entrance already at the survey's position", async () => {
    answer([station('s1', 'ent.1', { state: 'bound', bound: { id: 'e1', name: 'Invented entrance' }, distanceM: 0, move: 'available' })]);
    show();

    await screen.findByText('ent.1');
    expect(screen.queryByRole('button', { name: "Move to the survey's position…" })).toBeNull();
    expect(screen.getByRole('button', { name: 'Unbind' })).toBeTruthy();
  });

  it('speaks Romanian, to the person as tu', async () => {
    await i18n.changeLanguage('ro');
    answer([station('s1', 'ent.1', { verdict: 'near', nearest: { id: 'e1', name: 'Intrare inventată' }, distanceM: 40 })]);
    show();

    expect(await screen.findByRole('button', { name: 'Leagă de aceasta' })).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Adaugă ca intrare nouă…' })).toBeTruthy();
  });
});
