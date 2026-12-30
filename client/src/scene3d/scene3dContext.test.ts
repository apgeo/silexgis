// SPDX-License-Identifier: AGPL-3.0-or-later
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { FakeRenderedProvider, UrlTemplateImageryProvider } from './cesiumTestDouble.ts';

// The engine library is replaced wholesale: it needs a graphics context the runner does not have,
// and every behaviour under test here belongs to this application's configuration of it rather
// than to the library itself.
vi.mock('cesium', () => import('./cesiumTestDouble.ts'));

/** What trying a cut came to; undefined where it could not be tried, as in this runner. */
const cut = vi.hoisted(() => ({ works: undefined as boolean | undefined, asked: () => {} }));
vi.mock('./cutProbe.ts', () => ({
  groundCutWorks: () => {
    cut.asked();
    return cut.works;
  },
}));

// Imported after the mock is declared, so the module under test binds to the double. The scene it
// owns is a per-window singleton held in module scope, exactly like the drawing context it stands
// for — so every test below releases what it acquired, and the module is back to having no scene
// by the time the next one runs.
const engine = await import('./cesiumTestDouble.ts');
const { acquireScene3D, createLocalScan3D } = await import('./scene3dContext.ts');
type Scene3DSession = ReturnType<typeof acquireScene3D>;

function container(): HTMLElement {
  return document.createElement('div');
}

// Every hold taken through this is released after the test, so a failing assertion cannot leave a
// scene attached and take the rest of the file down with it. Releasing twice is a no-op by design.
const held: Scene3DSession[] = [];

function acquire(element: HTMLElement = container()): Scene3DSession {
  const session = acquireScene3D(element);
  held.push(session);
  return session;
}

beforeEach(() => {
  engine.engineState.reset();
  cut.works = undefined;
  cut.asked = () => {};
});

afterEach(() => {
  for (const session of held.splice(0)) {
    session.release();
  }
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('scene configuration', () => {
  it('never lets the engine build its own basemap from the vendor service', async () => {
    acquire();

    // Omitting this option makes the widget construct hosted vendor imagery, which is both an
    // outbound request and a basemap nobody configured.
    expect(engine.engineState.widgetOptions.at(-1)!.baseLayer).toBe(false);
  });

  it('clears the vendor access token', () => {
    // The double starts out holding the vendor default the real library ships with, and only the
    // scene module can have changed it — at its own module scope, so the token is already gone
    // before any code can reach for a scene.
    expect(engine.VENDOR_DEFAULT_TOKEN).not.toBe('');
    expect(engine.Ion.defaultAccessToken).toBe('');
  });

  it('draws on demand rather than continuously', async () => {
    acquire();
    expect(engine.engineState.widgetOptions.at(-1)!.requestRenderMode).toBe(true);
  });

  it('leaves nothing that would ask for a frame while the view is standing still', async () => {
    acquire();
    const options = engine.engineState.widgetOptions.at(-1)!;

    // These two are what make "draw on demand" mean anything. A non-zero render-time change makes
    // the scene redraw whenever simulation time has moved that far, and a running clock is what
    // moves it — so either one alone turns an idle view into a permanent redraw. Both happen to be
    // the library's own defaults, which is exactly why they are pinned and asserted: a version
    // that changed either would cost every phone its battery and look identical doing it.
    expect(options.maximumRenderTimeChange).toBe(0);
    expect(options.shouldAnimate).toBe(false);
  });

  it('spends its frame budget on the survey rather than on smoothing the whole surface', async () => {
    acquire();
    const options = engine.engineState.widgetOptions.at(-1)!;
    const { scene } = engine.engineState.widgets.at(-1)!;

    // Measured on this scene: the engine's four samples cost a third of the frame, and the
    // post-pass that replaces them costs nothing this instrument could see. The pair is asserted
    // together because taking either one on its own is a bad trade — samples alone loses the
    // smoothing, the post-pass alone pays twice for it.
    expect(options.msaaSamples).toBe(1);
    expect(scene.postProcessStages.fxaa.enabled).toBe(true);
  });

  it('builds no sky, which this view never looks at', async () => {
    acquire();
    const options = engine.engineState.widgetOptions.at(-1)!;

    // False rather than hidden, and that is the point of the assertion: an object that exists and
    // is switched off has already downloaded its textures. These skip creating the star field, the
    // sun, the moon and the atmosphere, and with them 865 KiB fetched on every cold start.
    expect(options.skyBox).toBe(false);
    expect(options.skyAtmosphere).toBe(false);
  });

  it('replaces the engine failure panel rather than showing its untranslated one', async () => {
    acquire();
    expect(engine.engineState.widgetOptions.at(-1)!.showRenderLoopErrors).toBe(false);
  });

  it('asks for no terrain source, so a stock deployment needs none', async () => {
    acquire();
    const options = engine.engineState.widgetOptions.at(-1)!;
    expect(options.terrainProvider).toBeUndefined();
    expect(options.terrain).toBeUndefined();
  });

  it('shows cave data through the terrain instead of behind it', async () => {
    acquire();
    expect(engine.engineState.widgets.at(-1)!.scene.globe.depthTestAgainstTerrain).toBe(false);
  });

  it('moves the near plane close enough to stand inside a passage', async () => {
    acquire();
    // The engine default of 1 m clips the walls away from a camera inside a narrow passage.
    expect(engine.engineState.widgets.at(-1)!.scene.camera.frustum.near).toBe(0.5);
  });

  it('opens over the same ground as the 2D map, looking straight down', async () => {
    acquire();

    const { camera } = engine.engineState.widgets.at(-1)!.scene;
    expect(camera.positionWC.longitudeDegrees).toBeCloseTo(25.3, 6);
    expect(camera.positionWC.latitudeDegrees).toBeCloseTo(45.7, 6);
    expect(camera.positionWC.height).toBeGreaterThan(0);
    expect(engine.CesiumMath.toDegrees(camera.pitch)).toBeCloseTo(-90, 6);
    // The opening view is a jump, not a flight — there is nothing to fly from.
    expect(camera.flightCount).toBe(0);
  });
});

describe('requests the scene module makes of its own accord', () => {
  it('asks the engine vendor for nothing itself while a scene is created and torn down', async () => {
    // What this can and cannot show: the library is replaced here by a stand-in that makes no
    // requests at all, so the only requests that could be seen are ones this application's own
    // scene code makes — an icon, a credit, a default it reached for by name. Whether the real
    // library, as configured, stays off the vendor's servers is a question only a browser can
    // answer, and the 3D browser spec answers it by watching every request the page makes. The
    // configuration that guarantee rests on is pinned above, option by option.
    const requested: string[] = [];
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: unknown) => {
        requested.push(String(input));
        return new Response(null);
      }),
    );
    vi.spyOn(XMLHttpRequest.prototype, 'open').mockImplementation(function stubOpen(
      _method: string,
      url: string | URL,
    ) {
      requested.push(String(url));
    });
    vi.spyOn(HTMLImageElement.prototype, 'src', 'set').mockImplementation((url: string) => {
      requested.push(url);
    });

    const session = acquire();
    session.engine.addImageryLayer('base:1', {
      urlTemplate: 'https://tile.openstreetmap.org/{z}/{x}/{y}.png',
    });
    session.engine.flyToZoom(25.3, 45.7, 12);
    session.release();

    expect(requested.filter((url) => /(^|\/\/|\.)cesium\.com/.test(url))).toEqual([]);
  });

  it('builds imagery only from the URL it was given', async () => {
    const session = acquire();
    session.engine.addImageryLayer('base:1', {
      urlTemplate: 'https://tile.openstreetmap.org/{z}/{x}/{y}.png',
      attribution: '© OpenStreetMap contributors',
    });

    expect(engine.engineState.providers).toEqual([
      {
        url: 'https://tile.openstreetmap.org/{z}/{x}/{y}.png',
        // Shown on the scene, not behind the engine's attribution link: the tile licence asks
        // for visible credit, and that is what the 2D map does.
        credit: new engine.Credit('© OpenStreetMap contributors', true),
        // Nothing picks features out of a basemap, and leaving it on invites a request to a
        // feature-info URL the catalog never configured.
        enablePickFeatures: false,
      },
    ]);
  });

  it('gives a layer with no attribution no credit at all, rather than an empty one', async () => {
    const session = acquire();
    // The catalog types attribution as optional, so this is an ordinary administrator-created
    // layer, not a malformed one.
    session.engine.addImageryLayer('base:1', { urlTemplate: 'https://a/{z}/{x}/{y}' });

    // An empty string is not the same as nothing: the engine wraps any string into a credit
    // object, and a credit that is not marked for on-screen display lands in its collapsed
    // attribution list. A single entry there — even a blank one — reveals a hard-coded English
    // link and an untranslated panel, which is exactly the engine chrome this view keeps off
    // the screen. Nothing else in the scene contributes to that list, so this is its only source.
    expect(engine.engineState.providers.at(-1)!.credit).toBeUndefined();
    session.release();
  });
});

describe('holding and releasing the scene', () => {
  it('shares one scene between two holders and tears it down when the last lets go', async () => {
    const element = container();

    const first = acquire(element);
    const second = acquire(element);
    expect(engine.engineState.widgets).toHaveLength(1);
    expect(second.engine).toBe(first.engine);

    first.release();
    expect(second.engine.isDestroyed()).toBe(false);

    second.release();
    expect(engine.engineState.widgets[0].isDestroyed()).toBe(true);
  });

  it('rebuilds cleanly after a development double mount', async () => {
    const element = container();

    // What React does in development: setup, cleanup, setup again, on the same element.
    const first = acquire(element);
    first.release();
    const second = acquire(element);

    expect(engine.engineState.widgets).toHaveLength(2);
    expect(engine.engineState.widgets[0].isDestroyed()).toBe(true);
    expect(second.engine.isDestroyed()).toBe(false);

    second.release();
    expect(engine.engineState.widgets[1].isDestroyed()).toBe(true);
  });

  it('keeps the drawing context when the two mounts overlap', async () => {
    const element = container();

    // The overlapping order: the second setup runs before the first cleanup does.
    const first = acquire(element);
    const second = acquire(element);
    first.release();

    expect(engine.engineState.widgets).toHaveLength(1);
    expect(second.engine.isDestroyed()).toBe(false);

    second.release();
    expect(engine.engineState.widgets[0].isDestroyed()).toBe(true);
  });

  it('ignores a release that runs twice, so the count cannot go negative', async () => {
    const element = container();

    const first = acquire(element);
    const second = acquire(element);
    first.release();
    first.release();

    // Had the second release counted, the scene would be gone with a holder still using it.
    expect(second.engine.isDestroyed()).toBe(false);
    second.release();
    expect(engine.engineState.widgets[0].destroyCount).toBe(1);
  });

  it('tears the scene down exactly once even if destroy is also called directly', async () => {
    const session = acquire();

    session.engine.destroy();
    session.engine.destroy();
    session.release();

    // The real widget throws on a second teardown; only one call ever reaches it.
    expect(engine.engineState.widgets[0].destroyCount).toBe(1);
  });

  it('refuses to attach one scene to two different elements', async () => {
    const session = acquire();

    expect(() => acquire()).toThrow(/different container/);

    session.release();
    // Once released, another element may have the scene.
    expect(() => acquire()).not.toThrow();
  });
});

describe('imagery layers', () => {
  it('builds a WMS provider on the tiling its coordinate system names', async () => {
    const session = acquire();
    session.engine.addImageryLayer('base:1', {
      kind: 'wms',
      url: 'https://maps.example/wms',
      layers: 'topo',
      styles: '',
      format: 'image/png',
      version: '1.3.0',
      transparent: false,
      crs: 'EPSG:3857',
      attribution: '© Agency',
      maximumLevel: 18,
    });
    session.engine.addImageryLayer('overlay:2', {
      kind: 'wms',
      url: 'https://maps.example/wms',
      layers: 'contours',
      styles: 'thin',
      format: 'image/png',
      version: '1.1.1',
      transparent: true,
      crs: 'EPSG:4326',
    });

    const [mercator, geographic] = engine.engineState.serviceProviders;
    expect(mercator).toMatchObject({
      kind: 'wms',
      url: 'https://maps.example/wms',
      layers: 'topo',
      parameters: { styles: '', format: 'image/png', transparent: false, version: '1.3.0' },
      enablePickFeatures: false,
      maximumLevel: 18,
    });
    expect(mercator.tilingScheme).toBeInstanceOf(engine.WebMercatorTilingScheme);
    expect(mercator.credit).toEqual(new engine.Credit('© Agency', true));
    expect(geographic.tilingScheme).toBeInstanceOf(engine.GeographicTilingScheme);
    // Each version is told the coordinate system under its own name, never left to the engine.
    expect(mercator).toMatchObject({ crs: 'EPSG:3857' });
    expect(mercator).not.toHaveProperty('srs');
    expect(geographic).toMatchObject({ srs: 'EPSG:4326' });
    expect(geographic).not.toHaveProperty('crs');
    // A z/x/y provider was built for neither.
    expect(engine.engineState.providers).toHaveLength(0);
    expect(engine.engineState.widgets[0].scene.imageryLayers.layers).toHaveLength(2);
    session.release();
  });

  it('asks a 1.3.0 service on the geographic tiling for EPSG:4326, as the flat map does, not CRS:84', async () => {
    const session = acquire();
    session.engine.addImageryLayer('base:4', {
      kind: 'wms',
      url: 'https://maps.example/wms',
      layers: 'topo',
      styles: '',
      format: 'image/png',
      version: '1.3.0',
      transparent: false,
      crs: 'EPSG:4326',
    });

    const [geographic] = engine.engineState.serviceProviders;
    expect(geographic.tilingScheme).toBeInstanceOf(engine.GeographicTilingScheme);
    expect(geographic).toMatchObject({ crs: 'EPSG:4326', parameters: { version: '1.3.0' } });
    session.release();
  });

  it('builds a WMTS provider with the matrix set and the service’s name for each level', async () => {
    const session = acquire();
    session.engine.addImageryLayer('base:3', {
      kind: 'wmts',
      url: 'https://tiles.example/wmts/{TileMatrix}/{TileRow}/{TileCol}.png',
      layer: 'topo',
      matrixSet: 'google3857',
      format: 'image/png',
      style: 'default',
      crs: 'EPSG:3857',
      matrixIds: ['0', '1', '2'],
    });

    const [wmts] = engine.engineState.serviceProviders;
    expect(wmts).toMatchObject({
      kind: 'wmts',
      url: 'https://tiles.example/wmts/{TileMatrix}/{TileRow}/{TileCol}.png',
      layer: 'topo',
      style: 'default',
      format: 'image/png',
      tileMatrixSetID: 'google3857',
      tileMatrixLabels: ['0', '1', '2'],
    });
    expect(wmts.tilingScheme).toBeInstanceOf(engine.WebMercatorTilingScheme);
    // No credit at all rather than an empty one, as for every kind.
    expect(wmts.credit).toBeUndefined();
    session.release();
  });

  it('stops asking a source for tiles past its last zoom, and hides it below its first', async () => {
    const session = acquire();
    session.engine.addImageryLayer('base:1', {
      urlTemplate: 'https://a/{z}/{x}/{y}',
      minimumLevel: 0,
      maximumLevel: 17,
    });
    session.engine.addImageryLayer('overlay:2', {
      urlTemplate: 'https://b/{z}/{x}/{y}',
      minimumLevel: 10,
      maximumLevel: 16,
    });

    expect(engine.engineState.providers.map((p) => p.maximumLevel)).toEqual([17, 16]);
    const [base, overlay] = engine.engineState.widgets[0].scene.imageryLayers.layers;
    // From the start means no lower bound at all, not a bound at the first level.
    expect(base.options.minimumTerrainLevel).toBeUndefined();
    // The ground's levels start one step coarser than the imagery's.
    expect(overlay.options.minimumTerrainLevel).toBe(9);
  });

  it('asks for no tile outside the ground a source says it covers', async () => {
    const session = acquire();
    session.engine.addImageryLayer('pack', { urlTemplate: 'https://a/{z}/{x}/{y}', bounds: [10, 20, 11, 21] });
    session.engine.addImageryLayer('world', { urlTemplate: 'https://b/{z}/{x}/{y}' });

    const [pack, world] = engine.engineState.providers;
    expect(pack.rectangle).toEqual({ west: 10, south: 20, east: 11, north: 21 });
    // Left out altogether rather than handed over empty: the engine then covers its whole tiling.
    expect(world).not.toHaveProperty('rectangle');

    session.engine.replaceImageryLayer('world', { urlTemplate: 'https://c/{z}/{x}/{y}', bounds: [1, 2, 3, 4] });
    expect(engine.engineState.providers.at(-1)!.rectangle).toEqual({ west: 1, south: 2, east: 3, north: 4 });
  });

  it('adds, lists and removes layers by the id the caller chose', async () => {
    const session = acquire();

    session.engine.addImageryLayer('base:1', { urlTemplate: 'https://a/{z}/{x}/{y}' });
    session.engine.addImageryLayer('base:2', { urlTemplate: 'https://b/{z}/{x}/{y}' });

    expect(session.engine.getImageryLayerIds()).toEqual(['base:1', 'base:2']);
    expect(session.engine.hasImageryLayer('base:1')).toBe(true);

    session.engine.removeImageryLayer('base:1');
    expect(session.engine.getImageryLayerIds()).toEqual(['base:2']);
    expect(engine.engineState.widgets[0].scene.imageryLayers.layers).toHaveLength(1);
    session.release();
  });

  it('ignores an id that is already in the scene', async () => {
    const session = acquire();

    session.engine.addImageryLayer('base:1', { urlTemplate: 'https://a/{z}/{x}/{y}' });
    session.engine.addImageryLayer('base:1', { urlTemplate: 'https://other/{z}/{x}/{y}' });

    expect(engine.engineState.widgets[0].scene.imageryLayers.layers).toHaveLength(1);
    expect(engine.engineState.providers).toHaveLength(1);
    session.release();
  });

  it('applies visibility and opacity to the layer they name', async () => {
    const session = acquire();

    session.engine.addImageryLayer('base:1', {
      urlTemplate: 'https://a/{z}/{x}/{y}',
      visible: false,
    });
    session.engine.addImageryLayer('base:2', { urlTemplate: 'https://b/{z}/{x}/{y}' });

    session.engine.setImageryLayerVisible('base:1', true);
    session.engine.setImageryLayerOpacity('base:2', 0.25);

    const [first, second] = engine.engineState.widgets[0].scene.imageryLayers.layers;
    expect(first.show).toBe(true);
    expect(second.alpha).toBe(0.25);
    session.release();
  });

  it('does nothing for an id the scene does not have', async () => {
    const session = acquire();

    expect(() => {
      session.engine.setImageryLayerVisible('missing', true);
      session.engine.setImageryLayerOpacity('missing', 0.5);
      session.engine.removeImageryLayer('missing');
    }).not.toThrow();
    session.release();
  });
});

describe('tiles the application draws itself', () => {
  /** A source standing in for a GeoTIFF or a vector style: it says what it covers and counts what it was asked. */
  function tileSource(info: Promise<{ bounds?: [number, number, number, number]; maximumLevel: number; tileSize: number }>) {
    const asked: [number, number, number][] = [];
    let destroyed = 0;
    let opened = 0;
    const tile = {} as HTMLCanvasElement;
    return {
      asked,
      tile,
      destroyed: () => destroyed,
      opened: () => opened,
      source: {
        open: () => {
          opened += 1;
          return info;
        },
        renderTile: (x: number, y: number, level: number) => {
          asked.push([x, y, level]);
          return Promise.resolve(tile);
        },
        destroy: () => {
          destroyed += 1;
        },
      },
    };
  }

  it('drapes a source once it has opened, on the web-mercator tiling, over the ground it covers', async () => {
    const session = acquire();
    const drawn = tileSource(Promise.resolve({ bounds: [24, 45, 26, 46], maximumLevel: 13, tileSize: 256 }));
    session.engine.addImageryLayer('base:9', {
      kind: 'rendered',
      source: drawn.source,
      attribution: '© Agency',
      visible: false,
      minimumLevel: 6,
    });

    const [layer] = engine.engineState.widgets[0].scene.imageryLayers.layers;
    // In the stack at once, in its place, before the source has said anything — and not opened
    // while hidden: every basemap is added up front, and nobody chose this one yet.
    expect(layer.show).toBe(false);
    expect(layer.options.minimumTerrainLevel).toBe(5);
    await Promise.resolve();
    expect(drawn.opened()).toBe(0);
    session.engine.setImageryLayerVisible('base:9', true);
    session.engine.setImageryLayerVisible('base:9', false);
    session.engine.setImageryLayerVisible('base:9', true);
    await layer.providerSettled;
    expect(drawn.opened()).toBe(1);
    const provider = layer.provider as FakeRenderedProvider;
    expect(provider.tilingScheme).toBeInstanceOf(engine.WebMercatorTilingScheme);
    expect(provider.rectangle).toEqual({ west: 24, south: 45, east: 26, north: 46 });
    expect(provider.maximumLevel).toBe(13);
    expect(provider.tileWidth).toBe(256);
    expect(provider.hasAlphaChannel).toBe(true);
    expect(provider.credit).toEqual(new engine.Credit('© Agency', true));
    // The engine's request reaches the source unchanged.
    await expect(provider.requestImage(4, 5, 6)).resolves.toBe(drawn.tile);
    expect(drawn.asked).toEqual([[4, 5, 6]]);
    // A picture of the scene names its credit like any other layer's.
    expect(session.engine.getVisibleCredits()).toEqual(['© Agency']);
    session.release();
  });

  it('keeps quiet in the console about a source that cannot open, which has said why itself', async () => {
    const session = acquire();
    const consoleError = vi.spyOn(console, 'error');
    const drawn = tileSource(Promise.reject(new Error('cog.unreadable')));
    session.engine.addImageryLayer('overlay:3', { kind: 'rendered', source: drawn.source });

    const [layer] = engine.engineState.widgets[0].scene.imageryLayers.layers;
    await layer.providerSettled;
    expect(layer.provider).toBeUndefined();
    expect(consoleError).not.toHaveBeenCalled();
    session.release();
  });

  it('retries a failed tile a couple of times, then settles for the parent', async () => {
    const session = acquire();
    session.engine.addImageryLayer('base:9', {
      kind: 'rendered',
      source: tileSource(Promise.resolve({ maximumLevel: 10, tileSize: 256 })).source,
    });
    const [layer] = engine.engineState.widgets[0].scene.imageryLayers.layers;
    await layer.providerSettled;
    const provider = layer.provider as FakeRenderedProvider;
    const failure = (timesRetried: number) => {
      const error = { timesRetried, retry: false };
      provider.errorEvent.raise(error);
      return error.retry;
    };
    expect([failure(1), failure(2), failure(3)]).toEqual([true, true, false]);
    session.release();
  });

  it('closes a source when its layer goes, and every source when the scene does', async () => {
    const session = acquire();
    const first = tileSource(Promise.resolve({ maximumLevel: 10, tileSize: 256 }));
    const second = tileSource(Promise.resolve({ maximumLevel: 10, tileSize: 256 }));
    session.engine.addImageryLayer('base:1', { kind: 'rendered', source: first.source });
    session.engine.addImageryLayer('base:2', { kind: 'rendered', source: second.source });

    session.engine.removeImageryLayer('base:1');
    expect(first.destroyed()).toBe(1);
    expect(second.destroyed()).toBe(0);

    session.engine.destroy();
    expect(second.destroyed()).toBe(1);
  });

  it('puts another source under the same id in the same place, keeping what the viewer set', async () => {
    const session = acquire();
    const drawn = tileSource(Promise.resolve({ maximumLevel: 10, tileSize: 256 }));
    session.engine.addImageryLayer('base:1', { urlTemplate: 'https://a/{z}/{x}/{y}' });
    session.engine.addImageryLayer('base:2', { kind: 'rendered', source: drawn.source });
    session.engine.addImageryLayer('overlay:3', { urlTemplate: 'https://c/{z}/{x}/{y}' });
    session.engine.setImageryLayerVisible('base:2', false);
    session.engine.setImageryLayerOpacity('base:2', 0.4);

    session.engine.replaceImageryLayer('base:2', { urlTemplate: 'https://stand-in/{z}/{x}/{y}', visible: true });

    expect(session.engine.getImageryLayerIds()).toEqual(['base:1', 'base:2', 'overlay:3']);
    const layers = engine.engineState.widgets[0].scene.imageryLayers.layers;
    expect(layers).toHaveLength(3);
    // Still under the overlay added after it, not on top of it.
    expect((layers[1].provider as UrlTemplateImageryProvider).options.url).toBe('https://stand-in/{z}/{x}/{y}');
    expect(layers[1].show).toBe(false);
    expect(layers[1].alpha).toBe(0.4);
    // The source it replaced was closed.
    expect(drawn.destroyed()).toBe(1);
    // And an id the scene does not have is left alone.
    expect(() => session.engine.replaceImageryLayer('missing', { urlTemplate: 'https://x/{z}/{x}/{y}' })).not.toThrow();
    expect(session.engine.getImageryLayerIds()).toHaveLength(3);
    session.release();
  });
});

