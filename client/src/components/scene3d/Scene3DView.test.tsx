// SPDX-License-Identifier: AGPL-3.0-or-later
import { Profiler, type ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import {
  getFeatureTypeNameByCode,
  setFeatureTypeCatalog,
} from '../../map/featureTypeCatalog.ts';
import type { FeatureType } from '../../api/hooks.ts';
import { requestReveal3d, takePendingReveal3d } from '../../scene3d/pendingReveal3d.ts';
import { surfaceFeaturesChanged } from '../../workspace/surfaceFeatureRefresh.ts';
import {
  applyViewExaggeration3d,
  setActiveViewCamera,
  viewExaggeration3d,
  viewFlyTo,
} from '../../workspace/viewCamera.ts';
import { afterRejectionsAreReported } from '../../testEventLoop.ts';
import { dismissedSceneNotices } from '../../stores/sceneNoticesStore.ts';

// The engine library is replaced by the same double the scene module's own suite uses; the test
// runner has no graphics context to give it.
vi.mock('cesium', () => import('../../scene3d/cesiumTestDouble.ts'));
// The two saved-filter layer loaders the view keeps (its own and a flyby's), real but with a way in:
// a test can tell the view one of them failed, and see what the view's Try again asks of each.
const filterLayerLoaders = vi.hoisted(
  () => [] as { emit(state: { loadFailed: boolean }): void; reload: ReturnType<typeof vi.fn> }[],
);
vi.mock('../../scene3d/filterLayers3d.ts', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../../scene3d/filterLayers3d.ts')>();
  return {
    ...actual,
    attachFilterLayers3d: (...args: Parameters<typeof actual.attachFilterLayers3d>) => {
      const handle = actual.attachFilterLayers3d(...args);
      const listeners = new Set<(state: { loadFailed: boolean }) => void>();
      const subscribe = handle.subscribe.bind(handle);
      const reload = vi.fn(handle.reload.bind(handle));
      Object.assign(handle, {
        subscribe(listener: (state: { loadFailed: boolean }) => void) {
          listeners.add(listener);
          const off = subscribe(listener);
          return () => {
            listeners.delete(listener);
            off();
          };
        },
        reload,
      });
      filterLayerLoaders.push({ emit: (state) => listeners.forEach((listener) => listener(state)), reload });
      return handle;
    },
  };
});
// How many of the next downloads of the engine's code fail the way a dropped connection makes them
// fail — after the retrying, which has its own tests. Zero leaves the real loading alone.
const codeDownload = vi.hoisted(() => ({ failures: 0 }));
vi.mock('../../codeLoading.ts', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../../codeLoading.ts')>();
  return {
    ...actual,
    importWithRetry: <T,>(load: () => Promise<T>): Promise<T> => {
      if (codeDownload.failures > 0) {
        codeDownload.failures -= 1;
        return Promise.reject(
          new TypeError('error loading dynamically imported module: https://example.test/assets/scene3dContext-x.js'),
        );
      }
      return actual.importWithRetry(load);
    },
  };
});
// The browser's own save, and the 2D canvas the credits are written with: the runner has neither,
// and what is under test here is what each of them is handed.
vi.mock('../../api/download.ts', () => ({
  saveBlob: (blob: Blob, fileName: string) => {
    savedFiles.push({ blob, fileName });
  },
}));
vi.mock('../../scene3d/sceneImage3d.ts', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../scene3d/sceneImage3d.ts')>()),
  imageWithCredits: (frame: Blob, credits: readonly string[]) => {
    composited.push({ frame, credits: [...credits] });
    return Promise.resolve(pictureWithCredits);
  },
}));
/** What the layer catalogue's read failed with, when a test makes it fail. */
let mapLayersFailure: unknown;
const mapLayersRefetch = vi.fn();
// The layer lists the scene offers. This installation has no georeferenced maps in these tests,
// which is the case the scene must handle without asking for one.
vi.mock('../../api/hooks/mapLayers.ts', () => ({
  useRasterMapLayers: () => ({ data: undefined, isError: false, error: null, refetch: vi.fn() }),
  useGeofileLayers: () => ({ data: geofilePage?.items, isError: false, error: null, refetch: vi.fn() }),
}));
vi.mock('../../api/hooks.ts', () => ({
  useMapLayers: () =>
    mapLayersFailure === undefined
      ? { data: mapLayers, isError: false, error: null, refetch: mapLayersRefetch }
      : { data: undefined, isError: true, error: mapLayersFailure, refetch: mapLayersRefetch },
  useMapConfig: () => ({ data: mapConfig }),
  useFeatureTypes: () => ({ data: featureTypes }),
  // Named for the same reason as fetchSurveyModels below: the factory replaces the whole module,
  // so an unnamed export is not an empty answer but a property access that raises during render.
  fetchGeofileFeatureCollection: (id: string, bbox: string) => {
    geofileRequests.push([id, bbox]);
    const answer = geofileResponses[id] ?? emptyCollection;
    return answer instanceof Error ? Promise.reject(answer) : Promise.resolve(answer);
  },
  fetchCenterlineFeatures: (...args: unknown[]) => {
    centerlineRequests.push(args);
    return Promise.resolve(centerlineResponse);
  },
  fetchEntranceFeatures: () => {
    entranceRequestCount += 1;
    const failure = entranceFailures.shift();
    return failure ? Promise.reject(failure) : Promise.resolve(entranceResponse);
  },
  fetchMapFeatures: () => Promise.resolve(featureResponse),
  // Named here because leaving it out is not an empty answer: the mock factory replaces the whole
  // module, so the loader's call would raise on the property access, be swallowed by its own
  // catch, and every selection in this file would silently exercise the failure path alone.
  fetchSurveyModels: (caveId: string) => {
    surveyModelRequests.push(caveId);
    return Promise.resolve(surveyModels);
  },
  // Named for the same reason: the loader of the photographs' places asks through these two. No
  // links in this file, so no station is ever asked for.
  fetchResLinksForTarget: () => Promise.resolve([]),
  fetchSurveyStationsNamed: () => Promise.resolve([]),
  // Named for the same reason: the loader for the walls of the caves in view asks through it.
  fetchCaveMeshesInView: (bbox: string, maxCaves?: number) => {
    caveMeshRequests.push(bbox);
    caveMeshCounts.push(maxCaves);
    return Promise.resolve(caveMeshesInView);
  },
  // Named for the same reason: the scans-in-view loader asks through it. No scans in this file,
  // so the layer, on by default, hears an empty answer rather than a failure it would announce.
  fetchCaveScansInView: () => Promise.resolve({ items: [], total: 0 }),
  // What a reveal reads to find out where the thing it names is, through the query cache.
  featureQuery: (id: string) => ({
    queryKey: ['features', id],
    queryFn: () => (id in featureFailures ? Promise.reject(featureFailures[id]) : Promise.resolve(featureRows[id])),
  }),
}));

const engine = await import('../../scene3d/cesiumTestDouble.ts');
const { useWorkspaceStore } = await import('../../stores/workspaceStore.ts');
const { useUiPrefsStore } = await import('../../stores/uiPrefsStore.ts');
const { default: Scene3DView, TERRAIN_OFFER_SETTLE_MILLISECONDS } = await import('./Scene3DView.tsx');

let mapLayers: unknown[] | undefined;
/** What was handed to the browser to save, and what the credits were written onto and with. */
let savedFiles: { blob: Blob; fileName: string }[] = [];
let composited: { frame: Blob; credits: string[] }[] = [];
const pictureWithCredits = new Blob(['a frame with its credits'], { type: 'image/png' });
/** What the server publishes about this installation, including its elevation model if it has one. */
let mapConfig: Record<string, unknown> | undefined;
/** What each kind of surface feature is called; this view fills the catalog the labels read. */
const featureTypes = [{ id: 3, code: 'sinkhole', name: 'Sinkhole', symbolFile: null }];
let centerlineRequests: unknown[][] = [];
const emptyCollection = { type: 'FeatureCollection', features: [] };
let centerlineResponse: unknown = {
  type: 'FeatureCollection',
  features: [],
  withheldCount: 0,
  detail: false,
  flatCount: 0,
};
/** What the cross-kind overlay answers with; a test that edits a feature changes it in place. */
let featureResponse: unknown = emptyCollection;
/** What the entrance layer answers with; empty unless a test is about entrances. */
let entranceResponse: unknown = emptyCollection;
/** Errors the next entrance requests fail with, in order; once used up they answer again. */
let entranceFailures: unknown[] = [];
let entranceRequestCount = 0;
/** Which caves the wall-mesh loader asked about, and what it was told they hold. */
let surveyModelRequests: string[] = [];
let surveyModels: unknown[] = [];
/** Which views the walls-in-view loader asked about, and what it was told they hold. */
let caveMeshRequests: string[] = [];
/** How many caves each of those requests asked to be answered with. */
let caveMeshCounts: (number | undefined)[] = [];
let caveMeshesInView: { items: unknown[]; total: number } = { items: [], total: 0 };
/** This installation's imported files, which of them were asked for, and what each answers. */
let geofilePage: { items: unknown[] } | undefined;
let geofileRequests: [string, string][] = [];
let geofileResponses: Record<string, unknown> = {};
/** What a read of one feature answers with, by id — the envelope a reveal reads its geometry from. */
let featureRows: Record<string, unknown> = {};
/** What a read of one feature fails with instead, by id. */
let featureFailures: Record<string, unknown> = {};

/** A rectangle as a build's extent is drawn: [longitude, latitude] corners, closed. */
function rectangle(west: number, south: number, east: number, north: number) {
  return {
    type: 'Polygon',
    coordinates: [
      [
        [west, south],
        [east, south],
        [east, north],
        [west, north],
        [west, south],
      ],
    ],
  };
}

/** A coarse build over the whole region, which the installation draws by default. */
const regionBuild = {
  id: 'b-region',
  extent: rectangle(24.0, 44.0, 27.0, 47.0),
  requestedMaxDepth: 12,
  url: '/terrain/region/',
  attribution: null,
  surveyHeightOffsetM: 0,
  isDrawn: true,
  finishedAt: '2026-03-02T08:00:00Z',
};
/** A finer build over one massif, baked later and converted to ellipsoidal heights. */
const massifBuild = {
  id: 'b-massif',
  extent: rectangle(25.0, 45.0, 25.5, 45.3),
  requestedMaxDepth: 14,
  url: '/terrain/massif/',
  attribution: '© Massif survey',
  surveyHeightOffsetM: 43,
  isDrawn: false,
  finishedAt: '2026-08-12T10:00:00Z',
};

/** A converted wall mesh of cave-1, whose own zero plane sits at 500 m. */
function aWallMesh(overrides: Record<string, unknown> = {}) {
  return {
    id: 'model-1',
    caveId: 'cave-1',
    name: 'Pereți',
    format: 'stl',
    fileId: 'file-1',
    description: null,
    surveyedAt: null,
    modelUrl: '/files/source.stl',
    status: 'ready',
    processingError: null,
    meshUrl: '/files/walls.glb',
    anchorLongitude: 25.44,
    anchorLatitude: 45.53,
    anchorHeightM: 500,
    triangleCount: 1_234_567,
    sourcePrecisionLost: false,
    isCurrent: false,
    meshSizeBytes: null,
    createdAt: '2026-08-01T00:00:00Z',
    updatedAt: '2026-08-01T00:00:00Z',
    ...overrides,
  };
}

/** One surface feature, whose name an edit beside the scene can change. */
function featureCollection(name: string) {
  return {
    type: 'FeatureCollection',
    features: [
      {
        type: 'Feature',
        geometry: { type: 'Point', coordinates: [25.5, 45.5] },
        properties: { id: 'f1', name },
      },
    ],
  };
}

/** Makes the browser look like one that can run the scene, or one that cannot. */
function withWebGl2(available: boolean) {
  if (!available) {
    // jsdom already has no WebGL 2 constructor, which is exactly the browser being simulated.
    return;
  }
  class FakeWebGl2Context {
    getExtension() {
      return { loseContext() {} };
    }
  }
  vi.stubGlobal('WebGL2RenderingContext', FakeWebGl2Context);
  vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(
    new FakeWebGl2Context() as unknown as CanvasRenderingContext2D,
  );
}

/**
 * Everything the view needs around it. The query client is here because the scene registers
 * itself as somewhere a link can be sent, and answering one means asking where the thing it
 * names is — a read, through the same cache every other read goes through.
 */
function Around({ children }: { children: ReactNode }) {
  return (
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter>{children}</MemoryRouter>
    </QueryClientProvider>
  );
}

function renderView() {
  return render(
    <Around>
      <Scene3DView />
    </Around>,
  );
}

