// SPDX-License-Identifier: AGPL-3.0-or-later

// A stand-in for the 3D engine library, used by the scene module's unit tests.
//
// The engine needs a real graphics context and the test runner has none, so the tests drive this
// instead. It is deliberately not a recording mock that returns undefined from everything: it
// models the handful of behaviours the tests are actually about — that positions round-trip
// through the camera, that a destroyed widget refuses further use the way the real one does, and
// that layers added to the scene can be read back. Anything the scene module does not touch is
// absent, so a new call site fails loudly here instead of silently passing.
//
// It sits beside the module it doubles rather than inside a test file because more than one suite
// needs it, and because test files are excluded from the module-boundary graph while this one is
// not — so this file must never import the real library, and it does not.

export interface FakeCartesian3 {
  longitudeDegrees: number;
  latitudeDegrees: number;
  height: number;
}

export interface FakeImageryProviderOptions {
  url: string;
  /** Undefined means "no credit at all"; the real library turns any string, '' included, into
   *  a credit object, so the distinction is behavioural rather than cosmetic. */
  credit: Credit | string | undefined;
  enablePickFeatures: boolean;
  maximumLevel?: number;
  /** The ground the tiles cover, as the fake rectangle keeps it: in degrees. */
  rectangle?: { west: number; south: number; east: number; north: number };
}

export interface FakeWidgetOptions {
  baseLayer?: unknown;
  showRenderLoopErrors?: boolean;
  requestRenderMode?: boolean;
  /** Zero, together with a stopped clock, is what makes an idle scene draw no frames at all. */
  maximumRenderTimeChange?: number;
  shouldAnimate?: boolean;
  /** `false` skips creating the star field, sun and moon rather than hiding them. */
  skyBox?: unknown;
  skyAtmosphere?: unknown;
  /** `false` builds a scene with no planet in it at all, which is what a scan on its own is shown in. */
  globe?: unknown;
  msaaSamples?: number;
  terrainProvider?: unknown;
  terrain?: unknown;
}

/** One `CesiumTerrainProvider.fromUrl` the scene made, with the options it passed. */
export interface FakeTerrainRequest {
  url: string;
  requestVertexNormals: boolean | undefined;
  credit: Credit | string | undefined;
}

/** The vendor default the real library ships with, so a test can see it being cleared. */
export const VENDOR_DEFAULT_TOKEN = 'a-vendor-default-token';

export const Ion = { defaultAccessToken: VENDOR_DEFAULT_TOKEN };

/**
 * Everything a test wants to look at afterwards. Reset between tests.
 *
 * `Ion.defaultAccessToken` is deliberately not reset: the scene module clears it once, when it is
 * first imported, and putting the vendor default back between tests would erase the very thing
 * one of them is checking.
 */
export const engineState = {
  widgets: [] as CesiumWidget[],
  widgetOptions: [] as FakeWidgetOptions[],
  providers: [] as FakeImageryProviderOptions[],
  /** The map-service providers the scene built, WMS and WMTS, in order. */
  serviceProviders: [] as (
    | ({ kind: 'wms' } & FakeWmsProviderOptions)
    | ({ kind: 'wmts' } & FakeWmtsProviderOptions)
  )[],
  /** Pointer handlers the scene built, so a test can drive a click or a move through one. */
  eventHandlers: [] as ScreenSpaceEventHandler[],
  /**
   * What the graphics context a new scene gets will admit to. Cleared before building a scene, it
   * stands in for a browser that draws the view perfectly well but cannot cut a hole in the
   * ground — which is asked once, when the scene is built, and so cannot be arranged afterwards.
   */
  webgl2: true,
  /**
   * Whether the graphics context a new scene gets publishes the depth-texture extension a line
   * laid along the ground needs. Independent of the flag above because a browser really can have
   * one without the other, and the fallback for a missing one — the line drawn at the positions
   * given — has to be reachable in a test.
   */
  depthTexture: true,
  /**
   * What the drawing surface's own context says about itself. `renderer` is the plain name every
   * browser gives, `unmasked` the fuller one behind an extension a browser may not have, and
   * `lost` a context the browser has taken away, which still exists and answers with null.
   */
  graphics: { renderer: 'Invented renderer', unmasked: 'Invented card 9000' as string | undefined, lost: false },
  /**
   * Every elevation model the scene asked to read, in order, and how each one answered.
   *
   * A test arranges the answer before the scene asks: `terrainFailures` names URLs whose read
   * rejects, standing in for a pyramid that is not there or whose `layer.json` cannot be parsed.
   * The real read is a network round trip, which is why the calls are recorded rather than
   * awaited — a test that cares about ordering can see two of them in flight.
   */
  terrainRequests: [] as FakeTerrainRequest[],
  terrainFailures: new Set<string>(),
  /**
   * Every model file the scene asked to read, in order, with where it said the model goes.
   *
   * Unlike the elevation reads, none of these answers on its own: a test lands one with
   * `Model.deliver(url)` or refuses it with `Model.deliver(url, error)`. That is not ceremony —
   * loading a survey mesh takes long enough for the scene to be torn down or told to load
   * something else underneath it, and those are the cases worth having a test for.
   */
  modelRequests: [] as FakeModelRequest[],
  /** Every tileset root the scene asked to read, in order; landed by hand like model reads. */
  pointCloudRequests: [] as FakePointCloudRequest[],
  /**
   * Every read of a drawing surface as a file, in order, with what the surface held at the time.
   *
   * `captureFails` stands in for a surface the browser will not hand over — a lost context — which
   * the real read reports by answering with nothing rather than by throwing.
   */
  captures: [] as FakeCapture[],
  captureFails: false,
  /**
   * The largest a drawing surface can be made, each way; a graphics card has such a number. Asked
   * for more, the surface is silently made this size while its element keeps the size it was told.
   */
  surfaceLimit: 16384,
  reset() {
    engineState.widgets = [];
    engineState.widgetOptions = [];
    engineState.providers = [];
    engineState.serviceProviders = [];
    engineState.eventHandlers = [];
    engineState.webgl2 = true;
    engineState.depthTexture = true;
    engineState.graphics = { renderer: 'Invented renderer', unmasked: 'Invented card 9000', lost: false };
    GroundPolylinePrimitive.forget();
    engineState.terrainRequests = [];
    engineState.terrainFailures = new Set();
    engineState.modelRequests = [];
    Model.forget();
    engineState.pointCloudRequests = [];
    Cesium3DTileset.forget();
    engineState.captures = [];
    engineState.captureFails = false;
    engineState.surfaceLimit = 16384;
  },
};

export const CesiumMath = {
  toDegrees: (radians: number) => (radians * 180) / Math.PI,
  toRadians: (degrees: number) => (degrees * Math.PI) / 180,
};

export const HeightReference = {
  NONE: 'none',
  CLAMP_TO_GROUND: 'clampToGround',
} as const;

export const VerticalOrigin = {
  CENTER: 'center',
  BOTTOM: 'bottom',
  TOP: 'top',
} as const;

export const LabelStyle = { FILL_AND_OUTLINE: 2 };

export const ScreenSpaceEventType = {
  LEFT_CLICK: 'leftClick',
  MOUSE_MOVE: 'mouseMove',
} as const;

/**
 * The real parser normalises to floats; the string is enough to tell two colours apart here. The
 * alpha channel is modelled properly, though, because fading a layer is a behaviour under test:
 * the scene module multiplies a colour's own transparency by the opacity a viewer set.
 */
export class Color {
  css: string;
  alpha: number;

  constructor(css: string, alpha = 1) {
    this.css = css;
    this.alpha = alpha;
  }

  withAlpha(alpha: number) {
    return new Color(this.css, alpha);
  }

  static readonly WHITE = new Color('#ffffff', 1);

  static fromCssColorString(css: string) {
    return new Color(css, 1);
  }
}

export const Material = {
  ColorType: 'Color',
  fromType(type: string, uniforms: Record<string, unknown>) {
    return {
      type,
      uniforms,
      destroyed: false,
      /** The library throws for anything destroyed twice, which is what a shared material comes to. */
      destroy() {
        if (this.destroyed) {
          throw new Error('This object was destroyed, i.e., destroy() was called.');
        }
        this.destroyed = true;
      },
    };
  },
};

// The library exports its own maths helpers under the name `Math`. Exported as an alias rather
// than declared under that name, so the global one stays reachable inside this file.
export { CesiumMath as Math };
export { FakeEvent as Event };

/**
 * A position. Built by `fromDegrees` it is the geographic triple the rest of this stand-in reads;
 * built with the constructor it is a plain vector, which is all the point-cloud styling's frame
 * arithmetic needs of it.
 */
export class Cartesian3 {
  x: number;
  y: number;
  z: number;

  constructor(x = 0, y = 0, z = 0) {
    this.x = x;
    this.y = y;
    this.z = z;
  }

  static fromDegrees(longitudeDegrees: number, latitudeDegrees: number, height = 0): FakeCartesian3 {
    return { longitudeDegrees, latitudeDegrees, height };
  }

