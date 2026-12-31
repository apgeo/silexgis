// SPDX-License-Identifier: AGPL-3.0-or-later
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { App } from 'antd';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { ApiError } from '../../api/client.ts';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import type { CaveDetail, CaveSummary, Entrance } from '../../api/hooks.ts';
import { takePendingReveal3d } from '../../scene3d/pendingReveal3d.ts';

/**
 * The entrances table, and specifically what it says about a position it is not allowed to state
 * precisely.
 *
 * The table prints five decimals — about a metre — for every row alike, including the rows the
 * server snapped to a 5 km grid before sending. That was already true before the map button was
 * added; the button made it matter, because a control that frames a coordinate is a much stronger
 * claim about it than a number in a cell. So what is asserted here is not "the button works" but
 * the pair: that an approximate row is marked as one, and that framing it goes to a zoom at which
 * the screen does not present a snapped point as a surveyed one.
 */

const navigate = vi.fn();
const fitGeoJsonGeometry = vi.fn();
const setSelection = vi.fn();
// What the permissions dialog was last handed; the dialog itself is somebody else's to test.
const permissionsModal = vi.fn();
// What the entrance editor was last handed: where its map opens and what position it starts from.
const entranceEditor = vi.fn();

let entrances: Entrance[] = [];
/** A read of the entrances that did not land, switched on by the test that needs it. */
const entrancesRead = vi.hoisted(() => ({ failed: false, refetch: vi.fn() }));
// The cave's own read, as the page receives it.
let caveQuery: Record<string, unknown> = {};
const deleteEntrance = vi.fn();
const deleteCave = vi.fn();
/** How long the installation keeps a deleted cave, or null for ever. */
let keptForDays: number | null = null;
// What the domain capability answers, which is what the page falls back on with no summary.
let can = false;
// What this cave's own summary answers about the caller, or nothing while it is still on its way.
let summary: CaveSummary | undefined;

vi.mock('react-router-dom', async () => ({
  ...(await vi.importActual<typeof import('react-router-dom')>('react-router-dom')),
  useNavigate: () => navigate,
  useParams: () => ({ id: 'cave-1' }),
}));

vi.mock('../../map/mapContext.ts', () => ({
  APPROXIMATE_MAX_ZOOM: 12,
  fitGeoJsonGeometry: (geometry: object, maxZoom?: number) => fitGeoJsonGeometry(geometry, maxZoom),
}));

vi.mock('../../stores/workspaceStore.ts', () => ({
  useWorkspaceStore: (selector: (s: { setSelection: typeof setSelection }) => unknown) =>
    selector({ setSelection }),
}));

vi.mock('../../api/hooks.ts', () => ({
  useCave: () => caveQuery,
  useCaveSummary: () => ({ data: summary }),
  // The declared-depths card is drawn on this page; nothing declared, so it says so.
  useCaveDepthPlaces: () => ({ data: [] }),
  // What the declared-places card reads beside its own list: the cave's surveys, to know which
  // one's stations to offer, and that survey's stations as a name is typed. None here.
  useSurveyModels: () => ({ data: [] }),
  useSurveyModelStationSearch: () => ({ data: undefined }),
  surveyModelCanPlaceACaver: () => false,
  useWriteCaveDepthPlace: () => ({ mutateAsync: vi.fn(), isPending: false }),
  useDeleteCaveDepthPlace: () => ({ mutateAsync: vi.fn(), isPending: false }),
  useEntrances: () =>
    entrancesRead.failed
      ? { data: undefined, isError: true, refetch: entrancesRead.refetch }
      : { data: entrances, isError: false, refetch: entrancesRead.refetch },
  useCaveTypes: () => ({ data: [] }),
  useFeatureTypes: () => ({ data: [] }),
  useRockTypes: () => ({ data: [] }),
  useEntranceTypes: () => ({ data: [{ id: 1, code: 'shaft', name: 'Shaft' }] }),
  useFeatureConfig: () => ({ data: { deletedRetentionDays: keptForDays } }),
  useDeleteCave: () => ({ mutateAsync: deleteCave }),
  useDeleteEntrance: () => ({ mutateAsync: deleteEntrance }),
  useUpdateCave: () => ({ mutateAsync: vi.fn() }),
  useUpdateEntrance: () => ({ mutateAsync: vi.fn() }),
  useCan: () => can,
}));

