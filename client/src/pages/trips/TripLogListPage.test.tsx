// SPDX-License-Identifier: AGPL-3.0-or-later
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import type { TripListFacets, TripLogInfo, TripLogListParams } from '../../api/hooks.ts';

const { listSpy, facetSpy, groupSpy, downloadSpy, canSpy, doorSpy } = vi.hoisted(() => ({
  listSpy: vi.fn(),
  facetSpy: vi.fn(),
  groupSpy: vi.fn(),
  downloadSpy: vi.fn((_url: string) => Promise.resolve()),
  canSpy: vi.fn((_domain: string, _action: string) => false),
  doorSpy: vi.fn(),
}));

vi.mock('../../api/hooks.ts', () => ({
  useTripLogs: (params: TripLogListParams) => listSpy(params),
  useTripLogFacets: (params: unknown) => facetSpy(params),
  useTripFacetSearch: () => ({ data: undefined, isFetching: false }),
  useTripLogGrouping: (params: unknown, enabled: boolean) => groupSpy(params, enabled),
  useTripTypes: () => ({ data: [{ id: 3, code: 'survey', name: 'Survey / mapping' }] }),
  useCan: (domain: string, action: string) => canSpy(domain, action),
  useCreateDoor: () => doorSpy(),
}));

// The form behind the create control is mounted by name and not exercised: it has tests of its
// own and asks the server for a dozen things this page knows nothing about. It is on the page
// only for an account the create door is open to, which here is the one that is shown the door
// to the deleted trips for the same reason.
vi.mock('./TripFormModal.tsx', () => ({ default: () => null }));

// Only the fetch is stood in for. The URL builder is the real one, because what this asserts is
// which parameters reach the export route — a stand-in for it would be asserting the stand-in.
vi.mock('../../api/download.ts', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../api/download.ts')>()),
  downloadFile: (url: string) => downloadSpy(url),
}));

const phone = vi.hoisted(() => ({ on: false }));
vi.mock('../../hooks/useIsMobile.ts', () => ({ useIsMobile: () => phone.on }));

const { default: TripLogListPage } = await import('./TripLogListPage.tsx');

function trip(overrides: Partial<TripLogInfo> = {}): TripLogInfo {
  return {
    id: '11111111-1111-1111-1111-111111111111',
    title: 'Coiba Mare recce',
    tripDate: '2026-09-05',
    tripDateEnd: null,
    tripTypeId: 3,
    locationText: null,
    state: 'done',
    visibility: 'private',
    participants: [],
    ...overrides,
  } as unknown as TripLogInfo;
}

function facets(overrides: Partial<TripListFacets> = {}): TripListFacets {
  return {
    matching: 4,
    overall: 12,
    types: [{ value: '3', label: null, count: 4 }],
    states: [{ value: 'done', label: null, count: 4 }],
    visibilities: [{ value: 'private', label: null, count: 4 }],
    incident: [{ value: 'true', label: null, count: 1 }],
    participants: [{ value: 'p1', label: 'Ana Pop', count: 3 }],
    areas: [{ value: 'a1', label: 'Padis', count: 2 }],
    moreParticipants: false,
    moreAreas: false,
    ...overrides,
  };
}

/** What the page last asked the listing for. */
const lastList = () => listSpy.mock.calls.at(-1)![0] as TripLogListParams;
/** What the page last asked for a shape of, and whether it asked at all. */
const lastGrouping = () => groupSpy.mock.calls.at(-1)! as [Record<string, unknown>, boolean];
/** What the page last asked the counts about. */
const lastFacets = () => facetSpy.mock.calls.at(-1)![0] as Record<string, unknown>;

/**
 * The words one control offers. antd builds a select's list only once it is opened, so a test
 * that never opens one is testing the closed control and not the options behind it.
 */
function open(testId: string): string {
  const control = screen.getByTestId(testId);
  fireEvent.mouseDown(control.querySelector('.ant-select-selector') ?? control);
  return document.body.textContent ?? '';
}

/**
 * The address, rendered, so a test can read where a navigation went. The router keeps it and the
 * page does not, and a filter that lives in the address is only testable by reading it back.
 */
function Address() {
  const location = useLocation();
  return <span data-testid="trip-list-address">{`${location.pathname}${location.search}`}</span>;
}

function show(address = '/trip-logs') {
  return render(
    <MemoryRouter initialEntries={[address]}>
      <TripLogListPage />
      <Address />
    </MemoryRouter>,
  );
}