  static fromRadians(longitude: number, latitude: number, height = 0): FakeCartesian3 {
    return {
      longitudeDegrees: CesiumMath.toDegrees(longitude),
      latitudeDegrees: CesiumMath.toDegrees(latitude),
      height,
    };
  }

  static normalize(value: Cartesian3, result: Cartesian3): Cartesian3 {
    const length = Math.hypot(value.x, value.y, value.z) || 1;
    result.x = value.x / length;
    result.y = value.y / length;
    result.z = value.z / length;
    return result;
  }

  static dot(a: Cartesian3, b: Cartesian3): number {
    return a.x * b.x + a.y * b.y + a.z * b.z;
  }

  static distance(a: Cartesian3, b: Cartesian3): number {
    return Math.hypot(a.x - b.x, a.y - b.y, a.z - b.z);
  }

  static clone(value: Cartesian3): Cartesian3 {
    return new Cartesian3(value.x, value.y, value.z);
  }
}

export class Cartesian4 {
  x: number;
  y: number;
  z: number;
  w: number;

  constructor(x = 0, y = 0, z = 0, w = 0) {
    this.x = x;
    this.y = y;
    this.z = z;
    this.w = w;
  }
}

export class HeadingPitchRoll {
  heading: number;
  pitch: number;
  roll: number;

  constructor(heading = 0, pitch = 0, roll = 0) {
    this.heading = heading;
    this.pitch = pitch;
    this.roll = roll;
  }
}

export class HeadingPitchRange {
  heading: number;
  pitch: number;
  range: number;

  constructor(heading = 0, pitch = 0, range = 0) {
    this.heading = heading;
    this.pitch = pitch;
    this.range = range;
  }
}

export class Cartesian2 {
  x: number;
  y: number;
  constructor(x: number, y: number) {
    this.x = x;
    this.y = y;
  }
}

export const Cartographic = {
  fromCartesian(position: FakeCartesian3 | undefined) {
    return position
      ? {
          longitude: CesiumMath.toRadians(position.longitudeDegrees),
          latitude: CesiumMath.toRadians(position.latitudeDegrees),
          height: position.height,
        }
      : undefined;
  },
  fromDegrees(longitudeDegrees: number, latitudeDegrees: number, height = 0): FakeCartesian3 {
    return { longitudeDegrees, latitudeDegrees, height };
  },
};

export const Ellipsoid = { WGS84: { name: 'WGS84' } };

export class Credit {
  html: string;
  showOnScreen: boolean;
  constructor(html: string, showOnScreen = false) {
    this.html = html;
    this.showOnScreen = showOnScreen;
  }
}

export const Rectangle = {
  fromDegrees(west: number, south: number, east: number, north: number) {
    return { west, south, east, north };
  },
};

/** Metres per degree of latitude, near enough for a stand-in that never leaves one country. */
const METERS_PER_DEGREE = 111320;

export const SceneTransforms = {
  /**
   * Where a position lands on the screen, modelled as a camera looking straight down.
   *
   * The three behaviours this exists to reproduce are the ones the contract warns callers about,
   * and each of them has caught something:
   *
   *   * the answer MOVES with the camera, so a test can show that chrome pinned to the globe
   *     follows the scene rather than sitting where it was first placed;
   *   * a point off the sides of the view projects to a pixel OUTSIDE the drawing surface rather
   *     than to nothing, because the real library tests no bounds and whatever places chrome from
   *     this has to do it itself;
   *   * the origin is the TOP LEFT — the real library flips the y axis as its last statement, and
   *     a stand-in that did not would let a tooltip ship upside down.
   *
   * Nothing undergroud is unprojectable here. That matters more than it sounds: the previous
   * stand-in answered "behind the camera" for anything below the ellipsoid, which is where this
   * application's whole subject matter lives, so every test of a cave label would have agreed that
   * cave labels cannot be drawn.
   *
   * What it does NOT model: tilt, roll, the curve of the globe, or a perspective camera's
   * convergence. Under a box frustum how much ground is on screen is the frustum's width and
   * nothing else, which is exact; under a perspective one the width is taken from the height, which
   * is exact only looking straight down. Anything that depends on tilt has to be tested against
   * the real engine.
   */
  worldToWindowCoordinates(scene: FakeScene | undefined, position: FakeCartesian3) {
    if (!scene) {
      return undefined;
    }
    const { camera } = scene;
    const eye = camera.positionWC;
    const orthographic = camera.frustum instanceof OrthographicFrustum;
    const widthPixels = 1200;
    const heightPixels = 800;

    if (!orthographic && position.height > eye.height) {
      // A nadir camera's "behind" is above it. A box frustum has no behind at all, which is why
      // the real library never answers undefined under one.
      return undefined;
    }

    const groundWidthMeters = orthographic
      ? (camera.frustum as OrthographicFrustum).width
      : 2 * Math.max(eye.height, 1) * Math.tan(Math.PI / 6);
    const metersPerPixel = groundWidthMeters / widthPixels;
    if (!(metersPerPixel > 0)) {
      return undefined;
    }

    const east =
      (position.longitudeDegrees - eye.longitudeDegrees) *
      METERS_PER_DEGREE *
      Math.cos((eye.latitudeDegrees * Math.PI) / 180);
    const north = (position.latitudeDegrees - eye.latitudeDegrees) * METERS_PER_DEGREE;
    const bearing = camera.heading; // radians, as the real camera reports it
    // Turning the compass one way turns the world under it the other.
    const screenRight = east * Math.cos(bearing) - north * Math.sin(bearing);
    const screenUp = north * Math.cos(bearing) + east * Math.sin(bearing);

    return new Cartesian2(
      widthPixels / 2 + screenRight / metersPerPixel,
      heightPixels / 2 - screenUp / metersPerPixel,
    );
  },
};

/** A light from one direction, holding a copy of the one it was given as the real one does. */
export class DirectionalLight {
  direction: object;
  intensity: number;

  constructor(options: { direction: object; intensity?: number }) {
    this.direction = { ...options.direction };
    this.intensity = options.intensity ?? 1;
  }
}

/** The only direction this stand-in's camera ever looks; see `FakeCamera.directionWC`. */
const STRAIGHT_DOWN = { straightDown: true } as const;

/**
 * The plane through a point, facing a direction — used to ask which side of the camera something
 * is on.
 *
 * Only the camera's own plane is ever built from this, and this stand-in's camera only ever looks
 * straight down, so the arithmetic reduces to comparing heights: a point below the camera is in
 * front of it, a point above it is behind. It refuses any other direction rather than answering
 * something plausible, because a caller that started asking about a tilted camera would need a
 * stand-in that models tilt and would otherwise get a confident wrong answer.
 */
export const Plane = {
  fromPointNormal(point: FakeCartesian3, normal: unknown) {
    if (normal !== STRAIGHT_DOWN) {
      throw new Error('this stand-in only models the plane of a camera looking straight down');
    }
    return { height: point.height };
  },
  getPointDistance(plane: { height: number }, point: FakeCartesian3) {
    return plane.height - point.height;
  },
};

export class PerspectiveFrustum {
  near = 1;
  fovy = Math.PI / 3;
  /** The angle across the wider side of the picture, which is what a lens is set by. */
  fov = Math.PI / 3;
}

/**
 * A frustum with no convergence: how much ground is on screen is its `width` and nothing else.
 *
 * Modelled because the scene module branches on which frustum the camera is holding — the zoom it
 * reports and the box it asks the server for are computed differently under each — and because the
 * real library replaces the frustum object outright when the projection is switched. A double that
 * merely flipped a flag would let a switch that never happened pass.
 */
export class OrthographicFrustum {
  near = 1;
  width = 0;
}

export class NearFarScalar {
  near: number;
  nearValue: number;
  far: number;
  farValue: number;

  constructor(near: number, nearValue: number, far: number, farValue: number) {
    this.near = near;
    this.nearValue = nearValue;
    this.far = far;
    this.farValue = farValue;
  }
}

// ---- cutting a hole in the ground -------------------------------------------
//
// The outline collection and the pieces the excavation inside it is built from. Only their shape
// is modelled: whether a hole is actually cut is a question for a graphics card, but which
// outline was handed over, whether the cut is switched on, and what the scene put inside it are
// all things this application decides and must therefore be checkable here.

/** The library's shader code, which nothing here can run: a check that needs it finds none. */
export const _shadersVectorCommon: string | undefined = undefined;

export class ClippingPolygon {
  readonly positions: FakeCartesian3[];
  constructor(options: { positions: FakeCartesian3[] }) {
    this.positions = options.positions;
  }
}

export class ClippingPolygonCollection {
  readonly polygons: ClippingPolygon[] = [];
  enabled: boolean;
  inverse: boolean;
  destroyed = false;

  /**
   * The outline the cut is actually being made against — what the last `update` packed into the
   * textures the renderer reads, which is not necessarily the outline the collection is holding.
   */
  packed: FakeCartesian3[] | undefined = undefined;
  private packedPositionCount = 0;

  constructor(
    options: { polygons?: ClippingPolygon[]; enabled?: boolean; inverse?: boolean } = {},
  ) {
    this.enabled = options.enabled ?? true;
    this.inverse = options.inverse ?? false;
    for (const polygon of options.polygons ?? []) {
      this.add(polygon);
    }
  }