// The page is a shell around a dozen independent sections, none of which this is about. Each is
// stubbed to nothing so a failure here can only be the table's.
// (each factory is written out because vi.mock calls are hoisted above any const they would share)
vi.mock('../../components/attachments/AttachmentSection.tsx', () => ({ default: () => null }));
vi.mock('../../components/history/HistoryPanel.tsx', () => ({ default: () => null }));
vi.mock('../../components/caves/CaveWatchButton.tsx', () => ({ default: () => null }));
vi.mock('../../components/permissions/PermissionsModal.tsx', () => ({
  default: (props: PermissionsDialogProps) => {
    permissionsModal(props);
    return null;
  },
}));
vi.mock('../../components/reslinks/LinksSection.tsx', () => ({ default: () => null }));
vi.mock('../../components/statistics/CaveCrossSectionPanel.tsx', () => ({ default: () => null }));
vi.mock('../../components/statistics/CavePatternPanel.tsx', () => ({ default: () => null }));
vi.mock('../../components/statistics/CaveHypsometryPanel.tsx', () => ({ default: () => null }));
vi.mock('../../components/statistics/CaveOverburdenPanel.tsx', () => ({ default: () => null }));
vi.mock('../../components/statistics/CaveSystemFiguresPanel.tsx', () => ({ default: () => null }));
vi.mock('../../components/statistics/CaveDepthProfilePanel.tsx', () => ({ default: () => null }));
vi.mock('../../components/statistics/CaveAltitudePanel.tsx', () => ({ default: () => null }));
vi.mock('../../components/statistics/CaveOrientationPanel.tsx', () => ({ default: () => null }));
vi.mock('../../components/statistics/CaveStatisticsPanel.tsx', () => ({ default: () => null }));
vi.mock('../../components/statistics/CaveStructurePanel.tsx', () => ({ default: () => null }));
vi.mock('../../components/statistics/CaveTopologyPanel.tsx', () => ({ default: () => null }));
vi.mock('../../components/statistics/KarstAnalysesPanel.tsx', () => ({ default: () => null }));
vi.mock('../../components/statistics/TripStatisticsPanel.tsx', () => ({ default: () => null }));
vi.mock('../../components/shares/ShareLinksModal.tsx', () => ({ default: () => null }));
vi.mock('../../components/qr/QrPublicationModal.tsx', () => ({ default: () => null }));
vi.mock('../../components/tags/TagChips.tsx', () => ({ default: () => null }));
vi.mock('../../components/caves/EntranceEditorModal.tsx', () => ({
  default: (props: object) => {
    entranceEditor(props);
    return null;
  },
}));
vi.mock('./CaveClosestApproachSection.tsx', () => ({ default: () => null }));
vi.mock('./CaveTripsSection.tsx', () => ({ default: () => null }));
vi.mock('./CaveRecordingsSection.tsx', () => ({ default: () => null }));
vi.mock('./CenterlineSection.tsx', () => ({ default: () => null }));
vi.mock('./CaveSurveysSection.tsx', () => ({ default: () => null }));
vi.mock('./CaveRepositoriesSection.tsx', () => ({ default: () => null }));
vi.mock('./SurveyModelSection.tsx', () => ({ default: () => null }));
vi.mock('./SurveySourceSection.tsx', () => ({ default: () => null }));
vi.mock('./SurveyQualityPanel.tsx', () => ({ default: () => null }));
vi.mock('./CaveExternalIdsSection.tsx', () => ({ default: () => null }));

const { default: CaveDetailPage } = await import('./CaveDetailPage.tsx');

/** What the page hands the permissions dialog. */
interface PermissionsDialogProps {
  open: boolean;
  onClose: () => void;
  grantTo?: string | null;
}