afterEach(cleanup);
beforeEach(() => {
  listSpy.mockReset();
  facetSpy.mockReset();
  groupSpy.mockReset();
  downloadSpy.mockClear();
  // An account that holds nothing over trips, which is what every test here assumed before the
  // two answers could be told apart: no right over the domain, and no caving group to record for.
  canSpy.mockReset().mockReturnValue(false);
  doorSpy.mockReset().mockReturnValue({ canCreate: false, unbound: false, cavingGroups: [] });
  groupSpy.mockReturnValue({ data: undefined });
  listSpy.mockReturnValue({
    data: { items: [trip()], page: 1, pageSize: 20, totalItems: 4 },
    isFetching: false,
    isError: false,
  });
  facetSpy.mockReturnValue({ data: facets() });
  phone.on = false;
});

describe('the trip listing on a phone', () => {
  it('keeps the search in sight and folds the other filters behind one button that counts them', () => {
    phone.on = true;
    show('/trip-logs?types=3&states=done');

    expect(screen.getByRole('searchbox', { name: 'Search by title…' })).toBeInTheDocument();
    expect(screen.queryByTestId('trip-facets')).toBeNull();
    const toggle = screen.getByRole('button', { name: 'Filters (2)' });
    fireEvent.click(toggle);
    expect(toggle).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByTestId('trip-facets')).toBeInTheDocument();
  });

  it('puts the less-used page buttons behind More, and keeps the new-trip button in sight', async () => {
    phone.on = true;
    canSpy.mockReturnValue(true);
    doorSpy.mockReturnValue({ canCreate: true, unbound: false, cavingGroups: [] });
    show();

    expect(screen.queryByTestId('trip-list-export')).toBeNull();
    expect(screen.queryByTestId('trip-list-show-on-map')).toBeNull();
    expect(screen.getByRole('button', { name: 'New trip log' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'More' }));
    fireEvent.click(await screen.findByText('Export'));
    expect(downloadSpy).toHaveBeenCalledTimes(1);
  });

  it('leaves every filter and button in place on a wide screen', () => {
    show();
    expect(screen.getByTestId('trip-facets')).toBeInTheDocument();
    expect(screen.getByTestId('trip-list-export')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'More' })).toBeNull();
  });
});