  get length() {
    return this.polygons.length;
  }

  add(polygon: ClippingPolygon) {
    this.polygons.push(polygon);
    return polygon;
  }

  removeAll() {
    this.polygons.length = 0;
  }

  /**
   * Repacks the outlines for the renderer, on every drawn frame the cut is switched on for.
   *
   * The guard is the real one, and it is the whole reason this method is modelled at all: judging
   * whether an outline has moved would mean comparing every point of it every frame, so the real
   * collection compares the TOTAL number of points it is holding instead and does nothing when
   * that has not changed. Emptying a collection and refilling it with a different outline of the
   * same length is therefore silently ignored — the cut stays where the first outline put it —
   * and neither emptying nor refilling resets the count.
   */
  update() {
    const total = this.polygons.reduce((sum, polygon) => sum + polygon.positions.length, 0);
    if (total === this.packedPositionCount) {
      return;
    }
    this.packedPositionCount = total;
    this.packed = this.polygons[0]?.positions;
  }

  destroy() {
    this.destroyed = true;
    return undefined;
  }

  /**
   * The real check asks the graphics context for floating-point texture support, which is a
   * WebGL 2 feature — so it reads exactly this flag off the scene, and a test can clear it to
   * stand in for a browser that cannot cut a hole in the ground.
   */
  static isSupported(scene: { context?: { webgl2?: boolean } } | undefined) {
    return scene?.context?.webgl2 === true;
  }
}

export class PolygonHierarchy {
  positions: FakeCartesian3[];
  constructor(positions: FakeCartesian3[]) {
    this.positions = positions;
  }
}

export interface FakePolygonOptions {
  polygonHierarchy: PolygonHierarchy;
  height: number;
  vertexFormat: unknown;
}

export class PolygonGeometry {
  options: FakePolygonOptions;
  constructor(options: FakePolygonOptions) {
    this.options = options;
  }
}

export interface FakeWallOptions {
  positions: FakeCartesian3[];
  maximumHeights: number[];
  minimumHeights: number[];
  vertexFormat: unknown;
}

export class WallGeometry {
  options: FakeWallOptions;
  constructor(options: FakeWallOptions) {
    this.options = options;
  }
}

export class GeometryInstance {
  geometry: unknown;
  attributes: { color: unknown } | undefined;
  id: unknown;
  constructor(options: { geometry: unknown; attributes?: { color: unknown }; id?: unknown }) {
    this.geometry = options.geometry;
    this.attributes = options.attributes;
    this.id = options.id;
  }
}

export const ColorGeometryInstanceAttribute = {
  fromColor(color: Color) {
    return { color };
  },
};

export class PerInstanceColorAppearance {
  readonly flat: boolean;
  readonly translucent: boolean;
  readonly closed: boolean;
  static readonly FLAT_VERTEX_FORMAT = { position: true };

  constructor(options: { flat?: boolean; translucent?: boolean; closed?: boolean } = {}) {
    this.flat = options.flat ?? false;
    this.translucent = options.translucent ?? true;
    this.closed = options.closed ?? false;
  }
}

export class Primitive {
  readonly geometryInstances: GeometryInstance[];
  readonly appearance: PerInstanceColorAppearance | undefined;
  readonly asynchronous: boolean;
  readonly allowPicking: boolean;
  show: boolean;
  destroyed = false;

  constructor(options: {
    geometryInstances: GeometryInstance[];
    appearance?: PerInstanceColorAppearance;
    asynchronous?: boolean;
    allowPicking?: boolean;
    show?: boolean;
  }) {
    this.geometryInstances = options.geometryInstances;
    this.appearance = options.appearance;
    this.asynchronous = options.asynchronous ?? true;
    this.allowPicking = options.allowPicking ?? true;
    this.show = options.show ?? true;
  }
}

// Lines laid along the ground. The real library draws these with a different shape from an
// ordinary line — a volume projected onto the terrain by the graphics card — so the two cannot
// share a batch, and which of them a line ended up in is exactly what a test about placement has
// to be able to see.

/** A line whose heights are ignored because it follows whatever the ground turns out to be. */
export class GroundPolylineGeometry {
  readonly positions: FakeCartesian3[];
  readonly width: number;
  constructor(options: { positions: FakeCartesian3[]; width?: number }) {
    this.positions = options.positions;
    this.width = options.width ?? 1;
  }
}

export class PolylineMaterialAppearance {
  readonly material: { type: string; uniforms: Record<string, unknown> } | undefined;
  constructor(
    options: { material?: { type: string; uniforms: Record<string, unknown> } } = {},
  ) {
    this.material = options.material;
  }
}

export class GroundPolylinePrimitive {
  readonly geometryInstances: GeometryInstance[];
  readonly appearance: PolylineMaterialAppearance | undefined;
  show: boolean;
  destroyed = false;

  constructor(
    options: {
      geometryInstances?: GeometryInstance[];
      appearance?: PolylineMaterialAppearance;
      show?: boolean;
    } = {},
  ) {
    this.geometryInstances = options.geometryInstances ?? [];
    this.appearance = options.appearance;
    this.show = options.show ?? true;
  }

  /**
   * The real check asks the graphics context for the depth-texture extension. It reads the scene's
   * own flag here for the same reason the hole-cutting check does: it is asked once, when the
   * scene is built, so a test cannot arrange it any later than that.
   */
  static isSupported(scene: { context?: { depthTexture?: boolean } } | undefined) {
    return scene?.context?.depthTexture === true;
  }

  /**
   * Loads the coarse worldwide height reference draping is projected against.
   *
   * The real one fetches a third of a megabyte over the network, so it lands well after the frame
   * that asked for it — and the scene only draws when it is asked to. That timing is the whole
   * behaviour worth modelling, so the promise stays pending until a test lets it land.
   */
  static terrainHeightRequests = 0;
  private static terrainHeightsArrived: ((error?: unknown) => void) | undefined;

  static initializeTerrainHeights() {
    GroundPolylinePrimitive.terrainHeightRequests += 1;
    return new Promise<void>((resolve, reject) => {
      GroundPolylinePrimitive.terrainHeightsArrived = (error) =>
        error === undefined ? resolve() : reject(error);
    });
  }

  /** Lets the load above finish, standing in for the reference file arriving — or not. */
  static deliverTerrainHeights(error?: unknown) {
    GroundPolylinePrimitive.terrainHeightsArrived?.(error);
    GroundPolylinePrimitive.terrainHeightsArrived = undefined;
  }

  static forget() {
    GroundPolylinePrimitive.terrainHeightRequests = 0;
    GroundPolylinePrimitive.terrainHeightsArrived = undefined;
  }
}

export class UrlTemplateImageryProvider {
  options: FakeImageryProviderOptions;
  constructor(options: FakeImageryProviderOptions) {
    this.options = options;
    engineState.providers.push(options);
  }
}

/** The two tilings a map service is drawn on; the double records which one it was given. */
export class WebMercatorTilingScheme {
  readonly name = 'web-mercator';
  readonly rectangle = { west: -180, south: -85.0511287798066, east: 180, north: 85.0511287798066 };
}

export class GeographicTilingScheme {
  readonly name = 'geographic';
}

export interface FakeWmsProviderOptions {
  url: string;
  layers: string;
  parameters: Record<string, unknown>;
  /** The coordinate system a 1.3.0 request names; the engine's own default is CRS:84 on a geographic tiling. */
  crs?: string;
  /** The same for 1.1.1, under that version's name for it. */
  srs?: string;
  tilingScheme: WebMercatorTilingScheme | GeographicTilingScheme;
  credit: Credit | string | undefined;
  enablePickFeatures: boolean;
  maximumLevel?: number;
}

export class WebMapServiceImageryProvider {
  options: FakeWmsProviderOptions;
  constructor(options: FakeWmsProviderOptions) {
    this.options = options;
    engineState.serviceProviders.push({ kind: 'wms', ...options });
  }
}

export interface FakeWmtsProviderOptions {
  url: string;
  layer: string;
  style: string;
  format: string;
  tileMatrixSetID: string;
  tileMatrixLabels: string[];
  tilingScheme: WebMercatorTilingScheme | GeographicTilingScheme;
  credit: Credit | string | undefined;
  maximumLevel?: number;
}

export class WebMapTileServiceImageryProvider {
  options: FakeWmtsProviderOptions;
  constructor(options: FakeWmtsProviderOptions) {
    this.options = options;
    engineState.serviceProviders.push({ kind: 'wmts', ...options });
  }
}

/**
 * What a provider for self-drawn tiles looks like to the engine: the members the real library
 * reads from any provider, and `requestImage`, which a test calls the way the engine would.
 */
export interface FakeRenderedProvider {
  tilingScheme: WebMercatorTilingScheme;
  rectangle: { west: number; south: number; east: number; north: number };
  tileWidth: number;
  tileHeight: number;
  maximumLevel: number;
  credit: Credit | undefined;
  hasAlphaChannel: boolean;
  errorEvent: FakeEvent;
  requestImage(x: number, y: number, level: number): Promise<unknown> | undefined;
}