/** The cave's own answer about the caller: whether they may manage its permissions, and nothing else. */
function summaryAnswering(canManagePermissions: boolean): CaveSummary {
  return {
    entranceCount: 0,
    centerlineCount: 0,
    surveyModelCount: 0,
    attachmentCount: 0,
    tripLogCount: 0,
    permissions: {
      canWrite: false,
      canDelete: false,
      canShare: false,
      canManagePermissions,
    },
  } as unknown as CaveSummary;
}

function cave(): CaveDetail {
  return {
    id: 'cave-1',
    name: 'Test cave',
    parents: [],
    visibility: 'internal',
    approximateLocation: false,
    properties: {},
  } as unknown as CaveDetail;
}

function entrance(id: string, lon: number, lat: number, approximate: boolean): Entrance {
  return {
    id,
    caveId: 'cave-1',
    name: `Entrance ${id}`,
    entranceTypeId: 1,
    isMain: false,
    approximateLocation: approximate,
    positionQuality: 'gps',
    geom: { type: 'Point', coordinates: [lon, lat] },
    canEdit: true,
    canDelete: true,
  } as unknown as Entrance;
}

function show() {
  return render(
    <MemoryRouter>
      <CaveDetailPage />
    </MemoryRouter>,
  );
}

/** The address the page is at, as the router sees it, so a test can watch the page change it. */
function LocationProbe() {
  return <span data-testid="location-search">{useLocation().search}</span>;
}

function showAt(path: string) {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <CaveDetailPage />
      <LocationProbe />
    </MemoryRouter>,
  );
}

/** The permissions dialog's props as of its latest render. */
function permissionsDialog(): PermissionsDialogProps {
  return permissionsModal.mock.lastCall![0] as PermissionsDialogProps;
}

/** Whether the dialog was drawn open at any point so far, however briefly. */
function dialogEverOpened(): boolean {
  return permissionsModal.mock.calls.some(([props]) => (props as PermissionsDialogProps).open);
}

/** The row for one entrance, found by the name in its first cell. */
function row(name: string) {
  return screen.getByText(name).closest('tr') as HTMLElement;
}

beforeEach(() => {
  navigate.mockClear();
  fitGeoJsonGeometry.mockClear();
  setSelection.mockClear();
  permissionsModal.mockClear();
  can = false;
  summary = undefined;
  caveQuery = { data: cave(), isPending: false };
  deleteEntrance.mockReset();
  deleteCave.mockReset();
});

afterEach(cleanup);

describe('CaveDetailPage header on a phone', () => {
  const desktopWidth = window.innerWidth;
  afterEach(() => {
    window.innerWidth = desktopWidth;
  });

  it('gives the cave name a full-width line and puts the buttons under it', () => {
    window.innerWidth = 390;
    entrances = [];
    show();
    const line = screen.getByTestId('page-header-title-line');
    expect(line).toHaveTextContent('Test cave');
    expect(line.style.flex).toBe('1 1 100%');
    expect(within(screen.getByTestId('page-header-actions')).getByRole('button', { name: /Open in 3D/ })).toBeTruthy();
  });
});

describe('a new entrance starts from a position somebody gave', () => {
  const snapped = { type: 'Point', coordinates: [25.25, 45.75] };

  function editorProps() {
    return entranceEditor.mock.lastCall![0] as {
      defaultCenter: [number, number];
      startPosition: [number, number] | null;
    };
  }

  it('starts empty over a cave whose position is the grid stand-in, but still centres the map there', () => {
    entrances = [];
    caveQuery = { data: { ...cave(), approximateLocation: true, geom: snapped }, isPending: false };
    show();
    expect(editorProps().startPosition).toBeNull();
    expect(editorProps().defaultCenter).toEqual([25.25, 45.75]);
  });

  it('starts from the position of a cave the caller sees exactly', () => {
    entrances = [];
    caveQuery = { data: { ...cave(), approximateLocation: false, geom: snapped }, isPending: false };
    show();
    expect(editorProps().startPosition).toEqual([25.25, 45.75]);
  });
});