beforeEach(() => {
  engine.engineState.reset();
  codeDownload.failures = 0;
  mapLayers = undefined;
  mapLayersFailure = undefined;
  mapLayersRefetch.mockReset();
  savedFiles = [];
  composited = [];
  mapConfig = undefined;
  centerlineRequests = [];
  featureResponse = emptyCollection;
  entranceResponse = emptyCollection;
  entranceFailures = [];
  entranceRequestCount = 0;
  surveyModelRequests = [];
  surveyModels = [];
  caveMeshRequests = [];
  caveMeshCounts = [];
  caveMeshesInView = { items: [], total: 0 };
  // Kept per browser, so a number one test set would otherwise bound the walls of the next.
  useUiPrefsStore.getState().setMeshesInViewLimits({});
  geofilePage = undefined;
  geofileRequests = [];
  geofileResponses = {};
  featureRows = {};
  featureFailures = {};
  // The slot is module state; a request a test left behind would send the next scene somewhere.
  takePendingReveal3d();
  centerlineResponse = {
    type: 'FeatureCollection',
    features: [],
    withheldCount: 0,
    detail: false,
    flatCount: 0,
  };
  useWorkspaceStore.setState({
    selection: null,
    overlayVisible: {},
    overlayOpacity: {},
    visibleGeofileIds: [],
    baseOpacity: {},
    scene3dSurfaceMode: 'overlay',
    scene3dCoupledToMap: true,
    scene3dWallsMode: 'selected',
  });
});