type FakeImageryProvider =
  | UrlTemplateImageryProvider
  | SingleTileImageryProvider
  | WebMapServiceImageryProvider
  | WebMapTileServiceImageryProvider
  | FakeRenderedProvider;

/** One picture pinned to a rectangle of ground, as the scene asks for a georeferenced map. */
export class SingleTileImageryProvider {
  options: Record<string, unknown>;
  constructor(options: Record<string, unknown>) {
    this.options = options;
  }
}

export interface FakeImageryLayerOptions {
  show?: boolean;
  alpha?: number;
  minimumTerrainLevel?: number;
}

export class ImageryLayer {
  show = true;
  alpha = 1;
  /** Undefined while a provider promised to {@link ImageryLayer.fromProviderAsync} has not arrived. */
  provider: FakeImageryProvider | undefined;
  options: FakeImageryLayerOptions;
  /** What the real layer raises when the provider it was promised fails to arrive. */
  readonly errorEvent = new FakeEvent();
  /** Settles once a promised provider has arrived or failed; a test awaits it instead of guessing. */
  providerSettled: Promise<void> = Promise.resolve();
  destroyed = false;
  constructor(provider: FakeImageryProvider | undefined, options: FakeImageryLayerOptions = {}) {
    this.provider = provider;
    this.options = options;
    this.show = options.show ?? true;
    this.alpha = options.alpha ?? 1;
  }

  /**
   * As the real one: the layer exists at once, in its place in the stack, and takes its provider
   * when the promise resolves. A rejection is raised on the layer's error event — and, as in the
   * library, written to the console when nothing listens, which is what a test can catch.
   */
  static fromProviderAsync(promise: Promise<FakeImageryProvider>, options: FakeImageryLayerOptions = {}) {
    const layer = new ImageryLayer(undefined, options);
    layer.providerSettled = promise.then(
      (provider) => {
        if (!layer.destroyed) {
          layer.provider = provider;
        }
      },
      (error: unknown) => {
        if (layer.errorEvent.listeners.size > 0) {
          layer.errorEvent.raise(error);
        } else {
          console.error(error);
        }
      },
    );
    return layer;
  }
}

const FakeImageryLayer = ImageryLayer;
type FakeImageryLayer = ImageryLayer;

class FakeImageryLayerCollection {
  readonly layers: FakeImageryLayer[] = [];
  addImageryProvider(provider: FakeImageryProvider) {
    const layer = new FakeImageryLayer(provider);
    this.layers.push(layer);
    return layer;
  }
  add(layer: FakeImageryLayer, index?: number) {
    if (index === undefined) {
      this.layers.push(layer);
    } else {
      this.layers.splice(index, 0, layer);
    }
  }
  indexOf(layer: FakeImageryLayer) {
    return this.layers.indexOf(layer);
  }
  remove(layer: FakeImageryLayer, destroy = true) {
    const index = this.layers.indexOf(layer);
    if (index >= 0) {
      this.layers.splice(index, 1);
      layer.destroyed = destroy;
    }
  }
}

// The real events forward every argument they were raised with, positionally, to each listener.
// That matters here because the render-error event is raised as `(scene, error)` and a double that
// passed only one argument would let a listener with the wrong arity keep passing its test.
export class FakeEvent {
  readonly listeners = new Set<(...args: unknown[]) => void>();
  addEventListener(listener: (...args: unknown[]) => void) {
    this.listeners.add(listener);
  }
  removeEventListener(listener: (...args: unknown[]) => void) {
    this.listeners.delete(listener);
  }
  raise(...args: unknown[]) {
    for (const listener of [...this.listeners]) {
      listener(...args);
    }
  }
}

interface FakeViewOptions {
  destination: unknown;
  orientation?: { heading: number; pitch: number; roll: number };
}

function rectangleCameraPosition(
  rectangle: { west: number; south: number; east: number; north: number },
  frustum: PerspectiveFrustum | OrthographicFrustum,
): FakeCartesian3 {
  const latitude = (rectangle.south + rectangle.north) / 2;
  const across =
    Math.abs(rectangle.east - rectangle.west) * METERS_PER_DEGREE * Math.cos((latitude * Math.PI) / 180);
  const along = Math.abs(rectangle.north - rectangle.south) * METERS_PER_DEGREE;
  const fovy = frustum instanceof PerspectiveFrustum ? frustum.fovy : Math.PI / 3;
  return {
    longitudeDegrees: (rectangle.west + rectangle.east) / 2,
    latitudeDegrees: latitude,
    height: Math.max(across, along) / 2 / Math.tan(fovy / 2),
  };
}

class FakeCamera {
  frustum: PerspectiveFrustum | OrthographicFrustum = new PerspectiveFrustum();
  positionWC: FakeCartesian3 = { longitudeDegrees: 0, latitudeDegrees: 0, height: 0 };
  /**
   * Which way the camera looks, which in this stand-in is always straight down.
   *
   * It is the same simplification the projection below makes — nothing here models tilt — and it
   * is enough for the one thing it is used for: deciding whether a position is in front of the
   * camera or behind it. Looking down, "in front" is "lower than the camera", which is exactly the
   * distinction that decides whether a label about a cave entrance can be drawn at all once the
   * viewer has descended past it.
   */
  readonly directionWC = STRAIGHT_DOWN;
  heading = 0;
  pitch = 0;
  private rollRadians = 0;
  /** Where the ground is, so the distance a box frustum is sized from can be worked out. */
  private readonly groundHeight: () => number;

  constructor(groundHeight: () => number = () => 0) {
    this.groundHeight = groundHeight;
  }

  /**
   * The roll the real library reports, quirk included.
   *
   * It does not hand back the roll it was given: it measures the angle from the camera's own axes
   * and folds the answer into a whole turn, so a camera placed level comes back as a *whole turn*
   * rather than as nothing — at every tilt except straight down, where the frame it measures
   * against degenerates and the answer really is nothing. Modelled here because reading that value
   * raw says a level camera is upside down, and nothing but a stand-in that reproduces it can
   * catch what follows from that without a graphics card.
   */
  get roll(): number {
    if (this.rollRadians !== 0) {
      return this.rollRadians;
    }
    return this.pitch <= -Math.PI / 2 + 1e-9 ? 0 : Math.PI * 2;
  }

  set roll(value: number) {
    this.rollRadians = value;
  }

  /** Destinations that were not point positions — how `fitBounds` becomes observable. */
  readonly framed: unknown[] = [];
  flightCount = 0;
  /** Raised once the camera has come to rest; a test raises it to stand in for navigating. */
  readonly moveEnd = new FakeEvent();

  /** The frame the camera was locked to orbit, and from where; undefined until `lookAtTransform`. */
  lookingAt: { transform: FakeMatrix4; offset: HeadingPitchRange | FakeCartesian3 | undefined } | undefined = undefined;

  lookAtTransform(transform: FakeMatrix4, offset?: HeadingPitchRange | FakeCartesian3) {
    this.lookingAt = { transform, offset };
  }

  setView(options: FakeViewOptions) {
    this.apply(options);
  }

  flyTo(options: FakeViewOptions) {
    this.flightCount += 1;
    this.apply(options);
  }

  /**
   * Stands in for the last tick of a flight, which a test raises by hand.
   *
   * The real library animates a flight by putting the camera through `setView` on every frame of
   * it, so anything a caller does to the frustum after starting the flight — rather than to the
   * camera the flight is heading for — is undone by the next frame. The destination is applied
   * here at once, as it is by `flyTo` above, so the only thing this changes is the box frustum's
   * width, which is exactly the behaviour it exists to expose.
   */
  finishFlight() {
    this.adjustOrthographicFrustum();
  }

  /**
   * Swaps in a box frustum, sized from how far the camera is from the ground, which is what the
   * real library does — the switch is meant to keep roughly the framing the viewer already had
   * rather than jumping to some default.
   */
  switchToOrthographicFrustum() {
    if (this.frustum instanceof OrthographicFrustum) {
      return;
    }
    this.frustum = new OrthographicFrustum();
    this.adjustOrthographicFrustum();
  }

  switchToPerspectiveFrustum() {
    if (this.frustum instanceof PerspectiveFrustum) {
      return;
    }
    // A fresh object carrying the library's defaults, so a scene that does not put its own near
    // plane back is caught rather than quietly inheriting the one it set before the switch.
    this.frustum = new PerspectiveFrustum();
  }

  pickEllipsoid(_windowPosition: Cartesian2, _ellipsoid: unknown): FakeCartesian3 | undefined {
    return undefined;
  }

  /** How many flights were called off; the destination of one is applied at once here anyway. */
  flightsCancelled = 0;

  cancelFlight() {
    this.flightsCancelled += 1;
  }

  /**
   * Where the real library stands a camera looking straight down to show a rectangle: over its
   * middle, as high above the ELLIPSOID as the wider side needs. The library knows nothing of the
   * ground for this, which is why a small box over high terrain comes out underground, and why
   * the stand-in places the camera rather than only recording the box.
   */
  getRectangleCameraCoordinates(rectangle: { west: number; south: number; east: number; north: number }) {
    this.framed.push(rectangle);
    return rectangleCameraPosition(rectangle, this.frustum);
  }