describe('CaveDetailPage breadcrumb', () => {
  it('starts with the register, whether or not the cave sits inside another feature', () => {
    entrances = [];
    show();
    const crumbs = document.querySelector('.ant-breadcrumb') as HTMLElement;
    expect(crumbs).toHaveTextContent(/^Caves.*Test cave$/);
    fireEvent.click(screen.getByText('Caves', { selector: '.ant-breadcrumb a' }));
    expect(navigate).toHaveBeenCalledWith('/caves');
  });
});

describe('CaveDetailPage open in 3D', () => {
  it('offers nothing to open in 3D for a cave with no entrance and no survey model, and says why', () => {
    entrances = [];
    summary = summaryAnswering(false);
    show();

    expect(screen.getByRole('button', { name: /Open in 3D/ })).toBeDisabled();
    expect(
      screen.getByText('This cave has no entrance yet, so it has no position on the map.'),
    ).toBeInTheDocument();
  });

  it('opens in 3D a cave that has a survey model but no entrance yet', () => {
    entrances = [];
    summary = { ...summaryAnswering(false), surveyModelCount: 1 } as CaveSummary;
    show();
    expect(screen.getByRole('button', { name: /Open in 3D/ })).toBeEnabled();
  });

  it('selects the cave, leaves the scene a place to fly to, and goes there', () => {
    entrances = [];
    show();

    fireEvent.click(screen.getByRole('button', { name: /Open in 3D/ }));

    // The scene loads the walls of whatever is selected, so the selection is set before the page
    // is left; the camera's destination waits in the one-shot slot because the scene is not
    // mounted yet and nothing else could carry it there.
    expect(setSelection).toHaveBeenCalledWith({ kind: 'cave', caveId: 'cave-1' });
    expect(takePendingReveal3d()).toEqual({
      targetType: 'feature',
      targetId: 'cave-1',
      label: 'Test cave',
    });
    expect(navigate).toHaveBeenCalledWith('/map3d');
  });
});

describe('CaveDetailPage entrances table', () => {
  it('frames a surveyed entrance at the ordinary zoom and goes to the map', () => {
    entrances = [entrance('a', 22.85, 46.55, false)];
    show();

    fireEvent.click(within(row('Entrance a')).getByRole('button', { name: 'Show on map' }));

    expect(setSelection).toHaveBeenCalledWith({
      kind: 'entrance',
      entranceId: 'a',
      caveId: 'cave-1',
    });
    // undefined, not a number: the caller declines to choose, so the framing helper's own
    // close-up default applies. Asserting the value here would restate that default in a second
    // place and let the two drift.
    expect(fitGeoJsonGeometry).toHaveBeenCalledWith(
      { type: 'Point', coordinates: [22.85, 46.55] },
      undefined,
    );
    expect(navigate).toHaveBeenCalledWith('/map');
  });

  it('frames an approximate entrance loosely instead', () => {
    entrances = [entrance('b', 22.85, 46.55, true)];
    show();

    fireEvent.click(within(row('Entrance b')).getByRole('button', { name: 'Show on map' }));

    expect(fitGeoJsonGeometry).toHaveBeenCalledWith(expect.anything(), 12);
    expect(navigate).toHaveBeenCalledWith('/map');
  });

  it('offers to edit and delete an entrance by what its own row says', () => {
    entrances = [
      { ...entrance('mine', 22.85, 46.55, false), canEdit: true, canDelete: true },
      { ...entrance('edited', 22.86, 46.55, false), canEdit: true, canDelete: false },
      { ...entrance('kept', 22.87, 46.55, false), canEdit: false, canDelete: false },
    ];
    show();

    const offered = (name: string) =>
      ['Edit', 'Delete'].map((action) => within(row(name)).queryByLabelText(`${action} the entrance ${name}`) !== null);
    expect(offered('Entrance mine')).toEqual([true, true]);
    expect(offered('Entrance edited')).toEqual([true, false]);
    expect(offered('Entrance kept')).toEqual([false, false]);
  });

  it('marks the approximate row and leaves the surveyed one unmarked', () => {
    entrances = [entrance('a', 22.85, 46.55, false), entrance('b', 23.6, 46.77, true)];
    show();

    expect(within(row('Entrance b')).getByText('approx.')).toBeInTheDocument();
    expect(within(row('Entrance a')).queryByText('approx.')).toBeNull();
  });

  it('writes the approximate row no finer than the grid, and the surveyed one to the metre', () => {
    entrances = [entrance('a', 22.85, 46.55, false), entrance('b', 23.6, 46.77, true)];
    show();

    expect(within(row('Entrance a')).getByText('46.55000°N 22.85000°E')).toBeInTheDocument();
    expect(within(row('Entrance b')).getByText('46.77°N 23.60°E')).toBeInTheDocument();
  });

  it('offers the map button on an approximate row rather than withholding it', () => {
    // Hiding it would protect nothing: the coordinate is printed in the same cell the button sits
    // in. The honest control is one that goes there and says how well the place is known.
    entrances = [entrance('b', 22.85, 46.55, true)];
    show();

    expect(within(row('Entrance b')).getByRole('button', { name: 'Show on map' })).toBeEnabled();
  });
});