afterEach(() => {
  cleanup();
  dismissedSceneNotices.getState().reset();
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('Scene3DView', () => {
  it('explains itself instead of showing a dead canvas when the browser cannot run it', () => {
    withWebGl2(false);
    renderView();

    expect(screen.getByTestId('scene3d-unsupported')).toBeInTheDocument();
    expect(screen.getByText('This browser cannot show the 3D view')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open the 2D map' })).toBeInTheDocument();
    // Nothing was mounted, so nothing downloaded the engine either.
    expect(screen.queryByTestId('scene3d-container')).not.toBeInTheDocument();
    expect(engine.engineState.widgets).toHaveLength(0);
  });

  it('builds the scene inside the window\'s one drawing surface, shown in its own box', async () => {
    withWebGl2(true);
    renderView();

    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));
    const surface = screen.getByTestId('scene3d-surface');
    // The scene is always built in the same element, whichever view is showing it, which is what
    // makes a second scene in one window impossible rather than merely unlikely.
    expect(engine.engineState.widgets[0].container).toBe(surface);
    expect(screen.getByTestId('scene3d-container')).toContainElement(surface);
    await waitFor(() => expect(screen.queryByTestId('scene3d-loading')).not.toBeInTheDocument());
  });

  it('lends the one scene to a second view instead of refusing it', async () => {
    // A route and a workspace panel are both mounted for a moment during every route change. A
    // second drawing context is not merely wasteful — a browser drops the oldest once a handful
    // are alive — so the second view joins this one, and says so rather than showing a blank box.
    withWebGl2(true);
    // The loaders' settle runs on a clock the test moves; it still moves on its own as well, so
    // the waits below proceed as they would.
    vi.useFakeTimers({ shouldAdvanceTime: true, toFake: ['setTimeout', 'clearTimeout'] });
    const first = render(
      <Around>
        <Scene3DView />
        <Scene3DView />
      </Around>,
    );

    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));
    expect(screen.queryByText('The 3D view could not be started')).not.toBeInTheDocument();
    expect(await screen.findByTestId('scene3d-elsewhere')).toBeInTheDocument();
    // The displaced mount is inert: it does not load a second copy of the cave data into the one
    // scene, which would build two batches under each source id and take each other's out of it.
    expect(screen.getAllByTestId('scene3d-camera-controls')).toHaveLength(1);
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));
    const drawn = engine.engineState.widgets[0].scene.primitives.items.length;
    expect(drawn).toBeGreaterThan(0);
    // Past the loaders' settle, nothing more was asked for or added: one view's worth, not two.
    // The clock is moved past it exactly, so the stretch does not depend on the machine's load.
    await act(async () => {
      await vi.advanceTimersByTimeAsync(2 * TERRAIN_OFFER_SETTLE_MILLISECONDS);
    });
    vi.useRealTimers();
    expect(centerlineRequests).toHaveLength(1);
    expect(caveMeshRequests.length).toBeLessThanOrEqual(1);
    expect(engine.engineState.widgets[0].scene.primitives.items.length).toBe(drawn);
    first.unmount();
  });

  it('tears the scene down when it goes away', async () => {
    withWebGl2(true);
    const view = renderView();
    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));

    view.unmount();

    await waitFor(() => expect(engine.engineState.widgets[0].isDestroyed()).toBe(true));
  });

  it('builds the scene again where it was after the browser takes the context, and stops at a second loss', async () => {
    withWebGl2(true);
    // The repeat guard reads the clock, and the window's one drawing surface keeps its guard for
    // the whole file: step past anything an earlier test left in it.
    const start = Date.now() + 3_600_000;
    let elapsed = 0;
    vi.spyOn(Date, 'now').mockImplementation(() => start + elapsed);
    // A docked pane, which owns no address: nothing but the scene itself remembers its camera.
    useWorkspaceStore.setState({ scene3dCoupledToMap: false });
    renderView();
    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));
    const first = engine.engineState.widgets[0];
    first.scene.camera.positionWC = { longitudeDegrees: 22.7, latitudeDegrees: 46.5, height: 3000 };

    // A second after opening — a phone backgrounded straight away. A first loss is rebuilt from,
    // however soon after opening it comes.
    elapsed = 1000;
    act(() => {
      (first.canvas as EventTarget).dispatchEvent(new Event('webglcontextlost', { cancelable: true }));
    });

    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(2));
    expect(first.isDestroyed()).toBe(true);
    expect(screen.queryByTestId('scene3d-context-lost')).toBeNull();
    // The rebuilt scene asks for its caves again, and opens where the lost one was looking.
    await waitFor(() => expect(centerlineRequests).toHaveLength(2));
    const rebuilt = engine.engineState.widgets[1].scene.camera.positionWC;
    expect(rebuilt.longitudeDegrees).toBeCloseTo(22.7, 6);
    expect(rebuilt.latitudeDegrees).toBeCloseTo(46.5, 6);
    expect(rebuilt.height).toBeCloseTo(3000, 3);

    // Lost again moments after coming back: a rebuild loop is not offered, a reload is.
    elapsed = 3000;
    act(() => {
      (engine.engineState.widgets[1].canvas as EventTarget).dispatchEvent(
        new Event('webglcontextlost', { cancelable: true }),
      );
    });
    const lost = await screen.findByTestId('scene3d-context-lost');
    expect(lost).toHaveTextContent('Reload');
    expect(engine.engineState.widgets).toHaveLength(2);
  });

  it('switches coupling to the flat map without reloading the cave it is drawing', async () => {
    // The trap this wiring exists to avoid, pinned. One effect owns the view exchange AND the
    // cave loader, the wall mesh and the pointer handlers, and its cleanup releases the graphics
    // memory the walls hold. Naming the coupling switch in its dependencies is the obvious way to
    // wire the button, and it would make every press drop the scene's contents and fetch them
    // again — tens of megabytes, on a control that should cost nothing. So the switch reaches the
    // exchange through a ref, and what proves it is that pressing it reads nothing and destroys
    // nothing.
    withWebGl2(true);
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));
    const reads = centerlineRequests.length;
    const widget = engine.engineState.widgets[0];

    act(() => useWorkspaceStore.getState().setScene3dCoupledToMap(false));
    act(() => useWorkspaceStore.getState().setScene3dCoupledToMap(true));

    expect(centerlineRequests).toHaveLength(reads);
    expect(engine.engineState.widgets).toHaveLength(1);
    expect(widget.isDestroyed()).toBe(false);
  });

  it('drapes the configured basemaps over the globe and shows the default one', async () => {
    withWebGl2(true);
    mapLayers = [
      {
        id: 1,
        name: 'OpenStreetMap',
        layerKind: 'xyz',
        urlTemplate: 'https://tile.openstreetmap.org/{z}/{x}/{y}.png',
        attribution: '© OpenStreetMap contributors',
        isBase: true,
        isDefault: true,
        sortOrder: 0,
        options: null,
      },
      {
        id: 2,
        name: 'OpenTopoMap',
        layerKind: 'xyz',
        urlTemplate: 'https://tile.opentopomap.org/{z}/{x}/{y}.png',
        attribution: null,
        isBase: true,
        isDefault: false,
        sortOrder: 1,
        options: null,
      },
    ];
    renderView();

    await waitFor(() => expect(engine.engineState.providers).toHaveLength(2));
    const layers = engine.engineState.widgets[0].scene.imageryLayers.layers;
    expect(layers.map((layer) => layer.show)).toEqual([true, false]);
    expect(engine.engineState.providers[0].url).toBe(
      'https://tile.openstreetmap.org/{z}/{x}/{y}.png',
    );
  });

  it('asks for the caves in view, with the depths they were surveyed at', async () => {
    withWebGl2(true);
    renderView();

    await waitFor(() => expect(centerlineRequests).toHaveLength(1));
    const [bbox, zoom, , , withAltitudes] = centerlineRequests[0];
    expect(typeof bbox).toBe('string');
    expect(String(bbox).split(',')).toHaveLength(4);
    expect(typeof zoom).toBe('number');
    // The whole point of drawing a survey in three dimensions; the flat map leaves this off.
    expect(withAltitudes).toBe(true);
  });

  it('says how many caves could only be drawn flat', async () => {
    withWebGl2(true);
    centerlineResponse = {
      type: 'FeatureCollection',
      features: [],
      withheldCount: 0,
      detail: false,
      flatCount: 2,
    };
    renderView();

    expect(await screen.findByText(/drawn on the surface/)).toBeInTheDocument();
  });

  it('says one flat centerline in the singular, and lets it be put away for the rest of the visit', async () => {
    withWebGl2(true);
    centerlineResponse = {
      type: 'FeatureCollection',
      features: [],
      withheldCount: 0,
      detail: false,
      flatCount: 1,
    };
    renderView();

    const notice = await screen.findByText(
      '1 centerline is drawn on the surface because it has no surveyed depths.',
    );
    fireEvent.click(within(notice.closest('.scene3d-notice') as HTMLElement).getByRole('button', { name: 'Dismiss' }));
    await waitFor(() => expect(screen.queryByText(/drawn on the surface/)).toBeNull());

    // Opened again in the same visit, the scene does not bring back what was put away.
    // The other notice the same answer brings is still said, so the data did arrive.
    cleanup();
    centerlineResponse = {
      type: 'FeatureCollection',
      features: [],
      withheldCount: 2,
      detail: false,
      flatCount: 1,
    };
    renderView();
    expect(await screen.findByText(/not shown at this zoom/)).toBeInTheDocument();
    expect(screen.queryByText(/drawn on the surface/)).toBeNull();
  });

  it('says a Romanian count of one in the singular', async () => {
    await i18n.changeLanguage('ro');
    try {
      expect(i18n.t('scene3d.centerlinesFlat', { count: 1 })).toMatch(/^1 drumuire este desenată/);
      expect(i18n.t('scene3d.centerlinesFlat', { count: 3 })).toMatch(/^3 drumuiri sunt desenate/);
    } finally {
      await i18n.changeLanguage('en');
    }
  });

  it('puts a click in the scene into the same selection the flat map writes', async () => {
    withWebGl2(true);
    renderView();
    await waitFor(() => expect(engine.engineState.eventHandlers).toHaveLength(1));

    const handler = engine.engineState.eventHandlers[0];
    const scene = engine.engineState.widgets[0].scene;
    // Whatever the scene reports is the object the loader attached, handed back untouched.
    scene.pickResult = { id: { kind: 'centerline', caveId: 'cave-1', centerlineId: 'line-1' } };
    handler.raise('leftClick', { position: new engine.Cartesian2(10, 20) });

    // A survey line belongs to a cave, so clicking one selects the cave — the same selection the
    // flat map produces from a cave picked anywhere else.
    expect(useWorkspaceStore.getState().selection).toEqual({ kind: 'cave', caveId: 'cave-1' });
  });

  it('clears the selection when the click lands on bare ground', async () => {
    withWebGl2(true);
    renderView();
    await waitFor(() => expect(engine.engineState.eventHandlers).toHaveLength(1));
    useWorkspaceStore.setState({ selection: { kind: 'cave', caveId: 'cave-1' } });

    const handler = engine.engineState.eventHandlers[0];
    const scene = engine.engineState.widgets[0].scene;
    scene.pickResult = undefined;
    scene.pickedPosition = { longitudeDegrees: 25, latitudeDegrees: 45, height: 700 };
    handler.raise('leftClick', { position: new engine.Cartesian2(10, 20) });

    expect(useWorkspaceStore.getState().selection).toBeNull();
  });

  it('names what was picked over the scene, and takes the name down when the pick is dismissed', async () => {
    withWebGl2(true);
    renderView();
    await waitFor(() => expect(engine.engineState.eventHandlers).toHaveLength(1));

    const handler = engine.engineState.eventHandlers[0];
    const scene = engine.engineState.widgets[0].scene;
    scene.pickResult = {
      id: {
        kind: 'entrance',
        entranceId: 'e1',
        caveId: 'cave-1',
        label: 'Intrarea Mică',
        anchor: { longitude: 25, latitude: 45, height: 0 },
      },
    };
    act(() => handler.raise('leftClick', { position: new engine.Cartesian2(10, 20) }));

    expect(await screen.findByTestId('scene3d-callout')).toHaveTextContent('Intrarea Mică');

    fireEvent.click(screen.getByTestId('scene3d-callout-close'));
    await waitFor(() => expect(screen.queryByTestId('scene3d-callout')).toBeNull());
    // Closing a label is not deselecting: the detail panel beside the scene is still showing it.
    expect(useWorkspaceStore.getState().selection).toEqual({
      kind: 'entrance',
      entranceId: 'e1',
      caveId: 'cave-1',
    });
  });

  it('takes the name down when the selection moves on somewhere else entirely', async () => {
    withWebGl2(true);
    renderView();
    await waitFor(() => expect(engine.engineState.eventHandlers).toHaveLength(1));

    const handler = engine.engineState.eventHandlers[0];
    const scene = engine.engineState.widgets[0].scene;
    scene.pickResult = {
      id: {
        kind: 'entrance',
        entranceId: 'e1',
        caveId: 'cave-1',
        label: 'Intrarea Mică',
        anchor: { longitude: 25, latitude: 45, height: 0 },
      },
    };
    act(() => handler.raise('leftClick', { position: new engine.Cartesian2(10, 20) }));
    expect(await screen.findByTestId('scene3d-callout')).toBeInTheDocument();

    // Selecting on the flat map, in a table, or in another window reaches this view only as a
    // change of selection — there is no other signal, and without acting on it the callout would
    // sit over the scene naming something the viewer has moved on from.
    act(() => useWorkspaceStore.setState({ selection: { kind: 'cave', caveId: 'cave-9' } }));

    await waitFor(() => expect(screen.queryByTestId('scene3d-callout')).toBeNull());
  });

  it('learns what each kind of feature is called, without the flat map being opened first', async () => {
    withWebGl2(true);
    renderView();
    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));

    // The flat map fills the same catalog when it opens. A session that goes straight to the 3D
    // route never opens it, and without this every feature here would be named as its kind alone
    // or not at all.
    await waitFor(() => expect(getFeatureTypeNameByCode('sinkhole')).toBe('Sinkhole'));
  });

  it('names what the pointer is resting on, once the scene has drawn a frame', async () => {
    withWebGl2(true);
    renderView();
    await waitFor(() => expect(engine.engineState.eventHandlers).toHaveLength(1));

    const handler = engine.engineState.eventHandlers[0];
    const scene = engine.engineState.widgets[0].scene;
    scene.pickResult = { id: { kind: 'feature', featureId: 'f1', label: 'Dolina Demo' } };
    // Hover is throttled to one hit test per drawn frame, so the move alone answers nothing.
    handler.raise('mouseMove', { endPosition: new engine.Cartesian2(40, 50) });
    await act(async () => {
      await new Promise((resolve) => requestAnimationFrame(() => resolve(undefined)));
    });

    expect(await screen.findByTestId('scene3d-hover-tooltip')).toHaveTextContent('Dolina Demo');
  });

  it('does not redraw the whole view while the pointer moves over the same thing', async () => {
    // The hover pick runs once per animation frame while the pointer moves. A new state object on
    // each one is a full reconciliation of this view per frame, on the same main thread the scene
    // is drawn on in software — for a name that has not changed.
    withWebGl2(true);
    let commits = 0;
    render(
      <Profiler id="scene" onRender={() => (commits += 1)}>
        <Around>
          <Scene3DView />
        </Around>
      </Profiler>,
    );
    await waitFor(() => expect(engine.engineState.eventHandlers).toHaveLength(1));
    const handler = engine.engineState.eventHandlers[0];
    engine.engineState.widgets[0].scene.pickResult = { id: { kind: 'feature', featureId: 'f1', label: 'Dolina Demo' } };
    const moveTo = async (x: number) => {
      handler.raise('mouseMove', { endPosition: new engine.Cartesian2(x, 50) });
      await act(async () => {
        await new Promise((resolve) => requestAnimationFrame(() => resolve(undefined)));
      });
    };
    await moveTo(40);
    expect(await screen.findByTestId('scene3d-hover-tooltip')).toHaveTextContent('Dolina Demo');
    await waitFor(() => expect(screen.getByTestId('scene3d-data')).toHaveAttribute('data-loading', 'false'));

    // One move more before counting: React may call a component once more after a state update
    // that changed nothing, before it learns to skip it — once, not once per frame.
    await moveTo(41);
    commits = 0;
    for (let x = 42; x <= 51; x += 1) {
      await moveTo(x);
    }

    expect(commits).toBe(0);
    expect(screen.getByTestId('scene3d-hover-tooltip')).toHaveTextContent('Dolina Demo');
  });

  it('stops naming what the pointer was on once the pointer has left the scene', async () => {
    withWebGl2(true);
    renderView();
    await waitFor(() => expect(engine.engineState.eventHandlers).toHaveLength(1));

    const handler = engine.engineState.eventHandlers[0];
    const widget = engine.engineState.widgets[0];
    widget.scene.pickResult = { id: { kind: 'feature', featureId: 'f1', label: 'Dolina Demo' } };
    handler.raise('mouseMove', { endPosition: new engine.Cartesian2(40, 50) });
    await act(async () => {
      await new Promise((resolve) => requestAnimationFrame(() => resolve(undefined)));
    });
    expect(await screen.findByTestId('scene3d-hover-tooltip')).toBeInTheDocument();

    // Nothing else can say so. The scene's pointer listeners are on its own drawing surface, so
    // once the pointer is off it — onto the callout, onto the controls, onto the browser's own
    // chrome, into another window — no further move ever arrives, and the last name stays pinned
    // over the middle of the scene with the pointer cursor stuck under it.
    act(() => {
      widget.canvas.dispatchEvent(new Event('pointerleave'));
    });

    await waitFor(() => expect(screen.queryByTestId('scene3d-hover-tooltip')).toBeNull());
  });

  it('answers the shared panel\'s "zoom to" with its own camera while it is on screen', async () => {
    withWebGl2(true);
    renderView();
    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));

    const { camera } = engine.engineState.widgets[0].scene;
    const flightsBefore = camera.flightCount;
    viewFlyTo(25.5, 45.5, 16);

    // The detail panel is mounted beside this scene and beside the flat map, and it names neither:
    // it asks the view the viewer is looking at. Reaching for the flat map's camera from here
    // would move a map that is not on the page, so the button would do nothing visible and then
    // take effect the next time the flat map was opened.
    expect(camera.flightCount).toBe(flightsBefore + 1);
    expect(camera.positionWC.longitudeDegrees).toBeCloseTo(25.5, 6);
    expect(camera.positionWC.latitudeDegrees).toBeCloseTo(45.5, 6);
  });

  it('stops answering camera commands once it is gone', async () => {
    withWebGl2(true);
    const view = renderView();
    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));
    const { camera } = engine.engineState.widgets[0].scene;

    view.unmount();
    const flightsBefore = camera.flightCount;
    viewFlyTo(25.5, 45.5, 16);

    expect(camera.flightCount).toBe(flightsBefore);
  });

  it('hands the camera back to the view it was opened beside', async () => {
    // This scene opens as a pane BESIDE the flat map, inside a page that is still mounted when the
    // pane closes and that registers its camera only once, when it mounts. A scene that cleared
    // the registration on its way out would therefore leave the map's own "zoom to" buttons doing
    // nothing at all for the rest of the visit, with nothing to say so.
    withWebGl2(true);
    const flatMap = { flyTo: vi.fn(), fitGeometry: vi.fn() };
    const detachFlatMap = setActiveViewCamera(flatMap);
    const view = renderView();
    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));

    view.unmount();
    viewFlyTo(25.5, 45.5, 16);

    expect(flatMap.flyTo).toHaveBeenCalledWith(25.5, 45.5, 16);
    detachFlatMap();
  });

  it('refetches the ground it is showing when a feature is written from beside it', async () => {
    withWebGl2(true);
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));

    // Deleting or editing a feature in the panel invalidates what is drawn here, and nothing else
    // will notice: these overlays ask for the box in view rather than reading a cache, so there is
    // no cached key a write can invalidate. Without this the deleted marker stays drawn and stays
    // clickable until the camera happens to move.
    surfaceFeaturesChanged();

    await waitFor(() => expect(centerlineRequests).toHaveLength(2));
  });

  it('draws the features again once it learns what their types are called', async () => {
    withWebGl2(true);
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));

    // What a feature is called is composed into the item as it is built, so anything drawn before
    // the taxonomy answered carries no type name at all — an unnamed sinkhole ends up labelled
    // "surface features" wherever it is named, and stays that way until the camera happens to
    // move. The taxonomy is a request of its own and can perfectly well answer after the features
    // do, all the more so on a cold load of this route where the scene is a megabyte of engine.
    // Only the three fields the catalog reads are given; the rest of what the taxonomy endpoint
    // serves has no bearing on what a feature is called.
    act(() =>
      setFeatureTypeCatalog([
        { id: 4, code: 'cave', name: 'Cave', symbolFile: null } as FeatureType,
      ]),
    );

    await waitFor(() => expect(centerlineRequests).toHaveLength(2));
  });

  it('shows the name a picked feature has now, not the one it had when it was clicked', async () => {
    withWebGl2(true);
    featureResponse = featureCollection('Doline veche');
    renderView();
    await waitFor(() => expect(engine.engineState.eventHandlers).toHaveLength(1));

    const handler = engine.engineState.eventHandlers[0];
    const scene = engine.engineState.widgets[0].scene;
    scene.pickResult = {
      id: {
        kind: 'feature',
        featureId: 'f1',
        label: 'Doline veche',
        anchor: { longitude: 25.5, latitude: 45.5, height: 0 },
      },
    };
    act(() => handler.raise('leftClick', { position: new engine.Cartesian2(10, 20) }));
    expect(await screen.findByTestId('scene3d-callout')).toHaveTextContent('Doline veche');

    // Renamed in the panel beside the scene, which announces and this refetches. The callout holds
    // the payload it was handed at the moment of the click, and every item in the scene has just
    // been replaced by one carrying the new name — so without finding its own thing again among
    // them it would state the old name beside a panel stating the new one.
    featureResponse = featureCollection('Doline nouă');
    act(() => surfaceFeaturesChanged());

    await waitFor(() =>
      expect(screen.getByTestId('scene3d-callout')).toHaveTextContent('Doline nouă'),
    );
  });

  it('reports a failure to start in the application\'s own words', async () => {
    withWebGl2(true);
    // A second scene on a different element is refused, which is the cheapest way to make the
    // start path fail for real rather than by stubbing the module.
    const { acquireScene3D } = await import('../../scene3d/scene3dContext.ts');
    const other = acquireScene3D(document.createElement('div'));

    renderView();

    expect(await screen.findByText('The 3D view could not be started')).toBeInTheDocument();
    // Said in the reader's language first; the browser's own words stay, small, for whoever is
    // asked about it.
    expect(screen.getByText(i18n.t('scene3d.startFailedHint'))).toBeInTheDocument();
    expect(await screen.findByText(/different container/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reload the page' })).toBeInTheDocument();

    // Once whatever held the scene has let go, trying again starts the view without a reload.
    other.release();
    fireEvent.click(screen.getByTestId('scene3d-start-retry'));
    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));
    expect(screen.queryByText('The 3D view could not be started')).not.toBeInTheDocument();
  });

  it('says the view did not finish downloading, not that it broke, and starts it when asked again', async () => {
    withWebGl2(true);
    codeDownload.failures = 1;

    renderView();

    expect(await screen.findByText('The 3D view did not finish downloading')).toBeInTheDocument();
    expect(screen.queryByText('The 3D view could not be started')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reload the page' })).toBeInTheDocument();

    fireEvent.click(screen.getByTestId('scene3d-download-retry'));

    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));
    expect(screen.queryByTestId('scene3d-download-failed')).not.toBeInTheDocument();
  });
});