describe('camera', () => {
  it('round-trips a camera state', async () => {
    const session = acquire();

    const state = { longitude: 22.5, latitude: 45.1, height: 1800, heading: 30, pitch: -45, roll: 0 };
    session.engine.setCamera(state);

    // Compared field by field: angles go out as radians and come back as degrees, so an exact
    // equality would be asserting the floating-point conversion rather than the round trip.
    const read = session.engine.getCamera();
    for (const key of Object.keys(state) as (keyof typeof state)[]) {
      expect(read[key]).toBeCloseTo(state[key], 9);
    }
    session.release();
  });

  it('reports a heading of a full turn as north', async () => {
    const session = acquire();
    const { camera } = engine.engineState.widgets[0].scene;

    // What the engine reports for a camera pointing straight down.
    camera.heading = 2 * Math.PI;

    // 360 and 0 are the same bearing, and a saved view comparing the two would see a change
    // where the camera never moved.
    expect(session.engine.getCamera().heading).toBe(0);
    session.release();
  });

  it('reports a level camera as level at a tilt, not as tipped right over', async () => {
    const session = acquire();

    // Placed level and tilted a little below the horizon — which is what each of the standard
    // compass views is. The engine measures roll from the camera's own axes and folds the answer
    // into a whole turn, so what it holds for this camera is a whole turn rather than nothing.
    session.engine.setCamera({
      longitude: 22.5, latitude: 45.1, height: 900, heading: 180, pitch: -10, roll: 0,
    });
    expect(engine.engineState.widgets[0].scene.camera.roll).toBeCloseTo(2 * Math.PI, 9);

    // Passed on raw, that value says the camera is upside down, and everything downstream that
    // asks whether a camera is level would answer no for every camera not pointing straight down.
    expect(session.engine.getCamera().roll).toBeCloseTo(0, 9);
    session.release();
  });

  it('animates only when asked to', async () => {
    const session = acquire();
    const { camera } = engine.engineState.widgets[0].scene;
    const before = camera.flightCount;

    session.engine.setCamera(
      { longitude: 1, latitude: 2, height: 3, heading: 0, pitch: -90, roll: 0 },
      { animate: true },
    );

    expect(camera.flightCount).toBe(before + 1);
    session.release();
  });

  it('reports back the map zoom it was flown to', async () => {
    const session = acquire();

    session.engine.flyToZoom(25.3, 45.7, 14);

    // The zoom a camera height was derived from is the zoom read back out of it, which is what
    // lets a 3D view ask the map endpoints for the same representation the 2D map would get.
    expect(session.engine.getPseudoZoom()).toBeCloseTo(14, 6);
    session.release();
  });

  it('measures zoom from the ground being looked at, not from sea level', async () => {
    const session = acquire();

    session.engine.flyToZoom(25.3, 45.7, 14);
    const overSeaLevel = session.engine.getPseudoZoom();

    // The same camera with a mountain under it sees less ground, so it is a closer zoom.
    engine.engineState.widgets[0].scene.globe.terrainHeight = 1500;
    expect(session.engine.getPseudoZoom()).toBeGreaterThan(overSeaLevel);
    session.release();
  });

  it('does not believe a ground height the earth does not have', async () => {
    const session = acquire();

    session.engine.flyToZoom(25.3, 45.7, 14);
    const overSeaLevel = session.engine.getPseudoZoom();

    // The globe answers about the ground from whatever surface tile it is holding, and just after
    // the camera arrives somewhere new that is a coarse one whose flat mesh runs tens of kilometres
    // under the curve it stands for. Believed, it makes a camera nine hundred metres over a cave
    // report a zoom thirty-seven kilometres up — a wide-area request, answered with counts instead
    // of names, that nothing afterwards corrects because nothing afterwards moves the camera.
    engine.engineState.widgets[0].scene.globe.terrainHeight = -35_966;
    expect(session.engine.getPseudoZoom()).toBeCloseTo(overSeaLevel, 6);

    // A height the earth does have is still honoured, in both directions.
    engine.engineState.widgets[0].scene.globe.terrainHeight = -400;
    expect(session.engine.getPseudoZoom()).toBeLessThan(overSeaLevel);
    session.release();
  });

  it('says how high to be for a map zoom, which is the inverse of the zoom it reports', async () => {
    const session = acquire();

    const height = session.engine.cameraHeightForZoom(14, 45.7);
    session.engine.setCamera({
      longitude: 25.3,
      latitude: 45.7,
      height,
      heading: 0,
      pitch: -90,
      roll: 0,
    });

    expect(session.engine.getPseudoZoom()).toBeCloseTo(14, 6);
    session.release();
  });

  it('reports the ground the middle of the screen is showing', async () => {
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];
    scene.pickedPosition = { longitudeDegrees: 25.44, latitudeDegrees: 45.53, height: 800 };

    // What a preset turns around and what a saved view is really about: a view is remembered as a
    // place seen from a direction, and only the place survives being reopened in a different
    // window shape.
    const target = session.engine.getCameraTarget()!;
    expect(target.longitude).toBeCloseTo(25.44, 9);
    expect(target.latitude).toBeCloseTo(45.53, 9);
    expect(target.height).toBeCloseTo(800, 6);
    session.release();
  });

  it('has no target when the middle of the screen is sky', async () => {
    const session = acquire();
    engine.engineState.widgets[0].scene.pickedPosition = undefined;

    expect(session.engine.getCameraTarget()).toBeUndefined();
    session.release();
  });

  it('frames a bounding box, and falls back to a close-up for a single point', async () => {
    const session = acquire();
    const { camera } = engine.engineState.widgets[0].scene;

    session.engine.fitBounds([22, 45, 23, 46]);
    expect(camera.framed).toEqual([{ west: 22, south: 45, east: 23, north: 46 }]);

    session.engine.fitBounds([22.5, 45.5, 22.5, 45.5]);
    // A point has no rectangle to frame; the camera goes to a fixed close-up over it instead.
    expect(camera.framed).toHaveLength(1);
    expect(camera.positionWC.longitudeDegrees).toBeCloseTo(22.5, 6);
    expect(session.engine.getPseudoZoom()).toBeCloseTo(17, 6);
    session.release();
  });

  it('frames a box that is flat in one axis instead of collapsing it to a point', async () => {
    const session = acquire();
    const { camera } = engine.engineState.widgets[0].scene;

    // Two entrances on the same meridian: no longitude width at all, but 55 km north to south.
    // Treating that as a point would put the camera a few hundred metres up over the midpoint
    // and leave all but half a kilometre of the extent off screen.
    session.engine.fitBounds([25, 45, 25, 45.5]);
    expect(camera.framed).toEqual([{ west: 25, south: 45, east: 25, north: 45.5 }]);

    // And the same the other way round: a survey line running due east.
    session.engine.fitBounds([25, 45, 25.5, 45]);
    expect(camera.framed).toEqual([
      { west: 25, south: 45, east: 25, north: 45.5 },
      { west: 25, south: 45, east: 25.5, north: 45 },
    ]);
    session.release();
  });
});

describe('placing the camera over raised ground', () => {
  // Every placement test above runs over the bare ellipsoid, where "height above the ground" and
  // "height above the ellipsoid" are the same number. With an elevation model drawn they are not:
  // a zoom asked for over an entrance at 1,100 m is a height above THAT ground, and handed to the
  // engine as an ellipsoid height it stands the camera inside the hill.
  const GROUND = 1100;

  it('stands a zoom-to above the ground under the point, at the zoom asked for', async () => {
    const session = acquire();
    engine.engineState.widgets[0].scene.globe.terrainHeight = GROUND;

    session.engine.flyToZoom(22.7, 46.5, 17);

    expect(session.engine.getCamera().height).toBeGreaterThan(GROUND);
    expect(session.engine.getPseudoZoom()).toBeCloseTo(17, 6);
    session.release();
  });

  it('stands the close-up of a single point above the ground', async () => {
    const session = acquire();
    engine.engineState.widgets[0].scene.globe.terrainHeight = GROUND;

    session.engine.fitBounds([22.7, 46.5, 22.7, 46.5]);

    expect(session.engine.getCamera().height).toBeGreaterThan(GROUND);
    expect(session.engine.getPseudoZoom()).toBeCloseTo(17, 6);
    session.release();
  });

  it('stands the framing of a small box above the ground, as high over it as over the ellipsoid', async () => {
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];

    // The engine frames a rectangle from the ellipsoid; a few hundred metres of box over a
    // kilometre of hill is the case that ends underground.
    session.engine.fitBounds([22.7, 46.5, 22.703, 46.502]);
    const overEllipsoid = session.engine.getCamera().height;
    scene.globe.terrainHeight = GROUND;
    session.engine.fitBounds([22.7, 46.5, 22.703, 46.502]);

    expect(overEllipsoid).toBeLessThan(GROUND);
    expect(session.engine.getCamera().height).toBeCloseTo(overEllipsoid + GROUND, 3);
    expect(scene.camera.framed).toHaveLength(2);
    session.release();
  });

  it('lifts a framed camera again when the ground arrives after it did', async () => {
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];

    // Just after arriving, the globe answers from a coarse tile; the real ground under the point
    // comes in with the finer tiles, and only then is "above the ground" known.
    session.engine.flyToZoom(22.7, 46.5, 17);
    const overEllipsoid = session.engine.getCamera().height;
    scene.globe.terrainHeight = GROUND;
    scene.globe.tileLoadProgressEvent.raise(0);

    expect(session.engine.getCamera().height).toBeCloseTo(overEllipsoid + GROUND, 3);
    expect(session.engine.getPseudoZoom()).toBeCloseTo(17, 6);
    session.release();
  });

  it('leaves the camera alone when the ground arrives after the viewer moved it', async () => {
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];

    session.engine.flyToZoom(22.7, 46.5, 17);
    const moved = { longitude: 22.8, latitude: 46.4, height: 5000, heading: 0, pitch: -90, roll: 0 };
    session.engine.setCamera(moved);
    scene.globe.terrainHeight = GROUND;
    scene.globe.tileLoadProgressEvent.raise(0);

    expect(session.engine.getCamera().height).toBeCloseTo(5000, 6);
    session.release();
  });

  it('still measures a camera that has gone below the ground, so loaders and the map keep following', async () => {
    const session = acquire();
    engine.engineState.widgets[0].scene.globe.terrainHeight = GROUND;

    // Going under the surface is what this view is for: the camera is three hundred metres into
    // the hill, among the passages. A zoom of NaN there stops every loader and the coupled map.
    session.engine.setCamera({
      longitude: 22.7,
      latitude: 46.5,
      height: GROUND - 300,
      heading: 0,
      pitch: -90,
      roll: 0,
    });

    expect(Number.isFinite(session.engine.getPseudoZoom())).toBe(true);
    expect(session.engine.getPseudoZoom()).toBeGreaterThan(14);
    const bounds = session.engine.getVisibleBounds();
    expect(bounds).toBeDefined();
    const [west, south, east, north] = bounds!;
    expect(west).toBeLessThan(22.7);
    expect(east).toBeGreaterThan(22.7);
    expect(south).toBeLessThan(46.5);
    expect(north).toBeGreaterThan(46.5);
    session.release();
  });
});

describe('coordinates', () => {
  it('puts what the camera is over in the middle, and moves it when the camera moves', async () => {
    const session = acquire();
    const { longitude, latitude, height } = session.engine.getCamera();

    const middle = session.engine.positionToScreen({ longitude, latitude, height: 0 })!;
    expect(middle.x).toBeCloseTo(600, 6);
    expect(middle.y).toBeCloseTo(400, 6);

    // East is to the right and level with it, on a camera looking straight down and facing north.
    const east = session.engine.positionToScreen({ longitude: longitude + 0.01, latitude, height: 0 })!;
    expect(east.x).toBeGreaterThan(middle.x);
    expect(east.y).toBeCloseTo(middle.y, 6);

    // North is UP the screen. That is the axis flip the engine applies as its very last step, and
    // it is what anything placed from this would otherwise ship upside down.
    const north = session.engine.positionToScreen({ longitude, latitude: latitude + 0.01, height: 0 })!;
    expect(north.y).toBeLessThan(middle.y);

    // The same place seen from somewhere else is somewhere else on the screen. Without this a
    // label pinned to a cave would sit where it was first drawn while the viewer flew away.
    session.engine.setCamera({
      longitude: longitude + 0.02,
      latitude,
      height,
      heading: 0,
      pitch: -90,
      roll: 0,
    });
    expect(session.engine.positionToScreen({ longitude, latitude, height: 0 })!.x).toBeLessThan(
      middle.x,
    );
    session.release();
  });

  it('places a position underground, which is where this application looks', async () => {
    const session = acquire();
    const { longitude, latitude } = session.engine.getCamera();

    // Not a formality. Everything this view exists to show is below the surface, so a projection
    // that treated "below the ellipsoid" as unanswerable would make every cave label unplaceable
    // while every test of one still passed.
    expect(session.engine.positionToScreen({ longitude, latitude, height: -800 })).toBeDefined();
    session.release();
  });

  it('reports nothing for a position behind the camera', async () => {
    const session = acquire();
    const camera = session.engine.getCamera();

    expect(
      session.engine.positionToScreen({
        longitude: camera.longitude,
        latitude: camera.latitude,
        height: camera.height + 1000,
      }),
    ).toBeUndefined();
    session.release();
  });

  it('reports nothing for a position behind the camera without perspective either', async () => {
    const session = acquire();
    const camera = session.engine.getCamera();
    session.engine.setProjection('orthographic');

    // A box frustum places a point from where it is sideways and from nothing else, so the library
    // answers with an ordinary-looking pixel — usually the middle of the view — for something that
    // is behind the viewer and drawn nowhere at all. Under perspective the same question is
    // answered with nothing, and the rest of this application is written against that answer, so
    // the two projections have to agree: otherwise taking the perspective out of the view and
    // descending past a cave leaves its name pinned in the middle of an empty screen.
    expect(
      session.engine.positionToScreen({
        longitude: camera.longitude,
        latitude: camera.latitude,
        height: camera.height + 1000,
      }),
    ).toBeUndefined();

    // And it still answers for what is in front of the camera, which is the whole of the view.
    expect(
      session.engine.positionToScreen({
        longitude: camera.longitude,
        latitude: camera.latitude,
        height: 0,
      }),
    ).toBeDefined();
    session.release();
  });

  it('answers with a pixel off the surface, not with nothing, for a position out of view', async () => {
    const session = acquire();
    const camera = session.engine.getCamera();

    // The engine tests no bounds. That is why the contract says so and why chrome placing itself
    // from this has to check for itself; a test expecting undefined here would enshrine a promise
    // the library does not make.
    const far = session.engine.positionToScreen({
      longitude: camera.longitude + 20,
      latitude: camera.latitude,
      height: 0,
    });
    expect(far).toBeDefined();
    expect(far!.x).toBeGreaterThan(1200);
    session.release();
  });

  it('answers nothing rather than failing once the scene has been torn down', async () => {
    const session = acquire();
    const scene = session.engine;
    session.release();

    // Chrome pinned to the globe asks on every drawn frame and again on every resize, and a resize
    // arriving between the scene's teardown and the observer's is ordinary rather than exotic. A
    // destroyed widget has no scene at all, so without the guard this fails inside the library.
    expect(() => scene.positionToScreen({ longitude: 25, latitude: 45, height: 0 })).not.toThrow();
    expect(scene.positionToScreen({ longitude: 25, latitude: 45, height: 0 })).toBeUndefined();
  });

  it('converts a screen pixel to the ground under it', async () => {
    const session = acquire();
    engine.engineState.widgets[0].scene.pickedPosition = {
      longitudeDegrees: 25,
      latitudeDegrees: 45,
      height: 900,
    };

    expect(session.engine.screenToPosition({ x: 100, y: 200 })).toEqual({
      longitude: 25,
      latitude: 45,
      height: 900,
    });
    session.release();
  });

  it('reports nothing for a pixel pointing at the sky', async () => {
    const session = acquire();

    expect(session.engine.screenToPosition({ x: 100, y: 200 })).toBeUndefined();
    session.release();
  });
});

describe('how much the ground asks of the machine', () => {
  const globe = () => engine.engineState.widgets.at(-1)!.scene.globe;
  const detail = () => [globe().maximumScreenSpaceError, globe().tileCacheSize];

  it('is left at the engine defaults until a host asks for something else', () => {
    acquire();
    expect(detail()).toEqual([2, 100]);
  });

  it('takes a coarser ground and a smaller cache, and asks for the frame that shows it', () => {
    const { engine: scene3d } = acquire();
    const { scene } = engine.engineState.widgets.at(-1)!;
    const before = scene.renderRequests;

    scene3d.setGroundDetail({ maximumScreenSpaceError: 4, tileCacheSize: 20 });

    expect(detail()).toEqual([4, 20]);
    expect(scene.renderRequests).toBeGreaterThan(before);
  });

  it('puts what a call leaves out, or gives no usable number for, back to the scene’s own', () => {
    const { engine: scene3d } = acquire();
    scene3d.setGroundDetail({ maximumScreenSpaceError: 4, tileCacheSize: 0 });
    expect(detail()).toEqual([4, 0]);

    scene3d.setGroundDetail({ tileCacheSize: 30 });
    expect(detail()).toEqual([2, 30]);

    // An error of nothing would have the engine refine the ground without end.
    scene3d.setGroundDetail({ maximumScreenSpaceError: 0, tileCacheSize: -1 });
    expect(detail()).toEqual([2, 100]);
    scene3d.setGroundDetail({ maximumScreenSpaceError: NaN, tileCacheSize: Infinity });
    expect(detail()).toEqual([2, 100]);

    scene3d.setGroundDetail({ maximumScreenSpaceError: 8, tileCacheSize: 5 });
    scene3d.setGroundDetail(undefined);
    expect(detail()).toEqual([2, 100]);
  });

  it('is ignored once the scene is gone', () => {
    const session = acquire();
    session.release();
    expect(() => session.engine.setGroundDetail({ tileCacheSize: 20 })).not.toThrow();
  });
});

describe('what lights the models', () => {
  const scene = () => engine.engineState.widgets.at(-1)!.scene;

  it('is the sun until a host asks for the light at the eye, and the same sun again after', () => {
    const { engine: scene3d } = acquire();
    const sun = scene().light;
    const before = scene().renderRequests;

    scene3d.setLight('camera');
    expect(scene().light).not.toBe(sun);
    // As strong as the sun it replaces, not the half of it that kind of light starts at.
    expect(scene().light).toMatchObject({ intensity: 2 });
    expect(scene().renderRequests).toBeGreaterThan(before);

    scene3d.setLight('sun');
    expect(scene().light).toBe(sun);
  });

  it('faces where the viewer looks on every frame drawn', () => {
    const { engine: scene3d } = acquire();
    scene3d.setLight('camera');
    Object.defineProperty(scene().camera, 'directionWC', { value: { x: 0, y: 0.6, z: 0.8 } });
    scene().render();
    expect(scene().light).toMatchObject({ direction: { x: 0, y: 0.6, z: 0.8 } });
  });

  it('is ignored once the scene is gone', () => {
    const session = acquire();
    session.release();
    expect(() => session.engine.setLight('camera')).not.toThrow();
  });
});

describe('which graphics the scene got', () => {
  it('names the WebGL version and the card', () => {
    expect(acquire().engine.getGraphics()).toEqual({ webglVersion: 2, renderer: 'Invented card 9000' });
  });

  it('says so when the browser gave the older WebGL, and takes the plain name where it is all there is', () => {
    engine.engineState.webgl2 = false;
    engine.engineState.graphics.unmasked = undefined;
    expect(acquire().engine.getGraphics()).toEqual({ webglVersion: 1, renderer: 'Invented renderer' });
  });

  it('keeps an answer it gave, because a lost context or a closed scene can no longer be asked', () => {
    const session = acquire();
    const answer = session.engine.getGraphics();
    engine.engineState.graphics.lost = true;
    expect(session.engine.getGraphics()).toEqual(answer);
    session.release();
    expect(session.engine.getGraphics()).toEqual(answer);
  });

  it('answers nothing rather than a made-up name when it was never asked in time', () => {
    const session = acquire();
    engine.engineState.graphics.lost = true;
    expect(session.engine.getGraphics()).toBeUndefined();
    session.release();
    expect(session.engine.getGraphics()).toBeUndefined();
  });
});

describe('render errors', () => {
  it('hands a lost graphics context to its subscribers, and stops on unsubscribe', async () => {
    const session = acquire();
    const seen: string[] = [];
    const unsubscribe = session.engine.subscribeRenderError((message) => seen.push(message));
    const { scene } = engine.engineState.widgets[0];

    // Raised exactly the way the engine raises it: the scene first, then the failure. A listener
    // that took only one argument would bind the scene and report "[object Object]" instead of
    // the diagnostic — which is the whole reason this path exists.
    scene.renderError.raise(scene, new Error('context lost'));
    expect(seen).toEqual(['context lost']);

    unsubscribe();
    scene.renderError.raise(scene, new Error('again'));
    expect(seen).toEqual(['context lost']);
    session.release();
  });

  it('stops listening to the engine once the scene is gone', async () => {
    const session = acquire();
    session.engine.subscribeRenderError(() => {});
    const { renderError } = engine.engineState.widgets[0].scene;

    session.release();

    expect(renderError.listeners.size).toBe(0);
  });

  it('draws a frame when asked, because it draws none on its own', async () => {
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];
    const before = scene.renderRequests;

    session.engine.requestRender();

    expect(scene.renderRequests).toBe(before + 1);
    session.release();
  });
});