describe('the trip listing', () => {
  it('leaves out the checklist and place columns when no trip on the page has either', () => {
    show();
    expect(screen.queryByRole('columnheader', { name: 'Checklist' })).toBeNull();
    expect(screen.queryByRole('columnheader', { name: 'Location' })).toBeNull();
    expect(screen.getByRole('columnheader', { name: 'Visibility' })).toBeTruthy();
  });

  it('draws the checklist and place columns as soon as one trip on the page has a value', () => {
    listSpy.mockReturnValue({
      data: {
        items: [trip(), trip({ id: 'b', locationText: 'Padis', checklistReadiness: { ticked: 1, total: 3 } } as never)],
        page: 1,
        pageSize: 20,
        totalItems: 2,
      },
      isFetching: false,
      isError: false,
    });
    show();
    expect(screen.getByRole('columnheader', { name: 'Checklist' })).toBeTruthy();
    expect(screen.getByRole('columnheader', { name: 'Location' })).toBeTruthy();
  });

  it('lets the visibility column take the width its words need, rather than cutting them off', () => {
    show();
    const header = screen.getByRole('columnheader', { name: 'Visibility' });
    const table = header.closest('table')!;
    const cols = Array.from(table.querySelectorAll('colgroup col'));
    const index = Array.from(header.parentElement!.children).indexOf(header);
    expect(cols[index]?.getAttribute('style') ?? '').not.toMatch(/width/);
  });

  it('takes its whole filter from the address, so a narrowed listing is a link', () => {
    show('/trip-logs?q=coiba&types=3&states=done&hadIncident=true&participantIds=p1,p2&sort=title');

    expect(lastList()).toMatchObject({
      search: 'coiba',
      types: '3',
      states: 'done',
      hadIncident: true,
      participantIds: 'p1,p2',
      sort: 'title',
      page: 1,
    });
  });

  it('asks the counts about the same narrowings as the page, minus paging and order', () => {
    // This is what keeps the number beside an option and the rows that option produces two
    // readings of one request rather than two requests that happen to look alike.
    show('/trip-logs?q=coiba&types=3&page=2&sort=title');

    const asked = lastFacets();
    expect(asked).toMatchObject({ search: 'coiba', types: '3' });
    expect('page' in asked).toBe(false);
    expect('sort' in asked).toBe(false);
  });

  it('says how many trips the filter leaves out of how many the reader may read', () => {
    show('/trip-logs?types=3');

    expect(screen.getByTestId('trip-list-count').textContent).toContain('4');
    expect(screen.getByTestId('trip-list-count').textContent).toContain('12');
  });

  it('claims no count before anything has answered', () => {
    // "Showing 0 of 0" over a request still in flight tells the reader they may read no trips at
    // all, and a script reading the line takes it at its word.
    listSpy.mockReturnValue({ data: undefined, isFetching: true, isError: false });
    facetSpy.mockReturnValue({ data: undefined });

    show();

    expect(screen.getByTestId('trip-list-count').textContent).toBe('Counting trips…');
  });

  it('prints the listing’s own total alone while the counts are on their way, or could not be had', () => {
    // Written as a fraction this would read "4 of 4" over a narrowed address, which says the
    // filter took nothing away.
    facetSpy.mockReturnValue({ data: undefined });
    show('/trip-logs?types=3');

    expect(screen.getByTestId('trip-list-count').textContent).toBe('4 trips match');
  });

  it('never prints the counts of the filter before beside the rows of this one', () => {
    facetSpy.mockReturnValue({ data: facets({ matching: 9 }), isPlaceholderData: true });
    show('/trip-logs?types=3');
    expect(screen.getByTestId('trip-list-count').textContent).toBe('4 trips match');
    cleanup();

    listSpy.mockReturnValue({
      data: { items: [trip()], page: 1, pageSize: 20, totalItems: 9 },
      isFetching: true,
      isError: false,
      isPlaceholderData: true,
    });
    show('/trip-logs?types=3');
    expect(screen.getByTestId('trip-list-count').textContent).toBe('Counting trips…');
  });

  /**
   * The router may draw the page again some time after it was asked to go somewhere, so a second
   * control can be turned on a page still drawn as it was before the first. Here the two are turned
   * inside one update, which is that situation made certain.
   */
  it('keeps the first of two filter changes made before the page has redrawn', () => {
    show('/trip-logs?types=3&states=done&page=4');

    act(() => {
      for (const facet of ['trip-facet-types', 'trip-facet-states']) {
        const control = screen.getByTestId(facet);
        fireEvent.mouseDown(control.querySelector('.ant-select-clear')!);
      }
    });

    expect(lastList().types).toBeUndefined();
    expect(lastList().states).toBeUndefined();
    expect(lastList().page).toBe(1);
  });

  it('offers every option with what it would leave, translated where the client has the words', () => {
    show();

    // The trip type's name comes from the vocabulary this client already holds; the person's
    // comes with the count, because a roster is not a vocabulary the client has.
    expect(open('trip-facet-types')).toContain('Survey / mapping (4)');
    expect(open('trip-facet-states')).toContain('Done (4)');
    expect(open('trip-facet-visibilities')).toContain('Private (4)');
    expect(open('trip-facet-participant')).toContain('Ana Pop (3)');
    expect(open('trip-facet-area')).toContain('Padis (2)');
  });

  it('keeps a chosen value the counts no longer reach, shown as leaving none', () => {
    // Otherwise the other facets excluding somebody's own choice would leave the control showing
    // a raw identifier, with no way to let go of it.
    facetSpy.mockReturnValue({ data: facets({ participants: [] }) });
    show('/trip-logs?participantIds=p1');

    expect(open('trip-facet-participant')).toContain('p1 (0)');
  });

  it('offers a reset only while something is narrowing, and clears the address', () => {
    const { unmount } = show();
    expect(screen.queryByTestId('trip-list-count-reset')).toBeNull();
    unmount();

    show('/trip-logs?types=3&participantIds=p1&pageSize=50');
    fireEvent.click(screen.getByTestId('trip-list-count-reset'));

    const asked = lastList();
    expect(asked.types).toBeUndefined();
    expect(asked.participantIds).toBeUndefined();
    // Where the reader was standing is not a narrowing and is not thrown away with them.
    expect(asked.pageSize).toBe(50);
  });

  it('hands the order to the server rather than rearranging the page it was given', () => {
    show('/trip-logs?sort=title');

    expect(lastList().sort).toBe('title');
    // Only the server can order a listing: sorting the rows already handed back would reorder
    // one page, which is a different answer as soon as there is more than one.
    expect(listSpy).toHaveBeenCalled();
  });

  it('tells a reader whose filter found nothing apart from one whose list is empty', () => {
    listSpy.mockReturnValue({
      data: { items: [], page: 1, pageSize: 20, totalItems: 0 },
      isFetching: false,
      isError: false,
    });
    const { unmount } = show('/trip-logs?types=3');
    expect(screen.getByTestId('trip-list-empty').textContent).toContain('match this filter');
    unmount();

    show();
    expect(screen.getByTestId('trip-list-empty').textContent).toContain('No trips yet');
  });

  it('says a request failed rather than that there is nothing to see', () => {
    listSpy.mockReturnValue({ data: undefined, isFetching: false, isError: true });
    show();

    expect(screen.getByTestId('trip-list-empty').textContent).toContain('could not be loaded');
  });
});