  private apply(options: FakeViewOptions) {
    const destination = options.destination as Partial<FakeCartesian3>;
    if (typeof destination?.longitudeDegrees === 'number') {
      this.positionWC = destination as FakeCartesian3;
    } else {
      this.framed.push(options.destination);
      const rectangle = options.destination as { west?: number };
      if (typeof rectangle?.west === 'number') {
        this.positionWC = rectangleCameraPosition(
          options.destination as { west: number; south: number; east: number; north: number },
          this.frustum,
        );
        this.heading = 0;
        this.pitch = -Math.PI / 2;
        this.roll = 0;
      }
    }
    if (options.orientation) {
      this.heading = options.orientation.heading;
      this.pitch = options.orientation.pitch;
      this.roll = options.orientation.roll;
    }
    this.adjustOrthographicFrustum();
  }

  /**
   * Resizes a box frustum from where the camera now stands, which the real library does on every
   * camera move — placing it, flying it, dragging it, zooming it.
   *
   * Modelled because it is the difference between a width being a property a caller can set and a
   * width being a reading off the camera's position, and the whole of how this application frames
   * a view without perspective turns on which of those it is. A stand-in that quietly let an
   * assigned width persist would certify a behaviour the library does not have.
   */
  private adjustOrthographicFrustum() {
    if (!(this.frustum instanceof OrthographicFrustum)) {
      return;
    }
    this.frustum.width = this.distanceToGround();
  }

  /**
   * Distance from the eye to the ground under the middle of the screen — the real measure the
   * library sizes a box frustum by. With the middle of the screen showing sky (or the camera under
   * the ground) there is nothing to measure to, and the library falls back to the height above the
   * ellipsoid, so this does the same.
   */
  private distanceToGround(): number {
    const above = this.positionWC.height - this.groundHeight();
    const sinPitch = Math.abs(Math.sin(this.pitch));
    if (above <= 0 || sinPitch < 1e-9) {
      return Math.max(this.positionWC.height, 0);
    }
    return above / sinPitch;
  }
}

/** A line as the collection stores it — whatever the scene module handed to `add`. */
export interface FakePolyline {
  positions: FakeCartesian3[];
  width: number;
  material: { type: string; uniforms: Record<string, unknown> };
  id: unknown;
}

export class PolylineCollection {
  readonly polylines: FakePolyline[] = [];
  show = true;
  /** The transform the whole collection is drawn under, when one was given. */
  modelMatrix: FakeMatrix4 | undefined;

  constructor(options?: { modelMatrix?: FakeMatrix4 }) {
    this.modelMatrix = options?.modelMatrix;
  }
  /** Set when the scene takes the collection out of the primitives list. */
  destroyed = false;

  add(options: FakePolyline): FakePolyline {
    this.polylines.push(options);
    return options;
  }

  removeAll() {
    this.polylines.length = 0;
  }

  /** A line owns its material, and takes it along when the collection goes. */
  destroy() {
    for (const { material } of this.polylines) {
      (material as { destroy?: () => void }).destroy?.();
    }
  }
}

/** A dot as the collection stores it. */
export interface FakePointPrimitive {
  position: FakeCartesian3;
  pixelSize: number;
  id: unknown;
}

export class PointPrimitiveCollection {
  readonly points: FakePointPrimitive[] = [];
  /** The transform the whole collection is drawn under, when one was given. */
  modelMatrix: FakeMatrix4 | undefined;
  /** Set when the scene takes the collection out of the primitives list. */
  destroyed = false;

  constructor(options?: { modelMatrix?: FakeMatrix4 }) {
    this.modelMatrix = options?.modelMatrix;
  }

  add(options: FakePointPrimitive): FakePointPrimitive {
    this.points.push(options);
    return options;
  }
}

/** A written name as the collection stores it. */
export interface FakeLabel {
  position: FakeCartesian3;
  text: string;
  disableDepthTestDistance: number;
  id: unknown;
}

export class LabelCollection {
  readonly labels: FakeLabel[] = [];
  /** The transform the whole collection is drawn under, when one was given. */
  modelMatrix: FakeMatrix4 | undefined;
  /** Set when the scene takes the collection out of the primitives list. */
  destroyed = false;
  /** Whether the letters have been made, which the engine does some frames after it is asked. */
  ready = false;

  constructor(options?: { modelMatrix?: FakeMatrix4 }) {
    this.modelMatrix = options?.modelMatrix;
  }

  add(options: FakeLabel): FakeLabel {
    this.labels.push(options);
    return options;
  }
}

/** A marker as the collection stores it. */
export interface FakeBillboard {
  position: FakeCartesian3;
  image: string;
  scale: number;
  heightReference: string;
  verticalOrigin: string;
  disableDepthTestDistance: number;
  /** Multiplies the icon; its alpha is how a marker batch is faded. */
  color: Color;
  id: unknown;
}

export class BillboardCollection {
  readonly billboards: FakeBillboard[] = [];
  readonly scene: unknown;
  show = true;
  destroyed = false;

  // The real collection needs the scene to resolve markers that sit on the terrain, so a test can
  // see that it was given one.
  constructor(options: { scene: unknown }) {
    this.scene = options.scene;
  }

  add(options: FakeBillboard): FakeBillboard {
    this.billboards.push(options);
    return options;
  }

  removeAll() {
    this.billboards.length = 0;
  }
}

/**
 * A placement frame, as the double models it: the point it was built at.
 *
 * The real thing is a 4×4 matrix carrying a rotation as well, and it is not reproduced here — the
 * rotation the scene asks for is always the local east-north-up one, so there is nothing about it
 * for a test to distinguish. Where a model was put is the whole of what is under test, and that is
 * exactly what this keeps.
 */
export interface FakeMatrix4 {
  origin: FakeCartesian3;
  /** Present when the frame was turned about its up axis; a plain east-north-up frame has none. */
  headingDegrees?: number;
  pitchDegrees?: number;
  rollDegrees?: number;
  /**
   * How many metres one metre of the frame's own up is drawn as, when the frame was stretched
   * along it; absent for an unstretched frame. The one scale the scene ever applies is that one,
   * so it is the only one modelled.
   */
  verticalScale?: number;
}

/** What the real library calls to build the frame a turn is applied in; see `headingPitchRollToFixedFrame`. */
type FakeLocalFrame = (origin: FakeCartesian3, ellipsoid?: unknown, result?: FakeMatrix4) => FakeMatrix4;

export const Transforms = {
  eastNorthUpToFixedFrame(origin: FakeCartesian3, _ellipsoid?: unknown, _result?: FakeMatrix4): FakeMatrix4 {
    return { origin };
  },
  /**
   * As the real one: the frame at the origin — the east-north-up one unless a function is given
   * to build another — followed by the turn. Whatever that function did to the frame is kept.
   */
  headingPitchRollToFixedFrame(
    origin: FakeCartesian3,
    orientation: HeadingPitchRoll,
    ellipsoid?: unknown,
    localFrame?: FakeLocalFrame,
  ): FakeMatrix4 {
    const frame = localFrame ? localFrame(origin, ellipsoid) : { origin };
    return {
      ...frame,
      headingDegrees: CesiumMath.toDegrees(orientation.heading),
      pitchDegrees: CesiumMath.toDegrees(orientation.pitch),
      rollDegrees: CesiumMath.toDegrees(orientation.roll),
    };
  },
};

/**
 * Only the two columns the scene reads off a frame: its up axis, which in this stand-in is always
 * straight up, and its origin, whose height is the one component the frame arithmetic can see.
 */
export class Matrix4 {
  static getColumn(matrix: FakeMatrix4, index: number, result: Cartesian4): Cartesian4 {
    if (index === 2) {
      result.x = 0;
      result.y = 0;
      result.z = 1;
    } else if (index === 3) {
      result.x = 0;
      result.y = 0;
      result.z = matrix.origin.height;
    }
    result.w = index === 3 ? 1 : 0;
    return result;
  }

  /**
   * The inverse of a frame, kept as the frame it undoes. The only frame anything is inverted for
   * is the local scan's, built at the synthetic origin with no turn, and the double treats that one
   * as the identity: world and tile coordinates are the same numbers in it.
   */
  static inverse(matrix: FakeMatrix4, _result: unknown): FakeMatrix4 {
    return { ...matrix };
  }

  /** A point through a frame. Identity here, for the reason {@link Matrix4.inverse} gives. */
  static multiplyByPoint(_matrix: FakeMatrix4, point: Cartesian3, result: Cartesian3): Cartesian3 {
    result.x = point.x;
    result.y = point.y;
    result.z = point.z;
    return result;
  }

  /** A frame with its own axes scaled; only the up axis's scale is kept, see `verticalScale`. */
  static multiplyByScale(matrix: FakeMatrix4, scale: Cartesian3, _result: unknown): FakeMatrix4 {
    return { ...matrix, verticalScale: (matrix.verticalScale ?? 1) * scale.z };
  }
}

/** One `Cesium3DTileset.fromUrl` the scene made, with the options it passed. */
export interface FakePointCloudRequest {
  url: string;
  options: FakeTilesetOptions;
}