describe('the box a loader should ask about', () => {
  it('is centred on the ground the middle of the screen is showing', async () => {
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];
    // The camera is at the default opening view; the ground under the screen centre is not.
    scene.pickedPosition = { longitudeDegrees: 22.7, latitudeDegrees: 46.5, height: 1100 };

    const [west, south, east, north] = session.engine.getVisibleBounds()!;

    expect((west + east) / 2).toBeCloseTo(22.7, 6);
    expect((south + north) / 2).toBeCloseTo(46.5, 6);
    session.release();
  });

  it('looks down the screen for the ground when the middle of it is sky', async () => {
    // The ordinary case, not an exotic one: the scene's own cardinal presets pitch the camera ten
    // degrees below horizontal, so the centre ray leaves over the horizon and everything the
    // viewer is looking at is in the lower half of the screen.
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];
    session.engine.setCamera({
      longitude: 25.3,
      latitude: 45.7,
      height: 4000,
      heading: 0,
      pitch: -10,
      roll: 0,
    });
    // A screen with a horizon across it: sky above the middle, and ground below it running from
    // far away just under the horizon to near the camera at the bottom edge. The height is read
    // off the widget's own canvas rather than assumed — an assumed one that disagrees with it puts
    // the fake horizon in the wrong place, and then the centre ray hits ground, the fallback never
    // runs, and this test passes whether or not the code under it works.
    const { clientHeight: screenHeight } = engine.engineState.widgets[0].canvas;
    scene.pickedPositionAt = (_x, y) =>
      y <= screenHeight / 2
        ? undefined
        : {
            longitudeDegrees: 25.3,
            latitudeDegrees: 46.0 - (0.2 * (y - screenHeight / 2)) / (screenHeight / 2),
            height: 900,
          };

    const [west, south, east, north] = session.engine.getVisibleBounds()!;

    // Ahead of the camera — which sits at 45.7 — rather than on top of it. Before this, the box
    // was centred on the camera's own ground: real, but behind the viewer, so the terrain on
    // screen was never asked for however much of it was showing.
    expect((south + north) / 2).toBeGreaterThan(45.75);
    expect((west + east) / 2).toBeCloseTo(25.3, 6);
    session.release();
  });

  it('falls back to the ground beneath the camera when there is no ground on screen at all', async () => {
    const session = acquire();
    session.engine.setCamera({
      longitude: 25.3,
      latitude: 45.7,
      height: 4000,
      heading: 0,
      pitch: -90,
      roll: 0,
    });

    const [west, south, east, north] = session.engine.getVisibleBounds()!;

    expect((west + east) / 2).toBeCloseTo(25.3, 6);
    expect((south + north) / 2).toBeCloseTo(45.7, 6);
    session.release();
  });

  it('is worked out once per camera rest however many loaders ask for it', async () => {
    // Every loader asks for the box when the camera settles, and each answer reads the depth of
    // the picture — up to a column of reads when the middle of the screen is sky, synchronous on
    // the main thread under software drawing. Asked again for the same camera and the same
    // picture, the answer cannot have changed.
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];
    session.engine.setCamera({ longitude: 25.3, latitude: 45.7, height: 4000, heading: 0, pitch: -10, roll: 0 });
    let reads = 0;
    const screenHeight = engine.engineState.widgets[0].canvas.clientHeight;
    scene.pickedPositionAt = (_x, y) => {
      reads += 1;
      return y <= screenHeight / 2 ? undefined : { longitudeDegrees: 25.3, latitudeDegrees: 45.9, height: 900 };
    };

    const first = session.engine.getVisibleBounds();
    const afterFirst = reads;
    for (let consumer = 0; consumer < 5; consumer += 1) {
      expect(session.engine.getVisibleBounds()).toEqual(first);
    }
    expect(afterFirst).toBeGreaterThan(0);
    expect(reads).toBe(afterFirst);

    // A camera that moved, or a frame drawn since — tiles arriving change the depth under the
    // same camera — is worked out afresh.
    session.engine.setCamera({ longitude: 25.4, latitude: 45.7, height: 4000, heading: 0, pitch: -10, roll: 0 });
    session.engine.getVisibleBounds();
    expect(reads).toBeGreaterThan(afterFirst);
    const afterMove = reads;
    scene.render();
    session.engine.getVisibleBounds();
    expect(reads).toBeGreaterThan(afterMove);
    session.release();
  });

  it('shrinks as the camera comes down, so a close view asks about a cave and not a county', async () => {
    const session = acquire();

    session.engine.flyToZoom(8, 45.7, 8);
    const wide = session.engine.getVisibleBounds()!;
    session.engine.flyToZoom(8, 45.7, 18);
    const close = session.engine.getVisibleBounds()!;

    expect(close[2] - close[0]).toBeLessThan((wide[2] - wide[0]) / 100);
    session.release();
  });
});

describe('being told the camera moved', () => {
  it('reports the camera coming to rest, which is when data is refetched', async () => {
    const session = acquire();
    const { camera } = engine.engineState.widgets[0].scene;
    let settled = 0;

    const unsubscribe = session.engine.onViewChanged(() => {
      settled += 1;
    });
    camera.moveEnd.raise();

    expect(settled).toBe(1);
    unsubscribe();
    camera.moveEnd.raise();
    expect(settled).toBe(1);
    session.release();
  });

  it('stops listening once the scene is gone', async () => {
    const session = acquire();
    session.engine.onViewChanged(() => {});
    const { camera } = engine.engineState.widgets[0].scene;

    session.release();

    expect(camera.moveEnd.listeners.size).toBe(0);
  });
});

describe('being told a frame is about to be drawn', () => {
  it('reports every drawn frame, and stops when the listener goes', async () => {
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];
    let frames = 0;

    const unsubscribe = session.engine.onBeforeRender(() => {
      frames += 1;
    });
    scene.render();
    scene.render();
    expect(frames).toBe(2);

    unsubscribe();
    scene.render();
    expect(frames).toBe(2);
    session.release();
  });

  it('costs nothing while nothing is being drawn', async () => {
    const session = acquire();
    let frames = 0;

    session.engine.onBeforeRender(() => {
      frames += 1;
    });

    // The whole reason chrome pinned to the globe hangs off this event rather than off an
    // animation-frame loop of its own: an idle scene draws nothing, so an idle scene costs the
    // chrome nothing. A loop would run at the display's refresh rate for ever and undo the one
    // property that makes this view affordable on a phone.
    expect(frames).toBe(0);
    session.release();
  });

  it('asks the scene for no extra frames of its own', async () => {
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];
    session.engine.onBeforeRender(() => {});
    const before = scene.renderRequests;

    scene.render();
    scene.render();

    // A listener that requested a redraw from inside a redraw would keep the scene drawing for
    // ever, which is the failure this whole arrangement exists to avoid and which looks identical
    // on screen to it working.
    expect(scene.renderRequests).toBe(before);
    session.release();
  });

  it('lets go of its listeners when the scene is torn down', async () => {
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];
    let frames = 0;
    session.engine.onBeforeRender(() => {
      frames += 1;
    });

    session.release();

    expect(scene.preRender.listeners.size).toBe(0);
    expect(frames).toBe(0);
  });
});

describe('vector sources', () => {
  function polylines(session: Scene3DSession) {
    return session.engine.createPolylineSource('centerlines');
  }

  it('draws lines straight between the positions it was given', async () => {
    const session = acquire();
    const source = polylines(session);
    const { primitives } = engine.engineState.widgets[0].scene;

    source.replace([
      {
        positions: [
          { longitude: 25.44, latitude: 45.53, height: 700 },
          { longitude: 25.441, latitude: 45.53, height: 690 },
        ],
        widthPixels: 2,
        color: '#7a1f1f',
        id: { kind: 'centerline' },
      },
    ]);

    const collection = primitives.items[0] as InstanceType<typeof engine.PolylineCollection>;
    expect(collection.polylines).toHaveLength(1);
    expect(collection.polylines[0].positions).toEqual([
      { longitudeDegrees: 25.44, latitudeDegrees: 45.53, height: 700 },
      { longitudeDegrees: 25.441, latitudeDegrees: 45.53, height: 690 },
    ]);
    expect(collection.polylines[0].width).toBe(2);
    session.release();
  });

  it('gives each line its own material, because clearing the batch destroys them', async () => {
    // A single material shared between lines is destroyed once per line when the batch is
    // cleared, and every line after the first fails on an object that is already gone.
    const session = acquire();
    const source = polylines(session);
    const { primitives } = engine.engineState.widgets[0].scene;
    const line = (id: string) => ({
      positions: [
        { longitude: 25, latitude: 45, height: 0 },
        { longitude: 25.1, latitude: 45, height: 0 },
      ],
      widthPixels: 2,
      color: '#7a1f1f',
      id,
    });

    source.replace([line('a'), line('b')]);

    const collection = primitives.items[0] as InstanceType<typeof engine.PolylineCollection>;
    expect(collection.polylines[0].material).not.toBe(collection.polylines[1].material);
    session.release();
  });

  it('keeps markers hittable whatever the ground in front of them is doing', async () => {
    const session = acquire();
    const source = session.engine.createMarkerSource('entrances');
    const { primitives } = engine.engineState.widgets[0].scene;

    source.replace([
      {
        position: { longitude: 25.44, latitude: 45.53, height: 0 },
        clampToGround: true,
        image: 'data:image/svg+xml;utf8,<svg/>',
        id: { kind: 'entrance' },
      },
    ]);

    const collection = primitives.items[0] as InstanceType<typeof engine.BillboardCollection>;
    // Without this a marker standing in a valley is drawn and cannot be clicked, which reads as
    // an unresponsive map rather than as a depth problem.
    expect(collection.billboards[0].disableDepthTestDistance).toBe(Number.POSITIVE_INFINITY);
    expect(collection.billboards[0].heightReference).toBe(engine.HeightReference.CLAMP_TO_GROUND);
    session.release();
  });

  it('asks for a frame on every change, because nothing else will', async () => {
    // This is the failure the whole arrangement exists to prevent: a batch added without a redraw
    // request appears only when the camera happens to move, which looks exactly like data that
    // never arrived.
    const session = acquire();
    const source = polylines(session);
    const { scene } = engine.engineState.widgets[0];
    const item = {
      positions: [
        { longitude: 25, latitude: 45, height: 0 },
        { longitude: 25.1, latitude: 45, height: 0 },
      ],
      widthPixels: 2,
      color: '#7a1f1f',
      id: 'a',
    };

    for (const change of [
      () => source.replace([item]),
      () => source.setOpacity(0.4),
      () => source.clear(),
      () => source.setVisible(false),
      () => source.remove(),
    ]) {
      const before = scene.renderRequests;
      change();
      expect(scene.renderRequests).toBe(before + 1);
    }
    session.release();
  });

  it('replaces the whole batch rather than merging into it', async () => {
    const session = acquire();
    const source = polylines(session);
    const { primitives } = engine.engineState.widgets[0].scene;
    const line = (id: string) => ({
      positions: [
        { longitude: 25, latitude: 45, height: 0 },
        { longitude: 25.1, latitude: 45, height: 0 },
      ],
      widthPixels: 2,
      color: '#7a1f1f',
      id,
    });

    source.replace([line('a'), line('b')]);
    source.replace([line('c')]);

    const collection = primitives.items[0] as InstanceType<typeof engine.PolylineCollection>;
    expect(collection.polylines.map((p) => p.id)).toEqual(['c']);
    session.release();
  });

  it('takes the batch out of the scene when it is removed, and ignores later use', async () => {
    const session = acquire();
    const source = polylines(session);
    const { primitives } = engine.engineState.widgets[0].scene;

    source.remove();

    expect(primitives.items).toHaveLength(0);
    // A handle that outlives its batch must go quiet rather than reach into a destroyed scene.
    expect(() => source.replace([])).not.toThrow();
    expect(() => source.remove()).not.toThrow();
    session.release();
  });

  it('replaces a batch built twice under one id, so nothing is left drawing unowned', async () => {
    const session = acquire();
    const { primitives } = engine.engineState.widgets[0].scene;

    polylines(session);
    polylines(session);

    expect(primitives.items).toHaveLength(1);
    session.release();
  });

  it('goes quiet once the scene it belongs to is destroyed', async () => {
    const session = acquire();
    const source = polylines(session);

    session.release();

    expect(() => source.replace([])).not.toThrow();
    expect(() => source.setVisible(true)).not.toThrow();
    expect(() => source.setOpacity(0.5)).not.toThrow();
  });

  it('fades lines by the transparency they asked for rather than flattening them to one value', async () => {
    const session = acquire();
    const source = polylines(session);
    const { primitives } = engine.engineState.widgets[0].scene;
    const line = (id: string) => ({
      positions: [
        { longitude: 25, latitude: 45, height: 0 },
        { longitude: 25.1, latitude: 45, height: 0 },
      ],
      widthPixels: 2,
      color: '#7a1f1f',
      id,
    });

    source.replace([line('a'), line('b')]);
    source.setOpacity(0.25);

    const collection = primitives.items[0] as InstanceType<typeof engine.PolylineCollection>;
    for (const drawn of collection.polylines) {
      expect((drawn.material.uniforms.color as InstanceType<typeof engine.Color>).alpha).toBe(0.25);
    }
    session.release();
  });

  it('keeps a fade when the data behind it is reloaded, because the viewer asked for it', async () => {
    // The camera settling refetches the whole batch. A fade that came back to full every time the
    // viewer panned would be a setting that only holds while nothing is happening.
    const session = acquire();
    const source = polylines(session);
    const { primitives } = engine.engineState.widgets[0].scene;
    const line = (id: string) => ({
      positions: [
        { longitude: 25, latitude: 45, height: 0 },
        { longitude: 25.1, latitude: 45, height: 0 },
      ],
      widthPixels: 2,
      color: '#7a1f1f',
      id,
    });

    source.setOpacity(0.5);
    source.replace([line('a')]);

    const collection = primitives.items[0] as InstanceType<typeof engine.PolylineCollection>;
    expect((collection.polylines[0].material.uniforms.color as InstanceType<typeof engine.Color>).alpha).toBe(0.5);
    session.release();
  });

  it('fades markers through their icon rather than through a second set of images', async () => {
    const session = acquire();
    const source = session.engine.createMarkerSource('entrances');
    const { primitives } = engine.engineState.widgets[0].scene;

    source.replace([
      {
        position: { longitude: 25.44, latitude: 45.53, height: 0 },
        clampToGround: true,
        image: 'data:image/svg+xml;utf8,<svg/>',
        id: { kind: 'entrance' },
      },
    ]);
    source.setOpacity(0.3);

    const collection = primitives.items[0] as InstanceType<typeof engine.BillboardCollection>;
    expect(collection.billboards[0].color.alpha).toBe(0.3);
    session.release();
  });
});

describe('lines that belong on the ground', () => {
  const scene = () => engine.engineState.widgets[0].scene;

  const onTheGround = (id: string, color = '#2f6f4f') => ({
    positions: [
      { longitude: 22.7, latitude: 46.5, height: 0 },
      { longitude: 22.71, latitude: 46.51, height: 0 },
    ],
    widthPixels: 3,
    color,
    clampToGround: true,
    id,
  });

  const inTheAir = (id: string) => ({
    positions: [
      { longitude: 22.7, latitude: 46.5, height: 640 },
      { longitude: 22.71, latitude: 46.51, height: 610 },
    ],
    widthPixels: 2,
    color: '#7a1f1f',
    id,
  });

  const flatBatch = () =>
    scene().primitives.items.find(
      (item): item is InstanceType<typeof engine.PolylineCollection> =>
        item instanceof engine.PolylineCollection,
    )!;

  const drapedBatches = () =>
    scene().groundPrimitives.items as InstanceType<typeof engine.GroundPolylinePrimitive>[];

  it('draws them in the ordinary batch while the globe has no relief on it', async () => {
    // The ellipsoid IS height zero, which is where these positions already are, so the ordinary
    // batch puts them in exactly the right place. This is the shipped state and it must stay
    // free: the draped shape additionally pulls a third of a megabyte of terrain reference data
    // into an installation that has no elevation model at all.
    const session = acquire();
    const source = session.engine.createPolylineSource('surface-feature-lines');

    source.replace([onTheGround('fault-1')]);

    expect(flatBatch().polylines).toHaveLength(1);
    expect(drapedBatches()).toHaveLength(0);
    session.release();
  });

  it('lays them on the ground once an elevation model is attached, with nothing replacing them', async () => {
    // Nothing put a new batch into the scene, and yet where these lines belong has just moved by
    // the whole height of the landscape. Left where they were they would be drawn a hillside
    // under the ground they describe, and under the markers of the same overlay.
    const session = acquire();
    const source = session.engine.createPolylineSource('surface-feature-lines');
    source.replace([onTheGround('fault-1'), inTheAir('survey-1')]);

    await session.engine.setTerrainSource({ url: '/terrain/' });

    expect(drapedBatches()).toHaveLength(1);
    expect(drapedBatches()[0].geometryInstances.map((instance) => instance.id)).toEqual(['fault-1']);
    // The line that has a height of its own is left exactly where it was.
    expect(flatBatch().polylines.map((line) => line.id)).toEqual(['survey-1']);
    session.release();
  });

  it('asks for a frame once the reference draping needs has arrived', async () => {
    // The engine starts that load from inside a frame, gives up on that frame, and asks for no
    // other when it lands. On a scene that draws only when it is asked to, the lines would then
    // sit invisible until the viewer next touched the camera — which looks exactly like data that
    // never loaded.
    const session = acquire();
    const source = session.engine.createPolylineSource('surface-feature-lines');
    source.replace([onTheGround('fault-1')]);
    await session.engine.setTerrainSource({ url: '/terrain/' });
    expect(engine.GroundPolylinePrimitive.terrainHeightRequests).toBeGreaterThan(0);
    const before = scene().renderRequests;

    engine.GroundPolylinePrimitive.deliverTerrainHeights();
    await Promise.resolve();
    await Promise.resolve();

    expect(scene().renderRequests).toBeGreaterThan(before);
    session.release();
  });

  it('draws them flat rather than not at all when that reference cannot be fetched', async () => {
    // Without it nothing can be draped, which is the same position a browser without the
    // extension is in and is answered the same way. Real data drawn a little out of place is a
    // great deal better than real data quietly not drawn.
    const session = acquire();
    const source = session.engine.createPolylineSource('surface-feature-lines');
    source.replace([onTheGround('fault-1')]);
    await session.engine.setTerrainSource({ url: '/terrain/' });
    expect(drapedBatches()).toHaveLength(1);

    engine.GroundPolylinePrimitive.deliverTerrainHeights(new Error('offline'));
    await Promise.resolve();
    await Promise.resolve();

    expect(drapedBatches()).toHaveLength(0);
    expect(flatBatch().polylines).toHaveLength(1);
    session.release();
  });

  it('brings them back to the ordinary batch when the elevation model is taken away', async () => {
    const session = acquire();
    const source = session.engine.createPolylineSource('surface-feature-lines');
    source.replace([onTheGround('fault-1')]);
    await session.engine.setTerrainSource({ url: '/terrain/' });

    await session.engine.setTerrainSource(undefined);

    expect(drapedBatches()).toHaveLength(0);
    expect(flatBatch().polylines).toHaveLength(1);
    session.release();
  });

  it('draws them flat where the browser cannot drape a line at all', async () => {
    // Draping needs a depth-texture extension a few drivers do not publish. Drawing the line at
    // the positions given is the bare-ellipsoid rendering, which is legible; dropping it would
    // take real data off the map over a capability the viewer has no say in.
    engine.engineState.depthTexture = false;
    const session = acquire();
    const source = session.engine.createPolylineSource('surface-feature-lines');
    source.replace([onTheGround('fault-1')]);

    await session.engine.setTerrainSource({ url: '/terrain/' });

    expect(drapedBatches()).toHaveLength(0);
    expect(flatBatch().polylines).toHaveLength(1);
    session.release();
  });

  it('groups them by colour, so a fade costs a number rather than a rebuild', async () => {
    const session = acquire();
    const source = session.engine.createPolylineSource('surface-feature-lines');
    source.replace([
      onTheGround('a', '#2f6f4f'),
      onTheGround('b', '#2f6f4f'),
      onTheGround('c', '#8c2f6b'),
    ]);
    await session.engine.setTerrainSource({ url: '/terrain/' });

    expect(drapedBatches()).toHaveLength(2);

    source.setOpacity(0.25);

    for (const batch of drapedBatches()) {
      const color = batch.appearance!.material!.uniforms.color as InstanceType<typeof engine.Color>;
      expect(color.alpha).toBe(0.25);
    }
    session.release();
  });

  it('hides and shows both halves of a batch together', async () => {
    const session = acquire();
    const source = session.engine.createPolylineSource('surface-feature-lines');
    source.replace([onTheGround('fault-1'), inTheAir('survey-1')]);
    await session.engine.setTerrainSource({ url: '/terrain/' });

    source.setVisible(false);

    expect(drapedBatches()[0].show).toBe(false);
    expect(flatBatch().show).toBe(false);
    session.release();
  });

  it('takes them out of the scene with the batch that owns them', async () => {
    const session = acquire();
    const source = session.engine.createPolylineSource('surface-feature-lines');
    source.replace([onTheGround('fault-1')]);
    await session.engine.setTerrainSource({ url: '/terrain/' });

    source.remove();

    expect(drapedBatches()).toHaveLength(0);
    // And a later change of ground does not resurrect a batch that is gone.
    await session.engine.setTerrainSource(undefined);
    expect(drapedBatches()).toHaveLength(0);
    session.release();
  });
});

describe('the lens', () => {
  const frustumOf = () => engine.engineState.widgets[0].scene.camera.frustum as InstanceType<typeof engine.PerspectiveFrustum>;

  it('opens on the scene\'s own lens, and narrows, widens and gives it back on request', async () => {
    const session = acquire();
    expect(session.engine.getFieldOfView()).toBeCloseTo(60);

    session.engine.setFieldOfView(25);
    expect(frustumOf().fov).toBeCloseTo((25 * Math.PI) / 180);
    expect(session.engine.getFieldOfView()).toBeCloseTo(25);

    session.engine.setFieldOfView(undefined);
    expect(frustumOf().fov).toBeCloseTo(Math.PI / 3);
    session.release();
  });

  it('holds a lens asked for outside what a camera can do to the nearest it can', async () => {
    const session = acquire();
    session.engine.setFieldOfView(2);
    expect(session.engine.getFieldOfView()).toBeCloseTo(10);
    session.engine.setFieldOfView(170);
    expect(session.engine.getFieldOfView()).toBeCloseTo(100);
    session.release();
  });

  it('keeps its lens through a spell without perspective', async () => {
    // The switch back builds a fresh frustum with the library's own angle on it.
    const session = acquire();
    session.engine.setFieldOfView(30);
    session.engine.setProjection('orthographic');
    session.engine.setProjection('perspective');
    expect(frustumOf()).toBeInstanceOf(engine.PerspectiveFrustum);
    expect(frustumOf().fov).toBeCloseTo((30 * Math.PI) / 180);
    session.release();
  });
});