/**
 * The permissions dialog has an address, so a message about granting access to this cave can
 * link to where the grant is made. What is asserted is the pair that makes an address safe: it
 * opens the dialog only for somebody who may use it, and closing hands back a clean address.
 */
describe('CaveDetailPage permissions address', () => {
  // An account's id, shaped as an address carries one.
  const ana = '0b6f2c1e-5a51-4c0e-9d1b-3f6a8a2d7c11';

  it('opens the permissions dialog from its address for a caller who may manage them', () => {
    summary = summaryAnswering(true);
    showAt('/caves/cave-1?permissions=1');

    expect(permissionsDialog().open).toBe(true);
  });

  it('leaves the address inert for a caller who may not', () => {
    summary = summaryAnswering(false);
    showAt('/caves/cave-1?permissions=1');

    expect(dialogEverOpened()).toBe(false);
    expect(screen.queryByRole('button', { name: /Permissions/ })).toBeNull();
  });

  it('leaves the address inert for a caller who holds the right over caves in general but not over this one', () => {
    // The coarse capability bridges the buttons until the cave's own answer arrives, and it is
    // the wrong question for an address: an editor of caves at large is not thereby somebody
    // who may hand out access to this one. Opening on it would draw the dialog, have its rules
    // refused, and shut it again a moment later.
    can = true;
    summary = summaryAnswering(false);
    showAt(`/caves/cave-1?permissions=1&grantTo=${ana}`);

    expect(dialogEverOpened()).toBe(false);
  });

  it('waits for the cave\'s own answer rather than opening on the coarse capability', () => {
    can = true;
    const view = showAt('/caves/cave-1?permissions=1');
    expect(dialogEverOpened()).toBe(false);

    summary = summaryAnswering(true);
    view.rerender(
      <MemoryRouter initialEntries={['/caves/cave-1?permissions=1']}>
        <CaveDetailPage />
        <LocationProbe />
      </MemoryRouter>,
    );

    expect(permissionsDialog().open).toBe(true);
  });

  it('clears the address when the dialog closes, and stays shut', () => {
    summary = summaryAnswering(true);
    showAt('/caves/cave-1?permissions=1');
    expect(screen.getByTestId('location-search').textContent).toBe('?permissions=1');

    act(() => permissionsDialog().onClose());

    expect(screen.getByTestId('location-search').textContent).toBe('');
    expect(permissionsDialog().open).toBe(false);
  });

  it('opens from the lock button without touching the address', () => {
    can = true;
    showAt('/caves/cave-1');

    fireEvent.click(screen.getByRole('button', { name: /Permissions/ }));

    expect(permissionsDialog().open).toBe(true);
    expect(screen.getByTestId('location-search').textContent).toBe('');
  });

  it('hands the dialog the account the address was written about', () => {
    summary = summaryAnswering(true);
    showAt(`/caves/cave-1?permissions=1&grantTo=${ana}`);

    expect(permissionsDialog().open).toBe(true);
    expect(permissionsDialog().grantTo).toBe(ana);
  });

  it('clears the account from the address with the dialog, and leaves what is not its own alone', () => {
    // An address copied after the dialog has been dealt with should not still carry somebody's
    // account in it, and whatever else the address said was not this dialog's to remove.
    summary = summaryAnswering(true);
    showAt(`/caves/cave-1?from=inbox&permissions=1&grantTo=${ana}`);

    act(() => permissionsDialog().onClose());

    expect(screen.getByTestId('location-search').textContent).toBe('?from=inbox');
    expect(permissionsDialog().open).toBe(false);
    expect(permissionsDialog().grantTo).toBeNull();
  });

  it('reads the account only beside the dialog\'s own parameter', () => {
    // Alone it opens nothing and names nobody: the dialog reached from the lock button is the
    // ordinary one, and closing it tidies the stray parameter away.
    can = true;
    summary = summaryAnswering(true);
    showAt(`/caves/cave-1?grantTo=${ana}`);
    expect(dialogEverOpened()).toBe(false);

    fireEvent.click(screen.getByRole('button', { name: /Permissions/ }));
    expect(permissionsDialog().open).toBe(true);
    expect(permissionsDialog().grantTo).toBeNull();

    act(() => permissionsDialog().onClose());
    expect(screen.getByTestId('location-search').textContent).toBe('');
  });
});