describe('Scene3DView camera controls', () => {
  it('turns the camera to a compass view in one press, and says which one it is at', async () => {
    withWebGl2(true);
    renderView();
    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));

    fireEvent.click(await screen.findByTestId('scene3d-preset-north'));

    const { camera } = engine.engineState.widgets[0].scene;
    // Standing to the north of what it is looking at, facing south.
    expect((camera.heading * 180) / Math.PI).toBeCloseTo(180, 4);
    await waitFor(() =>
      expect(screen.getByTestId('scene3d-preset-north')).toHaveAttribute('aria-pressed', 'true'),
    );
  });

  it('stops claiming a preset once the viewer moves the camera themselves', async () => {
    // Presets do not latch — nothing re-applies one — so the highlight is read off the camera and
    // goes out the moment it is dragged. A preset that fought the free camera would be unusable.
    withWebGl2(true);
    renderView();
    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));
    fireEvent.click(await screen.findByTestId('scene3d-preset-top'));
    await waitFor(() =>
      expect(screen.getByTestId('scene3d-preset-top')).toHaveAttribute('aria-pressed', 'true'),
    );

    const { camera } = engine.engineState.widgets[0].scene;
    act(() => {
      camera.pitch = (-31 * Math.PI) / 180;
      camera.moveEnd.raise();
    });

    await waitFor(() =>
      expect(screen.getByTestId('scene3d-preset-top')).toHaveAttribute('aria-pressed', 'false'),
    );
  });

  it('takes the perspective out of the view and puts it back', async () => {
    withWebGl2(true);
    renderView();
    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));
    const { scene } = engine.engineState.widgets[0];

    fireEvent.click(await screen.findByTestId('scene3d-projection-toggle'));
    await waitFor(() => expect(scene.camera.frustum).toBeInstanceOf(engine.OrthographicFrustum));

    fireEvent.click(screen.getByTestId('scene3d-projection-toggle'));
    await waitFor(() => expect(scene.camera.frustum).toBeInstanceOf(engine.PerspectiveFrustum));
    // The near plane a cave view needs inside a narrow passage has to be put back on the frustum
    // the switch built, which carries the library's own default.
    expect((scene.camera.frustum as InstanceType<typeof engine.PerspectiveFrustum>).near).toBe(0.5);
  });

  it('offers nothing to frame until a survey is drawn', async () => {
    withWebGl2(true);
    renderView();

    expect(await screen.findByTestId('scene3d-fit-cave')).toBeDisabled();
  });

  it('frames the cave the view is centred on once one is drawn', async () => {
    withWebGl2(true);
    centerlineResponse = {
      type: 'FeatureCollection',
      features: [
        {
          type: 'Feature',
          geometry: {
            type: 'LineString',
            coordinates: [
              [25.44, 45.53, 700],
              [25.45, 45.535, 420],
            ],
          },
          properties: { id: 'line-1', caveId: 'cave-1', hasZ: true },
        },
      ],
      withheldCount: 0,
      detail: true,
      flatCount: 0,
    };
    renderView();
    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));

    const fit = await screen.findByTestId('scene3d-fit-cave');
    await waitFor(() => expect(fit).not.toBeDisabled());
    const { camera } = engine.engineState.widgets[0].scene;
    const framedBefore = camera.framed.length;
    fireEvent.click(fit);

    // Framing a box is the one camera move the engine does by rectangle, and the double records
    // what it was asked to frame — which is the drawn survey's own extent.
    expect(camera.framed).toHaveLength(framedBefore + 1);
    expect(camera.framed.at(-1)).toMatchObject({ west: 25.44, south: 45.53, east: 25.45, north: 45.535 });
  });
});

describe('Scene3DView layer controls', () => {
  const oneBaseLayer = [
    {
      id: 1,
      name: 'OpenStreetMap',
      layerKind: 'xyz',
      urlTemplate: 'https://tile.openstreetmap.org/{z}/{x}/{y}.png',
      attribution: null,
      isBase: true,
      isDefault: true,
      sortOrder: 0,
      options: null,
    },
  ];

  const aSurvey = {
    type: 'FeatureCollection',
    features: [
      {
        type: 'Feature',
        geometry: {
          type: 'LineString',
          coordinates: [
            [25.44, 45.53, 700],
            [25.45, 45.535, 420],
          ],
        },
        properties: { id: 'line-1', caveId: 'cave-1', hasZ: true },
      },
    ],
    withheldCount: 0,
    detail: true,
    flatCount: 0,
  };

  it('offers the layer controls once there is a scene and a catalog to name', async () => {
    withWebGl2(true);
    mapLayers = oneBaseLayer;
    renderView();

    const trigger = await screen.findByTestId('scene3d-layers-trigger');
    fireEvent.click(trigger);

    expect(await screen.findByTestId('scene3d-layer-panel')).toBeInTheDocument();
  });

  it('offers them even where the basemap catalog cannot be read', async () => {
    // The catalog is one section of the panel; the layer switches, the fades and the surface mode
    // are about the scene. An installation that refuses the catalog to this viewer — or merely
    // answers slowly — would otherwise leave them with a scene and no way to control it.
    withWebGl2(true);
    mapLayers = undefined;
    renderView();

    const trigger = await screen.findByTestId('scene3d-layers-trigger');
    fireEvent.click(trigger);

    expect(await screen.findByRole('checkbox', { name: 'Cave centerlines' })).toBeInTheDocument();
    expect(screen.getByRole('radio', { name: 'Cut it away' })).toBeInTheDocument();
  });

  it('stops drawing a layer the viewer turned off', async () => {
    withWebGl2(true);
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));

    act(() => useWorkspaceStore.getState().setOverlayVisible('centerlines', false));

    const { primitives } = engine.engineState.widgets[0].scene;
    await waitFor(() => {
      const collection = primitives.items[0] as InstanceType<typeof engine.PolylineCollection>;
      expect(collection.show).toBe(false);
    });
  });

  it('offers no cave to frame once the viewer turns the survey layer off', async () => {
    // The control frames the cave the survey draws. With that layer off there is no survey on the
    // screen to frame, and a control left lit would fly the camera to geometry that is not drawn —
    // and go on doing so however far the viewer travelled, since a layer that is off is never
    // fetched again and so nothing would ever correct it.
    withWebGl2(true);
    centerlineResponse = aSurvey;
    renderView();
    const fit = await screen.findByTestId('scene3d-fit-cave');
    await waitFor(() => expect(fit).not.toBeDisabled());

    act(() => useWorkspaceStore.getState().setOverlayVisible('centerlines', false));

    await waitFor(() => expect(screen.getByTestId('scene3d-fit-cave')).toBeDisabled());
  });

  it('fades the basemap without touching what is drawn over it', async () => {
    // Fading the basemap is a legibility control and nothing more: it reveals nothing buried,
    // which is what the surface mode is for.
    withWebGl2(true);
    mapLayers = oneBaseLayer;
    renderView();
    await waitFor(() => expect(engine.engineState.providers).toHaveLength(1));

    act(() => useWorkspaceStore.getState().setBaseOpacity(1, 0.35));

    const { imageryLayers } = engine.engineState.widgets[0].scene;
    await waitFor(() => expect(imageryLayers.layers[0].alpha).toBe(0.35));
  });

  it('cuts the ground away over the survey when the viewer asks for it', async () => {
    withWebGl2(true);
    centerlineResponse = aSurvey;
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));
    const { globe } = engine.engineState.widgets[0].scene;
    await waitFor(() => expect(globe.clippingPolygons?.length).toBe(1));

    act(() => useWorkspaceStore.getState().setScene3dSurfaceMode('cutaway'));

    await waitFor(() => expect(globe.clippingPolygons?.enabled).toBe(true));
  });

  it('says so when the camera angle has taken the cutaway away', async () => {
    withWebGl2(true);
    centerlineResponse = aSurvey;
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));
    const { scene } = engine.engineState.widgets[0];
    await waitFor(() => expect(scene.globe.clippingPolygons?.length).toBe(1));
    act(() => useWorkspaceStore.getState().setScene3dSurfaceMode('cutaway'));

    // The viewer tilts towards the horizon, where the opening is edge-on and shows almost nothing.
    act(() => {
      scene.camera.pitch = (-4 * Math.PI) / 180;
      scene.render();
    });

    expect(await screen.findByText(/tilt the view down towards the cave/)).toBeInTheDocument();
  });

  it('does not tell a viewer under the ground to tilt, which would not help them', async () => {
    // Going below the surface to look up at a cave is what this view exists for. There is no
    // ground left between the camera and the cave down there, so the cutaway has nothing to
    // remove and no angle brings it back — only coming back up does.
    withWebGl2(true);
    centerlineResponse = aSurvey;
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));
    const { scene } = engine.engineState.widgets[0];
    await waitFor(() => expect(scene.globe.clippingPolygons?.length).toBe(1));
    act(() => useWorkspaceStore.getState().setScene3dSurfaceMode('cutaway'));

    act(() => {
      scene.camera.positionWC = {
        longitudeDegrees: 25.445,
        latitudeDegrees: 45.532,
        height: -300,
      };
      scene.render();
    });

    expect(await screen.findByText(/Rise back above it/)).toBeInTheDocument();
    expect(screen.queryByText(/tilt the view down towards the cave/)).not.toBeInTheDocument();
  });
});