describe('drawing without perspective', () => {
  it('starts with the ordinary projection and switches on request', async () => {
    const session = acquire();
    expect(session.engine.getProjection()).toBe('perspective');
    expect(session.engine.getOrthoHalfWidth()).toBeUndefined();

    session.engine.setProjection('orthographic');

    expect(session.engine.getProjection()).toBe('orthographic');
    expect(session.engine.getOrthoHalfWidth()).toBeGreaterThan(0);
    session.release();
  });

  it('adopts a width it is given, which is how a saved view is reopened as it was saved', async () => {
    const session = acquire();

    session.engine.setProjection('orthographic', 640);

    expect(session.engine.getOrthoHalfWidth()).toBe(640);
    session.release();
  });

  it('puts back the near plane a cave view needs when perspective returns', async () => {
    // Switching builds a fresh frustum carrying the library's own default, which clips the walls
    // away when the camera is inside a narrow passage — precisely where this view is most useful.
    const session = acquire();
    session.engine.setProjection('orthographic');

    session.engine.setProjection('perspective');

    const { frustum } = engine.engineState.widgets[0].scene.camera;
    expect(frustum).toBeInstanceOf(engine.PerspectiveFrustum);
    expect((frustum as InstanceType<typeof engine.PerspectiveFrustum>).near).toBe(0.5);
    session.release();
  });

  it('measures zoom from the width of the box on screen, not from the perspective arithmetic', async () => {
    // A box frustum has no cone that widens with distance, so what is on screen is its width and
    // nothing else. Left on the perspective arithmetic, a scene that had switched would report a
    // zoom it is not at and ask the server for a different patch of ground than the one drawn.
    const session = acquire();
    session.engine.flyToZoom(25.3, 45.7, 14);
    session.engine.setProjection('orthographic');
    const zoomAtWidth = session.engine.getPseudoZoom();
    // And the width is a reading off the camera rather than a setting of its own: the engine sizes
    // the box by how far the eye is from the ground it is looking at.
    expect(session.engine.getOrthoHalfWidth()).toBeCloseTo(session.engine.getCamera().height / 2, 6);

    const camera = session.engine.getCamera();
    session.engine.setCamera({ ...camera, height: camera.height * 2 });

    // Twice as far back is twice as much ground across the screen: exactly one zoom level out.
    expect(session.engine.getPseudoZoom()).toBeCloseTo(zoomAtWidth - 1, 6);
    session.release();
  });

  it('keeps a width it was given when the camera is next written to', async () => {
    // A saved plan view, reopened. The width is honoured by standing where it comes from, so the
    // next camera move — the flat map beside it reporting where it has been panned to, a preset
    // button, the depth clamp — carries it along instead of resizing the view from a distance.
    const session = acquire();
    session.engine.setProjection('orthographic', 640);
    expect(session.engine.getOrthoHalfWidth()).toBe(640);

    const camera = session.engine.getCamera();
    session.engine.setCamera({ ...camera, longitude: camera.longitude + 0.01 });

    expect(session.engine.getOrthoHalfWidth()).toBeCloseTo(640, 6);
    session.release();
  });

  it('resizes the view when it is flown to a zoom, not just moved', async () => {
    const session = acquire();
    session.engine.setProjection('orthographic');

    session.engine.flyToZoom(25.3, 45.7, 16);

    expect(session.engine.getPseudoZoom()).toBeCloseTo(16, 6);
    session.release();
  });

  it('lands an animated flight at the zoom it was asked for, which the flight cannot then undo', async () => {
    // The engine puts the camera through a view change on every frame of a flight, and each one
    // resizes the box from where the camera has got to. A width written down after the flight was
    // started therefore lives exactly one frame, so the view has to be framed by where it flies to.
    const session = acquire();
    session.engine.setProjection('orthographic');

    session.engine.flyToZoom(25.3, 45.7, 16, { animate: true });
    engine.engineState.widgets[0].scene.camera.finishFlight();

    expect(session.engine.getPseudoZoom()).toBeCloseTo(16, 6);
    session.release();
  });

  it('reopens a written-down plan view exactly as it was written down', async () => {
    // What a saved view is worth: the whole round trip through the neutral state, back into a
    // scene the viewer has since moved somewhere else entirely.
    const { applyCamera3D, readCamera3D } = await import('./camera3d.ts');
    const session = acquire();
    session.engine.flyToZoom(25.44, 45.53, 17);
    session.engine.setProjection('orthographic');
    const saved = readCamera3D(session.engine);
    expect(saved.projection).toBe('orthographic');
    expect(saved.orthoHalfWidth).toBeGreaterThan(0);

    session.engine.flyToZoom(22.1, 46.9, 9);

    applyCamera3D(session.engine, saved);

    const reopened = readCamera3D(session.engine);
    expect(reopened.eye.lon).toBeCloseTo(saved.eye.lon, 9);
    expect(reopened.eye.lat).toBeCloseTo(saved.eye.lat, 9);
    expect(reopened.eye.height).toBeCloseTo(saved.eye.height, 6);
    expect(reopened.orthoHalfWidth).toBeCloseTo(saved.orthoHalfWidth!, 6);
    session.release();
  });

  it('refuses to touch a scene that has been torn down', async () => {
    const session = acquire();
    session.release();

    expect(() => session.engine.setProjection('orthographic')).not.toThrow();
  });
});

describe('the camera below the ground', () => {
  /** Stands in for the scene drawing a frame, which is when the camera is looked at. */
  const drawFrame = () => engine.engineState.widgets[0].scene.render();

  const putCameraAt = (height: number) => {
    engine.engineState.widgets[0].scene.camera.positionWC = {
      longitudeDegrees: 25.3,
      latitudeDegrees: 45.7,
      height,
    };
  };

  it('lets the camera through the surface, because the cave is under it', async () => {
    acquire();

    expect(
      engine.engineState.widgets[0].scene.screenSpaceCameraController.enableCollisionDetection,
    ).toBe(false);
  });

  it('stops the descent at the floor, which nothing else does once it is let through', async () => {
    // With the engine's own collision detection off, both its "stop at the ground" behaviour and
    // its minimum zoom distance are skipped: a viewer who keeps zooming goes through the planet.
    const session = acquire();
    putCameraAt(-40000);

    drawFrame();

    expect(session.engine.getCamera().height).toBe(-2000);
    session.release();
  });

  it('leaves a camera above the floor exactly where the viewer put it', async () => {
    const session = acquire();
    putCameraAt(-500);

    drawFrame();

    expect(session.engine.getCamera().height).toBe(-500);
    session.release();
  });

  it('follows the data down but never fences a viewer out of a cave', async () => {
    const session = acquire();

    session.engine.setCameraFloorHeight(-5000);
    putCameraAt(-40000);
    drawFrame();
    expect(session.engine.getCamera().height).toBe(-5000);

    // A caller that under-reports how deep its data goes must not be able to raise the floor into
    // the caves that are already drawn.
    session.engine.setCameraFloorHeight(-10);
    putCameraAt(-1500);
    drawFrame();
    expect(session.engine.getCamera().height).toBe(-1500);
    session.release();
  });

  it('takes a descent limit handed back after the scene has gone, rather than throwing', async () => {
    // The scene is shared and reference counted, so a data loader can be told to let go after the
    // drawing surface it was reading has already been torn down — which is exactly the order a
    // page unmount produces. The engine no longer has a scene at that point, and a throw here
    // escapes into the unmount and takes the rest of the teardown with it.
    const session = acquire();
    // A floor different from the standing default, so the call cannot leave through the
    // no-change guard rather than through the one being tested.
    session.engine.setCameraFloorHeight(-4000);

    session.release();

    expect(() => session.engine.setCameraFloorHeight(-2000)).not.toThrow();
    expect(() => session.engine.requestRender()).not.toThrow();
  });

  it('puts rock under the surface rather than the basemap seen from its back', async () => {
    acquire();
    const { globe } = engine.engineState.widgets[0].scene;

    // The engine's default fades the underground colour out at close range, which is exactly the
    // range a cave is looked at from, leaving coastlines and lake outlines overhead.
    expect(globe.undergroundColor?.css).toBe('#3a332c');
    expect(globe.undergroundColorAlphaByDistance?.nearValue).toBe(1);
    // And the far end is rock too. The pair is measured from the eye to each patch of surface, not
    // from the camera to the region, so a value that fell away with distance would leave a viewer
    // underground looking at the basemap from behind — coastlines overhead — everywhere except
    // the nearest kilometre.
    expect(globe.undergroundColorAlphaByDistance?.farValue).toBe(1);
  });
});

describe('the ground over the cave', () => {
  const drawFrame = () => engine.engineState.widgets[0].scene.render();

  const footprint = () => ({
    ring: [
      { longitude: 25.3, latitude: 45.7, height: 0 },
      { longitude: 25.4, latitude: 45.7, height: 0 },
      { longitude: 25.4, latitude: 45.8, height: 0 },
      { longitude: 25.3, latitude: 45.8, height: 0 },
    ],
    floorHeight: -600,
  });

  /** Points the camera the way a viewer looking into a cave from above would have it. */
  const lookDownFromAbove = () => {
    const { camera } = engine.engineState.widgets[0].scene;
    camera.positionWC = { longitudeDegrees: 25.35, latitudeDegrees: 45.75, height: 3000 };
    camera.pitch = -Math.PI / 4;
  };

  it('starts by drawing the cave over the ground, which is legible from everywhere', async () => {
    const session = acquire();

    expect(session.engine.getSurfaceState().effective).toBe('overlay');
    expect(engine.engineState.widgets[0].scene.globe.depthTestAgainstTerrain).toBe(false);
    session.release();
  });

  it('cuts the ground away over the cave when that is asked for and the camera is over it', async () => {
    const session = acquire();
    lookDownFromAbove();
    session.engine.setCutawayFootprint(footprint());

    session.engine.setSurfaceMode('cutaway');

    const { globe } = engine.engineState.widgets[0].scene;
    expect(session.engine.getSurfaceState().effective).toBe('cutaway');
    expect(globe.clippingPolygons?.enabled).toBe(true);
    expect(globe.clippingPolygons?.length).toBe(1);
    // The ground in front of the cave has genuinely gone, so what is left is allowed to hide it.
    expect(globe.depthTestAgainstTerrain).toBe(true);
    session.release();
  });

  it('fills the opening rather than leaving the hole it cut', async () => {
    // Cutting ground away draws nothing in its place: without this the opening is a hard black
    // void, which reads as a broken renderer rather than as a hole in a hillside.
    const session = acquire();
    lookDownFromAbove();
    session.engine.setCutawayFootprint(footprint());
    session.engine.setSurfaceMode('cutaway');

    const { primitives } = engine.engineState.widgets[0].scene;
    const fill = primitives.items.find(
      (item): item is InstanceType<typeof engine.Primitive> =>
        item instanceof engine.Primitive,
    )!;
    expect(fill.show).toBe(true);
    // A wall around the opening and a floor under it.
    expect(fill.geometryInstances).toHaveLength(2);
    const wall = fill.geometryInstances[0].geometry as InstanceType<typeof engine.WallGeometry>;
    // The wall is a closed loop: as many points as the ring, plus the first one again.
    expect(wall.options.positions).toHaveLength(5);
    expect(wall.options.minimumHeights.every((height) => height === -600)).toBe(true);
    // Carried just past the ground so no hairline of background shows along the rim.
    expect(wall.options.maximumHeights.every((height) => height === 2)).toBe(true);
    // Nothing in the excavation is a thing a viewer can select, and it is built on the spot
    // rather than by a worker, so a scene that only draws when asked does not have to keep asking.
    expect(fill.allowPicking).toBe(false);
    expect(fill.asynchronous).toBe(false);
    session.release();
  });

  it('goes back to the overlay when the camera drops too near the horizon', async () => {
    // The opening is a vertical shaft: from a shallow angle a viewer sees its near wall and
    // under a third of the cave, whatever shape the outline is. Nothing fixes that but not
    // being there.
    const session = acquire();
    lookDownFromAbove();
    session.engine.setCutawayFootprint(footprint());
    session.engine.setSurfaceMode('cutaway');
    const reported: string[] = [];
    session.engine.onSurfaceStateChanged((state) => reported.push(state.effective));

    engine.engineState.widgets[0].scene.camera.pitch = (-5 * Math.PI) / 180;
    drawFrame();

    expect(session.engine.getSurfaceState()).toMatchObject({
      requested: 'cutaway',
      effective: 'overlay',
    });
    // Said out loud, so the chrome can explain a mode the viewer asked for and is not getting.
    expect(reported).toEqual(['overlay']);
    expect(engine.engineState.widgets[0].scene.globe.clippingPolygons?.enabled).toBe(false);
    session.release();
  });

  it('asks for a steeper view into a deep narrow shaft than into a broad shallow one', async () => {
    // The angle a viewer has to be at is a property of the excavation, not a constant. A survey a
    // few hundred metres across but half a kilometre deep is a shaft: from a third of the way up
    // it shows a lid of rock and none of the cave, while the overlay at the same angle shows all
    // of it — so the mode has to hand back long before the ground-level limit a broad opening uses.
    const session = acquire();
    const { camera } = engine.engineState.widgets[0].scene;
    camera.positionWC = { longitudeDegrees: 25.35, latitudeDegrees: 45.75, height: 3000 };
    camera.pitch = (-30 * Math.PI) / 180;

    // Kilometres across, six hundred metres deep: legible from thirty degrees.
    session.engine.setCutawayFootprint(footprint());
    session.engine.setSurfaceMode('cutaway');
    drawFrame();
    expect(session.engine.getSurfaceState().effective).toBe('cutaway');

    // A few hundred metres across, the same depth: not legible from thirty degrees.
    session.engine.setCutawayFootprint({
      ring: [
        { longitude: 25.35, latitude: 45.75, height: 0 },
        { longitude: 25.353, latitude: 45.75, height: 0 },
        { longitude: 25.353, latitude: 45.752, height: 0 },
        { longitude: 25.35, latitude: 45.752, height: 0 },
      ],
      floorHeight: -600,
    });
    drawFrame();
    expect(session.engine.getSurfaceState().effective).toBe('overlay');

    // Straight down it is legible again, and the mode comes back without being asked for twice.
    camera.pitch = (-80 * Math.PI) / 180;
    drawFrame();
    expect(session.engine.getSurfaceState()).toMatchObject({
      requested: 'cutaway',
      effective: 'cutaway',
    });
    session.release();
  });

  it('goes back to the overlay once the camera is under the ground itself', async () => {
    // From below there is no ground between the viewer and the cave to remove, and the opening
    // only adds a view of the underside of the surrounding terrain with the basemap on it.
    const session = acquire();
    lookDownFromAbove();
    session.engine.setCutawayFootprint(footprint());
    session.engine.setSurfaceMode('cutaway');

    engine.engineState.widgets[0].scene.camera.positionWC = {
      longitudeDegrees: 25.35,
      latitudeDegrees: 45.75,
      height: -200,
    };
    drawFrame();

    expect(session.engine.getSurfaceState().effective).toBe('overlay');
    session.release();
  });

  it('has nothing to cut when no survey has been drawn', async () => {
    const session = acquire();
    lookDownFromAbove();

    session.engine.setSurfaceMode('cutaway');

    expect(session.engine.getSurfaceState()).toMatchObject({
      requested: 'cutaway',
      effective: 'overlay',
      hasFootprint: false,
    });
    session.release();
  });

  it('takes the opening away with the survey it belonged to', async () => {
    const session = acquire();
    lookDownFromAbove();
    session.engine.setCutawayFootprint(footprint());
    session.engine.setSurfaceMode('cutaway');
    const { scene } = engine.engineState.widgets[0];
    const cut = scene.globe.clippingPolygons!;

    session.engine.setCutawayFootprint(undefined);

    // Taken off the globe rather than left on it holding nothing, and destroyed on the way out so
    // the textures a cut needs are not kept for a scene that is no longer cutting anything.
    expect(scene.globe.clippingPolygons).toBeUndefined();
    expect(cut.destroyed).toBe(true);
    expect(scene.primitives.items.some((item) => item instanceof engine.Primitive)).toBe(false);
    expect(session.engine.getSurfaceState().effective).toBe('overlay');
    session.release();
  });

  it('moves the opening to the survey the viewer moved to', async () => {
    // The outline handed over second has exactly as many points as the first, which is true of
    // every outline this application produces. An engine only rebuilds what it cuts with when
    // that count changes, so refilling one collection in place would leave the ground cut where
    // the first survey was — the second cave would sit under unbroken hillside, with the walls
    // and floor of its excavation drawn standing on top of the ground.
    const session = acquire();
    lookDownFromAbove();
    session.engine.setCutawayFootprint(footprint());
    session.engine.setSurfaceMode('cutaway');
    drawFrame();
    expect(
      engine.engineState.widgets[0].scene.globe.clippingPolygons?.packed?.[0].longitudeDegrees,
    ).toBeCloseTo(25.3, 6);

    const elsewhere = {
      ring: footprint().ring.map((position) => ({ ...position, longitude: position.longitude + 1 })),
      floorHeight: -600,
    };
    session.engine.setCutawayFootprint(elsewhere);
    drawFrame();

    const { globe } = engine.engineState.widgets[0].scene;
    expect(globe.clippingPolygons?.packed?.[0].longitudeDegrees).toBeCloseTo(26.3, 6);
    // Still cutting, and still cutting exactly one hole.
    expect(globe.clippingPolygons?.enabled).toBe(true);
    expect(globe.clippingPolygons?.length).toBe(1);
    session.release();
  });

  it('leaves the opening alone when the survey has not moved', async () => {
    // The outline is recomputed every time the camera comes to rest, and a viewer looking at one
    // cave gets an equal-but-new outline each time. Rebuilding for those would throw away and
    // re-upload the excavation and the textures behind the cut for no change at all.
    const session = acquire();
    lookDownFromAbove();
    session.engine.setCutawayFootprint(footprint());
    session.engine.setSurfaceMode('cutaway');
    const { scene } = engine.engineState.widgets[0];
    const cut = scene.globe.clippingPolygons;
    const fill = scene.primitives.items.find((item) => item instanceof engine.Primitive);

    session.engine.setCutawayFootprint(footprint());

    expect(scene.globe.clippingPolygons).toBe(cut);
    expect(cut?.destroyed).toBe(false);
    expect(scene.primitives.items.find((item) => item instanceof engine.Primitive)).toBe(fill);
    session.release();
  });

  it('tells a viewer under the ground something they can act on', async () => {
    // Two unrelated reasons a cutaway is not on screen, and the way out of one is not the way out
    // of the other: from below the surface no tilt in any direction brings the opening back.
    const session = acquire();
    lookDownFromAbove();
    session.engine.setCutawayFootprint(footprint());
    session.engine.setSurfaceMode('cutaway');
    const reported: (string | undefined)[] = [];
    session.engine.onSurfaceStateChanged((state) => reported.push(state.pausedBy));

    const { camera } = engine.engineState.widgets[0].scene;
    camera.pitch = (-5 * Math.PI) / 180;
    drawFrame();
    expect(session.engine.getSurfaceState().pausedBy).toBe('angle');

    // Under the ground and steeply pitched: nothing about the angle is wrong any more.
    camera.positionWC = { longitudeDegrees: 25.35, latitudeDegrees: 45.75, height: -200 };
    camera.pitch = (-80 * Math.PI) / 180;
    drawFrame();
    expect(session.engine.getSurfaceState().pausedBy).toBe('belowSurface');

    // A camera that is both under the ground and shallowly pitched has one thing to do about it.
    camera.pitch = (-5 * Math.PI) / 180;
    drawFrame();
    expect(session.engine.getSurfaceState().pausedBy).toBe('belowSurface');

    // Back over the cave, and the reason goes away with the pause.
    lookDownFromAbove();
    drawFrame();
    expect(session.engine.getSurfaceState()).toMatchObject({ effective: 'cutaway' });
    expect(session.engine.getSurfaceState().pausedBy).toBeUndefined();

    // Every one of those is a change the chrome has to be able to report.
    expect(reported).toEqual(['angle', 'belowSurface', undefined]);
    session.release();
  });

  it('tries the cut before the scene has a canvas that a later one could empty', () => {
    const scenesWhenAsked: number[] = [];
    cut.asked = () => scenesWhenAsked.push(engine.engineState.widgets.length);

    acquire();

    expect(scenesWhenAsked).toEqual([0]);
    expect(engine.engineState.widgets).toHaveLength(1);
  });

  it('refuses the cutaway where a cut was tried and removed no ground', () => {
    // Taken at its word, such a browser would hide the whole cave behind ground it never cut.
    cut.works = false;
    const session = acquire();
    lookDownFromAbove();
    session.engine.setCutawayFootprint(footprint());

    session.engine.setSurfaceMode('cutaway');

    expect(session.engine.getSurfaceState()).toMatchObject({
      requested: 'cutaway',
      effective: 'overlay',
      cutawayAvailable: false,
    });
    expect(engine.engineState.widgets[0].scene.globe.depthTestAgainstTerrain).toBe(false);
  });

  it.each([true, undefined])('offers the cutaway when trying one came to %s', (works) => {
    cut.works = works;
    expect(acquire().engine.getSurfaceState().cutawayAvailable).toBe(true);
  });

  it('refuses the cutaway on a browser that cannot draw one, and says so', async () => {
    // Reported rather than silently ignored: a control that quietly does nothing is worse than
    // one that says why it is unavailable.
    engine.engineState.webgl2 = false;
    const session = acquire();
    lookDownFromAbove();
    session.engine.setCutawayFootprint(footprint());

    session.engine.setSurfaceMode('cutaway');

    expect(session.engine.getSurfaceState()).toMatchObject({
      requested: 'cutaway',
      effective: 'overlay',
      cutawayAvailable: false,
    });
    // Nothing was cut and nothing was drawn into the ground either.
    expect(engine.engineState.widgets[0].scene.globe.clippingPolygons).toBeUndefined();
    expect(
      engine.engineState.widgets[0].scene.primitives.items.some(
        (item) => item instanceof engine.Primitive,
      ),
    ).toBe(false);
    session.release();
  });
});