export interface FakeTilesetOptions {
  modelMatrix?: FakeMatrix4;
  show?: boolean;
  maximumScreenSpaceError?: number;
  cacheBytes?: number;
  pointCloudShading?: { attenuation?: boolean; eyeDomeLighting?: boolean };
}

/** A style in the tileset styling language, kept as the object it was built from. */
export class Cesium3DTileStyle {
  readonly style: { color?: string; pointSize?: string | number };

  constructor(style: { color?: string; pointSize?: string | number } = {}) {
    this.style = style;
  }
}

/**
 * A tiled point cloud. Like a model, every read stays pending until a test lands it by URL, for
 * the same reason: the states worth testing exist only while the root is in the air.
 */
export class Cesium3DTileset {
  readonly url: string;
  modelMatrix: FakeMatrix4;
  show: boolean;
  maximumScreenSpaceError: number;
  cacheBytes: number;
  readonly pointCloudShading: { attenuation?: boolean; eyeDomeLighting?: boolean };
  style: Cesium3DTileStyle | undefined = undefined;
  /** A ten-metre ball about the frame's origin; what the height ramp and the camera read. */
  readonly boundingSphere: { center: FakeCartesian3; radius: number };
  destroyed = false;

  constructor(request: FakePointCloudRequest) {
    this.url = request.url;
    this.modelMatrix = request.options.modelMatrix ?? { origin: Cartesian3.fromDegrees(0, 0, 0) };
    this.show = request.options.show ?? true;
    this.maximumScreenSpaceError = request.options.maximumScreenSpaceError ?? 16;
    this.cacheBytes = request.options.cacheBytes ?? 512 * 1024 * 1024;
    this.pointCloudShading = request.options.pointCloudShading ?? {};
    this.boundingSphere = { center: this.modelMatrix.origin, radius: 10 };
  }

  private static waiting = new Map<
    string,
    { request: FakePointCloudRequest; resolve: (tileset: Cesium3DTileset) => void; reject: (error: unknown) => void }
  >();

  static fromUrl(url: string, options: FakeTilesetOptions = {}): Promise<Cesium3DTileset> {
    const request: FakePointCloudRequest = { url, options };
    engineState.pointCloudRequests.push(request);
    return new Promise<Cesium3DTileset>((resolve, reject) => {
      Cesium3DTileset.waiting.set(url, { request, resolve, reject });
    });
  }

  /** Lands a read the scene is waiting on; with an error, refuses it instead. */
  static deliver(url: string, error?: unknown) {
    const pending = Cesium3DTileset.waiting.get(url);
    if (!pending) {
      throw new Error(`no tileset read is waiting for ${url}`);
    }
    Cesium3DTileset.waiting.delete(url);
    if (error === undefined) {
      pending.resolve(new Cesium3DTileset(pending.request));
    } else {
      pending.reject(error);
    }
  }

  static isWaitingFor(url: string): boolean {
    return Cesium3DTileset.waiting.has(url);
  }

  static forget() {
    Cesium3DTileset.waiting.clear();
  }

  destroy() {
    this.destroyed = true;
  }
}

/** One read of a drawing surface as a file. */
export interface FakeCapture {
  /** The file type asked for. */
  type: string | undefined;
  /** How many frames the scene had drawn when the surface was read. */
  framesDrawn: number;
  /** True when the surface no longer held a frame, which the real read answers with a blank picture. */
  blank: boolean;
  /** What the read answered with; null when the surface could not be read at all. */
  blob: Blob | null;
}

/** One `Model.fromGltfAsync` the scene made, with the options it passed. */
export interface FakeModelRequest {
  url: string;
  modelMatrix: FakeMatrix4;
  allowPicking: boolean | undefined;
  forwardAxis: number | undefined;
}

/** The library's axis names, with its own values. */
export const Axis = { X: 0, Y: 1, Z: 2 } as const;

/** A model's bounding sphere; only the scene's recording handle combines them. */
export class BoundingSphere {
  center: unknown;
  radius: number;

  constructor(center: unknown = undefined, radius = 0) {
    this.center = center;
    this.radius = radius;
  }

  /** Not the library's smallest enclosing sphere: the first centre, and the largest radius. */
  static fromBoundingSpheres(spheres: BoundingSphere[]) {
    return new BoundingSphere(spheres[0]?.center, Math.max(0, ...spheres.map((sphere) => sphere.radius)));
  }
}

/** How a model's colour is combined with its own, with the library's values. */
export const ColorBlendMode = { HIGHLIGHT: 0, REPLACE: 1, MIX: 2 } as const;

/**
 * A loaded model.
 *
 * Reading one is a network round trip over a file that can be tens of megabytes, so the double
 * keeps every load pending until a test lands it by hand: the states worth testing — asked for but
 * not here, here, and refused — only exist while that is true. Landing is by URL because a scene
 * can legitimately have two reads in the air at once.
 */
/** The scene's custom shaders, recorded as what they were asked to do. */
export const UniformType = { VEC3: 'VEC3' } as const;

export class CustomShader {
  readonly uniforms: Record<string, { type: string; value: unknown }>;
  readonly fragmentShaderText: string;

  constructor(options: {
    uniforms?: Record<string, { type: string; value: unknown }>;
    fragmentShaderText?: string;
  }) {
    this.uniforms = options.uniforms ?? {};
    this.fragmentShaderText = options.fragmentShaderText ?? '';
  }
}

export class Model {
  readonly url: string;
  readonly allowPicking: boolean | undefined;
  modelMatrix: FakeMatrix4;
  show = true;
  /** Set when the scene takes the model out of the primitives list, or destroys it directly. */
  destroyed = false;
  /** False until {@link becomeReady}: the real library knows a model's nodes only once it is drawn. */
  ready = false;
  customShader: CustomShader | undefined;
  color: Color | undefined;
  colorBlendMode: number = ColorBlendMode.HIGHLIGHT;
  colorBlendAmount = 0.5;
  /**
   * The library's own flag for whether a model may be left out of a frame for being off the screen
   * — not on its published surface, read when it builds the model's draw commands. On, as in the
   * library, until the scene says otherwise.
   */
  _cull = true;
  readonly readyEvent = {
    listeners: [] as (() => void)[],
    addEventListener(listener: () => void) {
      this.listeners.push(listener);
      return () => {
        this.listeners = this.listeners.filter((l) => l !== listener);
      };
    },
  };
  /** The model's named nodes; a node not named here is not in the file. */
  readonly nodes = new Map<string, { show: boolean }>();

  getNode(name: string): { show: boolean } | undefined {
    if (!this.ready) {
      throw new Error('The model is not loaded. Use Model.readyEvent or wait for Model.ready to be true.');
    }
    return this.nodes.get(name);
  }

  /** What the first frames do to a real model: it learns its nodes and says it is ready. */
  becomeReady(nodeNames: readonly string[] = []) {
    for (const name of nodeNames) {
      this.nodes.set(name, { show: true });
    }
    this.ready = true;
    for (const listener of [...this.readyEvent.listeners]) {
      listener();
    }
  }

  // Public only so a test can name the instance type; the scene reaches one solely through
  // `fromGltfAsync`, which is the whole of how the real library hands a model over.
  constructor(request: FakeModelRequest) {
    this.url = request.url;
    this.modelMatrix = request.modelMatrix;
    this.allowPicking = request.allowPicking;
  }

  private static waiting = new Map<
    string,
    { request: FakeModelRequest; resolve: (model: Model) => void; reject: (error: unknown) => void }
  >();

  static fromGltfAsync(options: {
    url: string;
    modelMatrix: FakeMatrix4;
    allowPicking?: boolean;
    forwardAxis?: number;
  }): Promise<Model> {
    const request: FakeModelRequest = {
      url: options.url,
      modelMatrix: options.modelMatrix,
      allowPicking: options.allowPicking,
      forwardAxis: options.forwardAxis,
    };
    engineState.modelRequests.push(request);
    return new Promise<Model>((resolve, reject) => {
      Model.waiting.set(options.url, { request, resolve, reject });
    });
  }

  /**
   * Lands a read the scene is waiting on, and hands back the model it landed as, so a test can see
   * what became of it — drawn, or destroyed because nobody wanted it any more. With an error,
   * refuses the read instead and hands back nothing.
   */
  static deliver(url: string, error?: unknown): Model | undefined {
    const pending = Model.waiting.get(url);
    if (!pending) {
      throw new Error(`no model read is waiting for ${url}`);
    }
    Model.waiting.delete(url);
    if (error === undefined) {
      const model = new Model(pending.request);
      pending.resolve(model);
      return model;
    }
    pending.reject(error);
    return undefined;
  }

  /** Whether a read for this URL is still in the air. */
  static isWaitingFor(url: string): boolean {
    return Model.waiting.has(url);
  }

  static forget() {
    Model.waiting.clear();
  }

  destroy() {
    this.destroyed = true;
  }
}

class FakePrimitiveCollection {
  readonly items: unknown[] = [];

  add<T>(primitive: T): T {
    this.items.push(primitive);
    return primitive;
  }