/**
 * A delete takes the cave's entrances with it and removes nothing. The confirmation is where
 * somebody about to press it needs to read both halves, and where it can be put back from.
 */
describe('CaveDetailPage delete confirmations', () => {
  it('says before a cave is deleted that it can be restored with its entrances', async () => {
    entrances = [];
    can = true;
    show();

    fireEvent.click(screen.getByTestId('cave-delete'));

    const dialog = await screen.findByRole('tooltip');
    expect(dialog.textContent).toContain('Delete this cave?');
    expect(dialog.textContent).toContain(
      'Its entrances go with it. Nothing is removed: it can be restored, with them, from Deleted caves and features.',
    );
    expect(dialog.textContent).not.toContain('removed for good');
  });

  it('says after how long a deleted cave may go, where the installation removes them', async () => {
    entrances = [];
    can = true;
    keptForDays = 365;
    try {
      show();
      fireEvent.click(screen.getByTestId('cave-delete'));
      const dialog = await screen.findByRole('tooltip');
      expect(dialog.textContent).toContain('After 365 days it may be removed for good.');
    } finally {
      keptForDays = null;
    }
  });

  it('says before an entrance is deleted that it can be restored', async () => {
    entrances = [entrance('a', 25.5, 45.6, false)];
    can = true;
    show();

    fireEvent.click(within(row('Entrance a')).getAllByRole('button').at(-1)!);

    const dialog = await screen.findByRole('tooltip');
    expect(dialog.textContent).toContain('Delete this entrance?');
    expect(dialog.textContent).toContain('It can be restored from Deleted caves and features.');
  });
});

describe('CaveDetailPage when the cave cannot be read', () => {
  // A deleted cave and one the reader may not see are refused alike, and the refusal is not
  // retried: a page that only knew "loading" would spin for good on a link to either.
  it('says there is no such cave for a refusal, instead of loading forever', () => {
    caveQuery = {
      data: undefined,
      isPending: false,
      isError: true,
      error: new ApiError(404, 'cave.not_found'),
    };
    show();

    expect(screen.getByText('No such cave')).toBeInTheDocument();
    expect(document.querySelector('.ant-spin')).toBeNull();
  });

  it('says the cave could not be read, with a retry, when nothing answered', () => {
    const refetch = vi.fn();
    caveQuery = {
      data: undefined,
      isPending: false,
      isError: true,
      error: new TypeError('Failed to fetch'),
      refetch,
    };
    show();

    expect(screen.queryByText('No such cave')).toBeNull();
    fireEvent.click(screen.getByTestId('read-failed-retry'));
    expect(refetch).toHaveBeenCalledTimes(1);
  });
});