describe('the shape above the table', () => {
  it('asks for no slices until somebody asks to be shown some', () => {
    show('/trip-logs');
    expect(lastGrouping()[1]).toBe(false);
  });

  it('takes the grouping from the address and cuts it from the same narrowed set', () => {
    show('/trip-logs?q=coiba&states=done&groupBy=participant&thenBy=year');

    const [params, enabled] = lastGrouping();
    expect(enabled).toBe(true);
    expect(params).toMatchObject({
      search: 'coiba',
      states: 'done',
      groupBy: 'participant',
      thenBy: 'year',
    });
    // Which page somebody is standing on decides no slice, so it is not asked about.
    expect(params.page).toBeUndefined();
    expect(params.pageSize).toBeUndefined();
  });

  it('says the totals exceed the trips when a trip counts into every value it holds', () => {
    groupSpy.mockReturnValue({
      data: {
        groupBy: 'participant',
        thenBy: 'none',
        matching: 4,
        overlapping: true,
        truncated: false,
        groups: [
          {
            value: 'p1',
            label: 'Ana Pop',
            count: 3,
            firstDay: '2026-01-02',
            lastDay: '2026-03-04',
            topTypes: [{ value: '3', label: null, count: 3 }],
            topPeople: [{ value: 'p1', label: 'Ana Pop', count: 3 }],
            groups: [],
          },
        ],
      },
    });
    show('/trip-logs?groupBy=participant');

    expect(screen.getByTestId('trip-grouping-overlap')).toBeTruthy();
    // The count travels with every name, which is the figure a list of bare names throws away.
    expect(screen.getByTestId('trip-grouping-panel').textContent).toContain('Ana Pop (3)');
  });
});

describe('taking the listing away', () => {
  it('exports the filter and not the page', () => {
    show('/trip-logs?q=coiba&states=done&page=3');
    fireEvent.click(screen.getByTestId('trip-list-export'));

    const url = downloadSpy.mock.calls.at(-1)![0];
    expect(url).toContain('search=coiba');
    expect(url).toContain('states=done');
    // The page and its size are where the reader is standing, and a file has no page four.
    expect(url).not.toContain('page=');
    expect(url).not.toContain('pageSize=');
  });

  it('hands the narrowing to the map and nothing about where the reader was standing', () => {
    show('/trip-logs?q=coiba&states=done&page=3&sort=title&groupBy=year');
    fireEvent.click(screen.getByTestId('trip-list-show-on-map'));

    const address = screen.getByTestId('trip-list-address').textContent ?? '';
    expect(address).toContain('/map');
    expect(address).toContain('states=done');
    expect(address).toContain('trips=1');
    expect(address).not.toContain('sort=');
    expect(address).not.toContain('groupBy=');
  });
});

/**
 * The door to the deleted trips is offered to whoever could have deleted one. Which trips are on
 * the page behind it is the server's decision, row by row; this only decides whether the door is
 * worth showing. An author deletes their own trip by owning it, so "may record a trip" is half of
 * the answer — and that half is the create door's, not the domain-level right, because somebody
 * who records trips only for their caving group owns those trips like anybody else.
 */
describe('the door to the deleted trips', () => {
  it('is not shown to somebody who may neither record a trip nor delete one', () => {
    show();

    expect(screen.queryByTestId('trip-list-deleted')).toBeNull();
  });

  it('is shown to somebody who records trips only for their caving group', () => {
    // No right over trips as such, which is exactly what the domain-level answer says of them.
    doorSpy.mockReturnValue({
      canCreate: true,
      unbound: false,
      cavingGroups: [{ id: 'g1', name: 'Speo Club' }],
    });
    show();

    fireEvent.click(screen.getByTestId('trip-list-deleted'));
    expect(screen.getByTestId('trip-list-address').textContent).toBe('/trip-logs/deleted');
  });

  it('is shown to somebody who may delete trips and record none', () => {
    canSpy.mockImplementation((domain, action) => domain === 'tripLogs' && action === 'delete');
    show();

    expect(screen.getByTestId('trip-list-deleted')).toBeTruthy();
  });
});