describe('picking', () => {
  const clickAt = (x: number, y: number) => {
    engine.engineState.eventHandlers[0].raise('leftClick', {
      position: new engine.Cartesian2(x, y),
    });
  };

  it('hands back the payload the caller attached, untouched and by reference', async () => {
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];
    const payload = { kind: 'centerline', caveId: 'cave-1', centerlineId: 'line-1' };
    scene.pickResult = { id: payload };
    const picks: unknown[] = [];

    session.engine.onClick((pick) => picks.push(pick?.id));
    clickAt(10, 20);

    // Identity, not equality: the payload is the database key the caller is holding, and a copy
    // would force a lookup table alongside the geometry to get back to it.
    expect(picks[0]).toBe(payload);
    session.release();
  });

  it('reports the pixel the hit test was made at, which is where the pointer was', async () => {
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];
    scene.pickResult = { id: { kind: 'entrance' } };
    const screens: ({ x: number; y: number } | undefined)[] = [];

    session.engine.onClick((pick) => screens.push(pick?.screen));
    clickAt(10, 20);

    // A tooltip that follows the pointer cannot recover this from anything else it is given: the
    // item's own position projects to the middle of an icon the pointer is merely somewhere
    // within, and the hit test reaches several pixels further out again.
    expect(screens[0]).toEqual({ x: 10, y: 20 });
    session.release();
  });

  it('reaches further for a finger than for a cursor', async () => {
    vi.stubGlobal('matchMedia', (query: string) => ({ matches: query.includes('coarse') }));
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];
    session.engine.onClick(() => {});

    clickAt(10, 20);

    // A finger lands nowhere near as precisely as a cursor, and a marker is a few pixels of ink.
    expect(scene.pickCalls[0]).toEqual({ x: 10, y: 20, width: 12, height: 12 });
    session.release();
  });

  it('uses the tighter cursor tolerance when the pointer is a mouse', async () => {
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];
    session.engine.onClick(() => {});

    clickAt(10, 20);

    expect(scene.pickCalls[0]).toEqual({ x: 10, y: 20, width: 6, height: 6 });
    session.release();
  });

  it('reports where a click landed on the ground when it hit nothing drawn', async () => {
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];
    scene.pickResult = undefined;
    scene.pickedPosition = { longitudeDegrees: 25, latitudeDegrees: 45, height: 900 };
    const picks: unknown[] = [];

    session.engine.onClick((pick) => picks.push(pick));
    clickAt(10, 20);

    // The hit test never reports the globe itself, so this is the only way to answer "did the
    // viewer click the ground?".
    expect(picks[0]).toEqual({
      id: undefined,
      position: { longitude: 25, latitude: 45, height: 900 },
      screen: { x: 10, y: 20 },
    });
    session.release();
  });

  it('reports nothing at all for a click on the sky', async () => {
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];
    scene.pickResult = undefined;
    scene.pickedPosition = undefined;
    const picks: unknown[] = [];

    session.engine.onClick((pick) => picks.push(pick));
    clickAt(10, 20);

    expect(picks).toEqual([null]);
    session.release();
  });

  it('stops calling a listener that unsubscribed', async () => {
    const session = acquire();
    let seen = 0;

    const unsubscribe = session.engine.onClick(() => {
      seen += 1;
    });
    clickAt(10, 20);
    unsubscribe();
    clickAt(10, 20);

    expect(seen).toBe(1);
    session.release();
  });

  it('hit tests hover at most once per drawn frame, however fast the pointer moves', async () => {
    const frames: FrameRequestCallback[] = [];
    vi.stubGlobal('requestAnimationFrame', (callback: FrameRequestCallback) => {
      frames.push(callback);
      return frames.length;
    });
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];
    const hovers: unknown[] = [];
    session.engine.onHover((pick) => hovers.push(pick));

    const handler = engine.engineState.eventHandlers[0];
    for (let x = 0; x < 20; x += 1) {
      handler.raise('mouseMove', { endPosition: new engine.Cartesian2(x, 5) });
    }

    // An unthrottled hit test on every pointer move costs more than a frame's whole budget.
    expect(scene.pickCalls).toHaveLength(0);
    expect(frames).toHaveLength(1);

    frames[0](0);
    expect(scene.pickCalls).toHaveLength(1);
    // The newest position is the only one worth answering about.
    expect(scene.pickCalls[0].x).toBe(19);
    expect(hovers).toHaveLength(1);
    session.release();
  });

  it('says the pointer is over nothing once it has left the drawing surface', async () => {
    const frames: FrameRequestCallback[] = [];
    vi.stubGlobal('requestAnimationFrame', (callback: FrameRequestCallback) => {
      frames.push(callback);
      return frames.length;
    });
    const session = acquire();
    const widget = engine.engineState.widgets[0];
    widget.scene.pickResult = { id: { kind: 'entrance', entranceId: 'e1', caveId: 'c1' } };
    const hovers: unknown[] = [];
    session.engine.onHover((pick) => hovers.push(pick));

    engine.engineState.eventHandlers[0].raise('mouseMove', {
      endPosition: new engine.Cartesian2(3, 4),
    });
    frames[0](0);
    expect(hovers).toHaveLength(1);
    expect(hovers[0]).not.toBeNull();

    // The engine's pointer listeners are all on the drawing surface, so once the pointer is off it
    // no further move ever arrives: without this the last thing hovered stays named on the screen,
    // and the pointer cursor stays with it, while the viewer is somewhere else entirely.
    widget.canvas.dispatchEvent(new Event('pointerleave'));

    expect(hovers).toHaveLength(2);
    expect(hovers[1]).toBeNull();
    session.release();
  });

  it('drops a hit test still waiting for a frame when the pointer leaves', async () => {
    const frames: FrameRequestCallback[] = [];
    vi.stubGlobal('requestAnimationFrame', (callback: FrameRequestCallback) => {
      frames.push(callback);
      return frames.length;
    });
    const cancelled: number[] = [];
    vi.stubGlobal('cancelAnimationFrame', (handle: number) => cancelled.push(handle));
    const session = acquire();
    const widget = engine.engineState.widgets[0];
    widget.scene.pickResult = { id: { kind: 'entrance', entranceId: 'e1', caveId: 'c1' } };
    const hovers: unknown[] = [];
    session.engine.onHover((pick) => hovers.push(pick));

    // The move that leaves the surface is also a move, so a hit test is already queued for the
    // next frame when the pointer goes. Left to run, it would put the name straight back.
    engine.engineState.eventHandlers[0].raise('mouseMove', {
      endPosition: new engine.Cartesian2(3, 4),
    });
    widget.canvas.dispatchEvent(new Event('pointerleave'));

    expect(cancelled).toEqual([1]);
    expect(hovers).toEqual([null]);
    session.release();
  });

  it('takes its listener off the drawing surface when the scene goes', async () => {
    const session = acquire();
    const widget = engine.engineState.widgets[0];
    const hovers: unknown[] = [];
    session.engine.onHover((pick) => hovers.push(pick));

    session.release();
    widget.canvas.dispatchEvent(new Event('pointerleave'));

    // A listener left on an element that outlives the scene runs against a destroyed one.
    expect(hovers).toHaveLength(0);
  });

  it('takes off every listener it put on the drawing surface and the globe, and the queued hover frame', () => {
    // The two tests above watch the application's own callbacks, which the release empties before it
    // lets go of the surface — so they would hold for a listener left on the element. This counts
    // the element's own listeners instead.
    const added: [EventTarget, string, unknown][] = [];
    const removed: [EventTarget, string, unknown][] = [];
    const add = vi.spyOn(EventTarget.prototype, 'addEventListener').mockImplementation(function (
      this: EventTarget, type: string, listener: unknown,
    ) {
      added.push([this, type, listener]);
    });
    const remove = vi.spyOn(EventTarget.prototype, 'removeEventListener').mockImplementation(function (
      this: EventTarget, type: string, listener: unknown,
    ) {
      removed.push([this, type, listener]);
    });
    const frames: FrameRequestCallback[] = [];
    vi.stubGlobal('requestAnimationFrame', (callback: FrameRequestCallback) => {
      frames.push(callback);
      return frames.length;
    });
    const cancelled: number[] = [];
    vi.stubGlobal('cancelAnimationFrame', (id: number) => cancelled.push(id));
    try {
      const session = acquire();
      const widget = engine.engineState.widgets[0];
      const surface = widget.canvas as unknown as EventTarget;
      session.engine.onHover(() => {});
      // A hit test queued for the next frame when the scene goes.
      engine.engineState.eventHandlers[0].raise('mouseMove', { endPosition: new engine.Cartesian2(3, 4) });
      expect(frames).toHaveLength(1);
      const onSurface = added.filter(([target]) => target === surface);
      // Guards the count below: with nothing added, nothing would need taking off.
      expect(onSurface.map(([, type]) => type)).toEqual(
        expect.arrayContaining(['pointerleave', 'webglcontextlost']),
      );
      // Held before the release, which takes the scene off the widget.
      const tileProgress = widget.scene.globe.tileLoadProgressEvent;
      expect(tileProgress.listeners.size).toBeGreaterThan(0);

      session.release();

      const left = onSurface.filter(([, type, listener]) =>
        !removed.some(([target, t, l]) => target === surface && t === type && l === listener));
      expect(left.map(([, type]) => type)).toEqual([]);
      expect(tileProgress.listeners.size).toBe(0);
      expect(cancelled).toContain(1);
    } finally {
      add.mockRestore();
      remove.mockRestore();
    }
  });

  it('does not read the depth buffer on hover, which is the expensive half of a click', async () => {
    const frames: FrameRequestCallback[] = [];
    vi.stubGlobal('requestAnimationFrame', (callback: FrameRequestCallback) => {
      frames.push(callback);
      return frames.length;
    });
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];
    scene.pickResult = { id: { kind: 'entrance' } };
    scene.pickedPosition = { longitudeDegrees: 25, latitudeDegrees: 45, height: 900 };
    const hovers: { position?: unknown }[] = [];
    session.engine.onHover((pick) => hovers.push(pick!));

    engine.engineState.eventHandlers[0].raise('mouseMove', {
      endPosition: new engine.Cartesian2(3, 4),
    });
    frames[0](0);

    expect(hovers[0].position).toBeUndefined();
    session.release();
  });

  it('does not hit test hover on a touch device, where the answer cannot be shown', async () => {
    // A finger rests on nothing, and the only thing hover produces is a cursor. The engine
    // synthesises pointer moves from a one-finger drag, so without this guard every frame of every
    // pan on a phone would buy a hit test — a whole render pass of its own — for an answer the
    // device has no way to display.
    vi.stubGlobal('matchMedia', (query: string) => ({ matches: query.includes('coarse') }));
    const frames: FrameRequestCallback[] = [];
    vi.stubGlobal('requestAnimationFrame', (callback: FrameRequestCallback) => {
      frames.push(callback);
      return frames.length;
    });
    const session = acquire();
    const { scene } = engine.engineState.widgets[0];
    const hovers: unknown[] = [];
    session.engine.onHover((pick) => hovers.push(pick));

    const handler = engine.engineState.eventHandlers[0];
    for (let x = 0; x < 20; x += 1) {
      handler.raise('mouseMove', { endPosition: new engine.Cartesian2(x, 5) });
    }

    expect(frames).toHaveLength(0);
    expect(scene.pickCalls).toHaveLength(0);
    expect(hovers).toHaveLength(0);

    // Clicking is untouched: a finger still selects what it lands on.
    handler.raise('leftClick', { position: new engine.Cartesian2(10, 20) });
    expect(scene.pickCalls).toHaveLength(1);
    session.release();
  });

  it('does no hover work at all while nothing is listening for it', async () => {
    const frames: FrameRequestCallback[] = [];
    vi.stubGlobal('requestAnimationFrame', (callback: FrameRequestCallback) => {
      frames.push(callback);
      return frames.length;
    });
    const session = acquire();
    session.engine.onClick(() => {});

    engine.engineState.eventHandlers[0].raise('mouseMove', {
      endPosition: new engine.Cartesian2(3, 4),
    });

    expect(frames).toHaveLength(0);
    session.release();
  });

  it('lets go of the pointer handler when the scene is destroyed', async () => {
    const session = acquire();
    session.engine.onClick(() => {});
    const handler = engine.engineState.eventHandlers[0];

    session.release();

    expect(handler.destroyed).toBe(true);
  });
});

describe("the ground's elevation", () => {
  const scene = () => engine.engineState.widgets[0].scene;

  /** A hillside: 1100 m along one edge of the outline and 1400 m along the other. */
  const apuseniRelief = (longitude: number) => (longitude < 25.35 ? 1100 : 1400);

  const footprint = () => ({
    ring: [
      { longitude: 25.3, latitude: 45.7, height: 0 },
      { longitude: 25.4, latitude: 45.7, height: 0 },
      { longitude: 25.4, latitude: 45.8, height: 0 },
      { longitude: 25.3, latitude: 45.8, height: 0 },
    ],
    floorHeight: -600,
  });

  const currentFill = () =>
    scene().primitives.items.filter(
      (item): item is InstanceType<typeof engine.Primitive> => item instanceof engine.Primitive,
    ).at(-1);

  const wallTops = () => {
    const wall = currentFill()!.geometryInstances[0].geometry as InstanceType<
      typeof engine.WallGeometry
    >;
    return wall.options.maximumHeights as number[];
  };

  it('draws the smooth ellipsoid until an installation says otherwise', async () => {
    const session = acquire();

    expect(session.engine.hasTerrain()).toBe(false);
    expect(scene().terrainProvider).toBeInstanceOf(engine.EllipsoidTerrainProvider);
    // Nothing was fetched, so a stock deployment needs no elevation server and no pre-baking.
    expect(engine.engineState.terrainRequests).toEqual([]);
    session.release();
  });

  it('reads a configured pyramid, asking for the normals that make relief visible', async () => {
    const session = acquire();

    await session.engine.setTerrainSource({ url: '/terrain/', attribution: '© Copernicus' });

    expect(engine.engineState.terrainRequests).toHaveLength(1);
    const request = engine.engineState.terrainRequests[0];
    expect(request.url).toBe('/terrain/');
    // Without these the hillside is drawn as an unlit wash of basemap with no relief in it at
    // all, which is most of what attaching an elevation model was for.
    expect(request.requestVertexNormals).toBe(true);
    // Shown on the scene rather than filed behind the engine's collapsed attribution control:
    // the licences of the freely available elevation models ask for visible credit.
    expect((request.credit as InstanceType<typeof engine.Credit>).showOnScreen).toBe(true);
    expect(session.engine.hasTerrain()).toBe(true);
    expect(scene().terrainProvider).toBeInstanceOf(engine.CesiumTerrainProvider);
    session.release();
  });

  it('asks for a frame, because changing the ground moves no camera', async () => {
    const session = acquire();
    const before = scene().renderRequests;

    await session.engine.setTerrainSource({ url: '/terrain/' });

    // The scene draws only when asked. Without this the globe keeps showing the ellipsoid until
    // the viewer happens to touch it.
    expect(scene().renderRequests).toBeGreaterThan(before);
    session.release();
  });

  it('reads a pyramid once, however often it is told to use the same one', async () => {
    // Attaching one discards every surface tile the globe is holding, so repeating it because a
    // view re-rendered would empty and refill the globe for nothing.
    const session = acquire();

    await session.engine.setTerrainSource({ url: '/terrain/' });
    await session.engine.setTerrainSource({ url: '/terrain/' });

    expect(engine.engineState.terrainRequests).toHaveLength(1);
    session.release();
  });

  it('goes back to the ellipsoid when the source is taken away', async () => {
    const session = acquire();
    await session.engine.setTerrainSource({ url: '/terrain/' });

    await session.engine.setTerrainSource(undefined);

    expect(session.engine.hasTerrain()).toBe(false);
    expect(scene().terrainProvider).toBeInstanceOf(engine.EllipsoidTerrainProvider);
    session.release();
  });

  it('drops a pyramid that was taken away while it was still being read', async () => {
    // Reading a pyramid is a network round trip, and for the whole of it the model in force and
    // the model wanted are two different things. On a FIRST attach nothing is in force yet, so a
    // request to go back to the smooth globe arriving in that window looks exactly like a request
    // for what is already there — and if it is treated as one, the read it was meant to call off
    // lands afterwards. The globe then draws a hillside nothing asked for while everything placed
    // against it was placed for a smooth one, which is the whole failure the placement exists to
    // prevent, and nothing ever notices: no further change is coming to put it right.
    const session = acquire();
    const pending = session.engine.setTerrainSource({ url: '/terrain/' });

    await session.engine.setTerrainSource(undefined);
    await pending;

    expect(session.engine.hasTerrain()).toBe(false);
    expect(scene().terrainProvider).toBeInstanceOf(engine.EllipsoidTerrainProvider);
    session.release();
  });

  it('reads it again after a retry of a read that failed', async () => {
    // A read that failed put nothing in force, so what it recorded has to go with it — otherwise
    // asking for the same address again is mistaken for asking for what is already there and the
    // retry quietly does nothing at all.
    const session = acquire();
    engine.engineState.terrainFailures.add('/terrain/');
    await expect(session.engine.setTerrainSource({ url: '/terrain/' })).rejects.toThrow();

    engine.engineState.terrainFailures.delete('/terrain/');
    await session.engine.setTerrainSource({ url: '/terrain/' });

    expect(session.engine.hasTerrain()).toBe(true);
    session.release();
  });

  it('reports a pyramid it could not read rather than leaving the globe blank', async () => {
    const session = acquire();
    engine.engineState.terrainFailures.add('/nowhere/');

    await expect(session.engine.setTerrainSource({ url: '/nowhere/' })).rejects.toThrow();

    // The caller turns this into something a person can read. What must not happen is the scene
    // believing it has ground: that draws a black void with no error anywhere.
    expect(session.engine.hasTerrain()).toBe(false);
    expect(scene().terrainProvider).toBeInstanceOf(engine.EllipsoidTerrainProvider);
    session.release();
  });

  it('ignores a pyramid that finished reading after the scene was torn down', async () => {
    const session = acquire();
    const pending = session.engine.setTerrainSource({ url: '/terrain/' });

    session.release();
    await pending;

    // Nothing to assert on the destroyed scene beyond its not having thrown: the point is that a
    // network answer arriving into a scene that no longer exists is a no-op rather than a
    // rejection nobody is holding.
    expect(session.engine.hasTerrain()).toBe(false);
  });

  it('answers how high the drawn ground is, point by point', async () => {
    const session = acquire();
    scene().globe.terrainHeightAt = apuseniRelief;

    expect(session.engine.groundHeight(25.3, 45.7)).toBe(1100);
    expect(session.engine.groundHeight(25.4, 45.7)).toBe(1400);
    session.release();
  });

  it('tells ground that is not drawn yet from ground at the ellipsoid', () => {
    const { engine: scene3d, release } = acquire();
    scene().globe.terrainHeightAt = () => undefined;
    expect(scene3d.groundHeightIfDrawn(25.3, 45.7)).toBeUndefined();
    expect(scene3d.groundHeight(25.3, 45.7)).toBe(0);

    scene().globe.terrainHeightAt = () => 0;
    expect(scene3d.groundHeightIfDrawn(25.3, 45.7)).toBe(0);

    // The flat chord of a coarse tile is no answer either.
    scene().globe.terrainHeightAt = () => -35_966;
    expect(scene3d.groundHeightIfDrawn(25.3, 45.7)).toBeUndefined();

    release();
    expect(scene3d.groundHeightIfDrawn(25.3, 45.7)).toBeUndefined();
  });

  it('answers on the edge between two tiles from the ground beside it', () => {
    const { engine: scene3d, release } = acquire();
    // Nothing on the meridian itself, nor on a parallel through the point: a corner of four tiles.
    scene().globe.terrainHeightAt = (longitude, latitude) =>
      longitude === 25.3 || latitude === 45.7 ? undefined : 1100;

    expect(scene3d.groundHeightIfDrawn(25.3, 45.7)).toBe(1100);
    expect(scene3d.groundHeight(25.3, 45.7)).toBe(1100);
    release();
  });

  it('does not believe a ground height the earth does not have', async () => {
    // Just after the camera arrives somewhere the globe answers from a very coarse tile, whose
    // mesh is a flat chord across many degrees of a curved planet — tens of kilometres below the
    // surface it stands for. Attaching an elevation model makes that more frequent, not less.
    const session = acquire();
    scene().globe.terrainHeight = -35_966;

    expect(session.engine.groundHeight(25.3, 45.7)).toBe(0);
    session.release();
  });

  it('cuts the excavation into the hillside rather than into a flat disc', async () => {
    const session = acquire();
    scene().globe.terrainHeightAt = apuseniRelief;

    session.engine.setCutawayFootprint(footprint());

    // Two points of the outline stand on 1100 m ground and two on 1400 m, and the wall reaches
    // just past the ground at each of them: an excavation cut into real relief has a rim that
    // follows the hillside, not a flat lid at one height.
    // Five, not four: a wall is a path and the ring is an outline, so the first point closes it.
    expect(wallTops()).toEqual([1102, 1402, 1402, 1102, 1102]);
    session.release();
  });

  it('rebuilds the excavation when elevation data arrives under an outline that has not moved', async () => {
    // The defect this exists for: the walls are built from the ground of the moment, and the
    // moment they are built is the moment the surface is at its coarsest. The outline is compared
    // point by point and never changes for a cave the viewer is still looking at, so without this
    // the excavation stays a wall stopping hundreds of metres under its own hillside for the life
    // of the scene.
    const session = acquire();
    session.engine.setCutawayFootprint(footprint());
    expect(wallTops()).toEqual([2, 2, 2, 2, 2]);

    scene().globe.terrainHeightAt = apuseniRelief;
    scene().globe.tileLoadProgressEvent.raise(0);

    expect(wallTops()).toEqual([1102, 1402, 1402, 1102, 1102]);
    session.release();
  });

  it('leaves the excavation alone while elevation tiles are still arriving', async () => {
    const session = acquire();
    session.engine.setCutawayFootprint(footprint());
    const built = currentFill();

    scene().globe.terrainHeightAt = apuseniRelief;
    scene().globe.tileLoadProgressEvent.raise(7);

    // Rebuilding on every progress report would discard and re-upload the geometry dozens of
    // times while a region loads. Only a settled surface is worth rebuilding for.
    expect(currentFill()).toBe(built);
    session.release();
  });

  it('does not rebuild the excavation when the ground has not really moved', async () => {
    const session = acquire();
    scene().globe.terrainHeightAt = apuseniRelief;
    session.engine.setCutawayFootprint(footprint());
    const built = currentFill();

    scene().globe.tileLoadProgressEvent.raise(0);

    expect(currentFill()).toBe(built);
    session.release();
  });

  it('keeps a rebuilt excavation hidden while the scene is showing the overlay', async () => {
    // The cutaway is a mode the viewer chooses. A rebuild that put the shaft back on screen would
    // stand a brown pit on unbroken hillside in the middle of a view nobody asked to cut.
    const session = acquire();
    session.engine.setCutawayFootprint(footprint());

    scene().globe.terrainHeightAt = apuseniRelief;
    scene().globe.tileLoadProgressEvent.raise(0);

    expect(currentFill()!.show).toBe(false);
    session.release();
  });

  it('keeps a rebuilt excavation on screen while the scene is showing the cutaway', async () => {
    const session = acquire();
    const { camera } = scene();
    camera.positionWC = { longitudeDegrees: 25.35, latitudeDegrees: 45.75, height: 9000 };
    camera.pitch = -Math.PI / 2.2;
    session.engine.setCutawayFootprint(footprint());
    session.engine.setSurfaceMode('cutaway');
    expect(session.engine.getSurfaceState().effective).toBe('cutaway');

    scene().globe.terrainHeightAt = apuseniRelief;
    scene().globe.tileLoadProgressEvent.raise(0);

    expect(currentFill()!.show).toBe(true);
    session.release();
  });

  it('hands the cutaway back once the camera turns out to be inside the hillside', async () => {
    // A camera at 900 m over ground that was the ellipsoid a moment ago and is 1400 m now is
    // under the surface, where no angle recovers the opening — only climbing back above it.
    const session = acquire();
    const { camera } = scene();
    camera.positionWC = { longitudeDegrees: 25.4, latitudeDegrees: 45.75, height: 900 };
    camera.pitch = -Math.PI / 2.2;
    session.engine.setCutawayFootprint(footprint());
    session.engine.setSurfaceMode('cutaway');
    expect(session.engine.getSurfaceState().effective).toBe('cutaway');

    scene().globe.terrainHeightAt = apuseniRelief;
    scene().render();

    expect(session.engine.getSurfaceState().effective).toBe('overlay');
    expect(session.engine.getSurfaceState().pausedBy).toBe('belowSurface');
    session.release();
  });
});

describe('a graphics context the browser takes away', () => {
  // The drawing surface of the most recently built scene, which is where the browser reports a
  // lost context — on the canvas itself rather than through the engine.
  function loseContext(): Event {
    const widgets = engine.engineState.widgets;
    const surface = widgets[widgets.length - 1].canvas as unknown as EventTarget;
    const event = new Event('webglcontextlost', { cancelable: true });
    surface.dispatchEvent(event);
    return event;
  }

  it('cancels the event, because a context is only restorable if the page asks for it', () => {
    const session = acquire();
    session.engine.subscribeContextLoss(() => {});

    const event = loseContext();

    // Not politeness: without this the surface is dead for good and no rebuild can get a context
    // for it again. A test rather than a comment because nothing else would ever fail if it went.
    expect(event.defaultPrevented).toBe(true);
  });

  it('asks for a rebuild the first time, and gives up when it happens again straight away', () => {
    const element = container();
    const first = acquire(element);
    const states: string[] = [];
    first.engine.subscribeContextLoss((state) => states.push(state));

    loseContext();
    expect(states).toEqual(['recovering']);

    // The rebuild: a new scene in the SAME surface, which is how the real recovery works.
    first.release();
    const second = acquire(element);
    second.engine.subscribeContextLoss((state) => states.push(state));
    second.engine.reportContextRecovered();

    loseContext();

    // The history has to survive the rebuild, or a machine that cannot hold a context at all
    // would be rebuilt for ever instead of the viewer being told once.
    expect(states).toEqual(['recovering', 'lost']);
  });

  it('stops reporting once the scene is released', () => {
    const session = acquire();
    const states: string[] = [];
    session.engine.subscribeContextLoss((state) => states.push(state));

    session.release();
    loseContext();

    expect(states).toEqual([]);
  });
});