describe('the ground the caves are drawn against', () => {
  /** A survey whose top is at 700 m and which drops to 420 m. */
  const aSurvey = {
    type: 'FeatureCollection',
    features: [
      {
        type: 'Feature',
        geometry: {
          type: 'LineString',
          coordinates: [
            [25.44, 45.53, 700],
            [25.45, 45.535, 420],
          ],
        },
        properties: { id: 'line-1', caveId: 'cave-1', topAltitudeM: 700, hasZ: true },
      },
    ],
    withheldCount: 0,
    detail: true,
    flatCount: 0,
  };

  const LAYER_JSON = {
    format: 'quantized-mesh-1.0',
    available: [[{ startX: 0, endX: 2, startY: 0, endY: 1 }]],
  };

  /**
   * A web server holding a pyramid at `/terrain/`, or — with `tile` set to a gzip stream — one
   * serving it in the form that draws a globe with no ground on it and reports nothing.
   */
  function servingTerrain(tile = new Uint8Array([0x8d, 0x97, 0x6e, 0x3f])) {
    vi.stubGlobal('fetch', async (input: RequestInfo | URL) => {
      const url = String(input);
      const bytes = url.endsWith('layer.json')
        ? new TextEncoder().encode(JSON.stringify(LAYER_JSON))
        : tile;
      return { ok: true, status: 200, arrayBuffer: async () => bytes.buffer } as Response;
    });
  }

  /** The heights the survey was actually drawn at, out of every line handed to the scene. */
  function drawnHeights(): number[] {
    return engine.engineState.widgets[0].scene.primitives.items
      .filter(
        (item): item is InstanceType<typeof engine.PolylineCollection> =>
          item instanceof engine.PolylineCollection,
      )
      .flatMap((collection) => collection.polylines)
      .flatMap((line) => line.positions.map((position) => position.height));
  }

  it('draws a smooth globe, and hangs the caves from it, when nothing is configured', async () => {
    withWebGl2(true);
    centerlineResponse = aSurvey;
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));

    // Nothing was fetched and nothing was read: the shipped installation needs no elevation
    // server, no download and no pre-baking.
    expect(engine.engineState.terrainRequests).toEqual([]);
    await waitFor(() => expect(drawnHeights()).toContain(0));
    // The cave's top on the surface, everything else at its depth below it.
    expect(Math.min(...drawnHeights())).toBe(-280);
  });

  it('reads the configured pyramid and then puts the caves at their real altitude', async () => {
    withWebGl2(true);
    centerlineResponse = aSurvey;
    servingTerrain();
    mapConfig = {
      centerlineDetailZoom: 18,
      centerlineMaxPaths: 25000,
      terrainBuilds: [],
      terrain: {
        url: '/terrain/',
        attribution: '© Copernicus',
        surveyHeightOffsetM: 0,
        origin: 'build',
        buildId: null,
      },
    };

    renderView();

    await waitFor(() => expect(engine.engineState.terrainRequests).toHaveLength(1));
    expect(engine.engineState.terrainRequests[0].url).toBe('/terrain/');
    // The survey moves from hanging off the ellipsoid to sitting where it was surveyed, which
    // with a hillside drawn is inside it.
    await waitFor(() => expect(drawnHeights()).toContain(700));
    expect(Math.min(...drawnHeights())).toBe(420);
  });

  it('raises the caves by the correction the source declares, and by nothing else', async () => {
    withWebGl2(true);
    centerlineResponse = aSurvey;
    servingTerrain();
    mapConfig = {
      centerlineDetailZoom: 18,
      centerlineMaxPaths: 25000,
      terrainBuilds: [],
      // A pyramid converted to heights above the ellipsoid when it was baked. The server worked
      // this number out from the datum the source declares; the client is handed the answer.
      terrain: {
        url: '/terrain/',
        attribution: null,
        surveyHeightOffsetM: 43.03,
        origin: 'build',
        buildId: null,
      },
    };

    renderView();

    await waitFor(() => expect(Math.max(...drawnHeights())).toBeCloseTo(743.03, 6));
  });

  it('refuses a pyramid served in a form that cannot be drawn, and says so', async () => {
    // The whole reason the check exists. Handing this to the engine would resolve, answer 200 to
    // every tile, raise no error anywhere, and draw a globe with no ground on it — so the caves
    // stay hung from the surface and a sentence on screen says what is wrong.
    withWebGl2(true);
    centerlineResponse = aSurvey;
    servingTerrain(new Uint8Array([0x1f, 0x8b, 0x08, 0x00]));
    mapConfig = {
      centerlineDetailZoom: 18,
      centerlineMaxPaths: 25000,
      terrainBuilds: [],
      terrain: {
        url: '/terrain/',
        attribution: null,
        surveyHeightOffsetM: 0,
        origin: 'build',
        buildId: null,
      },
    };

    renderView();

    expect(await screen.findByText(/compression that does not match/)).toBeInTheDocument();
    expect(engine.engineState.terrainRequests).toEqual([]);
    expect(drawnHeights()).toContain(0);
  });

  it('takes a pyramid it can no longer verify off the globe, not just off the caves', async () => {
    // What is on screen and what is said about it are one statement. Refusing a source without
    // detaching the one already drawing leaves the globe with a hillside on it while every cave
    // is placed for a smooth one — each survey drawn a hillside below its own entrance marker —
    // under a sentence saying the ground is a smooth globe, which sends the operator to check
    // something that is not wrong. Reached by re-pointing the address at a directory that is not
    // there yet, which is an ordinary step of a re-bake.
    withWebGl2(true);
    centerlineResponse = aSurvey;
    servingTerrain();
    mapConfig = {
      centerlineDetailZoom: 18,
      centerlineMaxPaths: 25000,
      terrainBuilds: [],
      terrain: {
        url: '/terrain/',
        attribution: null,
        surveyHeightOffsetM: 0,
        origin: 'build',
        buildId: null,
      },
    };

    const view = renderView();
    await waitFor(() => expect(drawnHeights()).toContain(700));
    expect(engine.engineState.widgets[0].scene.terrainProvider).toBeInstanceOf(
      engine.CesiumTerrainProvider,
    );

    // A web server told to fall back to a single-page application answers 200 with HTML for a
    // path that does not exist, which is what a re-pointed pyramid looks like before it arrives.
    vi.stubGlobal(
      'fetch',
      async () =>
        ({
          ok: true,
          status: 200,
          arrayBuffer: async () => new TextEncoder().encode('<!doctype html>').buffer,
        }) as Response,
    );
    mapConfig = {
      ...mapConfig,
      terrain: {
        url: '/elevation/',
        attribution: null,
        surveyHeightOffsetM: 0,
        origin: 'build',
        buildId: null,
      },
    };
    view.rerender(
      <Around>
        <Scene3DView />
      </Around>,
    );

    expect(await screen.findByText(/does not hold a terrain tile set/)).toBeInTheDocument();
    await waitFor(() =>
      expect(engine.engineState.widgets[0].scene.terrainProvider).toBeInstanceOf(
        engine.EllipsoidTerrainProvider,
      ),
    );
    await waitFor(() => expect(drawnHeights()).toContain(0));
  });

  it('says which way to look when the address holds no pyramid at all', async () => {
    withWebGl2(true);
    vi.stubGlobal('fetch', async () =>
      ({
        ok: true,
        status: 200,
        arrayBuffer: async () => new TextEncoder().encode('<!doctype html>').buffer,
      }) as Response,
    );
    mapConfig = {
      centerlineDetailZoom: 18,
      centerlineMaxPaths: 25000,
      terrainBuilds: [],
      terrain: {
        url: '/terrain/',
        attribution: null,
        surveyHeightOffsetM: 0,
        origin: 'build',
        buildId: null,
      },
    };

    renderView();

    expect(await screen.findByText(/does not hold a terrain tile set/)).toBeInTheDocument();
    expect(engine.engineState.terrainRequests).toEqual([]);
  });

  /** Opens the layer panel and picks a ground entry by its label. */
  async function chooseGround(name: RegExp | string) {
    fireEvent.click(await screen.findByTestId('scene3d-layers-trigger'));
    fireEvent.click(await screen.findByRole('radio', { name }));
  }

  it('draws the build the viewer chose, and raises the caves by that build’s own correction', async () => {
    withWebGl2(true);
    centerlineResponse = aSurvey;
    servingTerrain();
    mapConfig = {
      centerlineDetailZoom: 18,
      centerlineMaxPaths: 25000,
      terrainBuilds: [massifBuild, regionBuild],
      terrain: {
        url: '/terrain/region/',
        attribution: null,
        surveyHeightOffsetM: 0,
        origin: 'build',
        buildId: 'b-region',
      },
      terrainFallback: null,
    };
    renderView();
    await waitFor(() => expect(engine.engineState.terrainRequests).toHaveLength(1));
    expect(engine.engineState.terrainRequests[0].url).toBe('/terrain/region/');
    await waitFor(() => expect(Math.max(...drawnHeights())).toBe(700));

    await chooseGround(/Level 14/);

    await waitFor(() => expect(engine.engineState.terrainRequests).toHaveLength(2));
    expect(engine.engineState.terrainRequests[1].url).toBe('/terrain/massif/');
    // The placement moves with the switch: the chosen build's heights are ellipsoidal, so the
    // survey is raised by its correction and not by the default build's.
    await waitFor(() => expect(Math.max(...drawnHeights())).toBeCloseTo(743, 6));
  });

  it('goes back to the configured address when the viewer chooses it again', async () => {
    withWebGl2(true);
    centerlineResponse = aSurvey;
    servingTerrain();
    mapConfig = {
      centerlineDetailZoom: 18,
      centerlineMaxPaths: 25000,
      terrainBuilds: [massifBuild],
      terrain: {
        url: '/elevation/',
        attribution: null,
        surveyHeightOffsetM: 0,
        origin: 'configured',
        buildId: null,
      },
      terrainFallback: null,
    };
    renderView();
    await waitFor(() => expect(engine.engineState.terrainRequests).toHaveLength(1));
    await waitFor(() => expect(Math.max(...drawnHeights())).toBe(700));

    await chooseGround(/Level 14/);
    await waitFor(() => expect(Math.max(...drawnHeights())).toBeCloseTo(743, 6));

    fireEvent.click(await screen.findByRole('radio', { name: 'The configured elevation model' }));

    await waitFor(() => expect(engine.engineState.terrainRequests).toHaveLength(3));
    expect(engine.engineState.terrainRequests[2].url).toBe('/elevation/');
    await waitFor(() => expect(Math.max(...drawnHeights())).toBe(700));
  });

  it('refuses a chosen build it cannot draw, and says so, rather than drawing another', async () => {
    // The viewer asked for this one by name. Quietly drawing the default instead would show them
    // ground they did not ask for under a control still naming the one they did.
    withWebGl2(true);
    centerlineResponse = aSurvey;
    vi.stubGlobal('fetch', async (input: RequestInfo | URL) => {
      const url = String(input);
      const bytes = url.endsWith('layer.json')
        ? new TextEncoder().encode(JSON.stringify(LAYER_JSON))
        : url.includes('/terrain/massif/')
          ? new Uint8Array([0x1f, 0x8b, 0x08, 0x00])
          : new Uint8Array([0x8d, 0x97, 0x6e, 0x3f]);
      return { ok: true, status: 200, arrayBuffer: async () => bytes.buffer } as Response;
    });
    mapConfig = {
      centerlineDetailZoom: 18,
      centerlineMaxPaths: 25000,
      terrainBuilds: [massifBuild, regionBuild],
      terrain: {
        url: '/terrain/region/',
        attribution: null,
        surveyHeightOffsetM: 0,
        origin: 'build',
        buildId: 'b-region',
      },
      terrainFallback: null,
    };
    renderView();
    await waitFor(() => expect(Math.max(...drawnHeights())).toBe(700));

    await chooseGround(/Level 14/);

    expect(await screen.findByText(/compression that does not match/)).toBeInTheDocument();
    await waitFor(() =>
      expect(engine.engineState.widgets[0].scene.terrainProvider).toBeInstanceOf(
        engine.EllipsoidTerrainProvider,
      ),
    );
    // No second source was tried: the default build is not a fallback for a named choice.
    expect(engine.engineState.terrainRequests).toHaveLength(1);
    await waitFor(() => expect(drawnHeights()).toContain(0));
  });
});

describe('finer ground under the camera', () => {
  const LAYER_JSON = {
    format: 'quantized-mesh-1.0',
    available: [[{ startX: 0, endX: 2, startY: 0, endY: 1 }]],
  };

  function servingTerrain() {
    vi.stubGlobal('fetch', async (input: RequestInfo | URL) => {
      const bytes = String(input).endsWith('layer.json')
        ? new TextEncoder().encode(JSON.stringify(LAYER_JSON))
        : new Uint8Array([0x8d, 0x97, 0x6e, 0x3f]);
      return { ok: true, status: 200, arrayBuffer: async () => bytes.buffer } as Response;
    });
  }

  /** The region build drawn by default, with the massif build there to be offered. */
  function twoBuilds() {
    mapConfig = {
      centerlineDetailZoom: 18,
      centerlineMaxPaths: 25000,
      terrainBuilds: [massifBuild, regionBuild],
      terrain: {
        url: '/terrain/region/',
        attribution: null,
        surveyHeightOffsetM: 0,
        origin: 'build',
        buildId: 'b-region',
      },
      terrainFallback: null,
    };
  }

  /** Moves the camera and lets it come to rest, which is when the scene looks at where it is. */
  function flyAndSettle(longitude: number, latitude: number) {
    act(() => {
      viewFlyTo(longitude, latitude, 14);
      engine.engineState.widgets[0].scene.camera.moveEnd.raise();
    });
  }

  it('offers the finer build the camera has entered, and draws it only when asked', async () => {
    withWebGl2(true);
    servingTerrain();
    twoBuilds();
    renderView();
    await waitFor(() => expect(engine.engineState.terrainRequests).toHaveLength(1));
    await waitFor(() => expect(centerlineRequests.length).toBeGreaterThanOrEqual(1));
    // The scene opens over the region, where the finer build covers nothing.
    expect(screen.queryByTestId('scene3d-terrain-offer')).toBeNull();

    flyAndSettle(25.25, 45.15);

    const offer = await screen.findByTestId('scene3d-terrain-offer');
    expect(offer.textContent).toMatch(/Finer terrain covers this area/);
    // Offered, not done: a swap reloads the ground and moves the datum under the viewer, and
    // nobody asked for that mid-pan.
    expect(engine.engineState.terrainRequests).toHaveLength(1);

    fireEvent.click(screen.getByRole('button', { name: 'Draw it' }));

    await waitFor(() => expect(engine.engineState.terrainRequests).toHaveLength(2));
    expect(engine.engineState.terrainRequests[1].url).toBe('/terrain/massif/');
    // Nothing finer than what is now drawn covers the place, so the offer comes down.
    await waitFor(() => expect(screen.queryByTestId('scene3d-terrain-offer')).toBeNull());
  });

  it('stops offering a build the viewer waved away, for the rest of the session', async () => {
    withWebGl2(true);
    servingTerrain();
    twoBuilds();
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));

    flyAndSettle(25.25, 45.15);
    expect(await screen.findByTestId('scene3d-terrain-offer')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Not now' }));
    expect(screen.queryByTestId('scene3d-terrain-offer')).toBeNull();

    // Leaving and coming back is the ordinary way a declined offer would nag; it must not. On a
    // clock this test drives: a real wait could end before a starved timer fired, and the absence
    // checked below would then prove nothing about the offer logic.
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    flyAndSettle(26.5, 46.5);
    flyAndSettle(25.3, 45.2);
    await act(() => vi.advanceTimersByTimeAsync(TERRAIN_OFFER_SETTLE_MILLISECONDS));
    vi.useRealTimers();
    expect(screen.queryByTestId('scene3d-terrain-offer')).toBeNull();
    expect(engine.engineState.terrainRequests).toHaveLength(1);
  });

  it('offers any build at all over the bare ellipsoid', async () => {
    withWebGl2(true);
    servingTerrain();
    mapConfig = {
      centerlineDetailZoom: 18,
      centerlineMaxPaths: 25000,
      terrainBuilds: [massifBuild],
      terrain: null,
      terrainFallback: null,
    };
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));

    flyAndSettle(25.25, 45.15);

    expect(await screen.findByTestId('scene3d-terrain-offer')).toBeInTheDocument();
  });
});