describe('CaveDetailPage deleting the cave', () => {
  it('says a refused delete in the words of a delete, not of a failed save', async () => {
    can = true;
    entrances = [];
    deleteCave.mockRejectedValue(new ApiError(503, undefined));
    render(
      <App>
        <MemoryRouter>
          <CaveDetailPage />
        </MemoryRouter>
      </App>,
    );

    fireEvent.click(screen.getByTestId('cave-delete'));
    const confirm = await screen.findByRole('tooltip');
    fireEvent.click(within(confirm).getByRole('button', { name: /OK|Yes/ }));

    expect(await screen.findByText(i18n.t('common.deleteFailed'))).toBeInTheDocument();
    expect(screen.queryByText(i18n.t('common.saveFailed'))).toBeNull();
  });

  it('leaves a version conflict to the application\'s own notice', async () => {
    can = true;
    entrances = [];
    deleteCave.mockRejectedValue(new ApiError(412, 'concurrency.version_mismatch'));
    render(
      <App>
        <MemoryRouter>
          <CaveDetailPage />
        </MemoryRouter>
      </App>,
    );

    fireEvent.click(screen.getByTestId('cave-delete'));
    const confirm = await screen.findByRole('tooltip');
    fireEvent.click(within(confirm).getByRole('button', { name: /OK|Yes/ }));

    await vi.waitFor(() => expect(deleteCave).toHaveBeenCalled());
    await act(async () => {});
    expect(screen.queryByText(i18n.t('common.deleteFailed'))).toBeNull();
    expect(screen.queryByText(i18n.t('common.saveFailed'))).toBeNull();
  });
});

describe('CaveDetailPage deleting an entrance', () => {
  // A refused delete leaves the row where it was; the reader is told why, in the page's own
  // words, and the refusal does not escape as an unhandled rejection.
  it('says why a refused delete did not happen', async () => {
    can = true;
    entrances = [entrance('e1', 22.5, 46.5, false)];
    deleteEntrance.mockRejectedValue(new ApiError(403, 'acl.forbidden'));
    render(
      <App>
        <MemoryRouter>
          <CaveDetailPage />
        </MemoryRouter>
      </App>,
    );

    fireEvent.click(screen.getByRole('button', { name: 'Delete the entrance Entrance e1' }));
    const confirm = await screen.findByRole('tooltip');
    fireEvent.click(within(confirm).getByRole('button', { name: /OK|Yes/ }));

    expect(deleteEntrance.mock.calls[0][0]).toMatchObject({ id: 'e1' });
    expect(await screen.findByText('You are not allowed to make that change.')).toBeInTheDocument();
  });

  // The delete is decided on the row as the table showed it, so it is held to that row's version:
  // an entrance somebody changed since is refused rather than deleted unseen.
  it('deletes against the version of the row the table showed', async () => {
    can = true;
    entrances = [{ ...entrance('e1', 22.5, 46.5, false), version: '"3"' }];
    deleteEntrance.mockResolvedValue(undefined);
    render(
      <App>
        <MemoryRouter>
          <CaveDetailPage />
        </MemoryRouter>
      </App>,
    );

    fireEvent.click(screen.getByRole('button', { name: 'Delete the entrance Entrance e1' }));
    const confirm = await screen.findByRole('tooltip');
    fireEvent.click(within(confirm).getByRole('button', { name: /OK|Yes/ }));

    await waitFor(() => expect(deleteEntrance).toHaveBeenCalledWith({ id: 'e1', ifMatch: '"3"' }));
  });
});