describe('models the scene loads', () => {
  const scene = () => engine.engineState.widgets[0].scene;
  const MESH_URL = '/api/v1/files/mesh.glb?token=abc';
  const OTHER_URL = '/api/v1/files/other.glb?token=def';

  /** A cave whose zero plane is 1100 m up and whose highest point is fifty metres above that. */
  const anchor = () => ({
    longitude: 25.2,
    latitude: 45.5,
    altitudeM: 1100,
    surveyTopAltitudeM: 1150,
  });

  const anchored = { absolute: false, offsetM: 0 };
  const overRelief = { absolute: true, offsetM: 43 };

  const loadedModels = () =>
    scene().primitives.items.filter(
      (item): item is InstanceType<typeof engine.Model> => item instanceof engine.Model,
    );

  it('puts a model where the altitude rule says, and asks for a frame', async () => {
    const session = acquire();
    const before = scene().renderRequests;

    const loading = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });
    expect(session.engine.modelStatus('cave-mesh')).toBe('loading');
    engine.Model.deliver(MESH_URL);
    await loading;

    expect(session.engine.modelStatus('cave-mesh')).toBe('loaded');
    const [model] = loadedModels();
    expect(model.url).toBe(MESH_URL);
    expect(model.modelMatrix.origin.longitudeDegrees).toBe(25.2);
    expect(model.modelMatrix.origin.latitudeDegrees).toBe(45.5);
    // With no relief on the globe the top of the cave sits on the surface, so the mesh's own zero
    // plane hangs the fifty metres below it that the survey recorded — exactly where the survey
    // lines of the same cave are drawn. Its recorded 1100 m would be a kilometre in the air.
    expect(model.modelMatrix.origin.height).toBe(-50);
    // A wall mesh names nothing, so a click on it must reach the survey lines drawn through it.
    expect(model.allowPicking).toBe(false);
    // The scene draws only when asked; a model that landed between frames would be invisible.
    expect(scene().renderRequests).toBeGreaterThan(before);
    session.release();
  });

  it('counts the models it holds off what it draws, hidden ones included, and none once removed', async () => {
    const session = acquire();
    const first = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });
    const second = session.engine.loadModel('other-mesh', {
      url: `${MESH_URL}?other`,
      anchor: anchor(),
      placement: anchored,
    });
    engine.Model.deliver(MESH_URL);
    engine.Model.deliver(`${MESH_URL}?other`);
    await Promise.all([first, second]);
    // Something that is not a model does not count.
    scene().primitives.add({});
    // Asked of the scene the way a scripted recording's handle asks it.
    const held = session.engine as unknown as { loadedModelCount(): number };

    expect(held.loadedModelCount()).toBe(2);
    // Hidden is still on the graphics card.
    session.engine.setModelVisible('cave-mesh', false);
    expect(held.loadedModelCount()).toBe(2);
    session.engine.removeModel('cave-mesh');
    session.engine.removeModel('other-mesh');
    expect(held.loadedModelCount()).toBe(0);
    session.release();
  });

  it('draws a model where it was surveyed once the ground has relief', async () => {
    const session = acquire();

    const loading = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: overRelief,
    });
    engine.Model.deliver(MESH_URL);
    await loading;

    // Its real altitude, raised by the correction the elevation model needs. Nothing here is
    // relative to the cave's top any more: there is a hillside to put it inside.
    expect(loadedModels()[0].modelMatrix.origin.height).toBe(1143);
    session.release();
  });

  it('reads a model as already facing east, so its walls line up with its survey lines', async () => {
    const session = acquire();
    const loading = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });
    engine.Model.deliver(MESH_URL);
    await loading;

    expect(engine.engineState.modelRequests[0].forwardAxis).toBe(engine.Axis.X);
    session.release();
  });

  it('tints a model that arrives after the tint was asked for, and not one after it is taken off', async () => {
    const session = acquire();
    session.engine.setModelTint({ red: 0, green: 0, blue: 1, amount: 0.5 });
    const first = session.engine.loadModel('first', { url: MESH_URL, anchor: anchor(), placement: anchored });
    engine.Model.deliver(MESH_URL);
    await first;
    const [early] = loadedModels();
    // Walls arriving while a flyby has the caves coloured come in that colour.
    expect(early.color).toMatchObject({ css: 'rgb(0, 0, 255)' });
    expect(early.colorBlendAmount).toBe(0.5);

    session.engine.setModelTint(undefined);
    expect(early.color).toBeUndefined();
    const second = session.engine.loadModel('second', { url: OTHER_URL, anchor: anchor(), placement: anchored });
    engine.Model.deliver(OTHER_URL);
    await second;
    expect(loadedModels()[1].color).toBeUndefined();
    session.release();
  });

  it('gives the models under some ids a colour of their own over the common one, now and when they arrive', async () => {
    const session = acquire();
    const first = session.engine.loadModel('lit', { url: MESH_URL, anchor: anchor(), placement: anchored });
    engine.Model.deliver(MESH_URL);
    await first;
    const [lit] = loadedModels();
    session.engine.setModelTint({ red: 0.5, green: 0.5, blue: 0.5, amount: 0.8 });
    session.engine.setModelTintFor(['lit', 'later'], { red: 1, green: 0, blue: 0, amount: 0.6 });
    expect(lit.color).toMatchObject({ css: 'rgb(255, 0, 0)' });
    expect(lit.colorBlendAmount).toBe(0.6);

    // One loaded later under an id given a colour of its own comes in that colour; the others in the common one.
    const later = session.engine.loadModel('later', { url: OTHER_URL, anchor: anchor(), placement: anchored });
    engine.Model.deliver(OTHER_URL);
    await later;
    expect(loadedModels()[1].color).toMatchObject({ css: 'rgb(255, 0, 0)' });

    // An amount of 0 is its own colours while the rest stay tinted; undefined hands it back to the common tint.
    session.engine.setModelTintFor(['lit'], { red: 1, green: 0, blue: 0, amount: 0 });
    expect(lit.color).toBeUndefined();
    session.engine.setModelTintFor(['lit'], undefined);
    expect(lit.color).toMatchObject({ css: 'rgb(128, 128, 128)' });
    session.engine.setModelTint(undefined);
    expect(lit.color).toBeUndefined();
    expect(loadedModels()[1].color).toMatchObject({ css: 'rgb(255, 0, 0)' });
    session.release();
  });

  it('fills what has no ground with a colour, and puts the black back', () => {
    const session = acquire();
    const requested = scene().renderRequests;
    session.engine.setBackgroundColor('#9db4cc');
    expect(scene().backgroundColor).toMatchObject({ css: '#9db4cc', alpha: 1 });
    expect(scene().renderRequests).toBeGreaterThan(requested);
    session.engine.setBackgroundColor(undefined);
    expect(scene().backgroundColor).toMatchObject({ css: '#000000' });
    session.release();
  });

  it('tints every loaded model for a recording, and takes the tint off again', async () => {
    const session = acquire();
    const loading = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });
    engine.Model.deliver(MESH_URL);
    await loading;
    const [model] = loadedModels();
    const scene3d = session.engine;

    scene3d.setModelTint({ red: 1, green: 0.5, blue: 0, amount: 0.8 });
    expect(model.color).toMatchObject({ css: 'rgb(255, 128, 0)', alpha: 1 });
    // Mixed into the model's own colour, so its shading still shows.
    expect(model.colorBlendMode).toBe(engine.ColorBlendMode.MIX);
    expect(model.colorBlendAmount).toBe(0.8);

    scene3d.setModelTint({ red: 1, green: 0.5, blue: 0, amount: 0 });
    expect(model.color).toBeUndefined();
    scene3d.setModelTint({ red: 1, green: 0.5, blue: 0, amount: 0.4 });
    scene3d.setModelTint(undefined);
    expect(model.color).toBeUndefined();
    session.release();
  });

  it('hides and recolours the passages drawn at an estimated size, and nothing else', async () => {
    const session = acquire();
    const loading = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });
    engine.Model.deliver(MESH_URL);
    await loading;
    const [model] = loadedModels();

    // Asked before the model knows its nodes, and applied once it does.
    session.engine.setEstimatedPassages({ visible: false, color: 'walls' });
    expect(model.customShader).toBeUndefined();
    model.becomeReady(['walls', 'estimated']);

    expect(model.nodes.get('estimated')!.show).toBe(false);
    expect(model.nodes.get('walls')!.show).toBe(true);
    expect(model.show).toBe(true);
    // Recoloured to exactly the walls' own linear colour, by a shader reading the file's mark.
    const shader = model.customShader!;
    expect(shader.fragmentShaderText).toContain('fsInput.attributes.estimated');
    const colour = shader.uniforms.u_estimatedColor!.value as { x: number; y: number; z: number };
    expect([colour.x, colour.y, colour.z]).toEqual([0.72, 0.68, 0.62]);

    // Back to the built colour: no shader at all.
    session.engine.setEstimatedPassages({ visible: true, color: 'built' });
    expect(model.nodes.get('estimated')!.show).toBe(true);
    expect(model.customShader).toBeUndefined();
    session.release();
  });

  it('leaves a model with no estimated passages exactly as it was', async () => {
    const session = acquire();
    session.engine.setEstimatedPassages({ visible: false, color: '#3a7bd5' });
    const loading = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });
    engine.Model.deliver(MESH_URL);
    await loading;
    const [model] = loadedModels();
    model.becomeReady(['walls']);

    expect(model.customShader).toBeUndefined();
    expect(model.nodes.get('walls')!.show).toBe(true);
    session.release();
  });

  it('moves a loaded model when the ground changes, without reading the file again', async () => {
    const session = acquire();
    const loading = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });
    engine.Model.deliver(MESH_URL);
    await loading;

    session.engine.setModelPlacement(overRelief);

    expect(loadedModels()[0].modelMatrix.origin.height).toBe(1143);
    // The whole point: a survey mesh is tens of megabytes, and moving one is arithmetic on what is
    // already on the graphics card rather than a second download.
    expect(engine.engineState.modelRequests).toHaveLength(1);
    session.release();
  });

  it('places a model that was still being read against the ground as it now is', async () => {
    const session = acquire();
    const loading = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });

    // The elevation model attaches while the file is in the air, which the read cannot notice.
    session.engine.setModelPlacement(overRelief);
    engine.Model.deliver(MESH_URL);
    await loading;

    expect(loadedModels()[0].modelMatrix.origin.height).toBe(1143);
    session.release();
  });

  it('re-places rather than re-reads when the same file is asked for again', async () => {
    const session = acquire();
    const first = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });
    engine.Model.deliver(MESH_URL);
    await first;

    await session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: { ...anchor(), surveyTopAltitudeM: 1200 },
      placement: anchored,
    });

    expect(engine.engineState.modelRequests).toHaveLength(1);
    expect(loadedModels()[0].modelMatrix.origin.height).toBe(-100);
    session.release();
  });

  it('reports a file it could not read, and stays failed rather than looking empty', async () => {
    const session = acquire();

    const loading = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });
    const said = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    engine.Model.deliver(
      MESH_URL, new Error('Failed to load /api/v1/files/walls.glb?token=secret: the mesh could not be read'));

    await expect(loading).rejects.toThrow('the mesh could not be read');
    // Left where the application's error reports and the browser tests look, once, and without
    // the pass in the file's address.
    expect(said.mock.calls).toEqual([
      ['A model could not be drawn: Failed to load /api/v1/files/walls.glb the mesh could not be read'],
    ]);
    said.mockRestore();
    // The promise tells whoever asked; the status tells chrome drawn afterwards, which is what
    // turns a silently empty scene into a sentence a viewer can act on.
    expect(session.engine.modelStatus('cave-mesh')).toBe('failed');
    expect(loadedModels()).toHaveLength(0);
    session.release();
  });

  it('reports nothing for a file nobody is waiting for any more', async () => {
    const session = acquire();
    const loading = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });
    const said = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    session.engine.removeModel('cave-mesh');
    engine.Model.deliver(MESH_URL, new Error('the mesh could not be read'));

    await expect(loading).rejects.toThrow('the mesh could not be read');
    expect(said).not.toHaveBeenCalled();
    said.mockRestore();
    session.release();
  });

  it('reads the file again after a failure, because a retry is the whole point', async () => {
    const session = acquire();
    const failing = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });
    vi.spyOn(console, 'error').mockImplementation(() => undefined); // the failure is meant
    engine.Model.deliver(MESH_URL, new Error('the mesh could not be read'));
    await expect(failing).rejects.toThrow();

    const retry = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });
    engine.Model.deliver(MESH_URL);
    await retry;

    expect(engine.engineState.modelRequests).toHaveLength(2);
    expect(session.engine.modelStatus('cave-mesh')).toBe('loaded');
    session.release();
  });

  it('gives the graphics memory back when a model is removed, rather than hiding it', async () => {
    const session = acquire();
    const loading = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });
    engine.Model.deliver(MESH_URL);
    await loading;
    const [model] = loadedModels();

    session.engine.removeModel('cave-mesh');

    // Not `show = false`: a hidden model still holds every byte of its geometry on the card, and
    // getting that back is the entire reason a viewer turns a wall mesh off.
    expect(model.destroyed).toBe(true);
    expect(loadedModels()).toHaveLength(0);
    expect(session.engine.modelStatus('cave-mesh')).toBeUndefined();
    session.release();
  });

  it('hides a model without unloading it', async () => {
    const session = acquire();
    const loading = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });
    engine.Model.deliver(MESH_URL);
    await loading;

    session.engine.setModelVisible('cave-mesh', false);

    expect(loadedModels()[0].show).toBe(false);
    expect(loadedModels()[0].destroyed).toBe(false);
    expect(session.engine.modelStatus('cave-mesh')).toBe('loaded');
    session.release();
  });

  it('replaces what an id held when it is pointed at another file', async () => {
    const session = acquire();
    const first = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });
    engine.Model.deliver(MESH_URL);
    await first;
    const [replaced] = loadedModels();

    const second = session.engine.loadModel('cave-mesh', {
      url: OTHER_URL,
      anchor: anchor(),
      placement: anchored,
    });
    engine.Model.deliver(OTHER_URL);
    await second;

    expect(replaced.destroyed).toBe(true);
    expect(loadedModels()).toHaveLength(1);
    expect(loadedModels()[0].url).toBe(OTHER_URL);
    session.release();
  });

  it('drops a file that lands after the model was removed', async () => {
    const session = acquire();
    const loading = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });

    session.engine.removeModel('cave-mesh');
    const landed = engine.Model.deliver(MESH_URL)!;
    await loading;

    // Nobody is waiting for it, so it is thrown away rather than drawn — the alternative is a mesh
    // reappearing seconds after a viewer switched it off.
    expect(loadedModels()).toHaveLength(0);
    expect(session.engine.modelStatus('cave-mesh')).toBeUndefined();
    // Thrown away means destroyed: its buffers are on the graphics card whether or not it is drawn.
    expect(landed.destroyed).toBe(true);
  });

  it('does not put a file that lands after teardown into a scene that is gone', async () => {
    const session = acquire();
    const loading = session.engine.loadModel('cave-mesh', {
      url: MESH_URL,
      anchor: anchor(),
      placement: anchored,
    });

    session.release();
    const landed = engine.Model.deliver(MESH_URL)!;

    // The widget is destroyed and every one of its methods throws, so the read has to notice that
    // rather than reach into it — and it still releases what it fetched.
    await expect(loading).resolves.toBeUndefined();
    expect(landed.destroyed).toBe(true);
  });
});

describe('a picture of the scene', () => {
  const scene = () => engine.engineState.widgets[0].scene;

  it('draws a frame and reads it back in the same task, as a PNG', async () => {
    const session = acquire();
    const drawn = scene().framesDrawn;
    const asked = scene().renderRequests;

    const pending = session.engine.captureImage();

    // All of it has already happened, before anything was awaited. The drawing surface is not
    // kept between frames, so a read in any later task finds it blank and reports nothing wrong.
    expect(scene().framesDrawn).toBe(drawn + 1);
    expect(engine.engineState.captures).toHaveLength(1);
    expect(engine.engineState.captures[0]).toMatchObject({
      type: 'image/png',
      framesDrawn: drawn + 1,
      blank: false,
    });
    // The frame was asked for before it was drawn: this scene draws on demand, and told to render
    // with nothing changed it would have decided there was nothing to do.
    expect(scene().renderRequests).toBeGreaterThan(asked);

    const image = await pending;
    expect(image).toBe(engine.engineState.captures[0].blob);
    expect(image.type).toBe('image/png');
  });

  it('refuses when the surface cannot be read, rather than answering with an empty picture', async () => {
    const session = acquire();
    engine.engineState.captureFails = true;

    await expect(session.engine.captureImage()).rejects.toThrow(/could not be read/);
  });

  it('refuses once the scene has been closed, without reaching for what is gone', async () => {
    const session = acquire();
    const closed = session.engine;
    session.release();

    await expect(closed.captureImage()).rejects.toThrow(/closed/);
    expect(engine.engineState.captures).toEqual([]);
  });

  describe('a run of frames at a size of their own', () => {
    const widget = () => engine.engineState.widgets[0];
    const surface = () => widget().canvas as unknown as { clientWidth: number; clientHeight: number; width: number; height: number };

    it('draws the surface at exactly the frame\'s size while frames are taken, and puts it back after', () => {
      const session = acquire();
      // The element is 1200 by 800; a frame of that shape, and larger than it.
      session.engine.beginCapture({ width: 1920, height: 1280 });
      expect([surface().width, surface().height]).toEqual([1920, 1280]);
      // Nothing on the page changed size: only what is drawn into it.
      expect([surface().clientWidth, surface().clientHeight]).toEqual([1200, 800]);

      const drawn = scene().framesDrawn;
      const frame = session.engine.captureFrame();
      expect(frame).toBe(widget().canvas);
      // Drawn within the call, so the caller can read it before anything is awaited.
      expect(scene().framesDrawn).toBe(drawn + 1);
      expect(scene().surfaceHoldsFrame).toBe(true);
      session.engine.captureFrame();
      expect(scene().framesDrawn).toBe(drawn + 2);

      const asked = scene().renderRequests;
      session.engine.endCapture();
      expect([surface().width, surface().height]).toEqual([1200, 800]);
      expect(widget().resolutionScale).toBe(1);
      // The page is shown a frame at its own size again without waiting for the camera to move.
      expect(scene().renderRequests).toBeGreaterThan(asked);
    });

    it('lands on the size asked for whatever the element\'s own size', () => {
      const session = acquire();
      // Sizes whose quotient does not multiply back exactly are where a pixel goes missing.
      for (const [clientWidth, clientHeight, width, height] of [
        [896, 504, 1920, 1080],
        [333, 592, 1080, 1920],
        [1168, 657, 3840, 2160],
        [1280, 720, 320, 180],
        [546, 728, 810, 1080],
      ]) {
        surface().clientWidth = clientWidth;
        surface().clientHeight = clientHeight;
        session.engine.beginCapture({ width, height });
        expect([surface().width, surface().height]).toEqual([width, height]);
        session.engine.endCapture();
      }
    });

    it('refuses a frame of another shape than the scene\'s element, and changes nothing', () => {
      const session = acquire();
      expect(() => session.engine.beginCapture({ width: 1920, height: 1080 })).toThrow(/not the shape/);
      expect(() => session.engine.beginCapture({ width: 0, height: 800 })).toThrow(/whole number/);
      expect(() => session.engine.beginCapture({ width: 1200.5, height: 800 })).toThrow(/whole number/);
      expect(widget().resolutionScale).toBe(1);
      expect([surface().width, surface().height]).toEqual([1200, 800]);
      // And is still ready to take one of the right shape.
      session.engine.beginCapture({ width: 600, height: 400 });
      expect([surface().width, surface().height]).toEqual([600, 400]);
    });

    it('refuses a size the graphics card cannot draw, rather than hand back smaller frames unsaid', () => {
      const session = acquire();
      engine.engineState.surfaceLimit = 4096;
      expect(() => session.engine.beginCapture({ width: 6000, height: 4000 })).toThrow(/could not be made/);
      expect(widget().resolutionScale).toBe(1);
      expect([surface().width, surface().height]).toEqual([1200, 800]);
      expect(() => session.engine.captureFrame()).toThrow(/No frames/);
    });

    it('takes no frame outside a capture, and only one capture at a time', () => {
      const session = acquire();
      expect(() => session.engine.captureFrame()).toThrow(/No frames/);
      session.engine.beginCapture({ width: 1200, height: 800 });
      expect(() => session.engine.beginCapture({ width: 1200, height: 800 })).toThrow(/already/);
      session.engine.endCapture();
      // Ending one that is not open is what a caller does on its way out of every failure.
      expect(() => session.engine.endCapture()).not.toThrow();
    });

    it('stops rather than take frames of a new size when the scene is resized under it', () => {
      const session = acquire();
      session.engine.beginCapture({ width: 1920, height: 1280 });
      session.engine.captureFrame();
      // The window was resized: the element is another size, and the surface follows it.
      surface().clientWidth = 900;
      surface().clientHeight = 600;
      const drawn = scene().framesDrawn;
      expect(() => session.engine.captureFrame()).toThrow(/changed size/);
      expect(scene().framesDrawn).toBe(drawn);
      session.engine.endCapture();
      expect([surface().width, surface().height]).toEqual([900, 600]);
    });

    it('refuses once the scene has been closed, and ends quietly', () => {
      const session = acquire();
      const closed = session.engine;
      closed.beginCapture({ width: 1200, height: 800 });
      session.release();
      expect(() => closed.captureFrame()).toThrow(/closed/);
      expect(() => closed.beginCapture({ width: 1200, height: 800 })).toThrow(/closed/);
      expect(() => closed.endCapture()).not.toThrow();
    });
  });

  it('names the credits of the layers being drawn, bottom first, and of no others', async () => {
    const session = acquire();
    session.engine.addImageryLayer('base:1', {
      urlTemplate: 'https://a/{z}/{x}/{y}',
      attribution: '© Base maps',
    });
    session.engine.addImageryLayer('overlay:2', {
      urlTemplate: 'https://b/{z}/{x}/{y}',
      attribution: '© Trails',
      visible: false,
    });
    // A layer nobody configured a credit for has none to show.
    session.engine.addImageryLayer('overlay:3', { urlTemplate: 'https://c/{z}/{x}/{y}' });
    session.engine.addImageOverlayLayer('raster:4', {
      imageUrl: 'blob:sheet',
      bounds: [25, 45, 26, 46],
      attribution: '© Survey sheet',
    });

    // The hidden layer is in no frame, so its credit is on no picture.
    expect(session.engine.getVisibleCredits()).toEqual(['© Base maps', '© Survey sheet']);

    // Shown again, and faded: its pixels are in the picture however faintly, so it is credited.
    session.engine.setImageryLayerVisible('overlay:2', true);
    session.engine.setImageryLayerOpacity('overlay:2', 0.2);
    expect(session.engine.getVisibleCredits()).toEqual([
      '© Base maps',
      '© Trails',
      '© Survey sheet',
    ]);

    session.engine.removeImageryLayer('base:1');
    expect(session.engine.getVisibleCredits()).toEqual(['© Trails', '© Survey sheet']);
  });

  it('credits the elevation model while it is the ground, and not once it is gone', async () => {
    const session = acquire();
    expect(session.engine.getVisibleCredits()).toEqual([]);

    await session.engine.setTerrainSource({ url: '/terrain/', attribution: '© Copernicus' });
    session.engine.addImageryLayer('base:1', {
      urlTemplate: 'https://a/{z}/{x}/{y}',
      attribution: '© Base maps',
    });
    // The ground's credit after the imagery's, whichever was attached first.
    expect(session.engine.getVisibleCredits()).toEqual(['© Base maps', '© Copernicus']);

    await session.engine.setTerrainSource(undefined);
    expect(session.engine.getVisibleCredits()).toEqual(['© Base maps']);
  });

  it('does not credit an elevation model that could not be read', async () => {
    const session = acquire();
    engine.engineState.terrainFailures.add('/missing/');

    await expect(
      session.engine.setTerrainSource({ url: '/missing/', attribution: '© Nobody' }),
    ).rejects.toThrow();

    // The globe is still the smooth one, and a picture of it owes that source nothing.
    expect(session.engine.getVisibleCredits()).toEqual([]);
  });
});