describe('arriving with a cave to reveal', () => {
  /** A cave whose outline runs between two surveyed points, as a page would have the scene show. */
  const aCaveRow = {
    kind: 'cave',
    feature: {
      id: 'cave-1',
      geometry: {
        type: 'LineString',
        coordinates: [
          [25.44, 45.53],
          [25.45, 45.535],
        ],
      },
      approximateLocation: false,
    },
  };

  it('frames the cave a page asked for when the scene comes up, and only once', async () => {
    withWebGl2(true);
    featureRows = { 'cave-1': aCaveRow };
    requestReveal3d({ targetType: 'feature', targetId: 'cave-1', label: 'Coiba Mare' });
    const view = renderView();
    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));

    const { camera } = engine.engineState.widgets[0].scene;
    await waitFor(() => expect(camera.framed).toHaveLength(1));
    expect(camera.framed[0]).toMatchObject({ west: 25.44, south: 45.53, east: 25.45, north: 45.535 });
    // Taken, so nothing else answers it.
    expect(takePendingReveal3d()).toBeUndefined();

    // A scene built again later — another visit, a rebuilt context — must not fly back to a cave
    // the viewer has since left.
    view.unmount();
    renderView();
    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(2));
    await waitFor(() => expect(centerlineRequests.length).toBeGreaterThanOrEqual(2));
    expect(engine.engineState.widgets[1].scene.camera.framed).toHaveLength(0);
  });

  it('says a link to something gone or not theirs to see could not be shown, and leaves the camera be', async () => {
    withWebGl2(true);
    const { ApiError } = await import('../../api/client.ts');
    const rejections: unknown[] = [];
    const onRejection = (event: PromiseRejectionEvent | Event) => rejections.push(event);
    window.addEventListener('unhandledrejection', onRejection);
    const unhandled = (reason: unknown) => rejections.push(reason);
    process.on('unhandledRejection', unhandled);
    try {
      featureFailures = { 'cave-gone': new ApiError(404, 'feature.not_found') };
      requestReveal3d({ targetType: 'feature', targetId: 'cave-gone', label: 'Coiba Mare' });
      renderView();
      await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));

      expect(
        await screen.findByText('What this link points at no longer exists, so the view stayed where it was.'),
      ).toBeInTheDocument();
      expect(engine.engineState.widgets[0].scene.camera.framed).toHaveLength(0);
      await afterRejectionsAreReported();
      expect(rejections).toEqual([]);
    } finally {
      window.removeEventListener('unhandledrejection', onRejection);
      process.off('unhandledRejection', unhandled);
    }
  });

  it('says a link to something the reader may not see could not be shown', async () => {
    withWebGl2(true);
    const { ApiError } = await import('../../api/client.ts');
    featureFailures = { 'cave-hidden': new ApiError(403, 'acl.forbidden') };
    requestReveal3d({ targetType: 'feature', targetId: 'cave-hidden', label: 'Coiba Mare' });
    renderView();

    expect(
      await screen.findByText('You may not see what this link points at, so the view stayed where it was.'),
    ).toBeInTheDocument();
  });

  it('leaves the camera where the scene opens when nothing was asked for', async () => {
    withWebGl2(true);
    featureRows = { 'cave-1': aCaveRow };
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));

    expect(engine.engineState.widgets[0].scene.camera.framed).toHaveLength(0);
  });
});

describe('the walls of the selected cave', () => {
  /** A survey of cave-1 whose top the server reports at 700 m. */
  const aSurvey = {
    type: 'FeatureCollection',
    features: [
      {
        type: 'Feature',
        geometry: {
          type: 'LineString',
          coordinates: [
            [25.44, 45.53, 700],
            [25.45, 45.535, 420],
          ],
        },
        properties: { id: 'line-1', caveId: 'cave-1', topAltitudeM: 700, hasZ: true },
      },
    ],
    withheldCount: 0,
    detail: true,
    flatCount: 0,
  };

  /** Where the scene actually put the model it was handed, in metres above the ellipsoid. */
  function meshHeight(): number | undefined {
    return engine.engineState.modelRequests.at(-1)?.modelMatrix.origin.height;
  }

  function selectCave(caveId: string) {
    act(() => {
      useWorkspaceStore.setState({ selection: { kind: 'cave', caveId } });
    });
  }

  it('reads a mesh only once a cave is picked, and hangs it from that cave’s survey top', async () => {
    withWebGl2(true);
    centerlineResponse = aSurvey;
    surveyModels = [aWallMesh()];
    // The places of the photographs read the same listing of the cave's models, and are off here
    // so that what is counted is the walls' own reading.
    useWorkspaceStore.setState({ overlayVisible: { 'station-photos': false } });
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));

    // Nothing is read for a scene nobody has picked a cave in. This overlay costs tens of
    // megabytes of graphics memory, so it is not driven by what the camera can see.
    expect(surveyModelRequests).toEqual([]);

    selectCave('cave-1');
    await waitFor(() => expect(surveyModelRequests).toEqual(['cave-1']));
    await waitFor(() => expect(engine.engineState.modelRequests).toHaveLength(1));
    expect(engine.engineState.modelRequests[0].url).toBe('/files/walls.glb');

    // The mesh declares its own zero plane at 500 m, and the cave's survey top is 700 m. On the
    // bare ellipsoid the cave hangs from the surface by its top, so the mesh's origin sits 200 m
    // below it — the same answer the survey lines drawn inside it get. Placing it by its own
    // origin would put it on the surface, 200 m above the lines it belongs with.
    expect(meshHeight()).toBe(-200);
  });

  it('says that the walls are on their way, and how big they are, without the panel being opened', async () => {
    withWebGl2(true);
    centerlineResponse = aSurvey;
    surveyModels = [aWallMesh()];
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));
    selectCave('cave-1');

    // The layer panel opens on a click. The acceptance case is a mesh of some tens of megabytes,
    // and a viewer staring at an unchanged scene has no reason to go looking behind a button for
    // the news that anything is happening at all.
    expect(await screen.findByText(/1,234,567/)).toBeInTheDocument();
    expect(screen.queryByTestId('scene3d-layer-panel')).toBeNull();
    await waitFor(() =>
      expect(screen.getByTestId('scene3d-data')).toHaveAttribute('data-loading', 'true'),
    );

    act(() => engine.Model.deliver('/files/walls.glb'));

    await waitFor(() =>
      expect(screen.getByTestId('scene3d-data')).toHaveAttribute('data-loading', 'false'),
    );
  });

  it('says how big the walls are in bytes while they are on their way, once the server has measured them', async () => {
    withWebGl2(true);
    centerlineResponse = aSurvey;
    surveyModels = [aWallMesh({ meshSizeBytes: 57_357_107 })];
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));
    selectCave('cave-1');

    // Megabytes are what a viewer waits on; the triangle count stands in only for a mesh the
    // server converted before it began measuring them.
    expect(await screen.findByText(/54\.7 MB/)).toBeInTheDocument();
    expect(screen.queryByText(/1,234,567/)).toBeNull();
  });

  it('says why the walls are missing rather than leaving the scene quietly empty', async () => {
    withWebGl2(true);
    centerlineResponse = aSurvey;
    // The conversion ran and could not read the file. Its own words are the useful ones: they name
    // a file the uploader can re-export.
    surveyModels = [
      aWallMesh({ status: 'failed', meshUrl: null, processingError: 'Not a binary STL.' }),
    ];
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));
    selectCave('cave-1');

    expect(await screen.findByText(/Not a binary STL\./)).toBeInTheDocument();
    expect(engine.engineState.modelRequests).toEqual([]);
  });

  it('releases the walls when the layer is switched off, and reads them again when it is back on', async () => {
    withWebGl2(true);
    centerlineResponse = aSurvey;
    surveyModels = [aWallMesh()];
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));
    selectCave('cave-1');
    await waitFor(() => expect(engine.engineState.modelRequests).toHaveLength(1));
    act(() => engine.Model.deliver('/files/walls.glb'));

    // Switching the layer off is what a viewer does to get the graphics memory back, so hiding
    // the model rather than dropping it would be the one thing they asked for not happening.
    act(() => {
      useWorkspaceStore.setState({ overlayVisible: { 'survey-mesh': false } });
    });
    await waitFor(() =>
      expect(
        engine.engineState.widgets[0].scene.primitives.items.filter(
          (item): item is InstanceType<typeof engine.Model> => item instanceof engine.Model,
        ),
      ).toHaveLength(0),
    );

    act(() => {
      useWorkspaceStore.setState({ overlayVisible: { 'survey-mesh': true } });
    });
    await waitFor(() => expect(engine.engineState.modelRequests).toHaveLength(2));
  });
});

describe('saving the view as an image', () => {
  const creditedBase = [
    {
      id: 1,
      name: 'OpenStreetMap',
      layerKind: 'xyz',
      urlTemplate: 'https://tile.openstreetmap.org/{z}/{x}/{y}.png',
      attribution: '© OpenStreetMap contributors',
      isBase: true,
      isDefault: true,
      sortOrder: 0,
      options: null,
    },
  ];

  it('captures the frame, has the visible credits written onto it, and saves a PNG named by the clock', async () => {
    withWebGl2(true);
    mapLayers = creditedBase;
    renderView();
    const save = await screen.findByRole('button', { name: 'Save image' });
    await waitFor(() => expect(engine.engineState.providers).toHaveLength(1));
    // Only the clock is held still; the scene's own timers keep running.
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date(2026, 9, 6, 14, 5, 9));

    fireEvent.click(save);

    await waitFor(() => expect(savedFiles).toHaveLength(1));
    // One capture, of a surface that still held the frame drawn for it.
    expect(engine.engineState.captures).toHaveLength(1);
    expect(engine.engineState.captures[0]).toMatchObject({ type: 'image/png', blank: false });
    // The frame is the drawing surface alone, so the basemap's credit — a page element beside it
    // — is handed to whatever writes it into the picture.
    expect(composited).toEqual([
      { frame: engine.engineState.captures[0].blob, credits: ['© OpenStreetMap contributors'] },
    ]);
    // What is saved is the picture with the credits on it, not the bare frame.
    expect(savedFiles[0].blob).toBe(pictureWithCredits);
    expect(savedFiles[0].fileName).toBe('silexgis-3d-20261006-140509.png');
    expect(screen.queryByText('This view could not be saved as an image.')).toBeNull();
  });

  it('says so when the picture could not be made, and saves nothing', async () => {
    withWebGl2(true);
    mapLayers = creditedBase;
    renderView();
    const save = await screen.findByRole('button', { name: 'Save image' });
    engine.engineState.captureFails = true;

    fireEvent.click(save);

    expect(
      await screen.findByText('This view could not be saved as an image.'),
    ).toBeInTheDocument();
    expect(savedFiles).toEqual([]);

    // The next press that works takes the sentence down again. Pressed once the button has been
    // handed back: the component library lets go of its busy state one render after it is told
    // to, and a press landing in that render is — correctly — not taken.
    engine.engineState.captureFails = false;
    await waitFor(() => expect(save).not.toHaveClass('ant-btn-loading'));
    fireEvent.click(save);
    await waitFor(() => expect(savedFiles).toHaveLength(1));
    expect(screen.queryByText('This view could not be saved as an image.')).toBeNull();
  });
});

describe('layer lists the server did not give', () => {
  it('says a failed layer catalogue read on the globe, rather than leaving it bare, and asks again', async () => {
    withWebGl2(true);
    mapLayersFailure = new TypeError('Failed to fetch');
    renderView();

    const notice = await screen.findByTestId('scene3d-layers-failed');
    expect(notice).toHaveTextContent('Some of the layers this view offers could not be read.');
    fireEvent.click(within(notice).getByRole('button', { name: 'Try again' }));
    expect(mapLayersRefetch).toHaveBeenCalledTimes(1);
  });

  it('offers no Try again when the server refused the read', async () => {
    withWebGl2(true);
    const { ApiError } = await import('../../api/client.ts');
    mapLayersFailure = new ApiError(403, 'forbidden');
    renderView();

    const notice = await screen.findByTestId('scene3d-layers-failed');
    expect(within(notice).queryByRole('button', { name: 'Try again' })).toBeNull();
  });
});

describe('cave data the server would not give', () => {
  it('says the caves of this view could not be loaded, rather than drawing an area with none, and tries again', async () => {
    withWebGl2(true);
    // A server error or a rate limit as the scene opens: the globe draws, the loading flag drops,
    // and without a word an area full of caves reads as one with none.
    entranceFailures = [Object.assign(new Error('Request failed with status 500'), { status: 500 })];
    renderView();

    const notice = await screen.findByTestId('scene3d-data-failed');
    expect(notice).toHaveTextContent('The caves of this view could not be loaded.');
    expect(screen.getByTestId('scene3d-data')).toHaveAttribute('data-loading', 'false');

    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));

    await waitFor(() => expect(entranceRequestCount).toBe(2));
    await waitFor(() => expect(screen.queryByTestId('scene3d-data-failed')).toBeNull());
  });

  it('says the map filter was refused, instead of emptying the scene without a reason', async () => {
    withWebGl2(true);
    const { setMapFilter } = await import('../../map/mapFilters.ts');
    setMapFilter({ kind: 'saved', savedFilterId: 'sf-1' });
    try {
      entranceFailures = [{ code: 'saved_filter.not_found', status: 404 }];
      renderView();

      expect(await screen.findByText(/The map's filter could not be run with your access/)).toBeInTheDocument();
      // A refusal is not a hiccup to retry: the filter has to change.
      expect(screen.queryByTestId('scene3d-data-failed')).toBeNull();
    } finally {
      setMapFilter(null);
    }
  });
});