  contains(primitive: unknown): boolean {
    return this.items.includes(primitive);
  }

  get length(): number {
    return this.items.length;
  }

  get(index: number): unknown {
    return this.items[index];
  }

  /** Removing a primitive destroys it, the way the real collection does. */
  remove(primitive: unknown): boolean {
    const index = this.items.indexOf(primitive);
    if (index < 0) {
      return false;
    }
    this.items.splice(index, 1);
    (primitive as { destroyed?: boolean }).destroyed = true;
    if (primitive instanceof PolylineCollection) {
      primitive.destroy();
    }
    return true;
  }
}

/** A pointer handler: a registry of actions a test raises by hand, since jsdom has no canvas. */
export class ScreenSpaceEventHandler {
  readonly canvas: unknown;
  readonly actions = new Map<string, (event: unknown) => void>();
  destroyed = false;

  constructor(canvas: unknown) {
    this.canvas = canvas;
    engineState.eventHandlers.push(this);
  }

  setInputAction(action: (event: unknown) => void, type: string) {
    this.actions.set(type, action);
  }

  removeInputAction(type: string) {
    this.actions.delete(type);
  }

  /** How a test delivers a pointer event the way the real handler would. */
  raise(type: string, event: unknown) {
    this.actions.get(type)?.(event);
  }

  destroy() {
    this.destroyed = true;
    this.actions.clear();
  }
}

/**
 * The globe's default surface: the smooth reference ellipsoid, which needs no server and answers
 * zero everywhere. What a scene with no elevation model configured draws.
 */
export class EllipsoidTerrainProvider {
  readonly kind = 'ellipsoid';
}

class FakeTerrainPickerNode {
  intersectingTriangles = new Uint32Array(0);
  children: FakeTerrainPickerNode[] = [];
  buildingChildren = false;
}

/**
 * The library's index of one surface tile's triangles, which every height read off the ground and
 * every marker laid on it goes through. Exported by the library though left out of its type
 * declarations. Modelled as far as the scene mends it, which is how it behaves when it is rebuilt —
 * after the tile is stretched again — while a split of it is still away on a worker:
 *
 *   - a rebuild hands every triangle back to the root and drops its children, but keeps the root
 *     itself, the same object the split in flight belongs to;
 *   - a pick tests the triangles of the nodes it reaches, and sends a root with no children off to
 *     be split one level down;
 *   - a split that comes back gives its children whatever triangles fell in them — none, for
 *     children a rebuild has dropped — and empties the node it split.
 *
 * So a split that left before a rebuild and lands after it empties a root the rebuild had just
 * filled: no node left holds a triangle, and every pick misses until the next rebuild.
 * `finishSplits` lands the splits in flight.
 */
export class TerrainPicker {
  _needsRebuild = true;
  _rootNode = new FakeTerrainPickerNode();
  private readonly splits: (() => void)[] = [];
  private readonly triangleCount: number;

  constructor(triangleCount: number) {
    this.triangleCount = triangleCount;
  }

  get needsRebuild(): boolean {
    return this._needsRebuild;
  }

  set needsRebuild(value: boolean) {
    this._needsRebuild = value;
  }

  /** Whether a pick through the tile finds any triangle to hit. */
  rayIntersect(): boolean {
    if (this._needsRebuild) {
      this._needsRebuild = false;
      this._rootNode.intersectingTriangles = Uint32Array.from({ length: this.triangleCount }, (_, index) => index);
      this._rootNode.children.length = 0;
    }
    const node = this._rootNode;
    const reached = node.children.length > 0 && !node.buildingChildren ? node.children : [node];
    const hit = reached.some((leaf) => leaf.intersectingTriangles.length > 0);
    if (node.children.length === 0 && !node.buildingChildren) {
      node.buildingChildren = true;
      const triangles = node.intersectingTriangles;
      node.children = [0, 1, 2, 3].map(() => new FakeTerrainPickerNode());
      this.splits.push(() => {
        node.children.forEach((child, index) => {
          child.intersectingTriangles = index === 0 ? triangles : new Uint32Array(0);
        });
        node.intersectingTriangles = new Uint32Array(0);
        node.buildingChildren = false;
      });
    }
    return hit;
  }

  finishSplits(): void {
    for (const land of this.splits.splice(0)) {
      land();
    }
  }
}

/**
 * A read of a pre-baked tile pyramid. Only the static factory is modelled, because that is the
 * whole of the surface the scene uses — and it is asynchronous in the real library, which is the
 * behaviour that matters here: a scene can be torn down, or pointed at a different pyramid, while
 * one of these is still in the air.
 */
export class CesiumTerrainProvider {
  readonly url: string;

  private constructor(url: string) {
    this.url = url;
  }

  static async fromUrl(
    url: string,
    options?: { requestVertexNormals?: boolean; credit?: Credit | string },
  ): Promise<CesiumTerrainProvider> {
    engineState.terrainRequests.push({
      url,
      requestVertexNormals: options?.requestVertexNormals,
      credit: options?.credit,
    });
    // A microtask rather than a timer: it is enough to make every caller go through the
    // asynchronous path, and it keeps tests free of fake clocks.
    await Promise.resolve();
    if (engineState.terrainFailures.has(url)) {
      throw new Error(`no terrain at ${url}`);
    }
    return new CesiumTerrainProvider(url);
  }
}

class FakeGlobe {
  /** Opposite of what the scene module sets, so the test proves the module set it. */
  depthTestAgainstTerrain = true;
  terrainHeight: number | undefined = 0;
  /**
   * Ground that varies from place to place, which is the whole difference an elevation model
   * makes and the one thing a single number cannot stand in for. Set it and `terrainHeight` is
   * ignored; leave it and every point answers the same, as the bare ellipsoid does.
   */
  terrainHeightAt: ((longitudeDegrees: number, latitudeDegrees: number) => number | undefined) | undefined =
    undefined;
  /**
   * Raised with the number of surface tiles still being fetched. The real globe raises it as
   * tiles arrive, and zero is the surface having settled — which is the only moment anything
   * built from ground heights can find out that the ground has changed under it.
   */
  readonly tileLoadProgressEvent = new FakeEvent();
  /** The engine's own defaults, so a test can see the scene replace them. */
  undergroundColor: Color | undefined = new Color('#000000', 1);
  undergroundColorAlphaByDistance: NearFarScalar | undefined = undefined;
  /** The library's own defaults for how fine the ground is drawn and how much of it is kept. */
  maximumScreenSpaceError = 2;
  tileCacheSize = 100;

  private outlines: ClippingPolygonCollection | undefined = undefined;

  get clippingPolygons() {
    return this.outlines;
  }

  /** The globe takes ownership: whatever it was holding is destroyed, as the real one does. */
  set clippingPolygons(value: ClippingPolygonCollection | undefined) {
    if (value === this.outlines) {
      return;
    }
    this.outlines?.destroy();
    this.outlines = value;
  }

  /**
   * The vertical exaggeration the surface tiles were last drawn at. The real globe re-stretches
   * every tile it holds while it draws a frame, not when the scene's factor is set, so between the
   * two its answers are still in the old factor. `FakeScene.render` brings this up to date.
   */
  drawnExaggeration = 1;

  /**
   * The library's own tree of surface tiles, as much of it as the scene reaches — not on the
   * published surface. Each loaded tile keeps the ground heights it found under markers laid on
   * the ground, keyed by place and not by factor, until something empties them.
   */
  readonly _surface = {
    loadedTiles: [0, 1].map(() => ({
      positionCacheClears: 0,
      clearPositionCache() {
        this.positionCacheClears += 1;
      },
    })),
    forEachLoadedTile(visit: (tile: { clearPositionCache(): void }) => void) {
      for (const tile of this.loadedTiles) {
        visit(tile);
      }
    },
  };

  /**
   * Height of the ground as drawn: what a test arranged in `terrainHeight` or `terrainHeightAt` is
   * the ground's true height, and the real globe answers from its stretched surface.
   */
  getHeight(cartographic: { longitudeDegrees: number; latitudeDegrees: number } | undefined) {
    const height =
      this.terrainHeightAt && cartographic
        ? this.terrainHeightAt(cartographic.longitudeDegrees, cartographic.latitudeDegrees)
        : this.terrainHeight;
    return height === undefined ? undefined : height * this.drawnExaggeration;
  }
}

/**
 * The engine's navigation controller. Only the two settings the scene changes are here — and
 * both start at the engine's own value, so a test that reads them back is reading a decision this
 * application made rather than a default it happened to agree with.
 */
class FakeScreenSpaceCameraController {
  enableCollisionDetection = true;
  minimumZoomDistance = 1;
}

/** One hit test the scene module asked for, so a test can check the tolerance it used. */
export interface FakePickCall {
  x: number;
  y: number;
  width: number | undefined;
  height: number | undefined;
}