describe('point clouds the scene loads', () => {
  const scene = () => engine.engineState.widgets[0].scene;
  const TILES_URL = '/api/v1/survey-models/s1/tiles/tileset.json?token=abc';
  const OTHER_URL = '/api/v1/survey-models/s2/tiles/tileset.json?token=def';

  /** A scan whose origin is at 1100 m, in a cave whose top is fifty metres above, facing 30° east of north. */
  const anchor = () => ({
    longitude: 25.2,
    latitude: 45.5,
    altitudeM: 1100,
    surveyTopAltitudeM: 1150,
    headingDeg: 30,
  });
  const anchored = { absolute: false, offsetM: 0 };
  const overRelief = { absolute: true, offsetM: 43 };
  const detail = { maximumScreenSpaceError: 16, cacheBytes: 512 * 1024 * 1024 };

  const loadedClouds = () =>
    scene().primitives.items.filter(
      (item): item is InstanceType<typeof engine.Cesium3DTileset> => item instanceof engine.Cesium3DTileset,
    );

  it('reads the tileset with shading on, places it by the altitude rule and turns it to its bearing', async () => {
    const session = acquire();
    const before = scene().renderRequests;

    const loading = session.engine.loadPointCloud('scan', { url: TILES_URL, anchor: anchor(), placement: anchored, detail });
    expect(session.engine.pointCloudStatus('scan')).toBe('loading');
    engine.Cesium3DTileset.deliver(TILES_URL);
    await loading;

    expect(session.engine.pointCloudStatus('scan')).toBe('loaded');
    const [cloud] = loadedClouds();
    expect(cloud.url).toBe(TILES_URL);
    // Attenuation and eye-dome lighting together: the second does nothing without the first.
    expect(cloud.pointCloudShading).toEqual({ attenuation: true, eyeDomeLighting: true });
    expect(cloud.maximumScreenSpaceError).toBe(16);
    expect(cloud.cacheBytes).toBe(512 * 1024 * 1024);
    // The same vertical answer a mesh of this cave gets: hung fifty metres below the surface.
    expect(cloud.modelMatrix.origin.longitudeDegrees).toBe(25.2);
    expect(cloud.modelMatrix.origin.height).toBe(-50);
    // And the one thing a mesh never has: the frame is turned by the scan's bearing.
    expect(cloud.modelMatrix.headingDegrees).toBeCloseTo(30);
    expect(scene().renderRequests).toBeGreaterThan(before);
    session.release();
  });

  it('turns the frame by a fitted tilt as well as the bearing', async () => {
    const session = acquire();
    const loading = session.engine.loadPointCloud('scan', {
      url: TILES_URL,
      anchor: { ...anchor(), pitchDeg: 2.5, rollDeg: -1.5 },
      placement: anchored,
      detail,
    });
    engine.Cesium3DTileset.deliver(TILES_URL);
    await loading;

    const [cloud] = loadedClouds();
    expect(cloud.modelMatrix.headingDegrees).toBeCloseTo(30);
    expect(cloud.modelMatrix.pitchDegrees).toBeCloseTo(2.5);
    expect(cloud.modelMatrix.rollDegrees).toBeCloseTo(-1.5);
    session.release();
  });

  it('colours by height unless told otherwise, and never with any transparency', async () => {
    const session = acquire();
    const loading = session.engine.loadPointCloud('scan', { url: TILES_URL, anchor: anchor(), placement: anchored, detail });
    engine.Cesium3DTileset.deliver(TILES_URL);
    await loading;

    const [cloud] = loadedClouds();
    const height = cloud.style!.style.color!;
    // The ramp reads the world position along the cloud's up axis, not the tile-relative one.
    expect(height).toContain('POSITION_ABSOLUTE');
    expect(height).toContain('dot(');
    expect(height).not.toMatch(/, 0\.[0-9]+\)\s*$/);

    session.engine.setPointCloudStyle('scan', { colorBy: 'intensity', intensityMax: 4095 });
    expect(cloud.style!.style.color).toContain('${intensity}');
    expect(cloud.style!.style.color).toContain('4095');

    session.engine.setPointCloudStyle('scan', { colorBy: 'rgb' });
    expect(cloud.style!.style.color).toBe('${COLOR}');
    session.release();
  });

  it('moves a loaded cloud with the models when the ground changes, without reading it again', async () => {
    const session = acquire();
    const loading = session.engine.loadPointCloud('scan', { url: TILES_URL, anchor: anchor(), placement: anchored, detail });
    engine.Cesium3DTileset.deliver(TILES_URL);
    await loading;

    session.engine.setModelPlacement(overRelief);

    expect(loadedClouds()[0].modelMatrix.origin.height).toBe(1143);
    expect(loadedClouds()[0].modelMatrix.headingDegrees).toBeCloseTo(30);
    expect(engine.engineState.pointCloudRequests).toHaveLength(1);
    session.release();
  });

  it('draws a scan’s centreline under the cloud’s own transform once the tiles land, moves it with the cloud and takes it away with it', async () => {
    const session = acquire();
    const centrelineOf = () =>
      scene().primitives.items.find(
        (item): item is InstanceType<typeof engine.PolylineCollection> =>
          item instanceof engine.PolylineCollection && item.polylines.some((line) => line.id === 'scan-centreline'),
      );
    const loading = session.engine.loadPointCloud('scan', { url: TILES_URL, anchor: anchor(), placement: anchored, detail });
    // The line arrives while the tiles are still being read: kept, not drawn alone where no scan is yet.
    void session.engine.loadPointCloud('scan', {
      url: TILES_URL,
      anchor: anchor(),
      placement: anchored,
      detail,
      centreline: [
        { x: 0, y: 0, z: 0 },
        { x: 4, y: 3, z: -1 },
        { x: 9, y: 3, z: -2 },
      ],
    });
    expect(centrelineOf()).toBeUndefined();
    engine.Cesium3DTileset.deliver(TILES_URL);
    await loading;

    const line = centrelineOf()!;
    expect(line.polylines[0].positions).toHaveLength(3);
    // In the tiles' own metres, under the very transform the cloud is drawn with.
    expect(line.polylines[0].positions[1]).toMatchObject({ x: 4, y: 3, z: -1 });
    expect(line.modelMatrix).toEqual(loadedClouds()[0].modelMatrix);

    session.engine.setModelPlacement(overRelief);
    expect(line.modelMatrix!.origin.height).toBe(1143);
    expect(engine.engineState.pointCloudRequests).toHaveLength(1);

    session.engine.removePointCloud('scan');
    expect(centrelineOf()).toBeUndefined();
    session.release();
  });

  it('re-places the same tileset under the same id instead of reading it twice', async () => {
    const session = acquire();
    const first = session.engine.loadPointCloud('scan', { url: TILES_URL, anchor: anchor(), placement: anchored, detail });
    engine.Cesium3DTileset.deliver(TILES_URL);
    await first;

    await session.engine.loadPointCloud('scan', {
      url: TILES_URL,
      anchor: { ...anchor(), headingDeg: 90 },
      placement: anchored,
      detail,
    });

    expect(engine.engineState.pointCloudRequests).toHaveLength(1);
    expect(loadedClouds()).toHaveLength(1);
    expect(loadedClouds()[0].modelMatrix.headingDegrees).toBeCloseTo(90);
    session.release();
  });

  it('applies a new detail budget to every loaded cloud and to the next one read', async () => {
    const session = acquire();
    const loading = session.engine.loadPointCloud('scan', { url: TILES_URL, anchor: anchor(), placement: anchored, detail });
    engine.Cesium3DTileset.deliver(TILES_URL);
    await loading;

    session.engine.setPointCloudDetail({ maximumScreenSpaceError: 32, cacheBytes: 1024 });
    expect(loadedClouds()[0].maximumScreenSpaceError).toBe(32);
    expect(loadedClouds()[0].cacheBytes).toBe(1024);

    const second = session.engine.loadPointCloud('other', {
      url: OTHER_URL,
      anchor: anchor(),
      placement: anchored,
      detail: { maximumScreenSpaceError: 8, cacheBytes: 2048 },
    });
    engine.Cesium3DTileset.deliver(OTHER_URL);
    await second;
    // The budget handed with the load is the one in force from then on, for both.
    expect(loadedClouds()[1].maximumScreenSpaceError).toBe(8);
    expect(loadedClouds()[0].maximumScreenSpaceError).toBe(32);
    session.release();
  });

  it('gives the tiles back when a cloud is removed, and hides one without unloading it', async () => {
    const session = acquire();
    const loading = session.engine.loadPointCloud('scan', { url: TILES_URL, anchor: anchor(), placement: anchored, detail });
    engine.Cesium3DTileset.deliver(TILES_URL);
    await loading;
    const [cloud] = loadedClouds();

    session.engine.setPointCloudVisible('scan', false);
    expect(cloud.show).toBe(false);
    expect(cloud.destroyed).toBe(false);

    session.engine.removePointCloud('scan');
    expect(cloud.destroyed).toBe(true);
    expect(loadedClouds()).toHaveLength(0);
    expect(session.engine.pointCloudStatus('scan')).toBeUndefined();
    // Removing what is not there is not an error.
    session.engine.removePointCloud('scan');
    session.release();
  });

  it('drops a tileset that lands after the cloud was removed, and marks one that could not be read', async () => {
    const session = acquire();
    const loading = session.engine.loadPointCloud('scan', { url: TILES_URL, anchor: anchor(), placement: anchored, detail });
    session.engine.removePointCloud('scan');
    engine.Cesium3DTileset.deliver(TILES_URL);
    await loading;
    expect(loadedClouds()).toHaveLength(0);

    const failing = session.engine.loadPointCloud('scan', { url: OTHER_URL, anchor: anchor(), placement: anchored, detail });
    vi.spyOn(console, 'error').mockImplementation(() => undefined); // the failure is meant
    engine.Cesium3DTileset.deliver(OTHER_URL, new Error('404'));
    await expect(failing).rejects.toThrow('404');
    expect(session.engine.pointCloudStatus('scan')).toBe('failed');
    session.release();
  });

  it('does not put a tileset that lands after teardown into a scene that is gone', async () => {
    const session = acquire();
    const loading = session.engine.loadPointCloud('scan', { url: TILES_URL, anchor: anchor(), placement: anchored, detail });
    session.release();
    engine.Cesium3DTileset.deliver(TILES_URL);
    await loading;
    expect(engine.engineState.widgets[0].destroyCount).toBe(1);
  });
});

describe('a scan on its own', () => {
  const TILES_URL = '/api/v1/survey-models/s1/tiles/tileset.json?token=abc';
  const detail = { maximumScreenSpaceError: 32, cacheBytes: 128 * 1024 * 1024 };

  it('is built with no globe, no sky and no basemap', () => {
    const local = createLocalScan3D(container());
    const options = engine.engineState.widgetOptions.at(-1)!;
    expect(options.globe).toBe(false);
    expect(options.skyBox).toBe(false);
    expect(options.skyAtmosphere).toBe(false);
    expect(options.baseLayer).toBe(false);
    expect(options.requestRenderMode).toBe(true);
    local.destroy();
    expect(local.isDestroyed()).toBe(true);
    local.destroy(); // twice is a no-op
  });

  it('reads the tileset at the synthetic origin, shaded, and parks the camera orbiting its centre', async () => {
    const local = createLocalScan3D(container());
    const scene = engine.engineState.widgets.at(-1)!.scene;

    const loading = local.load({ url: TILES_URL, detail });
    expect(local.status()).toBe('loading');
    engine.Cesium3DTileset.deliver(TILES_URL);
    await loading;

    expect(local.status()).toBe('loaded');
    const [cloud] = scene.primitives.items as InstanceType<typeof engine.Cesium3DTileset>[];
    expect(cloud.modelMatrix.origin).toEqual({ longitudeDegrees: 0, latitudeDegrees: 0, height: 0 });
    expect(cloud.pointCloudShading).toEqual({ attenuation: true, eyeDomeLighting: true });
    expect(cloud.maximumScreenSpaceError).toBe(32);
    // The camera is locked to a frame at the cloud's centre: with no planet to orbit, that is
    // what the default drag turns around.
    expect(scene.camera.lookingAt).toBeDefined();
    expect(scene.camera.lookingAt!.transform.origin).toEqual(cloud.boundingSphere.center);
    expect((scene.camera.lookingAt!.offset as { range: number }).range).toBeGreaterThan(cloud.boundingSphere.radius);

    local.setStyle({ colorBy: 'intensity' });
    expect(cloud.style!.style.color).toContain('${intensity}');
    local.setDetail({ maximumScreenSpaceError: 8, cacheBytes: 1 });
    expect(cloud.cacheBytes).toBe(1);
    local.destroy();
  });

  it('measures the distance between two clicks on the drawn cloud, and clears when turned off', async () => {
    const local = createLocalScan3D(container());
    const scene = engine.engineState.widgets.at(-1)!.scene;
    const loading = local.load({ url: TILES_URL, detail });
    engine.Cesium3DTileset.deliver(TILES_URL);
    await loading;
    const reported: unknown[] = [];
    local.subscribeMeasurement((measurement) => reported.push(measurement));
    const at = (x: number, y: number, z: number) =>
      new engine.Cartesian3(x, y, z) as unknown as typeof scene.pickedPosition;

    // No handler listens until the measure is on: an ordinary drag must not take points.
    const handlersBefore = engine.engineState.eventHandlers.length;
    local.setMeasuring(true);
    local.setMeasuring(true); // twice is one handler
    expect(engine.engineState.eventHandlers).toHaveLength(handlersBefore + 1);
    const handler = engine.engineState.eventHandlers.at(-1)!;
    const click = () => handler.raise(engine.ScreenSpaceEventType.LEFT_CLICK, { position: new engine.Cartesian2(10, 10) });

    // A click on the void — no depth under the pointer — takes nothing.
    scene.pickedPosition = undefined;
    click();
    expect(local.measurement()).toBeUndefined();

    scene.pickedPosition = at(0, 0, 0);
    click();
    expect(local.measurement()).toEqual({ points: 1 });

    scene.pickedPosition = at(3, 4, 0);
    click();
    expect(local.measurement()).toEqual({ points: 2, distanceM: 5 });
    const lines = scene.primitives.items.find((item) => item instanceof engine.PolylineCollection) as InstanceType<
      typeof engine.PolylineCollection
    >;
    expect(lines.polylines).toHaveLength(1);
    expect(lines.polylines[0].positions).toHaveLength(2);
    expect(lines.polylines[0].width).toBe(3);

    // A third click is a new measurement, not a longer path.
    scene.pickedPosition = at(1, 1, 1);
    click();
    expect(local.measurement()).toEqual({ points: 1 });
    expect(lines.polylines).toHaveLength(0);

    local.setMeasuring(false);
    expect(local.measurement()).toBeUndefined();
    expect(handler.destroyed).toBe(true);
    expect(reported).toEqual([{ points: 1 }, { points: 2, distanceM: 5 }, undefined, { points: 1 }, undefined]);
    local.destroy();
  });

  it('picks a point in the tiles’ own metres, one click at a time, and marks the points it is given', async () => {
    const local = createLocalScan3D(container());
    const scene = engine.engineState.widgets.at(-1)!.scene;
    const loading = local.load({ url: TILES_URL, detail });
    engine.Cesium3DTileset.deliver(TILES_URL);
    await loading;
    const picked: unknown[] = [];
    local.subscribePick((point) => picked.push(point));
    const at = (x: number, y: number, z: number) =>
      new engine.Cartesian3(x, y, z) as unknown as typeof scene.pickedPosition;

    local.setMeasuring(true);
    const measureHandler = engine.engineState.eventHandlers.at(-1)!;
    // Picking and the measure share the click: arming one puts the other away.
    local.setPicking(true);
    expect(measureHandler.destroyed).toBe(true);
    const handler = engine.engineState.eventHandlers.at(-1)!;
    const click = () => handler.raise(engine.ScreenSpaceEventType.LEFT_CLICK, { position: new engine.Cartesian2(5, 5) });

    scene.pickedPosition = undefined;
    click(); // the void takes nothing
    scene.pickedPosition = at(1.5, -2, 0.25);
    click();
    expect(picked).toEqual([{ x: 1.5, y: -2, z: 0.25 }]);

    local.setPicking(false);
    expect(handler.destroyed).toBe(true);

    local.setMarks([
      { x: 0, y: 0, z: 0 },
      { x: 1, y: 1, z: 1 },
    ]);
    const marks = scene.primitives.items.find((item) => item instanceof engine.PolylineCollection) as InstanceType<
      typeof engine.PolylineCollection
    >;
    // A cross of three short segments per point.
    expect(marks.polylines).toHaveLength(6);
    local.setMarks([]);
    expect(marks.polylines).toHaveLength(0);

    // The centreline goes under the scene's fixed frame, exactly as the tiles do.
    local.setCentreline([
      { x: 0, y: 0, z: 0 },
      { x: 2, y: 1, z: 0 },
    ]);
    const centreline = () =>
      scene.primitives.items.find(
        (item): item is InstanceType<typeof engine.PolylineCollection> =>
          item instanceof engine.PolylineCollection && item.polylines.some((polyline) => polyline.id === 'scan-centreline'),
      );
    expect(centreline()!.polylines[0].positions).toHaveLength(2);
    expect(centreline()!.modelMatrix).toBeDefined();
    local.setCentreline([]);
    expect(centreline()).toBeUndefined();
    local.destroy();
  });

  it('draws a survey in the tiles’ own frame, names the stations asked for, and answers a click near one', async () => {
    const local = createLocalScan3D(container());
    const scene = engine.engineState.widgets.at(-1)!.scene;
    const loading = local.load({ url: TILES_URL, detail });
    engine.Cesium3DTileset.deliver(TILES_URL);
    await loading;
    const drawn = <T,>(kind: new (...args: never[]) => T) =>
      scene.primitives.items.filter((item): item is T => item instanceof (kind as unknown as new () => object));
    const picked: string[] = [];
    local.subscribeSurveyPick((station) => picked.push(station));
    const handlersBefore = engine.engineState.eventHandlers.length;

    local.setSurveyLabels(['b', 'not in this survey']);
    local.setSurvey({
      stations: [
        { name: 'a', x: 0, y: 0, z: 0 },
        { name: 'b', x: 100, y: 0, z: -5 },
        { name: 'c', x: 100, y: 200, z: -5 },
      ],
      legs: [
        { from: 0, to: 1, color: '#00ff00' },
        { from: 1, to: 2 },
        { from: 2, to: 1 }, // two alike, which must not share what each of them destroys
        { from: 0, to: 2, surface: true, color: '#00ff00' },
      ],
    });

    const [legs] = drawn(engine.PolylineCollection);
    const [marks] = drawn(engine.PointPrimitiveCollection);
    const [names] = drawn(engine.LabelCollection);
    const [cloud] = drawn(engine.Cesium3DTileset);
    // Under the very frame the tiles are drawn in, or it would lie beside the cave.
    for (const collection of [legs, marks, names]) {
      expect(collection.modelMatrix).toEqual(cloud.modelMatrix);
    }
    expect(legs.polylines.map((leg) => (leg.positions[1] as unknown as { y: number }).y)).toEqual([0, 200, 0, 200]);
    const colours = legs.polylines.map((leg) => leg.material.uniforms.color as { css: string; alpha: number });
    expect(colours[0].css).toBe('#00ff00');
    expect(colours[1].css).not.toBe('#00ff00');
    expect(colours[0].alpha).toBe(1);
    expect(colours[3].alpha).toBeLessThan(1);
    expect(marks.points).toHaveLength(3);
    expect(names.labels.map((label) => label.text)).toEqual(['b']);

    // The screen as a plan of the survey, a pixel to the metre.
    const { worldToWindowCoordinates } = engine.SceneTransforms;
    engine.SceneTransforms.worldToWindowCoordinates = (_scene, position) => {
      const { x, y } = position as unknown as { x: number; y: number };
      return new engine.Cartesian2(x, y);
    };
    try {
      expect(engine.engineState.eventHandlers).toHaveLength(handlersBefore + 1);
      const handler = engine.engineState.eventHandlers.at(-1)!;
      const click = (x: number, y: number) =>
        handler.raise(engine.ScreenSpaceEventType.LEFT_CLICK, { position: new engine.Cartesian2(x, y) });
      click(97, 3);
      click(50, 60); // near nothing
      expect(picked).toEqual(['b']);

      // The measure and the picking of points own the click while they are on.
      local.setMeasuring(true);
      click(0, 0);
      local.setMeasuring(false);
      local.setPicking(true);
      click(0, 0);
      local.setPicking(false);
      expect(picked).toEqual(['b']);
      click(0, 0);
      expect(picked).toEqual(['b', 'a']);

      local.goToSurveyStation('c');
      expect(scene.camera.lookingAt!.transform.origin).toMatchObject({ x: 100, y: 200, z: -5 });
      const { lookingAt } = scene.camera;
      local.goToSurveyStation('nowhere');
      expect(scene.camera.lookingAt).toBe(lookingAt);

      local.setSurvey(null);
      expect(handler.destroyed).toBe(true);
    } finally {
      engine.SceneTransforms.worldToWindowCoordinates = worldToWindowCoordinates;
    }
    expect(drawn(engine.PolylineCollection)).toHaveLength(0);
    expect(drawn(engine.PointPrimitiveCollection)).toHaveLength(0);
    expect(drawn(engine.LabelCollection)).toHaveLength(0);
    local.destroy();
  });

  it('keeps drawing until the letters of the names are there, and no longer', async () => {
    const local = createLocalScan3D(container());
    const scene = engine.engineState.widgets.at(-1)!.scene;
    const loading = local.load({ url: TILES_URL, detail });
    engine.Cesium3DTileset.deliver(TILES_URL);
    await loading;
    const listenersBefore = scene.postRender.listeners.size;
    const survey = { stations: [{ name: 'a', x: 0, y: 0, z: 0 }], legs: [] };
    const names = () =>
      scene.primitives.items.find(
        (item): item is InstanceType<typeof engine.LabelCollection> => item instanceof engine.LabelCollection,
      )!;
    /** How many more frames a drawn frame asked for. */
    const askedBy = () => {
      const before = scene.renderRequests;
      scene.render();
      return scene.renderRequests - before;
    };
    local.setSurveyLabels(['a']);
    local.setSurvey(survey);

    expect([askedBy(), askedBy()]).toEqual([1, 1]);
    names().ready = true;
    expect(askedBy()).toBe(1); // the one that shows them
    expect(askedBy()).toBe(0);
    expect(scene.postRender.listeners.size).toBe(listenersBefore);

    // Names taken away are waited for no longer.
    local.setSurvey(survey);
    local.setSurvey(null);
    expect(askedBy()).toBe(0);
    expect(scene.postRender.listeners.size).toBe(listenersBefore);

    // Letters that never come do not keep it drawing for ever.
    local.setSurvey(survey);
    for (let frame = 0; frame < 200; frame += 1) {
      scene.render();
    }
    expect(names().ready).toBe(false);
    expect(askedBy()).toBe(0);
    expect(scene.postRender.listeners.size).toBe(listenersBefore);
    local.destroy();
  });

  it('reports a tileset that could not be read, and drops one that lands after teardown', async () => {
    const local = createLocalScan3D(container());
    const failing = local.load({ url: TILES_URL, detail });
    vi.spyOn(console, 'error').mockImplementation(() => undefined); // the failure is meant
    engine.Cesium3DTileset.deliver(TILES_URL, new Error('403'));
    await expect(failing).rejects.toThrow('403');
    expect(local.status()).toBe('failed');

    const late = local.load({ url: TILES_URL, detail });
    local.destroy();
    engine.Cesium3DTileset.deliver(TILES_URL);
    await late;
    expect(local.status()).toBeUndefined();
  });
});