describe('a layer the installation cut off at its limit', () => {
  /** This many point features, as either capped layer answers with them. */
  function points(count: number, properties: (index: number) => Record<string, unknown>) {
    return {
      type: 'FeatureCollection',
      features: Array.from({ length: count }, (_, index) => ({
        type: 'Feature',
        geometry: { type: 'Point', coordinates: [25.4 + index * 0.001, 45.5] },
        properties: properties(index),
      })),
    };
  }

  function publishLimit(maxPoints: number) {
    mapConfig = {
      centerlineDetailZoom: 18,
      centerlineMaxPaths: 25000,
      terrainBuilds: [],
      maxPoints,
      meshesInViewMinZoom: 14,
      meshesInViewMaxCaves: 12,
      meshesInViewMaxBytes: 64 * 1024 * 1024,
    };
  }

  it('says the surface features shown are the first so many, and that this is the limit', async () => {
    withWebGl2(true);
    publishLimit(1200);
    featureResponse = points(1200, (index) => ({ id: `f${index}`, name: `Dolină ${index}` }));
    renderView();

    // The number is written the way the reader's language writes numbers.
    expect(
      await screen.findByText(
        "Showing the first 1,200 surface features in this view, which is this installation's limit; zoom in to see the rest.",
      ),
    ).toBeInTheDocument();
    expect(screen.queryByText(/cave entrances in this view/)).toBeNull();
  });

  it('says the same of the entrances when they were served one by one', async () => {
    withWebGl2(true);
    publishLimit(3);
    entranceResponse = points(3, (index) => ({
      id: `e${index}`,
      caveId: `cave-${index}`,
      approximate: false,
    }));
    renderView();

    expect(
      await screen.findByText(
        "Showing the first 3 cave entrances in this view, which is this installation's limit; zoom in to see the rest.",
      ),
    ).toBeInTheDocument();
  });

  it('says nothing of the kind about a view the limit did not touch', async () => {
    withWebGl2(true);
    publishLimit(1200);
    featureResponse = points(4, (index) => ({ id: `f${index}`, name: `Dolină ${index}` }));
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));
    await waitFor(() =>
      expect(screen.getByTestId('scene3d-data')).toHaveAttribute('data-loading', 'false'),
    );

    expect(screen.queryByText(/installation's limit/)).toBeNull();
  });
});

describe('the walls of every cave in view', () => {
  const MB = 1024 * 1024;

  /** Two caves side by side, whose surveys top out at 700 m and at 900 m. */
  const twoSurveys = {
    type: 'FeatureCollection',
    features: [
      {
        type: 'Feature',
        geometry: {
          type: 'LineString',
          coordinates: [
            [25.44, 45.53, 700],
            [25.45, 45.535, 420],
          ],
        },
        properties: { id: 'line-1', caveId: 'cave-1', topAltitudeM: 700, hasZ: true },
      },
      {
        type: 'Feature',
        geometry: {
          type: 'LineString',
          coordinates: [
            [25.46, 45.54, 900],
            [25.47, 45.545, 810],
          ],
        },
        properties: { id: 'line-2', caveId: 'cave-2', topAltitudeM: 900, hasZ: true },
      },
    ],
    withheldCount: 0,
    detail: true,
    flatCount: 0,
  };

  /** One cave's mesh as the server lists it for a view. */
  function aMeshInView(caveId: string, overrides: Record<string, unknown> = {}) {
    return {
      caveId,
      caveName: `Peștera ${caveId}`,
      surveyModelId: `model-${caveId}`,
      modelName: 'Pereți',
      meshUrl: `/files/${caveId}.glb`,
      anchorLongitude: 25.44,
      anchorLatitude: 45.53,
      anchorHeightM: 500,
      triangleCount: 1200,
      sizeBytes: 300 * 1024,
      ...overrides,
    };
  }

  /** The installation's limits, with a floor low enough that the scene's opening view is above it. */
  function publishLimits(overrides: Record<string, unknown> = {}) {
    mapConfig = {
      centerlineDetailZoom: 18,
      centerlineMaxPaths: 25000,
      terrainBuilds: [],
      meshesInViewMinZoom: 0,
      meshesInViewMaxCaves: 12,
      meshesInViewMaxBytes: 64 * MB,
      meshesInViewMaxCavesLimit: 60,
      meshesInViewMaxBytesLimit: 512 * MB,
      ...overrides,
    };
  }

  function chooseEveryCaveInView() {
    act(() => {
      useWorkspaceStore.setState({ scene3dWallsMode: 'inView' });
    });
  }

  /** The models in the scene right now, which is what holds graphics memory. */
  function modelsInScene() {
    return engine.engineState.widgets[0].scene.primitives.items.filter(
      (item): item is InstanceType<typeof engine.Model> => item instanceof engine.Model,
    );
  }

  it('asks about the view only once that mode is chosen, and hangs each cave from its own top', async () => {
    withWebGl2(true);
    publishLimits();
    centerlineResponse = twoSurveys;
    caveMeshesInView = {
      items: [aMeshInView('cave-1'), aMeshInView('cave-2', { anchorHeightM: 880 })],
      total: 2,
    };
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));

    // The default is the selected cave's walls, and with no cave selected that reads nothing.
    expect(caveMeshRequests).toEqual([]);

    chooseEveryCaveInView();

    await waitFor(() => expect(caveMeshRequests).toHaveLength(1));
    await waitFor(() => expect(engine.engineState.modelRequests).toHaveLength(2));
    expect(engine.engineState.modelRequests.map((request) => request.url)).toEqual([
      '/files/cave-1.glb',
      '/files/cave-2.glb',
    ]);
    // On the bare ellipsoid each cave hangs from the surface by its own top: 500 under a top of
    // 700, and 880 under a top of 900. One top for the whole view would put one of them a
    // hillside away from the survey lines drawn inside it.
    expect(
      engine.engineState.modelRequests.map((request) => request.modelMatrix.origin.height),
    ).toEqual([-200, -20]);
  });

  it('says over the scene that the walls drawn are some of the caves in view, and what kept the rest out', async () => {
    withWebGl2(true);
    publishLimits({ meshesInViewMaxBytes: 400 * 1024 });
    caveMeshesInView = { items: [aMeshInView('cave-1'), aMeshInView('cave-2')], total: 2 };
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));

    chooseEveryCaveInView();

    // Without the panel being opened: a subset drawn in silence reads as "these are the caves
    // that have walls".
    expect(
      await screen.findByText(/Walls of 1 of 2 caves in view — the rest would exceed 400 KB\./),
    ).toBeInTheDocument();
    expect(screen.queryByTestId('scene3d-layer-panel')).toBeNull();
    expect(engine.engineState.modelRequests.map((request) => request.url)).toEqual([
      '/files/cave-1.glb',
    ]);
  });

  it('counts walls still arriving as the view still filling in, and says nothing once all of them are there', async () => {
    withWebGl2(true);
    publishLimits();
    caveMeshesInView = { items: [aMeshInView('cave-1')], total: 1 };
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));
    chooseEveryCaveInView();

    expect(await screen.findByText(/Still loading: 1\./)).toBeInTheDocument();
    expect(screen.getByTestId('scene3d-data')).toHaveAttribute('data-loading', 'true');

    act(() => engine.Model.deliver('/files/cave-1.glb'));

    await waitFor(() =>
      expect(screen.getByTestId('scene3d-data')).toHaveAttribute('data-loading', 'false'),
    );
    expect(screen.queryByText(/caves in view/)).toBeNull();
  });

  it('holds nothing below the installation’s zoom floor, and says to zoom in', async () => {
    withWebGl2(true);
    // No camera reaches this zoom, so every view is too wide.
    publishLimits({ meshesInViewMinZoom: 25 });
    caveMeshesInView = { items: [aMeshInView('cave-1')], total: 1 };
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));

    chooseEveryCaveInView();

    expect(
      await screen.findByText('Zoom in to see the walls of the caves in view.'),
    ).toBeInTheDocument();
    expect(caveMeshRequests).toEqual([]);
    expect(engine.engineState.modelRequests).toEqual([]);
  });

  it('releases every cave’s walls when the walls are switched off', async () => {
    withWebGl2(true);
    publishLimits();
    caveMeshesInView = { items: [aMeshInView('cave-1'), aMeshInView('cave-2')], total: 2 };
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));
    chooseEveryCaveInView();
    await waitFor(() => expect(engine.engineState.modelRequests).toHaveLength(2));
    act(() => {
      engine.Model.deliver('/files/cave-1.glb');
      engine.Model.deliver('/files/cave-2.glb');
    });
    await waitFor(() => expect(modelsInScene()).toHaveLength(2));

    act(() => {
      useWorkspaceStore.setState({ overlayVisible: { 'survey-mesh': false } });
    });

    await waitFor(() => expect(modelsInScene()).toHaveLength(0));
  });

  it('hands the walls back to the selected cave alone when that mode is chosen again', async () => {
    withWebGl2(true);
    publishLimits();
    centerlineResponse = twoSurveys;
    caveMeshesInView = { items: [aMeshInView('cave-1'), aMeshInView('cave-2')], total: 2 };
    surveyModels = [aWallMesh()];
    act(() => {
      useWorkspaceStore.setState({
        selection: { kind: 'cave', caveId: 'cave-1' },
        scene3dWallsMode: 'inView',
      });
    });
    // The places of the photographs read the same listing of the cave's models, and are off here
    // so that what is counted is the walls' own reading.
    useWorkspaceStore.setState({ overlayVisible: { 'station-photos': false } });
    renderView();
    await waitFor(() => expect(engine.engineState.modelRequests).toHaveLength(2));
    // In this mode the selected cave's walls come from the view's answer like every other
    // cave's; reading them a second time on their own would hold one mesh twice.
    expect(surveyModelRequests).toEqual([]);
    act(() => {
      engine.Model.deliver('/files/cave-1.glb');
      engine.Model.deliver('/files/cave-2.glb');
    });
    await waitFor(() => expect(modelsInScene()).toHaveLength(2));

    act(() => {
      useWorkspaceStore.setState({ scene3dWallsMode: 'selected' });
    });

    await waitFor(() => expect(surveyModelRequests).toEqual(['cave-1']));
    await waitFor(() => expect(engine.engineState.modelRequests).toHaveLength(3));
    expect(engine.engineState.modelRequests[2].url).toBe('/files/walls.glb');
    act(() => engine.Model.deliver('/files/walls.glb'));
    // The view's two are gone and the one picked cave's mesh is what is left.
    await waitFor(() => expect(modelsInScene()).toHaveLength(1));
  });

  it('offers the mode beside the walls switch, and remembers the choice where the other layer settings are', async () => {
    withWebGl2(true);
    publishLimits();
    renderView();
    fireEvent.click(await screen.findByTestId('scene3d-layers-trigger'));

    fireEvent.click(await screen.findByRole('radio', { name: 'Every cave in view' }));

    expect(useWorkspaceStore.getState().scene3dWallsMode).toBe('inView');
    await waitFor(() => expect(caveMeshRequests).toHaveLength(1));
    expect(await screen.findByTestId('scene3d-mesh-status')).toHaveTextContent(
      'No cave in view has walls to draw.',
    );
    // And under that sentence, the way to the numbers it is counted against.
    expect(screen.getByRole('link', { name: 'Change these limits in Settings › Advanced' })).toHaveAttribute(
      'href',
      '/settings/advanced',
    );
  });

  it('asks with the installation’s own count for a person who has set none', async () => {
    withWebGl2(true);
    publishLimits();
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));

    chooseEveryCaveInView();

    await waitFor(() => expect(caveMeshCounts).toEqual([12]));
  });

  it('works within the numbers this person set for this browser, held to the installation’s ceilings', async () => {
    withWebGl2(true);
    publishLimits({ meshesInViewMaxCavesLimit: 20 });
    act(() => {
      // More caves than the installation lets anybody ask for, and a budget of one megabyte.
      useUiPrefsStore.getState().setMeshesInViewLimits({ maxCaves: 500, maxBytes: MB });
    });
    caveMeshesInView = {
      items: [
        aMeshInView('cave-1', { sizeBytes: 700 * 1024 }),
        aMeshInView('cave-2', { sizeBytes: 700 * 1024 }),
      ],
      total: 2,
    };
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));

    chooseEveryCaveInView();

    // The count sent is the ceiling, not the number typed; the budget in force is the person's.
    await waitFor(() => expect(caveMeshCounts).toEqual([20]));
    expect(
      await screen.findByText(/Walls of 1 of 2 caves in view — the rest would exceed 1 MB\./),
    ).toBeInTheDocument();
    expect(engine.engineState.modelRequests.map((request) => request.url)).toEqual([
      '/files/cave-1.glb',
    ]);
  });

  it('takes a number changed while the scene is open at once, releasing what it no longer covers', async () => {
    withWebGl2(true);
    publishLimits();
    caveMeshesInView = { items: [aMeshInView('cave-1'), aMeshInView('cave-2')], total: 2 };
    renderView();
    await waitFor(() => expect(centerlineRequests).toHaveLength(1));
    chooseEveryCaveInView();
    await waitFor(() => expect(engine.engineState.modelRequests).toHaveLength(2));
    act(() => {
      engine.Model.deliver('/files/cave-1.glb');
      engine.Model.deliver('/files/cave-2.glb');
    });
    await waitFor(() => expect(modelsInScene()).toHaveLength(2));

    act(() => {
      useUiPrefsStore.getState().setMeshesInViewLimits({ maxCaves: 1 });
    });

    // Without the camera moving and without a reload: the second cave's walls are out of the
    // scene, and the view was asked about again for the one cave now allowed.
    await waitFor(() => expect(modelsInScene()).toHaveLength(1));
    await waitFor(() => expect(caveMeshCounts).toEqual([12, 1]));
    expect(
      await screen.findByText(/Walls of 1 of 2 caves in view — the rest are beyond the 1 drawn at once\./),
    ).toBeInTheDocument();
  });
});