class FakeScene {
  readonly globe = new FakeGlobe();
  // The camera is given the ground rather than the scene: sizing a box frustum is the one thing it
  // does that depends on anything outside itself. The ground as drawn, which is what it measures.
  readonly camera = new FakeCamera(() => (this.globe.terrainHeight ?? 0) * this.globe.drawnExaggeration);
  /**
   * How many times taller than true the library draws what it stretches itself — the ground, models
   * and the tiles of point clouds — about the ellipsoid. What it draws at a position it is given,
   * lines, markers, primitives and the camera, it leaves where it was given.
   */
  verticalExaggeration = 1;
  verticalExaggerationRelativeHeight = 0;
  readonly imageryLayers = new FakeImageryLayerCollection();
  readonly primitives = new FakePrimitiveCollection();
  /** Where anything drawn against the ground rather than in the air goes; a separate list. */
  readonly groundPrimitives = new FakePrimitiveCollection();
  readonly renderError = new FakeEvent();
  /** The sun, at the strength the real scene starts with. */
  light: object = { intensity: 2 };
  readonly screenSpaceCameraController = new FakeScreenSpaceCameraController();
  /** Raised before each drawn frame; a test raises it to stand in for the scene drawing one. */
  readonly preRender = new FakeEvent();
  /** Raised once a frame has been drawn, after the globe has been drawn in it. */
  readonly postRender = new FakeEvent();
  /** What the graphics context admits to, fixed when the scene is built, as the real one is. */
  readonly context = { webgl2: engineState.webgl2, depthTexture: engineState.depthTexture };
  /**
   * The full-screen passes. Only edge smoothing is modelled, and only because the engine ships it
   * switched off while this scene switches it on — a default the tests have to be able to see
   * being changed rather than merely restated.
   */
  readonly postProcessStages = { fxaa: { enabled: false } };
  /** What a scene with no globe shows behind everything; the real default is black. */
  backgroundColor: Color = Color.fromCssColorString('#000000');
  /**
   * What the ground is drawn from. The real scene starts on the bare ellipsoid and hands whatever
   * is assigned here down to its globe, so this is where a test sees an elevation model arrive.
   */
  terrainProvider: EllipsoidTerrainProvider | CesiumTerrainProvider = new EllipsoidTerrainProvider();
  renderRequests = 0;
  /** Frames actually drawn, as opposed to frames asked for. */
  framesDrawn = 0;
  /** The size of the surface actually drawn into, which a graphics card may hold below what was asked. */
  drawingBufferWidth = 1200;
  drawingBufferHeight = 800;
  /**
   * Whether the drawing surface still holds the frame last drawn into it.
   *
   * The real surface is not kept between frames: read in the task that drew it, it holds the
   * frame; read any later, it may hold nothing, and says so by answering with a blank picture
   * rather than an error. Modelled more strictly than the browser behaves — the frame is gone as
   * soon as anything at all has been awaited — so that code which draws, waits, and then reads
   * fails here every time instead of on some machines some of the time.
   */
  surfaceHoldsFrame = false;
  pickedPosition: FakeCartesian3 | undefined = undefined;
  /** What the next hit test answers with; the real one returns undefined when it finds nothing. */
  pickResult: { id?: unknown } | undefined = undefined;
  readonly pickCalls: FakePickCall[] = [];

  requestRender() {
    this.renderRequests += 1;
  }

  /**
   * Draws a frame, which is how a test stands in for the viewer's screen refreshing.
   *
   * It is a method rather than a bare event so it can do the two things a drawn frame does in the
   * order the real one does them: raise the pre-render event, then let the ground's outline
   * collection repack itself — which only happens while the cut is switched on.
   */
  render() {
    this.framesDrawn += 1;
    this.surfaceHoldsFrame = true;
    queueMicrotask(() => {
      this.surfaceHoldsFrame = false;
    });
    this.preRender.raise();
    // Drawing the globe is what re-stretches its tiles, between the two events, as in the library.
    this.globe.drawnExaggeration = this.verticalExaggeration;
    if (this.globe.clippingPolygons?.enabled) {
      this.globe.clippingPolygons.update();
    }
    this.postRender.raise();
  }

  /**
   * Ground per screen point, for a test that cares WHERE on the screen the question was asked.
   *
   * The flat `pickedPosition` answers every pixel with one place, which is right for "what is under
   * the cursor" and useless for anything that searches the screen: a probe running down the middle
   * column looking for ground below the horizon gets the same answer at every height, so sky and
   * ground become indistinguishable and the search cannot be exercised at all. Setting this instead
   * builds a screen that actually has a horizon in it.
   */
  pickedPositionAt: ((x: number, y: number) => FakeCartesian3 | undefined) | undefined = undefined;

  /**
   * The point the depth of the last frame shows at a pixel. What a test arranges is the true
   * point; the depth is of a drawn frame, so the answer is stretched by the factor that frame was
   * drawn at — which is the globe's.
   */
  pickPosition(windowPosition: Cartesian2) {
    const found = this.pickedPositionAt
      ? this.pickedPositionAt(windowPosition.x, windowPosition.y)
      : this.pickedPosition;
    return found && { ...found, height: found.height * this.globe.drawnExaggeration };
  }

  pick(windowPosition: Cartesian2, width?: number, height?: number) {
    this.pickCalls.push({ x: windowPosition.x, y: windowPosition.y, width, height });
    return this.pickResult;
  }
}

export class CesiumWidget {
  private liveScene: FakeScene | undefined = new FakeScene();

  /**
   * The real widget destroys its scene on teardown and its accessor then answers with nothing,
   * while its published type still promises a scene — so code that reads `widget.scene` after a
   * teardown does not fail on a destroyed object, it fails on `undefined`. The cast keeps that
   * exact shape here, because a double that kept the scene alive would let an unguarded call
   * survive the test suite and throw for the first viewer who navigated away.
   */
  get scene(): FakeScene {
    return this.liveScene as FakeScene;
  }

  /**
   * The element the scene draws into.
   *
   * A real event target rather than a bag of numbers, because the scene module puts a listener of
   * its own on it — the engine's pointer handler only reports moves *inside* the surface, so
   * leaving it is something only the element itself can tell anyone about. A plain object would
   * make that listener unattachable here and the behaviour untestable.
   */
  readonly canvas = Object.assign(new EventTarget(), {
    clientWidth: 1200,
    width: 1200,
    clientHeight: 800,
    height: 800,
    /**
     * A surface that already has a context answers with that one when asked for its kind, and with
     * nothing when asked for the other — the browser's rule, which the scene relies on.
     */
    getContext: (kind: string) => {
      if (kind !== (this.scene.context.webgl2 ? 'webgl2' : 'webgl')) {
        return null;
      }
      const { graphics } = engineState;
      const names: Record<number, string | undefined> = { 1: graphics.renderer, 2: graphics.unmasked };
      return {
        RENDERER: 1,
        isContextLost: () => graphics.lost,
        getExtension: (name: string) =>
          name === 'WEBGL_debug_renderer_info' && graphics.unmasked !== undefined && !graphics.lost
            ? { UNMASKED_RENDERER_WEBGL: 2 }
            : null,
        getParameter: (parameter: number) => (graphics.lost ? null : names[parameter]),
      };
    },
    /**
     * Reads the surface out as a file. What it copies is decided at the moment it is called —
     * which is the property the real read has and the reason a caller must not wait between
     * drawing and reading — while the answer arrives later, as the real one does.
     */
    toBlob: (callback: (blob: Blob | null) => void, type?: string) => {
      const scene = this.scene;
      const blank = !scene.surfaceHoldsFrame;
      const blob = engineState.captureFails
        ? null
        : new Blob([blank ? 'blank' : `frame ${scene.framesDrawn}`], { type: type ?? 'image/png' });
      engineState.captures.push({ type, framesDrawn: scene.framesDrawn, blank, blob });
      queueMicrotask(() => callback(blob));
    },
  }) as unknown as HTMLCanvasElement;
  readonly container: Element;
  destroyCount = 0;
  private destroyed = false;
  /** Pixels drawn for each pixel of the element. The real widget takes it in force at its next resize. */
  resolutionScale = 1;

  /**
   * Sizes the surface from its element, as the real widget does: the element's size times the
   * scale, truncated — which is the arithmetic a caller asking for an exact size has to allow for.
   */
  resize() {
    const canvas = this.canvas as { clientWidth: number; clientHeight: number; width: number; height: number };
    canvas.width = Math.trunc(canvas.clientWidth * this.resolutionScale);
    canvas.height = Math.trunc(canvas.clientHeight * this.resolutionScale);
    const scene = this.scene;
    scene.drawingBufferWidth = Math.min(canvas.width, engineState.surfaceLimit);
    scene.drawingBufferHeight = Math.min(canvas.height, engineState.surfaceLimit);
  }

  constructor(container: Element, options: FakeWidgetOptions = {}) {
    this.container = container;
    engineState.widgets.push(this);
    engineState.widgetOptions.push(options);
  }

  isDestroyed() {
    return this.destroyed;
  }

  destroy() {
    // The real widget replaces every one of its methods with a thrower once destroyed. That is
    // the part of the behaviour a caller can trip over, so the double reproduces it.
    if (this.destroyed) {
      throw new Error('This object was destroyed, i.e., destroy() was called.');
    }
    this.destroyed = true;
    this.destroyCount += 1;
    this.liveScene = undefined;
  }
}