describe('vertical exaggeration', () => {
  // Every height that crosses the engine contract is in true metres at every factor; the scene
  // stretches what it draws and unstretches what it reads back, at its boundary and nowhere else.
  // These cases go through each way in and each way out, at a factor above one and one below it,
  // and check both what the library was handed and what a caller is told.
  const scene = () => engine.engineState.widgets[0].scene;
  const drawFrame = () => scene().render();
  const FACTORS = [2, 0.5] as const;
  /** Decimal places for a height: the round trips are arithmetic, exact to well inside a millimetre. */
  const MM = 3;

  const camera = { longitude: 25.3, latitude: 45.7, height: 1800, heading: 30, pitch: -45, roll: 0 };

  const flatLines = () =>
    scene().primitives.items.find(
      (item): item is InstanceType<typeof engine.PolylineCollection> =>
        item instanceof engine.PolylineCollection,
    )!;
  const markerBatch = () =>
    scene().primitives.items.find(
      (item): item is InstanceType<typeof engine.BillboardCollection> =>
        item instanceof engine.BillboardCollection,
    )!;
  const leg = (height: number) => ({
    positions: [
      { longitude: 25.44, latitude: 45.53, height },
      { longitude: 25.441, latitude: 45.53, height: height - 10 },
    ],
    widthPixels: 2,
    color: '#7a1f1f',
    id: 'leg',
  });

  it('starts at true height, and hands the library its own factor about the ellipsoid', () => {
    const session = acquire();
    expect(session.engine.getVerticalExaggeration()).toBe(1);
    expect(scene().verticalExaggeration).toBe(1);

    session.engine.setVerticalExaggeration(2);

    expect(session.engine.getVerticalExaggeration()).toBe(2);
    // The ground, models and the tiles of scans are stretched by the library itself, by the same
    // number, and about the ellipsoid rather than about some height of its own choosing.
    expect(scene().verticalExaggeration).toBe(2);
    expect(scene().verticalExaggerationRelativeHeight).toBe(0);
    session.release();
  });

  it('keeps the factor in its range, ignores what is not a number, and asks for a frame only on a change', () => {
    const session = acquire();
    const before = scene().renderRequests;

    session.engine.setVerticalExaggeration(1);
    // The factor in force again is what a flyby holding it steady asks every frame: nothing.
    expect(scene().renderRequests).toBe(before);

    session.engine.setVerticalExaggeration(12);
    expect(session.engine.getVerticalExaggeration()).toBe(5);
    expect(scene().renderRequests).toBeGreaterThan(before);

    session.engine.setVerticalExaggeration(0.1);
    expect(session.engine.getVerticalExaggeration()).toBe(0.5);

    session.engine.setVerticalExaggeration(Number.NaN);
    expect(session.engine.getVerticalExaggeration()).toBe(0.5);
    session.release();
  });

  it('costs nothing when the factor has not changed, so a flyby can set it on every frame', () => {
    const session = acquire();
    const source = session.engine.createPolylineSource('centerlines');
    source.replace([leg(700)]);
    session.engine.setVerticalExaggeration(2);
    const drawn = flatLines().polylines[0];
    const before = scene().renderRequests;

    session.engine.setVerticalExaggeration(2);

    // The same line object: nothing was rebuilt, and no frame was asked for.
    expect(flatLines().polylines[0]).toBe(drawn);
    expect(scene().renderRequests).toBe(before);
    session.release();
  });

  for (const factor of FACTORS) {
    describe(`at ×${factor}`, () => {
      it('places the camera at the stretched height and reads it back true', () => {
        const session = acquire();
        session.engine.setVerticalExaggeration(factor);

        session.engine.setCamera(camera);

        expect(scene().camera.positionWC.height).toBeCloseTo(1800 * factor, MM);
        const read = session.engine.getCamera();
        for (const key of Object.keys(camera) as (keyof typeof camera)[]) {
          expect(read[key]).toBeCloseTo(camera[key], key === 'height' ? MM : 9);
        }
        session.release();
      });

      it('keeps the camera over the same ground at the same true height when the factor changes', () => {
        const session = acquire();
        session.engine.setCamera(camera);

        session.engine.setVerticalExaggeration(factor);

        const read = session.engine.getCamera();
        expect(read.longitude).toBeCloseTo(camera.longitude, 9);
        expect(read.latitude).toBeCloseTo(camera.latitude, 9);
        expect(read.height).toBeCloseTo(camera.height, MM);
        expect(read.heading).toBeCloseTo(camera.heading, 9);
        expect(read.pitch).toBeCloseTo(camera.pitch, 9);
        // Stretched with everything else: as many times higher over the stretched ground.
        expect(scene().camera.positionWC.height).toBeCloseTo(camera.height * factor, MM);
        // A flight under way was aimed under the old factor, and is called off rather than landed.
        expect(scene().camera.flightsCancelled).toBe(1);
        session.release();
      });

      it('draws a marker at a height that many times higher, and puts it on screen from its true height', () => {
        const session = acquire();
        // A camera only a hundred metres over the marker: drawn at the wrong height, the marker
        // lands on the wrong side of the camera and has no pixel at all.
        session.engine.setCamera({ ...camera, height: 1100, heading: 0, pitch: -90 });
        session.engine.setVerticalExaggeration(factor);
        const source = session.engine.createMarkerSource('entrances');

        source.replace([
          { position: { longitude: 25.3, latitude: 45.7, height: 1000 }, image: 'a.png', id: 'raised' },
        ]);

        const billboard = markerBatch().billboards[0];
        expect(billboard.position.height).toBeCloseTo(1000 * factor, MM);
        expect(billboard.heightReference).toBe(engine.HeightReference.NONE);
        const asked = session.engine.positionToScreen({ longitude: 25.3, latitude: 45.7, height: 1000 });
        const drawn = engine.SceneTransforms.worldToWindowCoordinates(scene(), billboard.position);
        expect(asked).toBeDefined();
        expect(asked).toEqual({ x: drawn!.x, y: drawn!.y });
        session.release();
      });

      it('reads the ground under a pixel back in true metres, before and after the next frame', () => {
        const session = acquire();
        scene().pickedPosition = { longitudeDegrees: 25.44, latitudeDegrees: 45.53, height: 1000 };

        session.engine.setVerticalExaggeration(factor);
        // The depth still on hand is the last frame's, drawn at the old factor.
        expect(session.engine.screenToPosition({ x: 600, y: 400 })!.height).toBeCloseTo(1000, MM);
        drawFrame();
        // And after a frame at the new factor, from depth drawn at the new one.
        expect(session.engine.screenToPosition({ x: 600, y: 400 })!.height).toBeCloseTo(1000, MM);
        expect(session.engine.getCameraTarget()!.height).toBeCloseTo(1000, MM);
        session.release();
      });

      it('reports where a click landed on the ground in true metres', () => {
        const session = acquire();
        scene().pickResult = undefined;
        scene().pickedPosition = { longitudeDegrees: 25, latitudeDegrees: 45, height: 900 };
        session.engine.setVerticalExaggeration(factor);
        drawFrame();
        const picks: ({ position?: { height: number } } | null)[] = [];

        session.engine.onClick((pick) => picks.push(pick));
        engine.engineState.eventHandlers[0].raise('leftClick', { position: new engine.Cartesian2(10, 20) });

        expect(picks[0]!.position!.height).toBeCloseTo(900, MM);
        session.release();
      });

      it('reports the height of the ground in true metres, before and after the next frame', () => {
        const session = acquire();
        scene().globe.terrainHeight = 1500;

        session.engine.setVerticalExaggeration(factor);
        expect(session.engine.groundHeight(25.3, 45.7)).toBeCloseTo(1500, MM);
        drawFrame();
        expect(scene().globe.getHeight({ longitudeDegrees: 25.3, latitudeDegrees: 45.7 })).toBeCloseTo(
          1500 * factor,
          MM,
        );
        expect(session.engine.groundHeight(25.3, 45.7)).toBeCloseTo(1500, MM);
        session.release();
      });

      it('draws lines at the stretched heights', () => {
        const session = acquire();
        session.engine.setVerticalExaggeration(factor);
        const source = session.engine.createPolylineSource('lines');

        source.replace([leg(700)]);

        expect(flatLines().polylines[0].positions.map((position) => position.height)).toEqual([
          700 * factor,
          690 * factor,
        ]);
        session.release();
      });

      it('puts the floor of the descent as deep as the data it follows is drawn', () => {
        const session = acquire();
        session.engine.setVerticalExaggeration(factor);
        scene().camera.positionWC = { longitudeDegrees: 25.3, latitudeDegrees: 45.7, height: -40000 };

        drawFrame();

        // The standing floor of two kilometres down, drawn that many times deeper, reported true.
        expect(scene().camera.positionWC.height).toBeCloseTo(-2000 * factor, MM);
        expect(session.engine.getCamera().height).toBeCloseTo(-2000, MM);
        session.release();
      });

      it('says how high to be for a map zoom, which is still the inverse of the zoom it reports', () => {
        const session = acquire();
        session.engine.setVerticalExaggeration(factor);

        session.engine.flyToZoom(25.3, 45.7, 14);

        expect(session.engine.getPseudoZoom()).toBeCloseTo(14, 6);
        // A true height that is drawn at the distance the zoom needs.
        expect(scene().camera.positionWC.height).toBeCloseTo(
          session.engine.cameraHeightForZoom(14, 45.7) * factor,
          MM,
        );
        session.release();
      });

      it('frames an orthographic view by the width on the screen', () => {
        const session = acquire();
        session.engine.setVerticalExaggeration(factor);

        session.engine.setProjection('orthographic', 640);

        expect(session.engine.getOrthoHalfWidth()).toBeCloseTo(640, MM);
        session.release();
      });
    });
  }

  it('shows more ground from the same true height when the scene is stretched', () => {
    // The camera stands as many times higher over the stretched ground, so it sees that much more
    // of it: one zoom level out at twice the height.
    const session = acquire();
    session.engine.flyToZoom(25.3, 45.7, 14);

    session.engine.setVerticalExaggeration(2);

    expect(session.engine.getPseudoZoom()).toBeCloseTo(13, 6);
    session.release();
  });

  it('believes a stretched ground height as long as its true height is one the earth has', () => {
    const session = acquire();
    scene().globe.terrainHeight = 2500;
    session.engine.setVerticalExaggeration(5);
    drawFrame();

    // Drawn at twelve and a half kilometres, which is no height the earth has; true, it is a
    // Carpathian summit.
    expect(session.engine.groundHeight(25.3, 45.7)).toBeCloseTo(2500, MM);
    session.release();
  });

  it('redraws every batch from what it was handed when the factor changes, without asking for it again', () => {
    const session = acquire();
    const lines = session.engine.createPolylineSource('lines');
    const markers = session.engine.createMarkerSource('markers');
    lines.replace([leg(700)]);
    markers.replace([
      { position: { longitude: 25.3, latitude: 45.7, height: 1000 }, image: 'a.png', id: 'raised' },
      { position: { longitude: 25.4, latitude: 45.7, height: 0 }, clampToGround: true, image: 'b.png', id: 'ground' },
    ]);
    lines.setOpacity(0.5);

    session.engine.setVerticalExaggeration(2);

    expect(flatLines().polylines.map((line) => line.positions.map((position) => position.height))).toEqual([
      [1400, 1380],
    ]);
    // What the viewer set on the batch survives its being rebuilt.
    expect((flatLines().polylines[0].material.uniforms.color as { alpha: number }).alpha).toBe(0.5);
    expect(markerBatch().billboards.map((billboard) => billboard.position.height)).toEqual([2000, 0]);
    // A marker on the ground is put on the stretched ground by the library, not by its own height.
    expect(markerBatch().billboards[1].heightReference).toBe(engine.HeightReference.CLAMP_TO_GROUND);

    session.engine.setVerticalExaggeration(0.5);
    expect(flatLines().polylines[0].positions.map((position) => position.height)).toEqual([350, 345]);
    expect(markerBatch().billboards[0].position.height).toBe(500);
    session.release();
  });

  it('lays lines on the ground of an elevation model at every factor', async () => {
    const session = acquire();
    const source = session.engine.createPolylineSource('surface');
    source.replace([{ ...leg(0), clampToGround: true }]);
    await session.engine.setTerrainSource({ url: '/terrain/' });

    session.engine.setVerticalExaggeration(3);

    // Still laid on the ground, which the library draws stretched, rather than flat at a height.
    expect(scene().groundPrimitives.items).toHaveLength(1);
    expect(flatLines().polylines).toHaveLength(0);
    session.release();
  });

  it('makes the library look for the ground under markers again when the factor changes', () => {
    // Every surface tile keeps the ground it found under a marker laid on the ground, keyed by the
    // place and not by the factor; left alone, it hands the old factor's ground back after a change.
    const session = acquire();
    const tiles = scene().globe._surface.loadedTiles;

    session.engine.setVerticalExaggeration(1);
    expect(tiles.map((tile) => tile.positionCacheClears)).toEqual([0, 0]);

    session.engine.setVerticalExaggeration(2);
    expect(tiles.map((tile) => tile.positionCacheClears)).toEqual([1, 1]);

    session.engine.setVerticalExaggeration(2);
    expect(tiles.map((tile) => tile.positionCacheClears)).toEqual([1, 1]);
    session.release();
  });

  it('keeps a surface tile pickable when it is stretched again while its triangles are being sorted', () => {
    // Two factor changes a frame apart: the first stretch's pick sends the tile's root off to be
    // split, the second stretch rebuilds the tree before the split is back, and the split lands on
    // the rebuilt tree. Unmended, the tile's every pick misses from then on, and the ground under
    // it reads as no ground at all.
    const session = acquire();
    const picker = new engine.TerrainPicker(8);
    const mended = engine.TerrainPicker.prototype.rayIntersect;
    expect(picker.rayIntersect()).toBe(true);

    picker.needsRebuild = true;
    expect(picker.rayIntersect()).toBe(true);
    picker.finishSplits();
    expect(picker.rayIntersect()).toBe(true);
    picker.finishSplits();
    expect(picker.rayIntersect()).toBe(true);

    // A scene made after this one does not wrap the library's picker a second time.
    session.release();
    const later = acquire(container());
    picker.needsRebuild = true;
    expect(picker.rayIntersect()).toBe(true);
    picker.finishSplits();
    expect(picker.rayIntersect()).toBe(true);
    expect(engine.TerrainPicker.prototype.rayIntersect).toBe(mended);
    later.release();
  });

  it('does not put a removed batch back when the factor changes', () => {
    const session = acquire();
    const source = session.engine.createPolylineSource('lines');
    source.replace([leg(700)]);
    source.remove();

    session.engine.setVerticalExaggeration(2);

    expect(scene().primitives.items.some((item) => item instanceof engine.PolylineCollection)).toBe(false);
    session.release();
  });

  describe('models and scans', () => {
    const MESH_URL = '/api/v1/files/mesh.glb?token=abc';
    const TILES_URL = '/api/v1/scans/one/tiles/tileset.json?token=abc';
    const overRelief = { absolute: true, offsetM: 43 };
    const detail = { maximumScreenSpaceError: 16, cacheBytes: 512 * 1024 * 1024 };
    const models = () =>
      scene().primitives.items.filter(
        (item): item is InstanceType<typeof engine.Model> => item instanceof engine.Model,
      );
    const clouds = () =>
      scene().primitives.items.filter(
        (item): item is InstanceType<typeof engine.Cesium3DTileset> => item instanceof engine.Cesium3DTileset,
      );
    const centreline = () =>
      scene().primitives.items.find(
        (item): item is InstanceType<typeof engine.PolylineCollection> =>
          item instanceof engine.PolylineCollection && item.polylines.some((line) => line.id === 'scan-centreline'),
      )!;

    it('hands a model over at its true height for the library to stretch, and lets it be culled only while never stretched', async () => {
      const session = acquire();
      const loading = session.engine.loadModel('mesh', {
        url: MESH_URL,
        anchor: { longitude: 25.2, latitude: 45.5, altitudeM: 1100, surveyTopAltitudeM: 1150 },
        placement: overRelief,
      });
      engine.Model.deliver(MESH_URL);
      await loading;
      const [model] = models();
      expect(model._cull).toBe(true);

      session.engine.setVerticalExaggeration(2);

      // Not stretched here as well: the library stretches every vertex of it, its origin
      // included, and a model placed at twice its height would be drawn at four times.
      expect(model.modelMatrix.origin.height).toBe(1143);
      // The library decides a model is off the screen from a sphere it does not stretch; drawn a
      // kilometre above that sphere, the walls would vanish exactly when they are looked at.
      expect(model._cull).toBe(false);

      // Back at true height the library is still drawing at a factor a hair above one (see the
      // next case), so the model stays unculled; a model is only ever culled the library's way in
      // a scene that has not been stretched.
      session.engine.setVerticalExaggeration(1);
      expect(model._cull).toBe(false);
      session.release();
    });

    it('loads a model into a stretched scene already unculled', async () => {
      const session = acquire();
      session.engine.setVerticalExaggeration(3);
      const loading = session.engine.loadModel('mesh', {
        url: MESH_URL,
        anchor: { longitude: 25.2, latitude: 45.5, altitudeM: 1100 },
        placement: overRelief,
      });
      engine.Model.deliver(MESH_URL);
      await loading;

      expect(models()[0]._cull).toBe(false);
      expect(models()[0].modelMatrix.origin.height).toBe(1143);
      session.release();
    });

    it('places a scan at its true height for the library, and draws its centreline and height ramp stretched', async () => {
      const session = acquire();
      const anchor = { longitude: 25.2, latitude: 45.5, altitudeM: 1100, surveyTopAltitudeM: 1150, headingDeg: 30 };
      const loading = session.engine.loadPointCloud('scan', {
        url: TILES_URL,
        anchor,
        placement: overRelief,
        detail,
        style: { colorBy: 'height', heightRangeM: [-20, 20] },
        centreline: [
          { x: 0, y: 0, z: 0 },
          { x: 4, y: 3, z: -1 },
        ],
      });
      engine.Cesium3DTileset.deliver(TILES_URL);
      await loading;
      const rampAtTrueHeight = clouds()[0].style!.style.color!;

      session.engine.setVerticalExaggeration(2);

      const [cloud] = clouds();
      expect(cloud.modelMatrix.origin.height).toBe(1143);
      expect(cloud.modelMatrix.verticalScale).toBeUndefined();
      // The line is drawn by the scene, not by the library: under the frame the tiles are drawn
      // in, at the stretched origin, every metre of its own up drawn as two.
      const frame = centreline().modelMatrix!;
      expect(frame.origin.height).toBe(2286);
      expect(frame.verticalScale).toBe(2);
      expect(frame.headingDegrees).toBeCloseTo(30);
      // The ramp colours stretched positions: its origin and its range are the stretched ones.
      const ramp = cloud.style!.style.color!;
      expect(ramp).toContain(`${2286 - 40}) / 80`);
      expect(rampAtTrueHeight).toContain(`${1143 - 20}) / 40`);

      session.engine.setVerticalExaggeration(1);
      expect(centreline().modelMatrix).toEqual(cloud.modelMatrix);
      expect(cloud.style!.style.color).toBe(rampAtTrueHeight);
      session.release();
    });
  });

  describe('the opening cut over a cave', () => {
    const footprint = () => ({
      ring: [
        { longitude: 25.3, latitude: 45.7, height: 0 },
        { longitude: 25.4, latitude: 45.7, height: 0 },
        { longitude: 25.4, latitude: 45.8, height: 0 },
        { longitude: 25.3, latitude: 45.8, height: 0 },
      ],
      floorHeight: -600,
    });
    const fill = () =>
      scene().primitives.items.find(
        (item): item is InstanceType<typeof engine.Primitive> => item instanceof engine.Primitive,
      )!;
    const wall = () => fill().geometryInstances[0].geometry as InstanceType<typeof engine.WallGeometry>;
    const floor = () => fill().geometryInstances[1].geometry as InstanceType<typeof engine.PolygonGeometry>;
    const lookDownFrom = (height: number, pitchDegrees: number) => {
      scene().camera.positionWC = { longitudeDegrees: 25.35, latitudeDegrees: 45.75, height };
      scene().camera.pitch = (pitchDegrees * Math.PI) / 180;
    };

    it('digs it from the stretched ground to the stretched floor, and follows a change of factor', () => {
      const session = acquire();
      scene().globe.terrainHeight = 900;
      lookDownFrom(6000, -45);
      session.engine.setCutawayFootprint(footprint());
      session.engine.setSurfaceMode('cutaway');
      expect(wall().options.maximumHeights.every((height) => height === 902)).toBe(true);
      expect(wall().options.minimumHeights.every((height) => height === -600)).toBe(true);

      session.engine.setVerticalExaggeration(2);

      // The rim is the ground as drawn; the overlap that closes the hairline is a drawn distance.
      expect(wall().options.maximumHeights.every((height) => height === 1802)).toBe(true);
      expect(wall().options.minimumHeights.every((height) => height === -1200)).toBe(true);
      expect(floor().options.height).toBe(-1200);
      expect(fill().show).toBe(true);

      session.engine.setVerticalExaggeration(1);
      expect(wall().options.maximumHeights.every((height) => height === 902)).toBe(true);
      expect(floor().options.height).toBe(-600);
      session.release();
    });

    it('asks for a steeper look into a shaft that is drawn deeper', () => {
      // A slant that sees into the opening at true height sees the near wall of the same opening
      // drawn five times as deep for the same width.
      const session = acquire();
      session.engine.setCutawayFootprint({ ...footprint(), floorHeight: -9000 });
      session.engine.setSurfaceMode('cutaway');
      const pitches = [-35, -45, -55, -65, -75, -85];
      const seeingIn = (height: number) =>
        pitches.filter((pitch) => {
          lookDownFrom(height, pitch);
          drawFrame();
          return session.engine.getSurfaceState().effective === 'cutaway';
        });
      const atTrueHeight = seeingIn(6000);

      session.engine.setVerticalExaggeration(5);

      expect(seeingIn(6000 * 5).length).toBeLessThan(atTrueHeight.length);
      session.release();
    });
  });

  it('never hands the library exactly one again once stretched, and reports true height regardless', () => {
    // The library's step back to its unstretched tile layout breaks tiles that share a layout with
    // another; a hair above one keeps them all stretched, a millimetre per thousand metres.
    const session = acquire();
    session.engine.setVerticalExaggeration(2);

    session.engine.setVerticalExaggeration(1);

    expect(scene().verticalExaggeration).toBe(1 + 1e-6);
    expect(session.engine.getVerticalExaggeration()).toBe(1);
    session.release();
  });

  it('puts everything back exactly as it was at true height', () => {
    // The first thing to prove and the last to check: back at one, every number the scene handed
    // the library, and every number it hands a caller, is the one from before a factor was set.
    const session = acquire();
    scene().globe.terrainHeight = 700;
    session.engine.setCamera(camera);
    const lines = session.engine.createPolylineSource('lines');
    const markers = session.engine.createMarkerSource('markers');
    lines.replace([leg(700)]);
    markers.replace([{ position: { longitude: 25.3, latitude: 45.7, height: 1000 }, image: 'a.png', id: 'm' }]);
    const before = {
      camera: { ...scene().camera.positionWC },
      lines: structuredClone(flatLines().polylines.map((line) => line.positions)),
      markers: structuredClone(markerBatch().billboards.map((billboard) => billboard.position)),
      read: session.engine.getCamera(),
      ground: session.engine.groundHeight(25.3, 45.7),
      zoom: session.engine.getPseudoZoom(),
    };

    for (const factor of [2, 0.5, 5, 1]) {
      session.engine.setVerticalExaggeration(factor);
      drawFrame();
    }

    // The camera was re-placed at each change, read and written through the same degree and
    // radian conversions every placement goes through, which is a few units in the fifteenth
    // place and no distance at all. Everything else is rebuilt from what it was handed: exact.
    const { longitudeDegrees, latitudeDegrees, height } = scene().camera.positionWC;
    expect(longitudeDegrees).toBeCloseTo(before.camera.longitudeDegrees, 12);
    expect(latitudeDegrees).toBeCloseTo(before.camera.latitudeDegrees, 12);
    expect(height).toBe(before.camera.height);
    expect(flatLines().polylines.map((line) => line.positions)).toEqual(before.lines);
    expect(markerBatch().billboards.map((billboard) => billboard.position)).toEqual(before.markers);
    // Read off ground the library draws a millionth taller, and divided by the same: true.
    expect(session.engine.groundHeight(25.3, 45.7)).toBeCloseTo(before.ground, 6);
    const read = session.engine.getCamera();
    for (const key of Object.keys(before.read) as (keyof typeof before.read)[]) {
      expect(read[key]).toBeCloseTo(before.read[key], 9);
    }
    expect(session.engine.getPseudoZoom()).toBeCloseTo(before.zoom, 6);
    expect(session.engine.getVerticalExaggeration()).toBe(1);
    session.release();
  });

  it('takes a factor handed over after the scene has gone, rather than throwing', () => {
    const session = acquire();
    session.release();

    expect(() => session.engine.setVerticalExaggeration(2)).not.toThrow();
  });
});