describe('tracks from imported files', () => {
  /** A web server holding a pyramid at `/terrain/`, the way the ground tests above arrange one. */
  function servingTerrain() {
    const layerJson = {
      format: 'quantized-mesh-1.0',
      available: [[{ startX: 0, endX: 2, startY: 0, endY: 1 }]],
    };
    vi.stubGlobal('fetch', async (input: RequestInfo | URL) => {
      const bytes = String(input).endsWith('layer.json')
        ? new TextEncoder().encode(JSON.stringify(layerJson))
        : new Uint8Array([0x8d, 0x97, 0x6e, 0x3f]);
      return { ok: true, status: 200, arrayBuffer: async () => bytes.buffer } as Response;
    });
  }

  const aGeofile = { id: 'file-1', name: 'Ridge walk.gpx', style: null, importStatus: 'imported' };
  /** A GPS track with recorded altitudes. */
  const aHike = {
    type: 'FeatureCollection',
    features: [
      {
        type: 'Feature',
        geometry: {
          type: 'LineString',
          coordinates: [
            [25.44, 45.53, 1100],
            [25.441, 45.531, 1150],
          ],
        },
        properties: { id: 'row-1' },
      },
    ],
  };
  /** A track written by a receiver that recorded no altitude at all. */
  const aPlanOnly = {
    type: 'FeatureCollection',
    features: [
      {
        type: 'Feature',
        geometry: {
          type: 'LineString',
          coordinates: [
            [25.45, 45.54],
            [25.451, 45.541],
          ],
        },
        properties: { id: 'row-2' },
      },
    ],
  };
  const isTrack = (id: unknown) => (id as { kind?: string } | null)?.kind === 'geofile-track';
  /** Every line drawn for an imported file at a height of its own, out of the ordinary batches. */
  function trackLines() {
    return engine.engineState.widgets[0].scene.primitives.items
      .filter(
        (item): item is InstanceType<typeof engine.PolylineCollection> =>
          item instanceof engine.PolylineCollection,
      )
      .flatMap((collection) => collection.polylines)
      .filter((line) => isTrack(line.id));
  }
  /** Every line laid along the ground for an imported file, which only exists once the ground has a shape. */
  function drapedTracks() {
    return (
      engine.engineState.widgets[0].scene.groundPrimitives.items as InstanceType<
        typeof engine.GroundPolylinePrimitive
      >[]
    )
      .flatMap((primitive) => primitive.geometryInstances)
      .filter((instance) => isTrack(instance.id));
  }

  it('draws the files the flat map has on, and takes a file out when it is turned off', async () => {
    withWebGl2(true);
    geofilePage = { items: [aGeofile] };
    geofileResponses = { 'file-1': aHike };
    useWorkspaceStore.setState({ visibleGeofileIds: ['file-1'] });
    renderView();

    await waitFor(() => expect(geofileRequests).toHaveLength(1));
    // The same request the flat map makes for the file: its id, and the box in view.
    expect(geofileRequests[0][0]).toBe('file-1');
    await waitFor(() => expect(trackLines()).toHaveLength(1));

    act(() => useWorkspaceStore.getState().setGeofileVisible('file-1', false));

    await waitFor(() => expect(trackLines()).toHaveLength(0));
    // A file that is off is not fetched either; nothing asked about it on the way out.
    expect(geofileRequests).toHaveLength(1);
  });

  it('says a file could not be loaded rather than showing no track, and tries again', async () => {
    withWebGl2(true);
    geofilePage = { items: [aGeofile] };
    geofileResponses = { 'file-1': Object.assign(new Error('Request failed with status 500'), { status: 500 }) };
    useWorkspaceStore.setState({ visibleGeofileIds: ['file-1'] });
    renderView();

    const notice = await screen.findByTestId('scene3d-tracks-failed');
    expect(notice).toHaveTextContent('The lines of an imported file could not be loaded.');
    expect(screen.queryByTestId('scene3d-data-failed')).toBeNull();

    geofileResponses = { 'file-1': aHike };
    fireEvent.click(within(notice).getByRole('button', { name: 'Try again' }));

    await waitFor(() => expect(trackLines()).toHaveLength(1));
    expect(screen.queryByTestId('scene3d-tracks-failed')).toBeNull();
  });

  it('lays a track on the smooth globe, where the entrances it walks past also sit', async () => {
    withWebGl2(true);
    geofilePage = { items: [aGeofile] };
    geofileResponses = { 'file-1': aHike };
    useWorkspaceStore.setState({ visibleGeofileIds: ['file-1'] });
    renderView();

    await waitFor(() => expect(trackLines()).toHaveLength(1));
    // No hillside to place 1100 m against: drawn there the track would float a kilometre over
    // the sphere, above the markers of the caves it visits.
    expect(trackLines()[0].positions.map((position) => position.height)).toEqual([0, 0]);
  });

  it('puts a track at its altitudes on real ground, and a track without any on the ground itself', async () => {
    withWebGl2(true);
    servingTerrain();
    mapConfig = {
      centerlineDetailZoom: 18,
      centerlineMaxPaths: 25000,
      terrainBuilds: [],
      terrain: {
        url: '/terrain/',
        attribution: null,
        surveyHeightOffsetM: 43,
        origin: 'build',
        buildId: null,
      },
    };
    geofilePage = { items: [aGeofile, { ...aGeofile, id: 'file-2', name: 'Plan.kml' }] };
    geofileResponses = { 'file-1': aHike, 'file-2': aPlanOnly };
    useWorkspaceStore.setState({ visibleGeofileIds: ['file-1', 'file-2'] });
    renderView();

    await waitFor(() => expect(engine.engineState.terrainRequests).toHaveLength(1));
    // The hike goes where it was recorded, raised by the same correction the surveys get, so it
    // sits on the same ground as the caves it visits.
    await waitFor(() =>
      expect(trackLines().map((line) => line.positions[0].height)).toEqual([1143]),
    );
    // The plan has no altitude to be placed at, and lies along the hillside instead of at sea
    // level under it: a draped line, whose heights are ignored by definition.
    await waitFor(() => expect(drapedTracks()).toHaveLength(1));
    expect(drapedTracks()[0].id).toMatchObject({ geofileId: 'file-2' });
  });

  it('fades a file by the key the flat map fades it under', async () => {
    withWebGl2(true);
    geofilePage = { items: [aGeofile] };
    geofileResponses = { 'file-1': aHike };
    useWorkspaceStore.setState({
      visibleGeofileIds: ['file-1'],
      // The file's own id: the flat map writes a file's fade under it, beside the built-in
      // overlays', and this view has to read the same key or a fade set there is lost here.
      overlayOpacity: { 'file-1': 0.25 },
    });
    renderView();

    await waitFor(() => expect(trackLines()).toHaveLength(1));
    const color = trackLines()[0].material.uniforms.color as { alpha: number };
    expect(color.alpha).toBeCloseTo(0.25, 6);
  });

  it('counts a file still arriving as the view still filling itself in', async () => {
    withWebGl2(true);
    let release: ((value: unknown) => void) | undefined;
    geofilePage = { items: [aGeofile] };
    geofileResponses = {
      'file-1': new Promise((resolve) => {
        release = resolve;
      }),
    };
    useWorkspaceStore.setState({ visibleGeofileIds: ['file-1'] });
    renderView();

    await waitFor(() => expect(geofileRequests).toHaveLength(1));
    expect(screen.getByTestId('scene3d-data')).toHaveAttribute('data-loading', 'true');

    act(() => release!(aHike));

    await waitFor(() =>
      expect(screen.getByTestId('scene3d-data')).toHaveAttribute('data-loading', 'false'),
    );
    expect(trackLines()).toHaveLength(1);
  });
});

describe('Scene3DView relief', () => {
  // The factor itself is the engine's business and is proven there; what is proven here is which
  // factor the view hands it, where the choice is kept, and that the view says it is on.
  const scene = () => engine.engineState.widgets[0].scene;

  beforeEach(() => {
    useUiPrefsStore.setState({ scene3dExaggeration: undefined });
    useWorkspaceStore.setState({ scene3dExaggerationOfView: undefined });
  });

  it('draws the scene at true height, and says nothing about it', async () => {
    withWebGl2(true);
    renderView();

    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));
    await waitFor(() => expect(screen.queryByTestId('scene3d-loading')).not.toBeInTheDocument());
    expect(scene().verticalExaggeration).toBe(1);
    expect(screen.queryByText(/^Relief ×/)).not.toBeInTheDocument();
  });

  it('draws the scene at this browser’s factor, and says so over the scene', async () => {
    withWebGl2(true);
    useUiPrefsStore.setState({ scene3dExaggeration: 2 });
    renderView();

    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));
    await waitFor(() => expect(scene().verticalExaggeration).toBe(2));
    expect(screen.getByText('Relief ×2')).toBeInTheDocument();
  });

  it('draws a saved view’s factor for the session, until the person chooses one of their own', async () => {
    withWebGl2(true);
    useUiPrefsStore.setState({ scene3dExaggeration: 2 });
    useWorkspaceStore.setState({ scene3dExaggerationOfView: 3 });
    renderView();
    await waitFor(() => expect(engine.engineState.widgets).toHaveLength(1));
    await waitFor(() => expect(scene().verticalExaggeration).toBe(3));
    expect(screen.getByText('Relief ×3')).toBeInTheDocument();

    fireEvent.click(await screen.findByTestId('scene3d-layers-trigger'));
    fireEvent.click(await screen.findByRole('button', { name: 'True height' }));

    // Chosen here, it is the person's own: kept for the browser, and the view's is let go. (The
    // library is handed a hair over one once a scene has been stretched: true height to a
    // millimetre in a thousand metres.)
    await waitFor(() => expect(scene().verticalExaggeration).toBeCloseTo(1, 5));
    expect(useUiPrefsStore.getState().scene3dExaggeration).toBeUndefined();
    expect(useWorkspaceStore.getState().scene3dExaggerationOfView).toBeUndefined();
    expect(screen.queryByText(/^Relief ×/)).not.toBeInTheDocument();
  });

  it('keeps a factor chosen in the panel for this browser', async () => {
    withWebGl2(true);
    renderView();
    fireEvent.click(await screen.findByTestId('scene3d-layers-trigger'));

    fireEvent.keyDown(await screen.findByRole('slider', { name: 'Vertical exaggeration' }), {
      key: 'ArrowRight',
      code: 'ArrowRight',
      keyCode: 39,
    });

    expect(useUiPrefsStore.getState().scene3dExaggeration).toBe(1.1);
    await waitFor(() => expect(scene().verticalExaggeration).toBe(1.1));
  });

  it('takes a saved view’s factor through the view on screen, and gives the one in force to a view being saved', async () => {
    withWebGl2(true);
    useUiPrefsStore.setState({ scene3dExaggeration: 2 });
    renderView();
    await waitFor(() => expect(scene().verticalExaggeration).toBe(2));
    expect(viewExaggeration3d()).toBe(2);

    act(() => applyViewExaggeration3d(4));

    // On the scene at once, before whatever camera the view restores next.
    expect(scene().verticalExaggeration).toBe(4);
    expect(useWorkspaceStore.getState().scene3dExaggerationOfView).toBe(4);
    // The person's own is left as it was.
    expect(useUiPrefsStore.getState().scene3dExaggeration).toBe(2);
    expect(viewExaggeration3d()).toBe(4);
  });
});

describe('saved-filter layers the scene could not load', () => {
  afterEach(() => {
    filterLayerLoaders.length = 0;
  });

  it.each([
    ['the scene\'s own', 0],
    ['a flyby\'s', 1],
  ])('says %s filter layers could not be loaded, and the retry asks both loaders again', async (_whose, which) => {
    withWebGl2(true);
    renderView();
    await waitFor(() => expect(filterLayerLoaders.length).toBeGreaterThanOrEqual(2));
    const [listed, flyby] = filterLayerLoaders.slice(-2);
    const failing = which === 0 ? listed : flyby;
    expect(screen.queryByTestId('scene3d-filter-layers-failed')).toBeNull();

    act(() => failing.emit({ loadFailed: true }));

    const notice = await screen.findByTestId('scene3d-filter-layers-failed');
    expect(notice).toHaveTextContent(i18n.t('scene3d.filterLayersFailed'));
    fireEvent.click(within(notice).getByRole('button', { name: 'Try again' }));
    expect(listed.reload).toHaveBeenCalled();
    expect(flyby.reload).toHaveBeenCalled();

    act(() => failing.emit({ loadFailed: false }));
    await waitFor(() => expect(screen.queryByTestId('scene3d-filter-layers-failed')).toBeNull());
  });
});