describe('a read of the entrances that did not land', () => {
  it('offers no Add entrance under a list that was never read, and does once it has been', () => {
    can = true;
    show();
    expect(screen.queryByText(i18n.t('entrances.add'))).toBeTruthy();
    cleanup();

    entrancesRead.failed = true;
    try {
      show();
      expect(screen.queryByText(i18n.t('entrances.add'))).toBeNull();
    } finally {
      entrancesRead.failed = false;
      can = false;
    }
  });

  it('says the read failed and offers Retry, rather than drawing an empty table', () => {
    entrancesRead.failed = true;
    try {
      show();
      expect(screen.getByTestId('cave-entrances-load-failed')).toBeTruthy();
      fireEvent.click(
        within(screen.getByTestId('cave-entrances-load-failed')).getByRole('button', {
          name: i18n.t('common.retry'),
        }),
      );
      expect(entrancesRead.refetch).toHaveBeenCalledTimes(1);
    } finally {
      entrancesRead.failed = false;
      entrancesRead.refetch.mockReset();
    }
  });
});

describe('CaveDetailPage deleting the cave', () => {
  function allowedToDelete(): CaveSummary {
    const answer = summaryAnswering(false);
    (answer.permissions as { canDelete: boolean }).canDelete = true;
    return answer;
  }

  async function confirmDelete() {
    fireEvent.click(screen.getByTestId('cave-delete'));
    const popover = (await screen.findByText(i18n.t('caves.deleteConfirm'))).closest('.ant-popover');
    await act(async () => {
      fireEvent.click(within(popover as HTMLElement).getByRole('button', { name: /OK|Yes/ }));
    });
  }

  function showInApp() {
    return render(
      <App>
        <MemoryRouter>
          <CaveDetailPage />
        </MemoryRouter>
      </App>,
    );
  }

  it('deletes this cave only once confirmed, says so and goes back to the list', async () => {
    entrances = [];
    summary = allowedToDelete();
    deleteCave.mockResolvedValue(undefined);
    showInApp();

    fireEvent.click(screen.getByTestId('cave-delete'));
    await screen.findByText(i18n.t('caves.deleteConfirm'));
    expect(deleteCave).not.toHaveBeenCalled();
    cleanup();

    showInApp();
    await confirmDelete();

    expect(await screen.findByText(i18n.t('common.deleted'))).toBeInTheDocument();
    expect(deleteCave).toHaveBeenCalledWith('cave-1');
    expect(navigate).toHaveBeenCalledWith('/caves');
  });

  it.each([
    ['refused', new ApiError(403, 'forbidden'), 'mapEdit.problems.forbidden'],
    ['cut off by a lost connection', new TypeError('Failed to fetch'), 'common.deleteFailed'],
  ])('says a delete that was %s failed and stays on the cave', async (_label, failure, words) => {
    entrances = [];
    summary = allowedToDelete();
    deleteCave.mockRejectedValue(failure);
    showInApp();

    await confirmDelete();

    expect(await screen.findByText(i18n.t(words))).toBeInTheDocument();
    expect(screen.queryByText(i18n.t('common.deleted'))).not.toBeInTheDocument();
    expect(navigate).not.toHaveBeenCalledWith('/caves');
  });
});

describe('a cave marked for a caving group that names none', () => {
  function unnamed(): CaveDetail {
    return { ...cave(), visibility: 'cavingGroup', cavingGroupId: null } as unknown as CaveDetail;
  }

  it('warns an editor that only editors can see it until a group is named', () => {
    entrances = [];
    can = true;
    caveQuery = { data: unnamed(), isPending: false };
    show();
    expect(screen.getByTestId('cave-unnamed-group-warning')).toHaveTextContent(/names no group/);
  });

  it('says nothing to a reader who may not edit it, nor about a cave that names its group', () => {
    entrances = [];
    can = false;
    caveQuery = { data: unnamed(), isPending: false };
    show();
    expect(screen.queryByTestId('cave-unnamed-group-warning')).toBeNull();
    cleanup();

    can = true;
    caveQuery = { data: { ...unnamed(), cavingGroupId: 'group-1' } as unknown as CaveDetail, isPending: false };
    show();
    expect(screen.queryByTestId('cave-unnamed-group-warning')).toBeNull();
  });
});
