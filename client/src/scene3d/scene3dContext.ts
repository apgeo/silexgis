// SPDX-License-Identifier: AGPL-3.0-or-later
import 'cesium/Source/Widgets/CesiumWidget/CesiumWidget.css';
import {
  Axis,
  BoundingSphere,
  type Billboard,
  BillboardCollection,
  Cartesian2,
  Cartesian3,
  Cartesian4,
  Cartographic,
  CesiumTerrainProvider,
  Cesium3DTileset,
  Cesium3DTileStyle,
  CesiumWidget,
  ClippingPolygon,
  ClippingPolygonCollection,
  Color,
  ColorBlendMode,
  ColorGeometryInstanceAttribute,
  Credit,
  CustomShader,
  Ellipsoid,
  DirectionalLight,
  EllipsoidTerrainProvider,
  Event as EngineEvent,
  GeographicTilingScheme,
  GeometryInstance,
  GroundPolylineGeometry,
  GroundPolylinePrimitive,
  HeadingPitchRange,
  HeadingPitchRoll,
  HeightReference,
  ImageryLayer,
  type ImageryProvider,
  Ion,
  LabelCollection,
  LabelStyle,
  Material,
  Math as CesiumMath,
  Matrix4,
  Model,
  NearFarScalar,
  OrthographicFrustum,
  PerInstanceColorAppearance,
  PerspectiveFrustum,
  Plane,
  PointPrimitiveCollection,
  PolygonGeometry,
  PolygonHierarchy,
  type Polyline,
  PolylineCollection,
  PolylineMaterialAppearance,
  Primitive,
  Rectangle,
  SceneTransforms,
  ScreenSpaceEventHandler,
  ScreenSpaceEventType,
  Transforms,
  SingleTileImageryProvider,
  UniformType,
  UrlTemplateImageryProvider,
  VerticalOrigin,
  WallGeometry,
  WebMapServiceImageryProvider,
  WebMapTileServiceImageryProvider,
  WebMercatorTilingScheme,
} from 'cesium';
// @ts-expect-error The library exports this class but leaves it out of its type declarations.
import { TerrainPicker as UntypedTerrainPicker } from 'cesium';
// @ts-expect-error The same for its shaders; this one holds the code it cuts the ground with.
import { _shadersVectorCommon as cuttingShader } from 'cesium';
import { coarsePointer } from '../map/pointer.ts';
import { drawnAltitude, samePlacement } from './altitude3d.ts';
import { groundCutWorks } from './cutProbe.ts';
import {
  DEFAULT_ESTIMATED_PASSAGES_DISPLAY,
  ESTIMATED_NODE_NAME,
  estimatedRecolour,
  type EstimatedPassagesDisplay,
} from './estimatedPassages.ts';
import type { Altitude3DPlacement } from './altitude3d.ts';
import { eyeLookingAt, wrapRoll } from './camera3d.ts';
import {
  cutawayPitchLimitDegrees,
  DEFAULT_CAMERA_FLOOR_METERS,
  footprintCenter,
} from './caveFootprint3d.ts';
import { createContextLossPolicy } from './contextLoss.ts';
import { clampExaggeration } from './exaggeration3d.ts';
import type { ContextLossPolicy } from './contextLoss.ts';
import type { Scene3DContextLossState } from './contextLoss.ts';
import {
  cameraGroundSampleDistance,
  cameraHeightForZoom,
  groundSampleDistance as groundSampleDistanceForZoom,
  orthographicGroundSampleDistance,
  zoomForGroundSampleDistance,
} from './pseudoZoom.ts';
import { viewportBounds } from './viewBounds3d.ts';
import { exposeScene3dToPresenter, presenterWanted } from './presenterBridge3d.ts';
import type {
  Scene3DBounds,
  Scene3DCameraOptions,
  Scene3DCameraState,
  Scene3DCore,
  Scene3DCutawayFootprint,
  Scene3DGraphics,
  Scene3DGroundDetail,
  Scene3DLight,
  Scene3DImageOverlayOptions,
  Scene3DImageryOptions,
  Scene3DLocalScan,
  Scene3DMeasurement,
  Scene3DScanPoint,
  Scene3DScanSurvey,
  Scene3DMarker,
  Scene3DModelAnchor,
  Scene3DModelOptions,
  Scene3DModelStatus,
  Scene3DModelTint,
  Scene3DPick,
  Scene3DPointCloudAnchor,
  Scene3DPointCloudDetail,
  Scene3DPointCloudOptions,
  Scene3DPointCloudStatus,
  Scene3DPointCloudStyle,
  Scene3DPolyline,
  Scene3DPosition,
  Scene3DProjection,
  Scene3DScreenPosition,
  Scene3DServiceCrs,
  Scene3DSurfaceMode,
  Scene3DSurfaceState,
  Scene3DTerrainSource,
  Scene3DTileSource,
  Scene3DTileSourceInfo,
  Scene3DVectorSource,
} from './scene3dEngine.ts';

// This is the ONLY module in the application allowed to import the 3D engine library, and the
// build fails if that stops being true (`npm run lint:deps`). Everything else works through the
// engine contract next door. The rule is not stylistic: an engine reached from fifty files is an
// engine that can never be replaced or upgraded across a breaking change, and a 3D library that
// leaks into stores and pages also leaks its ~1 MB of code into bundles that have no 3D in them.
//
// The module is written to be loaded on demand — nothing in the application imports it
// statically — so the engine and its runtime assets are downloaded only by a session that
// actually opens a 3D view.

// ---- air gap ---------------------------------------------------------------
//
// The library ships with a default access token for its vendor's hosted terrain, imagery and
// geocoding services, and several of its constructors reach for those services unless told not
// to. This installation is self-hosted and must work with no route to the internet at all, so the
// token is cleared here, at module scope, before anything can build a scene with it: an empty
// token also suppresses the vendor's "you are using the default token" credit, and it turns any
// future accidental use of a hosted service into an obvious failure rather than a silent outbound
// request carrying which caves are being looked at.
//
// This is a property of how the scene is configured, not of the library lacking those URLs — the
// bundle still contains them. That is why it is covered by a test that watches for requests
// rather than by a comment that hopes for the best.
Ion.defaultAccessToken = '';

/** Southern Carpathians, the same opening view the 2D workspace map uses. */
/**
 * The size a georeferenced picture is rasterised to, and therefore the size the scene is told to
 * expect. Stated once here so the rasteriser and the engine cannot disagree about it — they would
 * disagree silently, as an image stretched to the wrong corner of its own footprint.
 */
const SINGLE_TILE_SIZE = 2048;

const DEFAULT_LONGITUDE = 25.3;
const DEFAULT_LATITUDE = 45.7;
const DEFAULT_ZOOM = 8;

/** Matches the 2D map's camera animation, so moving between the two views feels like one app. */
const FLIGHT_SECONDS = 0.5;

/**
 * Closest distance the camera can see. The library's 1 m default clips the walls away when the
 * camera is inside a narrow passage, which is precisely where a cave view is most useful.
 */
const NEAR_PLANE_METERS = 0.5;

/** Fallback vertical field of view when the frustum is not the perspective one (60°, the default). */
const DEFAULT_FOVY_RADIANS = Math.PI / 3;

/** The lens the scene has when nobody has set one: the library's own, across the wider side. */
const DEFAULT_LENS_DEGREES = 60;
/** The narrowest and widest lens a caller may ask for, in degrees. */
const LENS_LIMITS = { min: 10, max: 100 } as const;

/**
 * How many places down the lower half of the screen to look for ground when the middle of it is
 * sky. Coarse deliberately: each one reads the depth buffer, and the answer only has to be good
 * enough to centre a box that is kilometres across.
 */
const GROUND_AHEAD_PROBES = 8;

/**
 * Furthest from the ellipsoid a reported ground height is believed, in metres. Comfortably outside
 * the range the earth's own surface occupies — about 11 km down and 9 km up — and inside the tens
 * of kilometres a coarse tile's chord reports. See `groundHeightAt`.
 */
const GROUND_HEIGHT_LIMIT_METERS = 12_000;

/**
 * How far to the side the ground is asked again where a point itself has no answer, in degrees:
 * about a metre. A point exactly on the edge of a tile can fall between the triangles of the two
 * tiles that meet there, with drawn ground all around it. Both diagonals, because at a corner one
 * of them may run along nothing but edges.
 */
const GROUND_EDGE_STEP_DEGREES = 1e-5;
const GROUND_EDGE_STEPS: readonly (readonly [number, number])[] = [
  [1, 1],
  [-1, -1],
  [1, -1],
  [-1, 1],
];

/** A point box gets this zoom instead of an unframeable rectangle — the 2D map's `fit` maximum. */
const POINT_FIT_ZOOM = 17;

/**
 * The least height over the ground, in drawn metres, the zoom arithmetic is given. A camera at or
 * below the surface — which is where this view goes to look at passages — has no positive height
 * over it, and the cone arithmetic answers NaN for that: no zoom, no box, and every loader and the
 * coupled map stop following. How far it is from the surface, either way, is what still describes
 * how much detail it is close enough to want.
 */
const MINIMUM_SAMPLE_HEIGHT_METERS = 1;

/** How far a camera may be from where a framing put it and still count as not moved since. */
const FRAMING_TOLERANCE_DEGREES = 1e-7;
const FRAMING_TOLERANCE_METERS = 0.5;

/**
 * How far from the pixel a hit test may reach, in pixels, by pointer type. The same figures the
 * flat map uses: a finger lands nowhere near as precisely as a cursor, and a marker is only a few
 * pixels of ink. Measured on this renderer, a wider tolerance is free — the hit test costs the
 * same at one pixel as at twenty-four — and it never returned a different object than the exact
 * test did, only an object where the exact test found nothing.
 */
const MOUSE_PICK_TOLERANCE_PIXELS = 6;
const TOUCH_PICK_TOLERANCE_PIXELS = 12;

/**
 * Markers are kept hittable no matter what is drawn in front of them. A marker on the far side of
 * a ridge is drawn — the cave data is deliberately not hidden by terrain — but without this the
 * hit test still consults the depth of the ridge and reports nothing, so the marker looks present
 * and simply refuses to be clicked. Measured: a marker in a valley had terrain forty metres nearer
 * the camera at its own pixel, and this is what makes it pickable again.
 */
const MARKER_PICKABLE_AT_ANY_DEPTH = Number.POSITIVE_INFINITY;

/**
 * How far the excavation's walls are carried above the ground they are cut into. A wall stopping
 * exactly at the surface leaves a hairline of background showing along the rim; a couple of metres
 * of overlap closes it and is far below anything visible at the distance a cave is looked at from.
 */
const CUTAWAY_RIM_OVERLAP_METERS = 2;

/**
 * How far the ground under the rim of an excavation has to have moved before the excavation is
 * rebuilt to follow it, in metres.
 *
 * The rim is the one piece of this scene that is built from ground heights once and then kept.
 * On the bare ellipsoid that is free — every point answers zero for ever — but an elevation model
 * answers from whatever surface tile has arrived, which is a coarse one at first and the real
 * hillside a moment later. A rim built from the coarse answer is a wall stopping hundreds of
 * metres under the ground it is supposed to be cut into: the excavation reads as a pit floating
 * inside the mountain, and nothing would ever rebuild it, because the outline it was made from
 * has not changed and never will.
 *
 * A metre is well under what is visible at the distance a cave is looked at from, and well over
 * the jitter between two answers about the same fully-loaded tile.
 */
const CUTAWAY_RIM_REFRESH_METERS = 1;

/**
 * What the library is told for true height once the scene has been stretched: one and a millionth,
 * which is under a millimetre on the highest summit and never drawn differently from one.
 *
 * Telling it exactly one makes it re-encode every surface tile it holds back to the unstretched
 * layout, and that step is broken for tiles that share their layout description with another — an
 * upsampled child, a fill — which it rewrites in place for the first and then finds already done
 * for the second. Seen in a browser after the factor came back to one: whole tiles of ground
 * drawn as holes onto the black behind the globe. A factor that is never quite one keeps every
 * tile in the stretched layout, which it handles. A scene that has never been stretched is told
 * nothing at all and is drawn exactly as it always was.
 */
const TRUE_HEIGHT_ONCE_STRETCHED = 1 + 1e-6;

/** The part of the library's per-tile triangle index that `mendTerrainPickerRebuilds` touches. */
interface TerrainPickerInternals {
  _needsRebuild: boolean;
  _rootNode: object;
}
interface TerrainPickerPrototype {
  rayIntersect(this: TerrainPickerInternals, ...args: unknown[]): unknown;
  /** Marks a prototype already mended, so a second scene does not wrap it twice. */
  silexgisMended?: true;
}

/**
 * Keeps the ground under a point findable when the vertical exaggeration changes twice in quick
 * succession — a slider stepped by its arrow keys, a flyby ramping the factor frame by frame.
 *
 * Every surface tile indexes its triangles in a tree, built lazily: a pick tests the triangles of
 * the node it reaches and sends that node off to a worker to be split into four. When the tile is
 * stretched to a new factor the tree is rebuilt at its next pick — every triangle handed back to
 * the root, the children dropped — but the root is the same object as before. A split of that root
 * which left before the rebuild and comes back after it finds no children to fill and then, as
 * every split does, empties the node it split: the rebuilt root. From then on the tile holds no
 * triangle anywhere in its tree, every pick through it misses until the factor changes again, the
 * ground there has no height, and a marker laid on it is not moved onto it. Seen in a browser: with the factor at ×2 and every tile drawn, the
 * ground under an entrance read as no ground at all (so zero), for as long as the factor stayed.
 *
 * Giving the rebuild a fresh root leaves the stale split to empty a node nothing reaches any more.
 * The rebuild is the library's own, run straight after; this changes only which object it fills.
 * The flag tested is the one the library's own pick sets just before, when the tile was stretched
 * since its last pick. Not on the library's published surface — the class is exported but left out
 * of its type declarations — so it is reached here, in the one module that speaks to the library,
 * and a library that no longer has it is left alone.
 */
function mendTerrainPickerRebuilds(picker: { prototype: TerrainPickerPrototype } | undefined): void {
  const prototype = picker?.prototype;
  if (!prototype || typeof prototype.rayIntersect !== 'function' || prototype.silexgisMended) {
    return;
  }
  const rayIntersect = prototype.rayIntersect;
  prototype.rayIntersect = function (this: TerrainPickerInternals, ...args: unknown[]) {
    if (this._needsRebuild && this._rootNode) {
      const Node = this._rootNode.constructor as new () => object;
      this._rootNode = new Node();
    }
    return rayIntersect.apply(this, args);
  };
  prototype.silexgisMended = true;
}

/**
 * The excavation is drawn in earth colours rather than left as the hole it is. Cutting the ground
 * away does not put anything in its place: the opening renders as a hard black void with a
 * stepped rim, which reads as a broken renderer rather than as a hole in a hillside. These are the
 * walls and the floor of the shaft, with the floor darker so the shaft has a visible bottom.
 */
const CUTAWAY_WALL_COLOR = Color.fromCssColorString('#7a6a58');
const CUTAWAY_FLOOR_COLOR = Color.fromCssColorString('#4a4038');

/**
 * What is under the ground when the camera is below it. The engine's default is to let the
 * surface stay see-through from beneath at close range, which shows the basemap from its back
 * side — coastlines and lake outlines above a viewer standing inside a mountain.
 *
 * The near/far pair is not "how far the camera is from the region", which is how it reads: the
 * shader measures the distance from the eye to each fragment of the surface, so a value that fell
 * away with distance would make the near ceiling solid rock and everything past the far distance
 * transparent — and from underground, a horizontal look reaches a hundred kilometres of shell and
 * a downward look the whole diameter of the planet, so most of the view would be back to showing
 * the basemap from behind. Both ends are therefore the same: solid rock at every range. The pair
 * is still a near/far one because the engine only takes the underground colour into account at all
 * when it is given one with a non-zero near value.
 */
/**
 * The recovery history of each drawing surface.
 *
 * Deliberately not held on the scene. Recovering from a lost graphics context means building a
 * *new* scene, so a counter living on the scene would be discarded by the very act it is meant to
 * count: every rebuild would look like a first loss, and a machine that cannot hold a context at
 * all would flicker for as long as the page was open. The surface outlives the scenes drawn into
 * it — there is one per window and the rebuild is handed the same element — so it is what the
 * history belongs to.
 */
const contextLossPolicies = new WeakMap<object, ContextLossPolicy>();

function contextLossPolicyFor(surface: object): ContextLossPolicy {
  const existing = contextLossPolicies.get(surface);
  if (existing) {
    return existing;
  }
  const created = createContextLossPolicy();
  contextLossPolicies.set(surface, created);
  return created;
}

const UNDERGROUND_COLOR = Color.fromCssColorString('#3a332c');
const UNDERGROUND_COLOR_ALPHA_BY_DISTANCE = new NearFarScalar(1000, 1, 500000, 1);

/**
 * One model the scene holds, and everything needed to put it back where it belongs without
 * re-reading it.
 *
 * The anchor and the placement are kept rather than the height they produce, because the height is
 * an answer that expires: attaching or dropping an elevation model changes it for every model in
 * the scene at once, and a survey mesh is tens of megabytes — moving one has to be arithmetic on
 * what is already on the graphics card, never a second download.
 */
interface LoadedModel {
  url: string;
  anchor: Scene3DModelAnchor;
  placement: Altitude3DPlacement;
  visible: boolean;
  status: Scene3DModelStatus;
  /** Absent while the file is still being read, and after the model has been taken out again. */
  model?: Model;
}

/**
 * One point cloud the scene holds: the same shape as a model's entry, plus how it is coloured,
 * for the same reason — the tiles on the graphics card are the expensive thing, and everything
 * that places or colours them is arithmetic and a property set that must never cost a re-read.
 */
interface LoadedPointCloud {
  url: string;
  anchor: Scene3DPointCloudAnchor;
  placement: Altitude3DPlacement;
  style: Scene3DPointCloudStyle;
  visible: boolean;
  status: Scene3DPointCloudStatus;
  /** Absent while the root is still being read, and after the cloud has been taken out again. */
  tileset?: Cesium3DTileset;
  /** The scan's centreline in the tiles' own metres, kept so it can be drawn when the tiles land. */
  centrelinePoints?: readonly Scene3DScanPoint[];
  /** The centreline as drawn, under the cloud's own transform; absent when there is none. */
  centreline?: PolylineCollection;
}

/** How a scan's centreline is drawn, in the scan viewer and on the map alike. */
const CENTRELINE_COLOR = '#ffd60a';
const CENTRELINE_WIDTH = 3;

/**
 * How a cave's survey is drawn in the scan viewer. Neither the centreline's yellow nor any colour of
 * the height ramp, which runs from blue through green to red.
 */
const SURVEY_COLOR = '#ff6ff2';
const SURVEY_WIDTH = 3;
const SURVEY_SURFACE_ALPHA = 0.45;
const SURVEY_STATION_PIXELS = 6;
/** How near a station a click has to fall, in pixels: about a fingertip's miss and no more. */
const SURVEY_PICK_PIXELS = 12;
/** From how far a station is looked at when somebody asks to be taken to it. */
const SURVEY_STATION_RANGE_M = 6;
/** How many frames are drawn at most while the letters of the stations' names are being made. */
const NAME_FRAMES = 120;

/**
 * A scan's centreline as a line collection under the given transform, its vertices in the tiles'
 * own metres. The transform is the collection's own rather than baked into the vertices, so a
 * re-placed cloud moves its line by one matrix set and nothing is rebuilt. Undefined for fewer
 * than two points, which draw no line.
 */
function centrelineCollection(points: readonly Scene3DScanPoint[], modelMatrix: Matrix4): PolylineCollection | undefined {
  if (points.length < 2) {
    return undefined;
  }
  const collection = new PolylineCollection({ modelMatrix });
  collection.add({
    positions: points.map((point) => new Cartesian3(point.x, point.y, point.z)),
    width: CENTRELINE_WIDTH,
    material: Material.fromType(Material.ColorType, { color: Color.fromCssColorString(CENTRELINE_COLOR) }),
    id: 'scan-centreline',
  });
  return collection;
}

/**
 * The engine's two point-cloud dials as shipped: 16 pixels of screen-space error and 512 MiB of
 * tiles. The scene starts here when nothing has said otherwise, and the per-browser setting
 * replaces both.
 */
const DEFAULT_POINT_CLOUD_DETAIL: Scene3DPointCloudDetail = {
  maximumScreenSpaceError: 16,
  cacheBytes: 512 * 1024 * 1024,
};

/** The batch-table field the tiler writes a point's return strength under. */
const INTENSITY_FIELD = 'intensity';

/**
 * What the tileset's own styling language is told to colour each point by.
 *
 * Every colour here has an alpha of one, and that is a rule rather than a taste: a style with any
 * translucency moves the cloud into the engine's translucent pass, and in that pass eye-dome
 * lighting — the thing that makes a wall read as a surface instead of a fog of dots — is silently
 * not applied. The height ramp reads the point's position in the world and projects it onto the
 * cloud's own up axis, because the position the language offers in the tile's frame is relative
 * to each tile's own centre and would restart the ramp at every tile boundary.
 */
function pointCloudTileStyle(
  style: Scene3DPointCloudStyle,
  frame: { up: Cartesian3; originAlongUp: number },
  heightRangeM: [number, number],
): Cesium3DTileStyle {
  switch (style.colorBy) {
    case 'rgb':
      return new Cesium3DTileStyle({ color: '${COLOR}' });
    case 'intensity': {
      const max = Math.max(1, style.intensityMax ?? 255);
      // Grey ramp from a dark floor rather than black, so a weak return is still a point.
      return new Cesium3DTileStyle({
        color: `color() * clamp(0.15 + 0.85 * \${${INTENSITY_FIELD}} / ${max}, 0.0, 1.0)`,
      });
    }
    case 'height': {
      const [low, high] = heightRangeM;
      const span = Math.max(0.01, high - low);
      const { up, originAlongUp } = frame;
      // Height above the cloud's origin, as a fraction of the range, then a blue-to-red ramp.
      const t = `clamp((dot(\${POSITION_ABSOLUTE}, vec3(${up.x}, ${up.y}, ${up.z})) - ${originAlongUp + low}) / ${span}, 0.0, 1.0)`;
      return new Cesium3DTileStyle({
        color: `mix(mix(vec4(0.13, 0.33, 0.85, 1.0), vec4(0.2, 0.8, 0.45, 1.0), clamp(${t} * 2.0, 0.0, 1.0)), vec4(0.95, 0.3, 0.15, 1.0), clamp(${t} * 2.0 - 1.0, 0.0, 1.0))`,
      });
    }
  }
}

/** The cloud's up axis in the world and where its origin sits along it, read off its frame. */
function frameOf(matrix: Matrix4): { up: Cartesian3; originAlongUp: number } {
  const up = Matrix4.getColumn(matrix, 2, new Cartesian4());
  const origin = Matrix4.getColumn(matrix, 3, new Cartesian4());
  const unit = Cartesian3.normalize(new Cartesian3(up.x, up.y, up.z), new Cartesian3());
  return {
    up: unit,
    originAlongUp: Cartesian3.dot(new Cartesian3(origin.x, origin.y, origin.z), unit),
  };
}

/** The tileset's vertical extent about its origin, used for a height ramp nobody bounded. */
function heightRangeOf(tileset: Cesium3DTileset): [number, number] {
  const radius = tileset.boundingSphere.radius;
  return [-radius, radius];
}


/**
 * The engine's imagery provider for one basemap, by the kind of source behind it.
 *
 * Three things hold for every kind. The credit is shown on the scene rather than behind the
 * engine's "data attribution" link, where a plain string would land: tile licences ask for visible
 * credit, and the 2D map puts the same text on the map itself. A layer with no attribution passes
 * `undefined`, not an empty string: the engine wraps any string it is given — including '' — into
 * a credit object, and a credit not marked for on-screen display is filed under the engine's
 * collapsed "data attribution" list, where one empty entry reveals a hard-coded English link
 * opening a hard-coded English panel listing a blank line. And past the source's last zoom the
 * engine stretches that level instead of asking for tiles that do not exist — blurry rather than
 * blank, as the 2D map does, and no refused requests.
 *
 * A map service is drawn on the tiling its coordinate system names: web mercator for EPSG:3857,
 * the two-tile geographic pyramid for EPSG:4326 — the same two grids the flat map builds, so the
 * two views ask a service for the same tiles.
 */
function imageryProviderFor(
  options: Exclude<Scene3DImageryOptions, { kind: 'rendered' }>,
): UrlTemplateImageryProvider | WebMapServiceImageryProvider | WebMapTileServiceImageryProvider {
  const credit = options.attribution ? new Credit(options.attribution, true) : undefined;
  const ceiling = options.maximumLevel !== undefined ? { maximumLevel: options.maximumLevel } : {};
  switch (options.kind) {
    case 'wms':
      return new WebMapServiceImageryProvider({
        url: options.url,
        layers: options.layers,
        parameters: {
          styles: options.styles,
          format: options.format,
          transparent: options.transparent,
          version: options.version,
        },
        // Named rather than left to the engine, which asks a 1.3.0 service on the geographic
        // tiling for CRS:84 while the flat map asks the same service for EPSG:4326 — a service
        // offering only one of the two then draws in one view and not the other. 1.3.0 names it
        // `crs`, 1.1.1 `srs`; the engine turns the box round for a 1.3.0 EPSG:4326 request itself.
        ...(options.version === '1.1.1' ? { srs: options.crs } : { crs: options.crs }),
        tilingScheme: tilingSchemeFor(options.crs),
        credit,
        // Nothing in this application picks features out of a raster basemap, and leaving it on
        // invites a GetFeatureInfo request the catalogue never configured.
        enablePickFeatures: false,
        ...ceiling,
      });
    case 'wmts':
      return new WebMapTileServiceImageryProvider({
        url: options.url,
        layer: options.layer,
        style: options.style,
        format: options.format,
        tileMatrixSetID: options.matrixSet,
        tileMatrixLabels: options.matrixIds,
        tilingScheme: tilingSchemeFor(options.crs),
        credit,
        ...ceiling,
      });
    default:
      return new UrlTemplateImageryProvider({
        url: options.urlTemplate,
        credit,
        // As above: no feature-info requests to a URL the catalogue never configured.
        enablePickFeatures: false,
        // The provider's tiling is the same web-mercator pyramid the template's {z} counts in.
        ...ceiling,
        ...(options.bounds ? { rectangle: Rectangle.fromDegrees(...options.bounds) } : {}),
      });
  }
}

function tilingSchemeFor(crs: Scene3DServiceCrs): GeographicTilingScheme | WebMercatorTilingScheme {
  return crs === 'EPSG:4326' ? new GeographicTilingScheme() : new WebMercatorTilingScheme();
}

/** A failed tile is asked for again this many times before the engine settles for its parent. */
const RENDERED_TILE_RETRIES = 2;

/**
 * The engine's provider for tiles this application draws itself — a catalogue GeoTIFF, a vector
 * style. It only adapts: what to draw, how much at once and what to say when it cannot are the
 * source's business, and the source is engine-free code.
 *
 * Web mercator always, whatever the source's own coordinate system: the source reprojects into
 * the tile it is asked for, and the z/x/y pyramid is the one every other catalogue tile is on, so
 * a self-drawn background and a tile template switch without the ground shifting under the camera.
 */
class RenderedTileImageryProvider {
  readonly tilingScheme = new WebMercatorTilingScheme();
  readonly rectangle: Rectangle;
  readonly tileWidth: number;
  readonly tileHeight: number;
  readonly minimumLevel = 0;
  readonly maximumLevel: number;
  readonly tileDiscardPolicy = undefined;
  readonly errorEvent = new EngineEvent();
  readonly credit: Credit | undefined;
  readonly proxy = undefined;
  readonly hasAlphaChannel = true;
  private readonly source: Scene3DTileSource;

  constructor(source: Scene3DTileSource, info: Scene3DTileSourceInfo, credit: Credit | undefined) {
    this.source = source;
    this.rectangle = info.bounds ? Rectangle.fromDegrees(...info.bounds) : this.tilingScheme.rectangle;
    this.tileWidth = info.tileSize;
    this.tileHeight = info.tileSize;
    this.maximumLevel = info.maximumLevel;
    this.credit = credit;
    // Listened to, so a failed tile is not also written to the console by the engine; retried a
    // couple of times, because a range request can fail once and answer the next time.
    this.errorEvent.addEventListener((error: { timesRetried: number; retry: boolean }) => {
      error.retry = error.timesRetried <= RENDERED_TILE_RETRIES;
    });
  }

  getTileCredits(): undefined {
    return undefined;
  }

  requestImage(x: number, y: number, level: number) {
    return this.source.renderTile(x, y, level);
  }

  pickFeatures(): undefined {
    return undefined;
  }
}

/**
 * Says on the console that something the scene was asked to draw could not be drawn.
 *
 * Whoever asked shows a sentence about it, and with nothing but that sentence a file the server had
 * judged good, or a fault in the drawing code, left no trace for an application's error reports or
 * for the browser tests to find: the console is where both look.
 *
 * Addresses are cut to their paths: a file's address may carry the pass that opens it, and a report
 * is written into a log.
 */
function reportDrawFault(what: string, error: unknown): void {
  const said = error instanceof Error ? error.message : String(error);
  console.error(`${what} could not be drawn: ${said.replace(/https?:\/\/[^\s/)'"]+/g, '').replace(/\?[^\s)'"]*/g, '')}`);
}

class CesiumScene3D implements Scene3DCore {
  private readonly widget: CesiumWidget;
  private readonly imageryById = new Map<string, ImageryLayer>();
  /** The self-drawn sources behind imagery layers, closed when their layer goes or the scene does. */
  private readonly tileSourceById = new Map<string, Scene3DTileSource>();
  /**
   * Self-drawn layers added hidden and not shown yet, with what opens their source. A source is
   * opened the first time its layer is shown, not when it is added: every basemap is added up
   * front, and opening each would read the header of every GeoTIFF and the style of every vector
   * background the catalogue lists — requests to their servers for layers nobody chose.
   */
  private readonly unopenedById = new Map<string, () => void>();
  /**
   * The attribution each imagery layer was added with, for the layers that were given one.
   *
   * Kept here as well as handed to the engine, because the engine only ever draws a credit and
   * cannot be asked what it is drawing — and a picture saved out of the scene has to carry the
   * same words the page shows beside it.
   */
  private readonly imageryCredit = new Map<string, string>();
  /** The attribution of the elevation model in force, when it was given one. */
  private terrainCredit: string | undefined;
  private readonly renderErrorListeners = new Set<(message: string) => void>();
  private readonly removeRenderErrorHandler: () => void;
  private readonly contextLossListeners = new Set<(state: Scene3DContextLossState) => void>();
  private readonly removeContextLostHandler: () => void;
  /** The light the scene was made with, which is the sun's; kept to be put back. */
  private readonly sunLight: CesiumWidget['scene']['light'];
  /** The light at the viewer's eye while it is the one in use, turned with the camera each frame. */
  private cameraLight: DirectionalLight | undefined;
  /** What `getGraphics` answered, kept because a lost context can no longer be asked. */
  private graphics: Scene3DGraphics | undefined;

  /** Every batch currently in the scene, so a source built twice under one id cannot orphan one. */
  private readonly vectorSourceIds = new Map<string, Scene3DVectorSource<never>>();

  private readonly viewChangedListeners = new Set<() => void>();
  private removeMoveEndHandler: (() => void) | undefined;

  private readonly clickListeners = new Set<(pick: Scene3DPick | null) => void>();
  private readonly hoverListeners = new Set<(pick: Scene3DPick | null) => void>();
  private inputHandler: ScreenSpaceEventHandler | undefined;
  /** Takes down the listeners this module puts on the drawing surface itself. */
  private removeSurfaceListeners: (() => void) | undefined;
  private hoverFrame: number | undefined;
  private hoverPosition: Cartesian2 | undefined;

  private requestedSurfaceMode: Scene3DSurfaceMode = 'overlay';
  private surfaceState: Scene3DSurfaceState = {
    requested: 'overlay',
    effective: 'overlay',
    cutawayAvailable: false,
    hasFootprint: false,
  };
  private readonly surfaceListeners = new Set<(state: Scene3DSurfaceState) => void>();
  /** The ground detail the engine started with, which is what this scene draws unless told. */
  private readonly ownGroundDetail: Required<Scene3DGroundDetail>;
  private cutawayFootprint: Scene3DCutawayFootprint | undefined;
  private clippingPolygons: ClippingPolygonCollection | undefined;
  private cutawayFill: Primitive | undefined;
  private cameraFloorHeight = DEFAULT_CAMERA_FLOOR_METERS;
  /**
   * How far over the opening the camera has to be before the cutaway is worth drawing, in degrees
   * below the horizon. Worked out from the outline when it is set rather than on every frame: it
   * only changes when the excavation does, and the answer is wanted on every drawn frame.
   */
  private cutawayPitchLimit = 0;
  /**
   * The ground heights the excavation's walls were built up to, one per outline point. Kept so
   * that elevation data arriving after the walls were built can be noticed: nothing else in the
   * scene would ever see it, because the outline itself does not change when the ground under it
   * does.
   */
  private cutawayWallTops: number[] = [];
  private readonly cutawayAvailable: boolean;
  /** Whether this browser can drape a line along the ground; see `Scene3DPolyline.clampToGround`. */
  private drapedLinesAvailable: boolean;
  /** The one load of the height reference draping is projected against, once anything needs it. */
  private drapingReference: Promise<void> | undefined;
  private readonly removePreRenderHandler: () => void;
  private readonly removePostRenderHandler: () => void;
  private readonly beforeRenderListeners = new Set<() => void>();

  /**
   * One per line batch in the scene: puts that batch back into the scene against the ground as it
   * now is. Called when the elevation model changes, which is the one event that moves a
   * ground-clamped line without anything having replaced it.
   */
  private readonly groundLineLayouts = new Set<() => void>();
  /**
   * One per vector batch in the scene, lines and markers alike: moves what that batch drew at a
   * height to where the factor in force draws it, from what the batch was last handed. Called when
   * the vertical exaggeration changes, which moves every such height without anything having
   * replaced it.
   */
  private readonly heightRestretches = new Set<() => void>();

  /**
   * How many times taller than true the scene is drawn. Read only through `drawnHeight` and
   * `trueHeight`, the one place a height crosses between what the contract speaks — true metres —
   * and what is drawn.
   */
  private exaggeration = 1;
  /**
   * The factor the last drawn frame was drawn at, which is not the factor in force for the moment
   * between a change and the next frame. Whatever the scene reads back out of a drawn picture —
   * the ground's height from the surface tiles the globe holds, a point from the depth of the last
   * frame — was stretched by this one: the globe re-stretches its tiles while it draws, not when
   * the factor is set.
   */
  private lastFrameExaggeration = 1;

  /** The elevation model in force, by the URL it was asked for, or undefined for the ellipsoid. */
  private terrainUrl: string | undefined;
  /**
   * The elevation model most recently ASKED for, recorded the moment it is asked for rather than
   * when it arrives.
   *
   * Reading a model is a network round trip, so for the whole of that trip the model in force and
   * the model wanted are two different things, and only this one can answer "is this call a
   * change?". Comparing against what is in force instead has a hole exactly where it matters: on
   * a first attach nothing is in force yet, so a request to go back to the bare ellipsoid arriving
   * mid-read looks like a request for what is already there, returns without cancelling anything,
   * and the read it was meant to call off lands afterwards — leaving the scene drawing ground that
   * the configuration no longer names, with everything the caller placed for a smooth globe now a
   * hillside out of place.
   */
  private terrainRequestedUrl: string | undefined;
  /**
   * Which attach request is the current one. Reading an elevation model is a network round trip,
   * and a viewer whose configuration changes twice — or who opens a scene, closes it and opens it
   * again — can have two of them in the air; without this the slower one wins whenever it happens
   * to answer last.
   */
  private terrainSeq = 0;
  private removeTileLoadHandler: (() => void) | undefined;
  /**
   * The last camera placement made as "this high over the ground here", kept so it can be made
   * again when the real ground arrives. Just after a camera lands somewhere new the globe answers
   * from a coarse surface tile, so the ground a zoom-to was measured from is not yet the ground it
   * will be drawn over. Dropped by any other placement; ignored once the camera has moved away.
   */
  /**
   * The view box last worked out, and the camera and picture it was worked out for. Every loader
   * asks for the box when the camera comes to rest, and each answer reads the depth of the
   * picture, synchronously — a column of reads when the middle of the screen is sky. For the same
   * camera over the same drawn frame the answer cannot differ, so it is worked out once. Cleared
   * whenever a frame is drawn: arriving tiles change the depth under a camera that did not move.
   */
  private visibleBoundsMemo: { key: string; bounds: Scene3DBounds | undefined } | undefined;
  private groundFraming:
    | { longitude: number; latitude: number; clearance: number; placedHeight: number }
    | undefined;

  /**
   * Every model in the scene, under the id its caller chose.
   *
   * The entry object is also the token that says a load is still wanted: a read that lands to find
   * its id holding something else — or holding nothing, or belonging to a scene that has been torn
   * down — has arrived for nobody, and throws its own bytes away rather than adding them.
   */
  private readonly models = new Map<string, LoadedModel>();
  /** Whether, and in what colour, the passages a reading drew at an estimated size are shown. */
  private estimatedPassages: EstimatedPassagesDisplay = DEFAULT_ESTIMATED_PASSAGES_DISPLAY;
  /** Every point cloud in the scene, under its caller's id; the entry is the load's token as above. */
  private readonly pointClouds = new Map<string, LoadedPointCloud>();
  /** The detail budget every cloud is loaded with; set from the per-browser preference. */
  private pointCloudDetail: Scene3DPointCloudDetail = DEFAULT_POINT_CLOUD_DETAIL;

  constructor(container: HTMLElement) {
    // Before the widget, whose canvas a drawing context made later can empty; see `groundCutWorks`.
    const cutFailed = groundCutWorks(cuttingShader) === false;
    this.widget = new CesiumWidget(container, {
      // Without this the widget builds its own basemap from the vendor's hosted imagery service.
      // Base imagery comes from this installation's own layer catalog instead.
      baseLayer: false,
      // The widget's built-in failure panel is an untranslated English overlay containing a link
      // to an external website — wrong on both counts for a self-hosted, bilingual application.
      // Turning it off also silences the panel the widget raises when rendering dies later, so
      // that event is subscribed to below and surfaced through the application's own chrome.
      showRenderLoopErrors: false,
      // Draw only when something changed. Measured: a still 3D view draws zero frames and costs
      // no battery, which is what makes the view affordable on a phone.
      requestRenderMode: true,
      // The two settings that decide whether the line above means anything, both pinned here
      // rather than left to the library's defaults because both happen to *be* the defaults and a
      // future version quietly changing either would turn an idle view into a permanent redraw
      // with no visible symptom at all — the view would look identical and the battery would go.
      //
      // A non-zero render-time change makes the scene redraw whenever simulation time has advanced
      // that far, and a running clock is what advances it. Zero and stopped together are what make
      // "nothing is happening" mean no frames rather than sixty a second. Measured on this scene:
      // zero frames drawn in three seconds and zero in ten, at rest, with the camera parked on its
      // descent floor, and with the ground cut away — the three states whose per-frame work could
      // have kept asking for another frame.
      maximumRenderTimeChange: 0,
      shouldAnimate: false,
      // No `terrainProvider`: the default smooth ellipsoid needs no terrain server, so a stock
      // deployment shows a working globe with nothing to install or pre-bake.
      //
      // No sky. The engine's default is a star field cube, a sun, a moon and an atmosphere shell,
      // and this view looks at the ground: at the distances a cave is read from, the sky is a few
      // pixels along the top edge or nothing at all. Turning it off is worth roughly 2% of a frame
      // — small enough to be inside this machine's run-to-run spread and not the reason — but it
      // also stops six star-field faces and a moon texture, 865 KiB together, being downloaded and
      // uploaded to the graphics card on every cold start. That is the reason, and it is a
      // measured byte count rather than a frame rate.
      //
      // These skip creation rather than hide the objects: an object that exists and is hidden
      // still fetched its textures.
      skyBox: false,
      skyAtmosphere: false,
      // Full-screen multisampling, which the engine defaults to four samples of. Measured on this
      // scene, at 1280x800 with 3100 survey lines drawn: four samples 124.9 fps / 8.01 ms a frame,
      // one sample 164.7 fps / 6.07 ms — a third of the frame budget spent on edge smoothing.
      // What replaces it is below: a post-pass that costs nothing measurable here and puts most of
      // the smoothing back.
      msaaSamples: 1,
    });

    const { scene } = this.widget;

    // The cheap half of the trade above. Measured in the same run, alternated five times: one
    // sample without it 164.7 fps, one sample with it 164.9 — no cost this instrument can see,
    // against multisampling's third of a frame. It matters here because a survey is drawn as
    // two-pixel lines at every angle, which is the worst case for an unsmoothed edge.
    //
    // The engine ships this switched off, so this is a change rather than a restatement.
    scene.postProcessStages.fxaa.enabled = true;

    // Draw the cave data over the terrain rather than letting the mountain hide it. Measured
    // against the alternatives (a see-through globe, and cutting a hole in the terrain): this is
    // the only one that shows the whole survey from every camera angle, it is the fastest of them
    // at oblique angles, and hit testing agrees with what is on screen. Its honest cost is that
    // there is no depth cue at all — a passage under 400 m of rock looks like one under 10 m — so
    // depth has to be carried by symbology, not by occlusion. A see-through globe was measured and
    // rejected: it leaves line geometry byte-for-byte unchanged while washing out the entire
    // planet, so it is not implemented in any form and there is no switch for it here.
    //
    // This is the overlay surface mode, which the scene starts in; the cutaway mode below turns
    // the depth test back on, because there the ground in front of the cave really has been taken
    // away and letting what is left occlude is the whole point of it.
    scene.globe.depthTestAgainstTerrain = false;
    scene.camera.frustum.near = NEAR_PLANE_METERS;

    // Default navigation is kept as shipped: the drag/zoom/tilt gestures are the ones users of
    // other 3D map applications already have in their fingers — with one exception.
    //
    // The camera is allowed through the ground. Refusing that would make the view useless for the
    // thing it exists for: a cave is under the surface and a viewer has to be able to go and look
    // at it from beside and below. What the engine gives up in return is its own descent limit —
    // read from its source: the code that stops a camera short of the surface, and the whole
    // block that honours a minimum zoom distance, are both skipped once collision detection is
    // off — so `clampCameraDepth` below is the only thing between a viewer and the centre of the
    // earth, and it is not optional.
    scene.screenSpaceCameraController.enableCollisionDetection = false;

    scene.globe.undergroundColor = UNDERGROUND_COLOR;
    scene.globe.undergroundColorAlphaByDistance = UNDERGROUND_COLOR_ALPHA_BY_DISTANCE;

    // Cutting a hole in the ground needs floating-point textures, which a browser may not have
    // even when it draws everything else here perfectly well. Asked once, and reported through
    // the surface state so the chrome can offer the mode or explain its absence rather than
    // presenting a control that quietly does nothing. Having them is not yet cutting: some drivers
    // then remove no ground at all, so a cut was tried as well, and only one that was tried and
    // failed counts against it.
    this.cutawayAvailable = ClippingPolygonCollection.isSupported(scene) && !cutFailed;
    // Laying a line along the ground needs a depth-texture extension for the same sort of reason,
    // and a browser can have one capability without the other. Asked once, here, so that deciding
    // how to draw a batch never costs a capability query.
    this.drapedLinesAvailable = GroundPolylinePrimitive.isSupported(scene);
    this.surfaceState = this.surfaceStateNow();
    this.ownGroundDetail = {
      maximumScreenSpaceError: scene.globe.maximumScreenSpaceError,
      tileCacheSize: scene.globe.tileCacheSize,
    };
    this.sunLight = scene.light;

    // Settings measured on this scene and deliberately LEFT AS THEY ARE, recorded so the next
    // person does not spend the afternoon rediscovering them:
    //
    //   * Distance fog. Turning it off measured +0.8% of a frame against 8.8% of drift between the
    //     two readings either side of it — indistinguishable from noise. It also raises the detail
    //     the globe asks for at distance, so switching it off would buy nothing and fetch more
    //     tiles.
    //   * The ground atmosphere. Two independent passes disagreed about its SIGN: +22.8% in one
    //     and -8.9% in the other, on the same machine within the hour. Its effect is not
    //     separable from run-to-run variance here, and changing a setting on evidence that cannot
    //     decide which way it points is guessing with extra steps.
    //   * Globe detail (`maximumScreenSpaceError`). Doubling it measured +4.3%, paid for with a
    //     visibly coarser basemap. Not worth it at the distances a survey is read from. A host on
    //     a device short of memory may still choose it, through `setGroundDetail`.
    //   * Resolution scale. Halving it measured +33%, and it is not taken: the engine already
    //     ignores a phone's device pixel ratio and draws at CSS resolution, so this view is not
    //     short of fill rate — it would trade a blurred image for headroom it does not need. The
    //     library default that ignores the pixel ratio is the cheap one and must not be overridden.
    //   * Antialiasing on the whole surface is dealt with above.

    // The depth clamp and the surface mode both depend on where the camera is, and the camera can
    // move without anything in this application being told. This runs on drawn frames only, and a
    // camera that moves always draws.
    //
    // Chrome pinned to a place on the globe is repositioned from the same event, fanned out the
    // way render errors and camera rests are: the scene keeps one listener, and a frame that is
    // never drawn costs the overlay nothing, which is exactly the property drawing on demand
    // exists to buy.
    const onPreRender = () => {
      this.clampCameraDepth();
      this.refreshSurface();
      for (const listener of [...this.beforeRenderListeners]) {
        listener();
      }
      // Last, so it is turned to where the camera ends up for this frame.
      if (this.cameraLight) {
        this.cameraLight.direction = Cartesian3.clone(
          scene.camera.directionWC,
          this.cameraLight.direction,
        );
      }
    };
    scene.preRender.addEventListener(onPreRender);
    this.removePreRenderHandler = () => scene.preRender.removeEventListener(onPreRender);

    // By the end of a drawn frame the globe has re-stretched every surface tile it holds to the
    // factor that frame was drawn at, and the depth it leaves behind is of that frame. From here
    // on, a height read out of either is undone by this factor; see `trueHeight`.
    const onPostRender = () => {
      this.lastFrameExaggeration = scene.verticalExaggeration;
      this.visibleBoundsMemo = undefined;
    };
    // Before any tile is stretched, and through every one; see the function.
    mendTerrainPickerRebuilds(UntypedTerrainPicker as { prototype: TerrainPickerPrototype } | undefined);
    scene.postRender.addEventListener(onPostRender);
    this.removePostRenderHandler = () => scene.postRender.removeEventListener(onPostRender);

    // The one thing that has to be redone when elevation data arrives rather than when the camera
    // moves. Everything else in the scene either reads the ground on the frame it needs it or is
    // rebuilt when the survey reloads; the excavation's walls are built once from the ground of
    // the moment and then kept, and the moment they are built is the moment the surface under
    // them is at its coarsest.
    //
    // The globe reports how many surface tiles it is still waiting for; zero is the surface
    // having settled. Subscribed unconditionally but inert while the globe is the bare ellipsoid,
    // where a rebuild would find the same zeroes it already has.
    const onTileLoadProgress = (queuedTileCount: number) => {
      if (queuedTileCount === 0) {
        this.refreshCutawayGround();
        this.reframeOverSettledGround();
      }
    };
    scene.globe.tileLoadProgressEvent.addEventListener(onTileLoadProgress);
    this.removeTileLoadHandler = () =>
      scene.globe.tileLoadProgressEvent.removeEventListener(onTileLoadProgress);

    // Two parameters, and the first one is deliberately unused: the engine raises this event as
    // `(scene, error)`, so a one-parameter listener silently binds the scene and every diagnostic
    // it was written to surface degrades to "[object Object]". The library's typings cannot catch
    // that — the event is declared with an untyped listener signature — so the arity is pinned
    // here and asserted by a test that raises the event the way the engine does.
    const onRenderError = (_scene: unknown, error: unknown) => {
      const message = error instanceof Error ? error.message : String(error);
      for (const listener of this.renderErrorListeners) {
        listener(message);
      }
    };
    scene.renderError.addEventListener(onRenderError);
    this.removeRenderErrorHandler = () => scene.renderError.removeEventListener(onRenderError);

    // A lost graphics context is reported on the drawing surface itself, not through the engine.
    //
    // `preventDefault()` here is not politeness, it is the whole mechanism: the browser only keeps
    // a context restorable if the page cancels this event. Without it the surface is dead for good
    // and no amount of rebuilding will get a context for it again. It has to run synchronously in
    // the handler, which is why the decision about what to do next is taken after it and not
    // before.
    const canvas = this.widget.canvas as unknown as EventTarget;
    const onContextLost = (event: Event) => {
      event.preventDefault();
      const state = contextLossPolicyFor(this.widget.container).recordLoss();
      for (const listener of this.contextLossListeners) {
        listener(state);
      }
    };
    canvas.addEventListener('webglcontextlost', onContextLost);
    this.removeContextLostHandler = () =>
      canvas.removeEventListener('webglcontextlost', onContextLost);

    this.flyToZoom(DEFAULT_LONGITUDE, DEFAULT_LATITUDE, DEFAULT_ZOOM);
  }

  /** The element the widget was told to fill — used to refuse a second, conflicting mount. */
  get container(): Element {
    return this.widget.container;
  }

  // ---- lifecycle ----

  isDestroyed(): boolean {
    return this.widget.isDestroyed();
  }

  destroy(): void {
    if (this.widget.isDestroyed()) {
      return; // The library replaces every method with a thrower once destroyed.
    }
    if (this.hoverFrame !== undefined) {
      window.cancelAnimationFrame(this.hoverFrame);
      this.hoverFrame = undefined;
    }
    this.removeSurfaceListeners?.();
    this.removeSurfaceListeners = undefined;
    this.inputHandler?.destroy();
    this.inputHandler = undefined;
    this.clickListeners.clear();
    this.hoverListeners.clear();
    this.removeMoveEndHandler?.();
    this.removeMoveEndHandler = undefined;
    this.viewChangedListeners.clear();
    this.removePreRenderHandler();
    this.removePostRenderHandler();
    this.removeTileLoadHandler?.();
    this.removeTileLoadHandler = undefined;
    // Any elevation model still being read answers into a destroyed scene otherwise; bumping the
    // sequence makes it a no-op rather than a throw from inside a promise nobody is holding.
    this.terrainSeq += 1;
    this.beforeRenderListeners.clear();
    this.surfaceListeners.clear();
    // The globe owns the clipping outline and the scene owns the excavation, and both go down
    // with the widget below; only the references to them are this object's to drop.
    this.clippingPolygons = undefined;
    this.cutawayFill = undefined;
    this.cutawayFootprint = undefined;
    this.removeRenderErrorHandler();
    this.renderErrorListeners.clear();
    this.removeContextLostHandler();
    this.contextLossListeners.clear();
    this.imageryById.clear();
    for (const source of this.tileSourceById.values()) {
      source.destroy();
    }
    this.tileSourceById.clear();
    this.unopenedById.clear();
    // The widget takes every batch down with the scene; the map only exists so a source built
    // twice under one id can be found, and it must not outlive the scene it named.
    this.vectorSourceIds.clear();
    this.groundLineLayouts.clear();
    this.heightRestretches.clear();
    // Same reason as the elevation sequence above: a model file still being read would otherwise
    // answer into a destroyed scene. Emptying the registry is what makes that answer nobody's, and
    // the widget below takes the models already in the scene down with it.
    this.models.clear();
    this.pointClouds.clear();
    this.widget.destroy();
  }

  requestRender(): void {
    if (this.widget.isDestroyed()) {
      return;
    }
    this.widget.scene.requestRender();
  }

  onBeforeRender(listener: () => void): () => void {
    this.beforeRenderListeners.add(listener);
    return () => {
      this.beforeRenderListeners.delete(listener);
    };
  }

  subscribeRenderError(listener: (message: string) => void): () => void {
    this.renderErrorListeners.add(listener);
    return () => {
      this.renderErrorListeners.delete(listener);
    };
  }

  subscribeContextLoss(listener: (state: Scene3DContextLossState) => void): () => void {
    this.contextLossListeners.add(listener);
    return () => {
      this.contextLossListeners.delete(listener);
    };
  }

  reportContextRecovered(): void {
    contextLossPolicyFor(this.widget.container).recordRecovered();
  }

  getGraphics(): Scene3DGraphics | undefined {
    if (this.graphics || this.widget.isDestroyed()) {
      return this.graphics;
    }
    // Asked of the drawing surface rather than of the library, whose own handle on the context is
    // private: a surface that already has a context hands the same one back when asked for its
    // kind, and nothing when asked for the other.
    const { canvas } = this.widget;
    const webgl2 = canvas.getContext('webgl2');
    const gl = webgl2 ?? canvas.getContext('webgl');
    // A lost context answers every question with null.
    if (!gl || gl.isContextLost()) {
      return undefined;
    }
    const names = gl.getExtension('WEBGL_debug_renderer_info');
    const renderer: unknown = gl.getParameter(names ? names.UNMASKED_RENDERER_WEBGL : gl.RENDERER);
    this.graphics = { webglVersion: webgl2 ? 2 : 1, renderer: String(renderer ?? '') };
    return this.graphics;
  }

  // ---- what a scripted recording asks of the scene ----

  /**
   * True when nothing in the scene is still on its way: every ground tile in view and its imagery,
   * every model and every point cloud's tiles. A model or cloud that failed counts as settled —
   * it will not arrive, and a recording waiting for it would wait for ever.
   */
  isSettled(): boolean {
    if (this.widget.isDestroyed()) {
      return true;
    }
    if (!this.widget.scene.globe.tilesLoaded) {
      return false;
    }
    for (const entry of this.models.values()) {
      if (entry.status === 'loading' || (entry.model && !entry.model.ready)) {
        return false;
      }
    }
    for (const entry of this.pointClouds.values()) {
      if (entry.status === 'loading' || (entry.visible && entry.tileset && !entry.tileset.tilesLoaded)) {
        return false;
      }
    }
    return true;
  }

  /** One sphere around every visible model that has finished loading; undefined when there is none. */
  modelSphere(): { longitude: number; latitude: number; height: number; radius: number } | undefined {
    const spheres: BoundingSphere[] = [];
    for (const entry of this.models.values()) {
      if (entry.visible && entry.model?.ready) {
        spheres.push(entry.model.boundingSphere);
      }
    }
    if (spheres.length === 0) {
      return undefined;
    }
    const sphere = BoundingSphere.fromBoundingSpheres(spheres);
    const centre = Cartographic.fromCartesian(sphere.center);
    if (!centre) {
      return undefined;
    }
    return {
      longitude: CesiumMath.toDegrees(centre.longitude),
      latitude: CesiumMath.toDegrees(centre.latitude),
      height: centre.height,
      radius: sphere.radius,
    };
  }

  /**
   * How many models are in the scene's primitives — the list the renderer draws from, and the only
   * thing holding a model's geometry on the graphics card. Counted there rather than in the map of
   * ids, so a removal that forgot the scene would still be counted.
   */
  loadedModelCount(): number {
    if (this.widget.isDestroyed()) {
      return 0;
    }
    const primitives = this.widget.scene.primitives;
    let count = 0;
    for (let index = 0; index < primitives.length; index += 1) {
      if (primitives.get(index) instanceof Model) {
        count += 1;
      }
    }
    return count;
  }

  /** The colour mixed into every model, held so a model that arrives later is mixed with it too. */
  private modelTint: Scene3DModelTint | undefined;
  /** Colours of their own for the models under some ids, over the one above; held for the same reason. */
  private readonly modelTints = new Map<string, Scene3DModelTint>();

  /**
   * Tints every loaded model, and every one loaded after: `amount` 0 leaves its own colours, 1
   * paints it in the colour alone, the shading kept either way. A flyby recolours the caves' walls
   * with it while walls are still arriving, and a scripted recording does the same in front of the
   * camera.
   */
  setModelTint(tint: Scene3DModelTint | undefined): void {
    if (this.widget.isDestroyed()) {
      return;
    }
    this.modelTint = tint && tint.amount > 0 ? { ...tint } : undefined;
    for (const [id, entry] of this.models) {
      if (entry.model) {
        this.tintModel(entry.model, id);
      }
    }
    this.widget.scene.requestRender();
  }

  setModelTintFor(ids: readonly string[], tint: Scene3DModelTint | undefined): void {
    if (this.widget.isDestroyed()) {
      return;
    }
    for (const id of ids) {
      // An amount of 0 is a colour of its own too: the walls of the one cave in their own colours
      // while every other is tinted. Only undefined hands the model back to the common tint.
      if (tint) {
        this.modelTints.set(id, { ...tint });
      } else {
        this.modelTints.delete(id);
      }
      const model = this.models.get(id)?.model;
      if (model) {
        this.tintModel(model, id);
      }
    }
    this.widget.scene.requestRender();
  }

  private tintModel(model: Model, id: string): void {
    const own = this.modelTints.get(id);
    const tint = own ? (own.amount > 0 ? own : undefined) : this.modelTint;
    if (!tint) {
      // No colour is the library's own default and its documented way to draw a model untinted;
      // its type declaration just does not say so.
      model.color = undefined as unknown as Color;
      return;
    }
    const byte = (channel: number) => Math.round(Math.min(1, Math.max(0, channel)) * 255);
    model.color = Color.fromCssColorString(`rgb(${byte(tint.red)}, ${byte(tint.green)}, ${byte(tint.blue)})`);
    model.colorBlendMode = ColorBlendMode.MIX;
    model.colorBlendAmount = Math.min(1, tint.amount);
  }

  // ---- a picture of the scene ----

  /** The frame size an open capture fixed, and the scale the surface was drawn at before it. */
  private capture: { width: number; height: number; scaleBefore: number } | undefined;

  beginCapture(size: { width: number; height: number }): void {
    if (this.widget.isDestroyed()) {
      throw new Error('The scene has been closed.');
    }
    if (this.capture) {
      throw new Error('Frames are already being taken from this scene.');
    }
    const { width, height } = size;
    if (!Number.isInteger(width) || !Number.isInteger(height) || width <= 0 || height <= 0) {
      throw new Error('A frame is a whole number of pixels each way.');
    }
    const { canvas } = this.widget;
    const { clientWidth, clientHeight } = canvas;
    if (!(clientWidth > 0) || !(clientHeight > 0)) {
      throw new Error('The scene is not on the screen.');
    }
    // The engine sizes the surface as the element's size times this scale, truncated. The quarter
    // of a pixel is what lands the width on the number asked for: the product of a size and the
    // quotient that should give it back can come out a hair under, and truncates to one less.
    const scale = (width + 0.25) / clientWidth;
    if (Math.floor(clientHeight * scale) !== height) {
      throw new Error(
        `The scene is drawn ${clientWidth} by ${clientHeight}, which is not the shape of a frame ${width} by ${height}.`,
      );
    }
    const scaleBefore = this.widget.resolutionScale;
    this.widget.resolutionScale = scale;
    // Otherwise done by the engine's own loop on the next refresh of the screen; a caller about
    // to take a frame in this same task cannot wait for one.
    this.widget.resize();
    // Asked of the surface rather than assumed: past what the graphics card allows the element
    // keeps the size it was told while the surface behind it is silently made smaller.
    const { scene } = this.widget;
    if (
      canvas.width !== width ||
      canvas.height !== height ||
      scene.drawingBufferWidth !== width ||
      scene.drawingBufferHeight !== height
    ) {
      this.widget.resolutionScale = scaleBefore;
      this.widget.resize();
      throw new Error(`The drawing surface could not be made ${width} by ${height}.`);
    }
    this.capture = { width, height, scaleBefore };
  }

  captureFrame(): HTMLCanvasElement {
    if (this.widget.isDestroyed()) {
      throw new Error('The scene has been closed.');
    }
    const capture = this.capture;
    if (!capture) {
      throw new Error('No frames are being taken from this scene.');
    }
    const { scene, canvas } = this.widget;
    // The engine follows its element whenever the element changes size. Brought up to date here,
    // so that a frame is never taken off a surface a resize has not reached yet — and so that a
    // surface that has changed is seen to have.
    this.widget.resize();
    if (canvas.width !== capture.width || canvas.height !== capture.height) {
      throw new Error('The scene changed size while frames were being taken from it.');
    }
    // Asked for before it is drawn, as for a single picture: told to render with nothing having
    // changed, this scene would decide there was nothing to do.
    scene.requestRender();
    scene.render();
    return canvas;
  }

  endCapture(): void {
    const capture = this.capture;
    if (!capture) {
      return;
    }
    this.capture = undefined;
    if (this.widget.isDestroyed()) {
      return;
    }
    this.widget.resolutionScale = capture.scaleBefore;
    this.widget.resize();
    this.widget.scene.requestRender();
  }

  captureImage(): Promise<Blob> {
    if (this.widget.isDestroyed()) {
      return Promise.reject(new Error('The scene has been closed.'));
    }
    const { scene, canvas } = this.widget;
    // Drawn and read with nothing awaited in between, and that is the whole of the technique. The
    // drawing surface is not preserved between frames — keeping it would cost a copy of the frame
    // on every frame for the sake of a button pressed once a session — so by the time any later
    // task runs the browser may already have cleared it, and reading it then answers with a blank
    // picture and no error at all. The copy the file is made from is taken as the read is asked
    // for; only the encoding happens afterwards.
    //
    // The frame is asked for before it is drawn because this scene draws on demand: told to
    // render with nothing having changed, it would decide there was nothing to do.
    scene.requestRender();
    scene.render();
    return new Promise<Blob>((resolve, reject) => {
      canvas.toBlob((blob) => {
        if (blob) {
          resolve(blob);
        } else {
          reject(new Error('The drawing surface could not be read as an image.'));
        }
      }, 'image/png');
    });
  }

  getVisibleCredits(): string[] {
    const credits: string[] = [];
    // In the order the layers are composited, which is the order they were added in.
    for (const [id, layer] of this.imageryById) {
      const credit = this.imageryCredit.get(id);
      // A hidden layer is in no frame, and the engine takes its credit off the page as well. A
      // faded one still is: its pixels are in the picture, however faintly.
      if (credit && layer.show) {
        credits.push(credit);
      }
    }
    if (this.terrainCredit) {
      credits.push(this.terrainCredit);
    }
    return credits;
  }

  // ---- imagery ----

  addImageryLayer(id: string, options: Scene3DImageryOptions): void {
    if (this.imageryById.has(id)) {
      return;
    }
    this.insertImageryLayer(id, options);
  }

  replaceImageryLayer(id: string, options: Scene3DImageryOptions): void {
    const existing = this.imageryById.get(id);
    if (!existing) {
      return;
    }
    const collection = this.widget.scene.imageryLayers;
    const index = collection.indexOf(existing);
    const show = existing.show;
    const alpha = existing.alpha;
    // The id keeps its entry, and so its place in the order the credits are listed in; only what
    // the entry holds changes.
    this.imageryCredit.delete(id);
    this.tileSourceById.get(id)?.destroy();
    this.tileSourceById.delete(id);
    this.unopenedById.delete(id);
    collection.remove(existing, true);
    this.insertImageryLayer(id, { ...options, visible: show, opacity: alpha }, index);
  }

  /** Builds the layer for a source and puts it at `index` in the stack, or on top. */
  private insertImageryLayer(id: string, options: Scene3DImageryOptions, index?: number): void {
    const layerOptions = {
      show: options.visible ?? true,
      alpha: options.opacity ?? 1,
      // The lower end hides the layer, as in 2D, rather than asking for a continent of tiles: the
      // provider's own minimum would make the engine request every tile of that level at once. It
      // is stated in the ground's levels, whose pyramid starts with two tiles where the imagery's
      // starts with one, so ground level n is about imagery zoom n + 1.
      ...(options.minimumLevel ? { minimumTerrainLevel: Math.max(0, options.minimumLevel - 1) } : {}),
    };
    let layer: ImageryLayer;
    if (options.kind === 'rendered') {
      const source = options.source;
      const credit = options.attribution ? new Credit(options.attribution, true) : undefined;
      // The provider exists once the source has opened (a file's header read, a style loaded);
      // until then the layer is in the stack, in its place, drawing nothing.
      const opened = new Promise<void>((resolve) => {
        if (layerOptions.show) {
          resolve();
        } else {
          this.unopenedById.set(id, resolve);
        }
      });
      const provider = opened
        .then(() => source.open())
        .then((info) => new RenderedTileImageryProvider(source, info, credit) as unknown as ImageryProvider);
      layer = ImageryLayer.fromProviderAsync(provider, layerOptions);
      // A source that cannot open has already said why, through its own report to the layer list.
      // Listened to here only so the engine does not write the same failure to the console.
      layer.errorEvent.addEventListener(() => undefined);
      this.tileSourceById.set(id, source);
    } else {
      layer = new ImageryLayer(imageryProviderFor(options), layerOptions);
    }
    this.widget.scene.imageryLayers.add(layer, index);
    this.imageryById.set(id, layer);
    if (options.attribution) {
      this.imageryCredit.set(id, options.attribution);
    }
  }

  /** Drops what this object holds about a layer, closing its source; the layer itself is the caller's. */
  private forgetImageryLayer(id: string): void {
    this.imageryById.delete(id);
    this.imageryCredit.delete(id);
    this.tileSourceById.get(id)?.destroy();
    this.tileSourceById.delete(id);
    this.unopenedById.delete(id);
  }

  addImageOverlayLayer(id: string, options: Scene3DImageOverlayOptions): void {
    if (this.imageryById.has(id)) {
      return;
    }
    const [west, south, east, north] = options.bounds;
    const provider = new SingleTileImageryProvider({
      url: options.imageUrl,
      rectangle: Rectangle.fromDegrees(west, south, east, north),
      // The engine would otherwise fetch the image once purely to measure it, before fetching it
      // again to draw it. These are pinned to a rectangle that came from the raster's own
      // footprint, so its pixel size tells the scene nothing it does not already know.
      tileWidth: SINGLE_TILE_SIZE,
      tileHeight: SINGLE_TILE_SIZE,
      credit: options.attribution ? new Credit(options.attribution, true) : undefined,
    });
    const layer = this.widget.scene.imageryLayers.addImageryProvider(provider);
    layer.show = options.visible ?? true;
    layer.alpha = options.opacity ?? 1;
    this.imageryById.set(id, layer);
    if (options.attribution) {
      this.imageryCredit.set(id, options.attribution);
    }
  }

  removeImageryLayer(id: string): void {
    const layer = this.imageryById.get(id);
    if (!layer) {
      return;
    }
    this.forgetImageryLayer(id);
    this.widget.scene.imageryLayers.remove(layer, true);
  }

  hasImageryLayer(id: string): boolean {
    return this.imageryById.has(id);
  }

  getImageryLayerIds(): string[] {
    return [...this.imageryById.keys()];
  }

  setImageryLayerVisible(id: string, visible: boolean): void {
    const layer = this.imageryById.get(id);
    if (layer) {
      layer.show = visible;
    }
    if (visible) {
      this.unopenedById.get(id)?.();
      this.unopenedById.delete(id);
    }
  }

  setImageryLayerOpacity(id: string, opacity: number): void {
    const layer = this.imageryById.get(id);
    if (layer) {
      layer.alpha = opacity;
    }
  }

  // ---- camera ----

  getCamera(): Scene3DCameraState {
    const { camera } = this.widget.scene;
    const carto = Cartographic.fromCartesian(camera.positionWC);
    return {
      longitude: carto ? CesiumMath.toDegrees(carto.longitude) : 0,
      latitude: carto ? CesiumMath.toDegrees(carto.latitude) : 0,
      height: carto ? this.trueHeight(carto.height) : 0,
      // Wrapped into [0, 360): looking straight down the engine reports a heading of exactly one
      // full turn, and a saved view or a 2D handover comparing 360 with 0 would see a change
      // where the camera did not move.
      heading: wrapDegrees(CesiumMath.toDegrees(camera.heading)),
      pitch: CesiumMath.toDegrees(camera.pitch),
      // Folded around zero for the same reason, and it bites harder: the engine reports a level
      // camera's roll as a whole turn at every tilt except straight down, so read raw it says the
      // camera is upside down nearly all the time — and "is this camera level" is exactly what
      // decides whether one of the standard views is shown as the current one.
      roll: wrapRoll(CesiumMath.toDegrees(camera.roll)),
    };
  }

  setCamera(state: Scene3DCameraState, options: Scene3DCameraOptions = {}): void {
    this.groundFraming = undefined;
    const destination = this.toDrawnCartesian(state);
    const orientation = {
      heading: CesiumMath.toRadians(state.heading),
      pitch: CesiumMath.toRadians(state.pitch),
      roll: CesiumMath.toRadians(state.roll),
    };
    const { camera } = this.widget.scene;
    if (options.animate) {
      camera.flyTo({ destination, orientation, duration: FLIGHT_SECONDS });
    } else {
      camera.setView({ destination, orientation });
    }
  }

  getCameraTarget(): Scene3DPosition | undefined {
    return this.screenToPosition({
      x: this.viewportWidthPixels() / 2,
      y: this.viewportHeightPixels() / 2,
    });
  }

  getProjection(): Scene3DProjection {
    return this.widget.scene.camera.frustum instanceof OrthographicFrustum
      ? 'orthographic'
      : 'perspective';
  }

  setProjection(projection: Scene3DProjection, halfWidthMeters?: number): void {
    if (this.widget.isDestroyed()) {
      return;
    }
    const { camera } = this.widget.scene;
    if (projection === 'orthographic') {
      if (!(camera.frustum instanceof OrthographicFrustum)) {
        // The engine derives the width from how far the camera currently is from the ground, so
        // the switch keeps roughly the framing the viewer already had rather than jumping.
        camera.switchToOrthographicFrustum();
      }
      if (halfWidthMeters !== undefined && halfWidthMeters > 0) {
        this.standWhereWidthIs(halfWidthMeters * 2);
      }
    } else if (camera.frustum instanceof OrthographicFrustum) {
      camera.switchToPerspectiveFrustum();
      // The switch builds a fresh frustum carrying the library's defaults, so the near plane this
      // scene needs to see inside a narrow passage has to be put back on it — and the lens.
      camera.frustum.near = NEAR_PLANE_METERS;
      this.applyLens();
    }
    this.requestRender();
  }

  /** The lens asked for, in degrees; undefined while the scene has its own. */
  private lensDegrees: number | undefined;

  setFieldOfView(degrees: number | undefined): void {
    if (this.widget.isDestroyed()) {
      return;
    }
    this.lensDegrees =
      degrees === undefined || !Number.isFinite(degrees)
        ? undefined
        : Math.min(LENS_LIMITS.max, Math.max(LENS_LIMITS.min, degrees));
    this.applyLens();
    this.requestRender();
  }

  getFieldOfView(): number {
    const { frustum } = this.widget.scene.camera;
    return frustum instanceof PerspectiveFrustum && frustum.fov !== undefined && frustum.fov > 0
      ? (frustum.fov * 180) / Math.PI
      : (this.lensDegrees ?? DEFAULT_LENS_DEGREES);
  }

  /** Puts the lens asked for on a perspective frustum; one that is a box has no angle to set. */
  private applyLens(): void {
    const { frustum } = this.widget.scene.camera;
    if (frustum instanceof PerspectiveFrustum) {
      frustum.fov = ((this.lensDegrees ?? DEFAULT_LENS_DEGREES) * Math.PI) / 180;
    }
  }

  getOrthoHalfWidth(): number | undefined {
    const { frustum } = this.widget.scene.camera;
    return frustum instanceof OrthographicFrustum && frustum.width !== undefined
      ? frustum.width / 2
      : undefined;
  }

  cameraHeightForZoom(zoom: number, latitude: number): number {
    // How much ground is on screen is a matter of the distance the scene is drawn at, which is the
    // stretched one: the answer is worked out there and handed back as the true height that is
    // drawn at that distance.
    return this.trueHeight(this.drawnCameraHeightForZoom(zoom, latitude));
  }

  private drawnCameraHeightForZoom(zoom: number, latitude: number): number {
    if (this.getProjection() === 'orthographic') {
      // An orthographic view has no cone to widen with distance: how much ground is on screen is
      // the width of its box, and this engine does not let that be an independent property — it
      // recomputes the width from how far the camera stands from the ground under the middle of
      // the screen, on every single camera move including every frame of an animated one. So the
      // only durable way to ask for an amount of ground is to stand where that amount implies,
      // and for a camera looking straight down the distance to the ground is its height over it.
      return groundSampleDistanceForZoom(zoom, latitude) * this.viewportWidthPixels();
    }
    return cameraHeightForZoom(zoom, {
      latitudeDegrees: latitude,
      fieldOfViewRadians: this.fieldOfViewRadians(),
      viewportHeightPixels: this.viewportHeightPixels(),
    });
  }

  flyToZoom(
    longitude: number,
    latitude: number,
    zoom: number,
    options: Scene3DCameraOptions = {},
  ): void {
    // Nothing is done to the frustum afterwards, deliberately: under an orthographic projection
    // the height above answers for the zoom, and a width written here would be overwritten by the
    // engine on the next camera move — including, when this move is animated, by every frame of
    // the flight it has just started.
    const height = this.cameraHeightForZoom(zoom, latitude);
    this.placeOverGround(longitude, latitude, Number.isFinite(height) ? height : 0, options);
  }

  /**
   * Stands the camera straight down over a point, `clearance` true metres above the ground drawn
   * there. A zoom is a height over the ground being looked at; handed to the engine as a height
   * over the ellipsoid it would put a close-up of an entrance on a 1,100 m hill inside the hill.
   */
  private placeOverGround(
    longitude: number,
    latitude: number,
    clearance: number,
    options: Scene3DCameraOptions,
  ): void {
    const height = this.groundHeightAt(longitude, latitude) + clearance;
    this.setCamera({ longitude, latitude, height, heading: 0, pitch: -90, roll: 0 }, options);
    this.groundFraming = { longitude, latitude, clearance, placedHeight: height };
  }

  /**
   * Makes the last framing again over the ground as it is now drawn, once the surface tiles have
   * settled — but only while the camera is still where that framing put it. A flight still under
   * way is not there yet and is left to land; a camera the viewer has moved is theirs.
   */
  private reframeOverSettledGround(): void {
    const framing = this.groundFraming;
    if (!framing || this.widget.isDestroyed()) {
      return;
    }
    const camera = this.getCamera();
    if (
      Math.abs(camera.longitude - framing.longitude) > FRAMING_TOLERANCE_DEGREES ||
      Math.abs(camera.latitude - framing.latitude) > FRAMING_TOLERANCE_DEGREES ||
      Math.abs(camera.height - framing.placedHeight) > FRAMING_TOLERANCE_METERS
    ) {
      return;
    }
    const height = this.groundHeightAt(framing.longitude, framing.latitude) + framing.clearance;
    if (Math.abs(height - framing.placedHeight) <= FRAMING_TOLERANCE_METERS) {
      return;
    }
    this.setCamera({ ...camera, longitude: framing.longitude, latitude: framing.latitude, height });
    this.groundFraming = { ...framing, placedHeight: height };
    this.widget.scene.requestRender();
  }

  fitBounds(bounds: Scene3DBounds, options: Scene3DCameraOptions = {}): void {
    const [west, south, east, north] = bounds;
    // Only a box degenerate in BOTH axes gets the close-up. The engine frames a rectangle by
    // taking the largest distance over its corners and edge midpoints, with no floor under the
    // result: for a true point every one of those is zero, so it would place the camera exactly
    // on the surface. A box that is flat in one axis still has a real extent in the other and the
    // engine frames it correctly, so a zero-width box — two entrances on the same meridian, a
    // survey line running due north — must be passed through rather than collapsed to its
    // midpoint, which would throw the whole of that extent away. The 2D map behaves the same way:
    // it frames the full extent and merely caps how far in the zoom may go.
    if (west === east && south === north) {
      this.flyToZoom((west + east) / 2, (south + north) / 2, POINT_FIT_ZOOM, options);
      return;
    }
    // Where the engine would stand to frame the box is worked out from the ellipsoid; the ground
    // it is drawn over is added here, so a box a few hundred metres across on a high plateau is
    // framed from above the plateau rather than from inside it.
    const { camera } = this.widget.scene;
    const standing = Cartographic.fromCartesian(
      camera.getRectangleCameraCoordinates(Rectangle.fromDegrees(west, south, east, north)),
    );
    if (!standing) {
      return;
    }
    this.placeOverGround(
      CesiumMath.toDegrees(standing.longitude),
      CesiumMath.toDegrees(standing.latitude),
      this.trueHeight(standing.height),
      options,
    );
  }

  getPseudoZoom(): number {
    const camera = this.getCamera();
    return zoomForGroundSampleDistance(this.groundSampleDistance(camera), camera.latitude);
  }

  getVisibleBounds(): Scene3DBounds | undefined {
    const width = this.viewportWidthPixels();
    const height = this.viewportHeightPixels();
    const camera = this.getCamera();
    const key = JSON.stringify([camera, width, height, this.exaggeration, this.getOrthoHalfWidth()]);
    if (this.visibleBoundsMemo?.key === key) {
      return this.visibleBoundsMemo.bounds;
    }
    const bounds = this.workOutVisibleBounds(width, height, camera);
    this.visibleBoundsMemo = { key, bounds };
    return bounds;
  }

  private workOutVisibleBounds(
    width: number,
    height: number,
    camera: Scene3DCameraState,
  ): Scene3DBounds | undefined {
    // The ground under the middle of the screen, which is what the view is about — and, when the
    // middle of the screen is sky, the ground the viewer is looking at instead of it.
    const center =
      this.screenToPosition({ x: width / 2, y: height / 2 }) ?? this.groundAhead(width, height);
    return viewportBounds({
      centerLongitude: center?.longitude ?? camera.longitude,
      centerLatitude: center?.latitude ?? camera.latitude,
      // The same figure the zoom is derived from, deliberately: the box and the zoom sent with it
      // have to describe one view, and a box scaled off the true distance to a tilted camera's
      // aim point would cover more ground than the zoom it is paired with claims to.
      metersPerPixel: this.groundSampleDistance(camera),
      viewportWidthPixels: width,
      viewportHeightPixels: height,
    });
  }

  /**
   * The middle of the ground a view with sky in its centre is looking at, or undefined when it can
   * see no ground at all.
   *
   * The case is ordinary rather than exotic: the scene's own cardinal presets pitch the camera ten
   * degrees below horizontal, so the centre ray leaves over the horizon and the whole of the ground
   * being looked at sits in the lower part of the screen. The previous answer here was the point
   * directly BENEATH the camera, which is real but is behind the viewer — so the box that decides
   * what gets loaded was centred on ground they had already flown over, and the terrain they were
   * looking at came back empty however much of it was on screen.
   *
   * Probing down the middle column of the screen finds the ground instead. The first hit is the
   * farthest visible ground, just below the horizon; the bottom of the screen is the nearest. The
   * midpoint of the two is the middle of what is actually in view, which is what the box wants to
   * be centred on. Either alone is an answer when the other misses.
   */
  private groundAhead(width: number, height: number): Scene3DPosition | undefined {
    const x = width / 2;
    const nearest = this.screenToPosition({ x, y: height - 1 });

    let farthest: Scene3DPosition | undefined;
    // Coarse on purpose: each probe reads the depth buffer, this runs whenever the camera settles,
    // and the answer only has to be good enough to centre a box that is kilometres across.
    for (let step = 1; step <= GROUND_AHEAD_PROBES; step += 1) {
      const found = this.screenToPosition({
        x,
        y: height / 2 + ((height / 2) * step) / GROUND_AHEAD_PROBES,
      });
      if (found) {
        farthest = found;
        break;
      }
    }

    if (!farthest) {
      return nearest;
    }
    if (!nearest) {
      return farthest;
    }
    return {
      longitude: (farthest.longitude + nearest.longitude) / 2,
      latitude: (farthest.latitude + nearest.latitude) / 2,
      height: (farthest.height + nearest.height) / 2,
    };
  }

  onViewChanged(listener: () => void): () => void {
    if (this.widget.isDestroyed()) {
      return () => {};
    }
    // Fanned out from one engine subscription, the same way render errors are: the scene's own
    // event then has exactly one listener, which is removed with the scene rather than left
    // holding a closure over application state after the drawing surface is gone.
    if (!this.removeMoveEndHandler) {
      const onMoveEnd = () => {
        for (const viewListener of [...this.viewChangedListeners]) {
          viewListener();
        }
      };
      const { moveEnd } = this.widget.scene.camera;
      moveEnd.addEventListener(onMoveEnd);
      this.removeMoveEndHandler = () => moveEnd.removeEventListener(onMoveEnd);
    }
    this.viewChangedListeners.add(listener);
    return () => {
      this.viewChangedListeners.delete(listener);
    };
  }

  setCameraFloorHeight(height: number): void {
    // A caller hands the descent limit back as it goes away, and by then the drawing surface it
    // was set on may already have been torn down — the scene is shared and reference counted, so
    // the order of two teardowns is not this object's to decide. Everything below reads the
    // scene, which a destroyed widget no longer has.
    if (this.widget.isDestroyed()) {
      return;
    }
    // Never shallower than the standing default: a caller that under-reports how deep its data
    // goes may lower the floor but must not be able to strand a viewer above the cave they came
    // to look at.
    const floor = Math.min(height, DEFAULT_CAMERA_FLOOR_METERS);
    if (floor === this.cameraFloorHeight) {
      return;
    }
    this.cameraFloorHeight = floor;
    this.clampCameraDepth();
    this.requestRender();
  }

  // ---- the ground's elevation ----

  async setTerrainSource(source: Scene3DTerrainSource | undefined): Promise<void> {
    if (this.widget.isDestroyed()) {
      return;
    }
    const url = source?.url;
    // Compared against what was last ASKED for rather than against what is drawing. The two differ
    // for the whole of a read, and that window is where the important case lives: being told to go
    // back to the bare ellipsoid while a first pyramid is still being read has to call that read
    // off, and it looks like "no change" to anything comparing against the ellipsoid still in
    // force. Being told the same thing twice is still free — the second call matches this and
    // returns without discarding the surface tiles the globe has already loaded.
    if (url === this.terrainRequestedUrl) {
      return;
    }
    this.terrainRequestedUrl = url;
    const seq = ++this.terrainSeq;

    if (!url) {
      this.terrainUrl = undefined;
      this.terrainCredit = undefined;
      this.widget.scene.terrainProvider = new EllipsoidTerrainProvider();
      this.afterTerrainChanged();
      return;
    }

    // `requestVertexNormals` asks for the per-vertex normals a pre-baked pyramid may carry, which
    // are what let the ground be lit at all: without them a hillside is a flat wash of basemap
    // with no relief visible in it, which is most of what attaching an elevation model was for.
    // A pyramid baked without them simply does not send any and nothing here changes.
    //
    // The credit is shown on the scene rather than filed behind the engine's collapsed
    // "data attribution" control, for the same reason the basemap's is: the licences of the freely
    // available elevation models ask for visible credit. What the pyramid's own metadata claims is
    // deliberately not used — the pre-baker writes a placeholder string into it — so an
    // installation states its own or shows none.
    let provider: CesiumTerrainProvider;
    try {
      provider = await CesiumTerrainProvider.fromUrl(url, {
        requestVertexNormals: true,
        credit: source.attribution ? new Credit(source.attribution, true) : undefined,
      });
    } catch (error) {
      // A read that failed put nothing in force, so the request it recorded has to be taken back
      // with it — otherwise asking for that same model again is mistaken for asking for what is
      // already there and the retry does nothing at all.
      if (seq === this.terrainSeq) {
        this.terrainRequestedUrl = this.terrainUrl;
      }
      throw error;
    }
    // The scene can have been torn down, or asked for a different model, while this was in the
    // air. Either way this answer is no longer the one wanted.
    if (seq !== this.terrainSeq || this.widget.isDestroyed()) {
      return;
    }
    this.terrainUrl = url;
    // Recorded only now that this model is the one drawing: a credit for ground that failed to
    // arrive would be written onto pictures of a smooth globe.
    this.terrainCredit = source?.attribution || undefined;
    this.widget.scene.terrainProvider = provider;
    this.afterTerrainChanged();
  }

  hasTerrain(): boolean {
    return this.terrainUrl !== undefined;
  }

  groundHeight(longitude: number, latitude: number): number {
    return this.groundHeightAt(longitude, latitude);
  }

  groundHeightIfDrawn(longitude: number, latitude: number): number | undefined {
    return this.widget.isDestroyed() ? undefined : this.drawnGroundHeightAt(longitude, latitude);
  }

  // ---- vertical exaggeration ----

  setVerticalExaggeration(factor: number): void {
    if (this.widget.isDestroyed()) {
      return;
    }
    const next = clampExaggeration(factor);
    // The same factor again is what a flyby holding it steady asks on every frame, so it has to
    // cost nothing.
    if (next === undefined || next === this.exaggeration) {
      return;
    }
    const { scene } = this.widget;
    const { camera } = scene;
    // A flight under way would land where it was aimed under the old factor, which is a different
    // true height under the new one; it is called off where it is. The camera is then read as it
    // stands — radians and the factor it was placed at, nothing rounded through degrees — to be
    // put back over the same ground, facing the same way, at the same true height.
    camera.cancelFlight();
    const standing = Cartographic.fromCartesian(camera.positionWC);
    const trueCameraHeight = standing ? this.trueHeight(standing.height) : undefined;
    const orientation = { heading: camera.heading, pitch: camera.pitch, roll: camera.roll };

    this.exaggeration = next;
    // The ground, models and the tiles of point clouds the library stretches itself, about the
    // ellipsoid. Everything else is stretched by this object, by the same number; see `drawnHeight`.
    // True height after a stretch is handed over as a hair above one; see the constant.
    scene.verticalExaggeration = next === 1 ? TRUE_HEIGHT_ONCE_STRETCHED : next;
    scene.verticalExaggerationRelativeHeight = 0;
    this.forgetGroundUnderMarkers();

    if (standing && trueCameraHeight !== undefined) {
      camera.setView({
        destination: Cartesian3.fromRadians(
          standing.longitude,
          standing.latitude,
          this.drawnHeight(trueCameraHeight),
        ),
        orientation,
      });
    }
    for (const entry of this.models.values()) {
      if (entry.model) {
        this.cullAtTrueHeightOnly(entry.model);
      }
    }
    for (const entry of this.pointClouds.values()) {
      if (entry.tileset) {
        if (entry.centreline) {
          entry.centreline.modelMatrix = this.pointCloudMatrix(entry, true);
        }
        this.stylePointCloud(entry);
      }
    }
    // Moved from what each batch was last handed, in true metres; nobody is asked to send
    // anything again.
    for (const restretch of [...this.heightRestretches]) {
      restretch();
    }
    const footprint = this.cutawayFootprint;
    if (footprint) {
      this.cutawayPitchLimit = this.cutawayPitchLimitFor(footprint);
      if (this.cutawayFill) {
        this.replaceCutawayFill(footprint);
      }
    }
    this.refreshSurface();
    this.requestRender();
  }

  getVerticalExaggeration(): number {
    return this.exaggeration;
  }

  /**
   * Makes the library find the ground under every marker it lays on the ground afresh.
   *
   * When the factor changes the library re-stretches its surface tiles and asks again where the
   * ground is under each such marker — but every tile keeps the answers it found before, keyed by
   * the place and not by the factor, and hands the old one back. Seen in a browser: after a change
   * of factor, entrance markers stayed at the height the ground had been drawn at before, above or
   * inside the hillside. Emptying those answers before the next frame is what makes the library's
   * own second look a real one. The tiles and their caches are not on its published surface; they
   * are reached here, at the one place that knows the factor changed, and nowhere else.
   */
  private forgetGroundUnderMarkers(): void {
    const surface = (
      this.widget.scene.globe as unknown as {
        _surface?: { forEachLoadedTile?(visit: (tile: { clearPositionCache?(): void }) => void): void };
      }
    )._surface;
    surface?.forEachLoadedTile?.((tile) => tile.clearPositionCache?.());
  }

  // ---- models ----

  async loadModel(id: string, options: Scene3DModelOptions): Promise<void> {
    if (this.widget.isDestroyed()) {
      return;
    }
    const held = this.models.get(id);
    if (held && held.url === options.url && held.status !== 'failed') {
      // The same file under the same id. Where it belongs may have moved — the ground under it can
      // have gained relief since it was asked for — but that is a matrix, not a hundred megabytes
      // fetched again, so the model already on the graphics card is simply put back in its place.
      held.anchor = options.anchor;
      held.placement = options.placement;
      held.visible = options.visible ?? held.visible;
      this.placeModel(held);
      return;
    }
    this.removeModel(id);

    const entry: LoadedModel = {
      url: options.url,
      anchor: options.anchor,
      placement: options.placement,
      visible: options.visible ?? true,
      status: 'loading',
    };
    this.models.set(id, entry);

    let model: Model;
    try {
      model = await Model.fromGltfAsync({
        url: options.url,
        modelMatrix: this.modelMatrix(entry),
        // The meshes this draws are written Y-up with east along +X and north along -Z, so the
        // model matrix's east-north-up frame receives them as they are once Y is turned up. The
        // library's default assumes the glTF convention of a +Z-facing model and turns it to face
        // +X as well, which is a quarter turn about the vertical: every cave's walls would stand
        // at right angles to its own survey lines.
        forwardAxis: Axis.X,
        // A converted survey mesh identifies nothing: it carries geometry and no attributes worth
        // naming, so a click on it should reach the survey lines drawn through it, which do say
        // which cave this is. Not taking part in hit testing also keeps the cost of a click
        // independent of how many triangles the wall has.
        allowPicking: false,
      });
    } catch (error) {
      // Recorded on the entry rather than swallowed: the promise tells whoever asked, and the
      // status tells anything that looks later, such as chrome drawn after the failure.
      if (this.models.get(id) === entry) {
        entry.status = 'failed';
        if (!this.widget.isDestroyed()) {
          reportDrawFault('A model', error);
        }
      }
      throw error;
    }

    // The scene can have been torn down, the id reloaded with a different file, or the model
    // removed, while this was in the air. In every one of those cases what arrived belongs to
    // nobody, and the one thing that must not happen is putting it into a widget that is gone.
    if (this.widget.isDestroyed() || this.models.get(id) !== entry) {
      model.destroy();
      return;
    }
    entry.model = model;
    entry.status = 'loaded';
    // Walls that arrive while the others are tinted come in the same colour as them.
    if (this.modelTint || this.modelTints.has(id)) {
      this.tintModel(model, id);
    }
    this.cullAtTrueHeightOnly(model);
    this.widget.scene.primitives.add(model);
    // Placed again on arrival rather than trusting the matrix the read started with: an elevation
    // model attaching during a long read changes where this belongs, and the read does not notice.
    this.placeModel(entry);
    // A model's nodes are known only once its first frames are drawn, which is after it lands.
    model.readyEvent.addEventListener(() => {
      if (this.models.get(id) === entry) {
        this.styleEstimatedPassages(entry);
      }
    });
    this.styleEstimatedPassages(entry);
  }

  setEstimatedPassages(display: EstimatedPassagesDisplay): void {
    if (
      display.visible === this.estimatedPassages.visible &&
      display.color === this.estimatedPassages.color
    ) {
      return;
    }
    this.estimatedPassages = { ...display };
    for (const entry of this.models.values()) {
      this.styleEstimatedPassages(entry);
    }
  }

  /**
   * Shows or hides one model's estimated passages, and colours them.
   *
   * Hidden by their node, so hiding them draws nothing for them rather than drawing them
   * transparent. Coloured by a shader that recolours only the vertices the file marks as
   * estimated, because the library colours a model whole or not at all. A model with no estimated
   * passages is left exactly as it was: the shader reads a mark only such a file carries.
   */
  private styleEstimatedPassages(entry: LoadedModel): void {
    const model = entry.model;
    if (this.widget.isDestroyed() || !model || !model.ready) {
      return;
    }
    const node = model.getNode(ESTIMATED_NODE_NAME);
    if (!node) {
      return;
    }
    node.show = this.estimatedPassages.visible;
    const recolour = estimatedRecolour(this.estimatedPassages.color);
    // The library's types say a model always has a shader; it takes none as "draw as the file
    // says", which is what leaving the estimates in their built colour means.
    (model as { customShader: CustomShader | undefined }).customShader = recolour
      ? new CustomShader({
          uniforms: {
            u_estimatedColor: {
              type: UniformType.VEC3,
              value: new Cartesian3(recolour[0], recolour[1], recolour[2]),
            },
          },
          // The material's colour is linear here, as the file states it, so the chosen colour is
          // handed over linear too and comes out on screen as the colour that was picked.
          fragmentShaderText: `
void fragmentMain(FragmentInput fsInput, inout czm_modelMaterial material) {
  if (fsInput.attributes.estimated > 0.5) {
    material.diffuse = u_estimatedColor;
  }
}`,
        })
      : undefined;
    this.requestRender();
  }

  removeModel(id: string): void {
    const entry = this.models.get(id);
    if (!entry) {
      return;
    }
    // Deleted first, so that a read still in flight for this id finds itself orphaned and drops
    // what it fetched instead of adding it to a scene nothing is expecting it in.
    this.models.delete(id);
    if (this.widget.isDestroyed() || !entry.model) {
      return;
    }
    // Removing from the collection destroys the model, and that is the whole point of this call:
    // a hidden model still holds every byte of its geometry on the graphics card, and getting that
    // memory back is the reason a viewer turns a wall mesh off.
    this.widget.scene.primitives.remove(entry.model);
    entry.model = undefined;
    this.requestRender();
  }

  setModelVisible(id: string, visible: boolean): void {
    const entry = this.models.get(id);
    if (!entry || entry.visible === visible) {
      return;
    }
    entry.visible = visible;
    if (this.widget.isDestroyed() || !entry.model) {
      return; // A model still being read is drawn, or not, the moment it lands.
    }
    entry.model.show = visible;
    this.requestRender();
  }

  setModelPlacement(placement: Altitude3DPlacement): void {
    let moved = false;
    for (const entry of this.models.values()) {
      if (samePlacement(entry.placement, placement)) {
        continue;
      }
      entry.placement = placement;
      moved = true;
      if (!this.widget.isDestroyed() && entry.model) {
        entry.model.modelMatrix = this.modelMatrix(entry);
      }
    }
    // A placed scan hangs from the same rule as the mesh of its cave, so it moves with it.
    for (const entry of this.pointClouds.values()) {
      if (samePlacement(entry.placement, placement)) {
        continue;
      }
      entry.placement = placement;
      moved = true;
      if (!this.widget.isDestroyed() && entry.tileset) {
        entry.tileset.modelMatrix = this.pointCloudMatrix(entry);
        if (entry.centreline) {
          entry.centreline.modelMatrix = this.pointCloudMatrix(entry, true);
        }
      }
    }
    if (moved) {
      this.requestRender();
    }
  }

  modelStatus(id: string): Scene3DModelStatus | undefined {
    return this.models.get(id)?.status;
  }

  /**
   * Where a model sits and which way it faces.
   *
   * The height is the shared altitude placement rule's answer and nothing else — the same call the
   * survey lines of the same cave go through, so a mesh and the lines drawn inside it cannot drift
   * apart vertically. The frame is the local east-north-up one at the anchor, which puts the
   * model's own up along the local up and its own north along true north; the conversion that
   * produced the file has already turned its vertices off its source grid's north, and turning it
   * again here would be a second rotation rather than a correction.
   */
  private modelMatrix(entry: LoadedModel): Matrix4 {
    const { anchor, placement } = entry;
    const height = drawnAltitude(
      anchor.altitudeM,
      anchor.surveyTopAltitudeM ?? anchor.altitudeM,
      placement,
    );
    return Transforms.eastNorthUpToFixedFrame(
      Cartesian3.fromDegrees(anchor.longitude, anchor.latitude, height),
    );
  }

  /**
   * Lets the library leave a model out of a frame for being off the screen only while the scene is
   * at true height.
   *
   * The library stretches a model's vertices as it draws them, and decides whether the model is on
   * the screen at all from a sphere around it that it does not stretch. At twice the height the
   * walls of a cave a kilometre up are drawn a kilometre above the sphere that stands for them, so
   * a camera looking at the walls is not looking at the sphere and the walls vanish exactly when
   * they are looked at. The flag is the library's own and not on its published surface: it is read
   * when a model's draw commands are built, and the library rebuilds them precisely when its factor
   * moves to or from one — which is when this changes it, so it follows the library's factor.
   */
  private cullAtTrueHeightOnly(model: Model): void {
    const flags = model as unknown as { _cull: boolean };
    const cull = this.widget.scene.verticalExaggeration === 1;
    if (flags._cull !== cull) {
      flags._cull = cull;
    }
  }

  /** Puts a model where its anchor and the current placement say it goes, and asks for a frame. */
  private placeModel(entry: LoadedModel): void {
    if (!this.widget.isDestroyed() && entry.model) {
      entry.model.modelMatrix = this.modelMatrix(entry);
      entry.model.show = entry.visible;
    }
    this.requestRender();
  }

  // ---- point clouds ----

  async loadPointCloud(id: string, options: Scene3DPointCloudOptions): Promise<void> {
    if (this.widget.isDestroyed()) {
      return;
    }
    const held = this.pointClouds.get(id);
    if (held && held.url === options.url && held.status !== 'failed') {
      // The same tileset under the same id: re-placed and re-styled, never re-read.
      held.anchor = options.anchor;
      held.placement = options.placement;
      held.visible = options.visible ?? held.visible;
      held.style = options.style ?? held.style;
      if (options.centreline !== undefined) {
        this.drawPointCloudCentreline(held, options.centreline);
      }
      this.placePointCloud(held);
      return;
    }
    this.removePointCloud(id);
    this.pointCloudDetail = options.detail;

    const entry: LoadedPointCloud = {
      url: options.url,
      anchor: options.anchor,
      placement: options.placement,
      style: options.style ?? { colorBy: 'height' },
      visible: options.visible ?? true,
      status: 'loading',
      ...(options.centreline !== undefined ? { centrelinePoints: options.centreline } : {}),
    };
    this.pointClouds.set(id, entry);

    let tileset: Cesium3DTileset;
    try {
      tileset = await Cesium3DTileset.fromUrl(
        options.url,
        pointCloudTilesetOptions(this.pointCloudMatrix(entry), options.detail, entry.visible),
      );
    } catch (error) {
      if (this.pointClouds.get(id) === entry) {
        entry.status = 'failed';
        if (!this.widget.isDestroyed()) {
          reportDrawFault('A scan', error);
        }
      }
      throw error;
    }

    // Same orphan rule as a model: torn down, replaced or removed while in the air means the
    // tiles that arrived belong to nobody.
    if (this.widget.isDestroyed() || this.pointClouds.get(id) !== entry) {
      tileset.destroy();
      return;
    }
    entry.tileset = tileset;
    entry.status = 'loaded';
    this.widget.scene.primitives.add(tileset);
    applyPointCloudDetail(tileset, this.pointCloudDetail);
    if (entry.centrelinePoints !== undefined) {
      this.drawPointCloudCentreline(entry, entry.centrelinePoints);
    }
    this.placePointCloud(entry);
  }

  removePointCloud(id: string): void {
    const entry = this.pointClouds.get(id);
    if (!entry) {
      return;
    }
    this.pointClouds.delete(id);
    if (entry.centreline && !this.widget.isDestroyed()) {
      this.widget.scene.primitives.remove(entry.centreline);
    }
    entry.centreline = undefined;
    if (this.widget.isDestroyed() || !entry.tileset) {
      return;
    }
    // Removing from the collection destroys the tileset and frees every tile it held.
    this.widget.scene.primitives.remove(entry.tileset);
    entry.tileset = undefined;
    this.requestRender();
  }

  setPointCloudVisible(id: string, visible: boolean): void {
    const entry = this.pointClouds.get(id);
    if (!entry || entry.visible === visible) {
      return;
    }
    entry.visible = visible;
    if (this.widget.isDestroyed() || !entry.tileset) {
      return;
    }
    entry.tileset.show = visible;
    if (entry.centreline) {
      entry.centreline.show = visible;
    }
    this.requestRender();
  }

  setPointCloudStyle(id: string, style: Scene3DPointCloudStyle): void {
    const entry = this.pointClouds.get(id);
    if (!entry) {
      return;
    }
    entry.style = style;
    if (this.widget.isDestroyed() || !entry.tileset) {
      return; // A cloud still being read takes the style when it lands.
    }
    this.stylePointCloud(entry);
    this.requestRender();
  }

  setPointCloudDetail(detail: Scene3DPointCloudDetail): void {
    this.pointCloudDetail = detail;
    if (this.widget.isDestroyed()) {
      return;
    }
    for (const entry of this.pointClouds.values()) {
      if (entry.tileset) {
        applyPointCloudDetail(entry.tileset, detail);
      }
    }
    this.requestRender();
  }

  pointCloudStatus(id: string): Scene3DPointCloudStatus | undefined {
    return this.pointClouds.get(id)?.status;
  }

  /**
   * Where a cloud sits and which way it faces: the local east-north-up frame at its anchor, at
   * the height the shared altitude rule gives, turned about the local up by the bearing of the
   * cloud's own +y — the one rotation a mesh anchor forbids and a scan anchor carries.
   */
  private pointCloudMatrix(entry: LoadedPointCloud, asDrawn = false): Matrix4 {
    const { anchor, placement } = entry;
    const height = drawnAltitude(
      anchor.altitudeM,
      anchor.surveyTopAltitudeM ?? anchor.altitudeM,
      placement,
    );
    const orientation = new HeadingPitchRoll(
      CesiumMath.toRadians(anchor.headingDeg),
      CesiumMath.toRadians(anchor.pitchDeg ?? 0),
      CesiumMath.toRadians(anchor.rollDeg ?? 0),
    );
    if (!asDrawn || this.exaggeration === 1) {
      return Transforms.headingPitchRollToFixedFrame(
        Cartesian3.fromDegrees(anchor.longitude, anchor.latitude, height),
        orientation,
      );
    }
    // The cloud as the library draws it: its origin at the stretched height, and every metre of
    // its own up drawn as that many metres. The tiles are placed with the true frame above and
    // stretched by the library; this frame is for what the scene draws in the cloud's own metres
    // beside them — its centreline — and for the height ramp, which colours stretched positions.
    // The stretch is applied in the local east-north-up frame before the cloud's own turn, so it
    // is along the vertical, as the library's is, even for a cloud fitted with a slight tilt.
    const stretch = new Cartesian3(1, 1, this.exaggeration);
    return Transforms.headingPitchRollToFixedFrame(
      Cartesian3.fromDegrees(anchor.longitude, anchor.latitude, this.drawnHeight(height)),
      orientation,
      Ellipsoid.WGS84,
      (origin, ellipsoid, result) =>
        Matrix4.multiplyByScale(
          Transforms.eastNorthUpToFixedFrame(origin, ellipsoid),
          stretch,
          result ?? new Matrix4(),
        ),
    );
  }

  private placePointCloud(entry: LoadedPointCloud): void {
    if (!this.widget.isDestroyed() && entry.tileset) {
      entry.tileset.modelMatrix = this.pointCloudMatrix(entry);
      entry.tileset.show = entry.visible;
      if (entry.centreline) {
        // Drawn by this scene, in the tiles' own metres, so the library does not stretch it: it is
        // put under the frame the tiles are drawn in, which is the stretched one.
        entry.centreline.modelMatrix = this.pointCloudMatrix(entry, true);
        entry.centreline.show = entry.visible;
      }
      this.stylePointCloud(entry);
    }
    this.requestRender();
  }

  /**
   * Replaces a cloud's centreline. Drawn only once the cloud's tiles are in the scene — a line
   * standing alone where a scan has not appeared yet would say where the cave is with nothing to
   * show for it — so before then the points are only kept, and the load draws them.
   */
  private drawPointCloudCentreline(entry: LoadedPointCloud, points: readonly Scene3DScanPoint[]): void {
    entry.centrelinePoints = points;
    if (this.widget.isDestroyed()) {
      return;
    }
    if (entry.centreline) {
      this.widget.scene.primitives.remove(entry.centreline);
      entry.centreline = undefined;
    }
    if (!entry.tileset) {
      return;
    }
    const drawn = centrelineCollection(points, this.pointCloudMatrix(entry, true));
    if (drawn) {
      drawn.show = entry.visible;
      entry.centreline = this.widget.scene.primitives.add(drawn);
    }
  }

  private stylePointCloud(entry: LoadedPointCloud): void {
    if (!entry.tileset) {
      return;
    }
    // The ramp reads each point where it is drawn, so its frame and its range are the stretched
    // ones: a range somebody set is in true metres and is stretched here; the one the scene makes
    // up for a cloud nobody bounded is the library's own sphere, which it stretches itself.
    const range = entry.style.heightRangeM;
    entry.tileset.style = pointCloudTileStyle(
      entry.style,
      frameOf(this.exaggeration === 1 ? entry.tileset.modelMatrix : this.pointCloudMatrix(entry, true)),
      range ? [this.drawnHeight(range[0]), this.drawnHeight(range[1])] : heightRangeOf(entry.tileset),
    );
  }

  /**
   * What has to happen when the ground stops being one shape and starts being another.
   *
   * The excavation's walls stood on the old surface and have to be rebuilt on the new one, and
   * the scene draws only when asked — changing the globe's elevation model moves nothing and
   * therefore requests nothing, so a scene at rest would keep showing the ellipsoid until the
   * viewer happened to touch it.
   *
   * Lines that belong on the ground are laid out again for the same reason: nothing replaced them,
   * and yet where they belong has just moved by the whole height of the landscape.
   */
  private afterTerrainChanged(): void {
    for (const layOut of [...this.groundLineLayouts]) {
      layOut();
    }
    this.refreshCutawayGround();
    this.requestRender();
  }

  /**
   * Rebuilds the excavation when the ground under its rim has moved, and does nothing otherwise.
   *
   * Called when elevation data settles rather than when the outline changes, which is the only
   * moment this can be noticed: the outline is recomputed from the survey after every camera rest
   * and is compared point by point, so an unchanged cave produces an unchanged outline however
   * far the ground under it has travelled since it was drawn.
   */
  private refreshCutawayGround(): void {
    const footprint = this.cutawayFootprint;
    if (this.widget.isDestroyed() || !footprint || !this.cutawayFill) {
      return;
    }
    const tops = this.wallTopsFor(footprint);
    const moved = tops.some(
      (top, index) => Math.abs(top - (this.cutawayWallTops[index] ?? 0)) > CUTAWAY_RIM_REFRESH_METERS,
    );
    if (!moved) {
      return;
    }
    // How far over the opening a viewer has to be depends on how deep it is, and it just got
    // deeper by the whole height of the hillside.
    this.cutawayPitchLimit = this.cutawayPitchLimitFor(footprint);
    this.replaceCutawayFill(footprint);
    this.refreshSurface();
    this.requestRender();
  }

  /** Puts a freshly built excavation in the scene in place of the one that is there. */
  private replaceCutawayFill(footprint: Scene3DCutawayFootprint): void {
    const { scene } = this.widget;
    const wasShown = this.cutawayFill?.show === true;
    if (this.cutawayFill) {
      scene.primitives.remove(this.cutawayFill);
    }
    this.cutawayFill = this.buildCutawayFill(footprint);
    this.cutawayFill.show = wasShown;
    scene.primitives.add(this.cutawayFill);
  }

  // ---- the ground surface ----

  setSurfaceMode(mode: Scene3DSurfaceMode): void {
    if (this.requestedSurfaceMode === mode) {
      return;
    }
    this.requestedSurfaceMode = mode;
    this.refreshSurface();
  }

  getSurfaceState(): Scene3DSurfaceState {
    return this.surfaceState;
  }

  setBackgroundColor(css: string | undefined): void {
    if (this.widget.isDestroyed()) {
      return;
    }
    // Black is the engine's own default and what this scene has always shown with no sky drawn.
    this.widget.scene.backgroundColor = Color.fromCssColorString(css ?? '#000000');
    this.widget.scene.requestRender();
  }

  setGroundDetail(detail: Scene3DGroundDetail | undefined): void {
    if (this.widget.isDestroyed()) {
      return;
    }
    const { maximumScreenSpaceError: error = NaN, tileCacheSize: kept = NaN } = detail ?? {};
    const { globe } = this.widget.scene;
    globe.maximumScreenSpaceError =
      Number.isFinite(error) && error > 0 ? error : this.ownGroundDetail.maximumScreenSpaceError;
    globe.tileCacheSize =
      Number.isFinite(kept) && kept >= 0 ? kept : this.ownGroundDetail.tileCacheSize;
    this.widget.scene.requestRender();
  }

  setLight(light: Scene3DLight): void {
    if (this.widget.isDestroyed()) {
      return;
    }
    const { scene } = this.widget;
    this.cameraLight =
      light === 'camera'
        ? new DirectionalLight({
            direction: scene.camera.directionWC,
            // As strong as the sun it stands in for: this class of light is half that by default.
            intensity: this.sunLight.intensity,
          })
        : undefined;
    scene.light = this.cameraLight ?? this.sunLight;
    scene.requestRender();
  }

  onSurfaceStateChanged(listener: (state: Scene3DSurfaceState) => void): () => void {
    this.surfaceListeners.add(listener);
    return () => {
      this.surfaceListeners.delete(listener);
    };
  }

  setCutawayFootprint(footprint: Scene3DCutawayFootprint | undefined): void {
    if (this.widget.isDestroyed()) {
      return;
    }
    // Two points enclose no ground; anything that thin is treated as no footprint at all rather
    // than as a cut nobody could see.
    const usable = footprint && footprint.ring.length >= 3 ? footprint : undefined;

    if (usable) {
      // Worked out on every call rather than only when the outline changes: how deep the
      // excavation is depends on the ground it is cut into, and that ground can move under an
      // unchanged outline as elevation data for it arrives.
      this.cutawayPitchLimit = this.cutawayPitchLimitFor(usable);
    }

    // The outline is recomputed every time the camera comes to rest, and most of those recomputes
    // produce the outline that is already in force. Rebuilding the cut and its excavation for one
    // of those would discard and re-upload their GPU textures and geometry for no change at all.
    if (sameFootprint(this.cutawayFootprint, usable)) {
      this.refreshSurface();
      return;
    }
    this.cutawayFootprint = usable;
    const { scene } = this.widget;

    if (this.cutawayFill) {
      scene.primitives.remove(this.cutawayFill);
      this.cutawayFill = undefined;
    }

    // Worked out here rather than left to the refresh below, which reports a *change* and does
    // nothing when there is none: swapping one outline for another while the mode is already on
    // changes nothing it compares, so anything built here has to arrive already switched on.
    const cutaway = this.surfaceStateNow().effective === 'cutaway';

    if (this.cutawayAvailable) {
      // A new outline collection every time, rather than emptying and refilling the one already
      // there. The engine only rebuilds the textures it clips with when the TOTAL number of
      // points across the outlines it holds changes — and every outline this application produces
      // has the same number of points — so refilling one in place is silently discarded and the
      // ground stays cut where the first survey was, for the life of the scene. Handing the globe
      // a new collection destroys the one it held, which is the whole cost of doing it this way,
      // and it is paid once per survey rather than once per frame.
      this.clippingPolygons = usable
        ? new ClippingPolygonCollection({
            // The default sense is what is wanted: ground inside the outline is removed, ground
            // outside it is kept. The inverse — an island of ground and nothing else — is not a
            // view of a cave.
            polygons: [
              new ClippingPolygon({
                positions: usable.ring.map((position) => this.toDrawnCartesian(position)),
              }),
            ],
            enabled: cutaway,
          })
        : undefined;
      // No collection is how the globe is told to cut nothing; the engine's declared type has
      // no room for that, although the globe reads a missing one exactly so.
      scene.globe.clippingPolygons = this.clippingPolygons as ClippingPolygonCollection;

      if (usable) {
        // Only ever alongside a cut. On a browser that cannot cut the ground away this would be a
        // brown shaft standing on unbroken hillside.
        const fill: Primitive = scene.primitives.add(this.buildCutawayFill(usable));
        fill.show = cutaway;
        this.cutawayFill = fill;
      }
    }

    this.refreshSurface();
    this.requestRender();
  }

  // ---- coordinates ----

  positionToScreen(position: Scene3DPosition): Scene3DScreenPosition | undefined {
    // Guarded, unlike most read-only members, because of who calls it: chrome pinned to the globe
    // asks on every drawn frame and again whenever the window changes size, and a resize arriving
    // between the widget's teardown and the observer's is ordinary rather than exotic. A destroyed
    // widget has no scene at all — the property is undefined, not a destroyed object — so this
    // would fail inside the library rather than answer "nowhere".
    if (this.widget.isDestroyed()) {
      return undefined;
    }
    const { scene } = this.widget;
    const world = this.toDrawnCartesian(position);
    // Behind the camera means there is no answer, and this has to be decided here because the
    // library only decides it under a converging frustum. Under a box one, where screen position
    // does not depend on distance at all, it hands back an ordinary-looking pixel for a point that
    // is behind the viewer and is drawn nowhere — typically the middle of the view, which is the
    // most convincing place for a label about something that is not there. Reaching that is
    // ordinary rather than exotic in this application: take the perspective out of the view, then
    // descend past the cave, and every marker above is behind you.
    const inFront = Plane.getPointDistance(
      Plane.fromPointNormal(scene.camera.positionWC, scene.camera.directionWC),
      world,
    );
    if (!(inFront > 0)) {
      return undefined;
    }
    const screen = SceneTransforms.worldToWindowCoordinates(scene, world);
    return screen ? { x: screen.x, y: screen.y } : undefined;
  }

  screenToPosition(screen: Scene3DScreenPosition): Scene3DPosition | undefined {
    const { scene } = this.widget;
    const windowPosition = new Cartesian2(screen.x, screen.y);
    // `pickPosition` reads the depth buffer, so it answers with the terrain surface actually
    // drawn; it returns nothing when the pixel is sky, and also when the last frame's depth is
    // unusable. The ellipsoid intersection is the honest fallback for both, and is exact on the
    // smooth globe a stock deployment runs.
    const world =
      scene.pickPosition(windowPosition) ??
      scene.camera.pickEllipsoid(windowPosition, Ellipsoid.WGS84);
    if (!world) {
      return undefined;
    }
    const carto = Cartographic.fromCartesian(world);
    if (!carto) {
      return undefined;
    }
    return {
      longitude: CesiumMath.toDegrees(carto.longitude),
      latitude: CesiumMath.toDegrees(carto.latitude),
      // The depth read is of the last frame drawn, and so is its stretch. The ellipsoid answer is
      // height zero, which no factor moves.
      height: this.trueHeight(carto.height, this.lastFrameExaggeration),
    };
  }

  // ---- picking ----

  onClick(listener: (pick: Scene3DPick | null) => void): () => void {
    this.ensureInputHandler();
    this.clickListeners.add(listener);
    return () => {
      this.clickListeners.delete(listener);
    };
  }

  onHover(listener: (pick: Scene3DPick | null) => void): () => void {
    this.ensureInputHandler();
    this.hoverListeners.add(listener);
    return () => {
      this.hoverListeners.delete(listener);
    };
  }

  // ---- vector sources ----

  createPolylineSource(id: string): Scene3DVectorSource<Scene3DPolyline> {
    // A collection of lines drawn straight between the positions given, which is what a survey
    // leg is. The alternative shape a mapping library offers — a line following a constant compass
    // bearing — would subdivide every metre-scale shot into vertices describing a curve that is
    // not there, on geometry already counted in the tens of thousands of components.
    const collection = new PolylineCollection();
    this.widget.scene.primitives.add(collection);
    // Each line's own colour object, with the transparency it asked for, so a fade applied later
    // multiplies that rather than flattening every line to the same value.
    const colors: { color: Color; baseAlpha: number }[] = [];
    // The lines of this batch that belong on the ground, one draped primitive per colour. There is
    // one per colour rather than one per line because a fade multiplies a material's colour, which
    // costs nothing, while rebuilding a draped primitive rebuilds its geometry.
    const draped: { color: Color; baseAlpha: number; primitive: GroundPolylinePrimitive }[] = [];
    // The lines drawn at their own heights, each with what it was drawn from.
    const flat: { line: Polyline; item: Scene3DPolyline }[] = [];
    // The last batch as it was handed over, kept because the ground can change shape underneath
    // it: attaching an elevation model is exactly what turns "height zero" from the right place
    // for a ground-clamped line into a hillside's worth of error.
    let items: readonly Scene3DPolyline[] = [];
    let opacity = 1;
    let visible = true;

    const addFlat = (item: Scene3DPolyline) => {
      const color = Color.fromCssColorString(item.color);
      const baseAlpha = color.alpha;
      color.alpha = baseAlpha * opacity;
      colors.push({ color, baseAlpha });
      const line = collection.add({
        positions: item.positions.map((position) => this.toDrawnCartesian(position)),
        width: item.widthPixels,
        // One material object per line, not one shared between them: clearing the collection
        // destroys each line's material, so a shared instance would be destroyed once per
        // line and every line after the first would fail. Lines carrying the same colour are
        // still drawn in one batch — the renderer groups them by the material's value, not by
        // its identity — so this costs objects, not draw calls.
        material: Material.fromType(Material.ColorType, { color }),
        id: item.id,
      });
      flat.push({ line, item });
    };

    const addDraped = (onGround: readonly Scene3DPolyline[]) => {
      const byColor = new Map<string, Scene3DPolyline[]>();
      for (const item of onGround) {
        const group = byColor.get(item.color);
        if (group) {
          group.push(item);
        } else {
          byColor.set(item.color, [item]);
        }
      }
      for (const [css, group] of byColor) {
        const color = Color.fromCssColorString(css);
        const baseAlpha = color.alpha;
        color.alpha = baseAlpha * opacity;
        const primitive = new GroundPolylinePrimitive({
          geometryInstances: group.map(
            (item) =>
              new GeometryInstance({
                // Heights are ignored by this geometry by definition — it is a line laid on
                // whatever the ground turns out to be — which is precisely why it is the right
                // shape for data that never had a height of its own.
                geometry: new GroundPolylineGeometry({
                  positions: item.positions.map((position) => this.toDrawnCartesian(position)),
                  width: item.widthPixels,
                }),
                id: item.id,
              }),
          ),
          appearance: new PolylineMaterialAppearance({
            material: Material.fromType(Material.ColorType, { color }),
          }),
          show: visible,
        });
        draped.push({ color, baseAlpha, primitive });
        this.widget.scene.groundPrimitives.add(primitive);
      }
      this.ensureDrapingReference();
    };

    const clear = () => {
      collection.removeAll();
      colors.length = 0;
      flat.length = 0;
      for (const group of draped) {
        this.widget.scene.groundPrimitives.remove(group.primitive);
      }
      draped.length = 0;
    };

    /**
     * Puts the batch into the scene, deciding for each line which of the two shapes draws it where
     * it belongs.
     *
     * Draping is only reached for once the ground actually has a shape. On the bare ellipsoid the
     * ground IS height zero, which is where a ground-clamped line's positions already are, so the
     * ordinary batch draws it in exactly the right place — and the draped shape would additionally
     * pull the engine's terrain-height reference data (a third of a megabyte) into an installation
     * that has no elevation model at all. The second condition is the browser: draping needs a
     * depth-texture extension that a few drivers do not publish, and where it is missing the flat
     * rendering is the honest fallback rather than a reason to drop the line.
     */
    const layOut = () => {
      clear();
      const drape = this.drapedLinesAvailable && this.terrainUrl !== undefined;
      const onGround: Scene3DPolyline[] = [];
      for (const item of items) {
        if (drape && item.clampToGround) {
          onGround.push(item);
        } else {
          addFlat(item);
        }
      }
      if (onGround.length > 0) {
        addDraped(onGround);
      }
    };
    this.groundLineLayouts.add(layOut);

    // A new factor moves the lines drawn at a height where they stand, from the positions they were
    // handed in true metres, rather than emptying the batch and filling it again. Measured with
    // four thousand survey legs, that is a seventeenth of the work, and it leaves the library's
    // grouping of the batch by colour as it was. A line laid on the ground is on the ground at
    // every factor, and is left alone.
    const restretch = () => {
      for (const { line, item } of flat) {
        line.positions = item.positions.map((position) => this.toDrawnCartesian(position));
      }
    };
    this.heightRestretches.add(restretch);

    return this.registerVectorSource<Scene3DPolyline>(
      id,
      () => {
        items = [];
        clear();
      },
      (next) => {
        items = next;
        layOut();
      },
      (next) => {
        visible = next;
        collection.show = next;
        for (const group of draped) {
          group.primitive.show = next;
        }
      },
      (next) => {
        opacity = next;
        for (const entry of colors) {
          // Changed in the colour the material already holds, rather than by handing each line a
          // new material. The batch reads this value when it groups the lines into draw calls,
          // which it does every frame, so the change lands on the next one; replacing the
          // material instead marks the line's geometry dirty and rebuilds the vertex buffers of
          // a survey counted in thousands of components for what is a change of shade.
          entry.color.alpha = entry.baseAlpha * next;
        }
        for (const group of draped) {
          group.color.alpha = group.baseAlpha * next;
        }
      },
      () => {
        this.groundLineLayouts.delete(layOut);
        this.heightRestretches.delete(restretch);
        for (const group of draped) {
          this.widget.scene.groundPrimitives.remove(group.primitive);
        }
        draped.length = 0;
        this.widget.scene.primitives.remove(collection);
      },
    );
  }

  createMarkerSource(id: string): Scene3DVectorSource<Scene3DMarker> {
    // The scene is handed over so the collection can resolve markers that sit on the terrain.
    const collection = new BillboardCollection({ scene: this.widget.scene });
    this.widget.scene.primitives.add(collection);
    // Each marker with what it was drawn from, in true metres, for the same reason a line batch
    // keeps its own: a new factor puts a marker at a new height and nobody hands it over again.
    const markers: { billboard: Billboard; item: Scene3DMarker }[] = [];
    let opacity = 1;
    const clear = () => {
      collection.removeAll();
      markers.length = 0;
    };
    const addAll = (items: readonly Scene3DMarker[]) => {
      for (const item of items) {
        markers.push({
          item,
          billboard: collection.add({
            position: this.toDrawnCartesian(item.position),
            image: item.image,
            scale: item.scale ?? 1,
            // A marker on the ground is put there by the library, against the ground as it draws
            // it — stretched with everything else — so its own height plays no part.
            heightReference: item.clampToGround
              ? HeightReference.CLAMP_TO_GROUND
              : HeightReference.NONE,
            // The icons are symbols centred on the thing they mark, the way the flat map draws
            // them, rather than pins standing on it.
            verticalOrigin: VerticalOrigin.CENTER,
            disableDepthTestDistance: MARKER_PICKABLE_AT_ANY_DEPTH,
            // The icon's own colours multiplied by white, which changes nothing until a fade
            // lowers the alpha. The icons are images, so this is the only place a marker's
            // transparency can live.
            color: Color.WHITE.withAlpha(opacity),
            id: item.id,
          }),
        });
      }
    };
    // Moved where they stand, as lines are. One on the ground is on the ground at every factor.
    const restretch = () => {
      for (const { billboard, item } of markers) {
        if (!item.clampToGround) {
          billboard.position = this.toDrawnCartesian(item.position);
        }
      }
    };
    this.heightRestretches.add(restretch);
    return this.registerVectorSource<Scene3DMarker>(
      id,
      clear,
      addAll,
      (visible) => {
        collection.show = visible;
      },
      (next) => {
        opacity = next;
        for (const { billboard } of markers) {
          // Assigned rather than mutated: the batch keeps colours in a GPU buffer and only the
          // property setter tells it that one of them has moved.
          billboard.color = Color.WHITE.withAlpha(next);
        }
      },
      () => {
        this.heightRestretches.delete(restretch);
        this.widget.scene.primitives.remove(collection);
      },
    );
  }

  // ---- internals ----

  /**
   * Wraps one batch in the contract's handle. Every mutating path asks for a frame here rather
   * than at the call site: the scene draws only when asked, so a batch that left the redraw to
   * its caller would appear to work whenever the camera happened to be moving and to do nothing
   * whenever it was not — which is the same symptom as the data never arriving.
   */
  private registerVectorSource<TItem>(
    id: string,
    clearItems: () => void,
    addItems: (items: readonly TItem[]) => void,
    setShow: (visible: boolean) => void,
    setAlpha: (opacity: number) => void,
    removeFromScene: () => void,
  ): Scene3DVectorSource<TItem> {
    // Creating a source under an id already in the scene replaces it. A view that remounts without
    // tearing down would otherwise leave the previous batch drawing forever, with nothing holding
    // a handle to it.
    this.vectorSourceIds.get(id)?.remove();

    let removed = false;
    const alive = () => !removed && !this.widget.isDestroyed();

    const handle: Scene3DVectorSource<TItem> = {
      replace: (items) => {
        if (!alive()) return;
        clearItems();
        addItems(items);
        this.requestRender();
      },
      clear: () => {
        if (!alive()) return;
        clearItems();
        this.requestRender();
      },
      setVisible: (visible) => {
        if (!alive()) return;
        setShow(visible);
        this.requestRender();
      },
      setOpacity: (opacity) => {
        if (!alive()) return;
        setAlpha(opacity);
        this.requestRender();
      },
      remove: () => {
        if (removed) return;
        removed = true;
        this.vectorSourceIds.delete(id);
        if (this.widget.isDestroyed()) return;
        removeFromScene();
        this.requestRender();
      },
    };
    this.vectorSourceIds.set(id, handle as Scene3DVectorSource<never>);
    return handle;
  }

  /**
   * Starts the one load a draped line needs before it can be drawn, and deals with both endings.
   *
   * A line laid on the ground is projected onto it against a coarse worldwide height reference,
   * which the engine fetches the first time one is drawn. It starts that fetch from inside a
   * frame, abandons that frame, and asks for no other when the fetch lands — so on a scene that
   * draws only when it is asked to, the lines would sit invisible until the viewer next touched
   * the camera, which is indistinguishable from data that never arrived.
   *
   * If the reference cannot be fetched at all, nothing can be draped. That is the same position a
   * browser without the necessary extension is in, so it is answered the same way — the lines go
   * back into the ordinary batch at the positions they were given, which is where the smooth globe
   * draws them. Real data drawn a little out of place is very much better than real data silently
   * not drawn.
   */
  private ensureDrapingReference(): void {
    if (this.drapingReference) {
      return;
    }
    this.drapingReference = GroundPolylinePrimitive.initializeTerrainHeights();
    void this.drapingReference.then(
      () => this.requestRender(),
      () => {
        this.drapedLinesAvailable = false;
        if (this.widget.isDestroyed()) {
          return;
        }
        for (const layOut of [...this.groundLineLayouts]) {
          layOut();
        }
        this.requestRender();
      },
    );
  }

  /**
   * The excavation itself: the walls of the shaft and the floor at the bottom of it.
   *
   * Removing ground draws nothing in its place, and the engine's own "what is under the surface"
   * colour cannot help — it applies to the far side of a globe seen from beneath, not to a region
   * that was cut out, and setting it leaves the opening black whatever it is set to. So the hole
   * gets a body of its own: a ring of wall from the floor up to the ground at each point of the
   * outline, and a floor closing it off underneath.
   *
   * Both faces of the wall are drawn, because the camera is expected to be inside the shaft as
   * often as outside it, and the whole thing is built on the spot rather than in the background:
   * the geometry is a hundred-odd vertices, and a scene that only draws when asked would
   * otherwise have to keep asking until a worker somewhere finished with it.
   */
  private buildCutawayFill(footprint: Scene3DCutawayFootprint): Primitive {
    const ring = footprint.ring.map((position) => this.toDrawnCartesian(position));
    const wallTops = this.wallTopsFor(footprint);
    // Remembered as they are used, so that the next time elevation data settles there is
    // something to compare against.
    this.cutawayWallTops = wallTops;
    const floorHeight = this.drawnHeight(footprint.floorHeight);
    const floors = footprint.ring.map(() => floorHeight);

    const walls = new GeometryInstance({
      geometry: new WallGeometry({
        // The ring is stored open — the outline of a shape, not a path — and a wall is a path, so
        // the first point is repeated here to close it.
        positions: [...ring, ring[0]],
        maximumHeights: [...wallTops, wallTops[0]],
        minimumHeights: [...floors, floors[0]],
        vertexFormat: PerInstanceColorAppearance.FLAT_VERTEX_FORMAT,
      }),
      attributes: { color: ColorGeometryInstanceAttribute.fromColor(CUTAWAY_WALL_COLOR) },
    });

    const floor = new GeometryInstance({
      geometry: new PolygonGeometry({
        polygonHierarchy: new PolygonHierarchy(ring),
        height: floorHeight,
        vertexFormat: PerInstanceColorAppearance.FLAT_VERTEX_FORMAT,
      }),
      attributes: { color: ColorGeometryInstanceAttribute.fromColor(CUTAWAY_FLOOR_COLOR) },
    });

    return new Primitive({
      geometryInstances: [walls, floor],
      appearance: new PerInstanceColorAppearance({
        flat: true,
        // Opaque, so it writes depth and takes part in occlusion the way rock does.
        translucent: false,
        // Not a closed solid: the camera goes inside it, and culling the faces nearest the camera
        // would leave the viewer looking out through the walls.
        closed: false,
      }),
      asynchronous: false,
      // Nothing here is a thing a viewer can select. Leaving it out of hit testing keeps a click
      // inside the opening answering with the cave behind it rather than with the hole's wall.
      allowPicking: false,
      show: false,
    });
  }

  /**
   * How high the wall of the excavation stands at each point of the outline: the ground there,
   * carried a little above it so the rim leaves no hairline of background showing.
   *
   * On a bare ellipsoid every one of these is the same number and the rim is a flat disc. With an
   * elevation model they are ninety-six different numbers and the rim follows the hillside, which
   * is what an excavation cut into real ground looks like.
   *
   * Heights as drawn: the ground the walls meet is the stretched one. The overlap is not stretched
   * — it closes a hairline on the screen, and is a drawn distance to begin with.
   */
  private wallTopsFor(footprint: Scene3DCutawayFootprint): number[] {
    return footprint.ring.map(
      (position) =>
        this.drawnHeight(this.groundHeightAt(position.longitude, position.latitude)) +
        CUTAWAY_RIM_OVERLAP_METERS,
    );
  }

  /**
   * How far over the opening the camera has to be for the cut to show the cave, worked out from
   * the excavation as it is drawn: the angle into a shaft is its depth against its width, and only
   * the depth stretches.
   */
  private cutawayPitchLimitFor(footprint: Scene3DCutawayFootprint): number {
    const center = footprintCenter(footprint);
    return cutawayPitchLimitDegrees(
      { ...footprint, floorHeight: this.drawnHeight(footprint.floorHeight) },
      this.drawnHeight(this.groundHeightAt(center.longitude, center.latitude)),
    );
  }

  /** What the surface state would be right now, from what was asked for and what is possible. */
  private surfaceStateNow(): Scene3DSurfaceState {
    const requested = this.requestedSurfaceMode;
    const hasFootprint = this.cutawayFootprint !== undefined;
    const possible = requested === 'cutaway' && this.cutawayAvailable && hasFootprint;
    const pausedBy = possible ? this.cutawayPausedBy() : undefined;
    return {
      requested,
      effective: possible && !pausedBy ? 'cutaway' : 'overlay',
      cutawayAvailable: this.cutawayAvailable,
      hasFootprint,
      ...(pausedBy ? { pausedBy } : {}),
    };
  }

  /**
   * Why the cut would not show the cave from where the camera is, or undefined when it would.
   *
   * Two places it would not, and they are reported apart because the way out of one is not the way
   * out of the other. From underneath, a cut does nothing useful at all: the ground is no longer
   * between the camera and the cave, and all the opening adds is a view of the underside of the
   * surrounding terrain with the basemap painted on it — no angle recovers that, only coming back
   * up. Too near the ground, the opening is edge-on and its near wall is all there is to see, and
   * tilting down does recover it; how near counts depends on how deep the excavation is against
   * how wide it is, which is why the angle comes from the outline rather than from a constant.
   *
   * Under the ground is checked first: a camera that is both underneath and shallowly pitched has
   * one thing to do about it, and being told to tilt would send it the wrong way.
   */
  private cutawayPausedBy(): 'angle' | 'belowSurface' | undefined {
    const camera = this.getCamera();
    if (camera.height <= this.groundHeightAt(camera.longitude, camera.latitude)) {
      return 'belowSurface';
    }
    return camera.pitch > this.cutawayPitchLimit ? 'angle' : undefined;
  }

  /**
   * Applies the surface mode the scene should be in, and reports it if it changed.
   *
   * Called on every drawn frame as well as on every request, because half of what decides the
   * answer is where the camera is: a viewer who tilts towards the horizon has changed the mode
   * without touching a control, and the chrome has to be able to say so.
   */
  private refreshSurface(): void {
    if (this.widget.isDestroyed()) {
      return;
    }
    const next = this.surfaceStateNow();
    const previous = this.surfaceState;
    if (
      next.requested === previous.requested &&
      next.effective === previous.effective &&
      next.hasFootprint === previous.hasFootprint &&
      next.cutawayAvailable === previous.cutawayAvailable &&
      next.pausedBy === previous.pausedBy
    ) {
      return;
    }
    this.surfaceState = next;

    const cutaway = next.effective === 'cutaway';
    if (this.clippingPolygons) {
      this.clippingPolygons.enabled = cutaway;
    }
    if (this.cutawayFill) {
      this.cutawayFill.show = cutaway;
    }
    // With the ground over the cave gone, what is left in front of it is genuinely in front of
    // it, and letting it occlude is what makes the view read as depth. Without the cut the same
    // setting would hide the entire survey inside the hillside.
    this.widget.scene.globe.depthTestAgainstTerrain = cutaway;
    this.requestRender();

    for (const listener of [...this.surfaceListeners]) {
      listener(next);
    }
  }

  /**
   * Frames an orthographic view a given number of metres wide, by standing where that width comes
   * from rather than by writing the width down.
   *
   * The engine treats an orthographic frustum's width as derived, not given: every camera move
   * recomputes it as the distance from the eye to the ground under the middle of the screen. That
   * is not an implementation detail to work around — it is what makes an ordinary zoom gesture
   * work at all under this projection, since zooming moves the camera and the box follows. A width
   * assigned on top of that survives until the next move, which in practice means until the flight
   * that was just started puts its next frame through, or until the viewer nudges either view. So
   * a width that has to last is applied as a distance, and then nothing has to defend it.
   *
   * Nothing moves when the camera already stands at that distance, which is the ordinary case when
   * a saved view is reopened: the width it carries was read off the very camera being restored.
   */
  private standWhereWidthIs(widthMeters: number): void {
    const currentHalfWidth = this.getOrthoHalfWidth();
    if (currentHalfWidth === undefined || !(widthMeters > 0)) {
      return;
    }
    // A relative comparison, because these are metres of ground and range from a cave passage to
    // half a continent; an absolute tolerance would be meaningless at one end or the other.
    if (Math.abs(currentHalfWidth * 2 - widthMeters) <= widthMeters * 1e-9) {
      return;
    }
    const camera = this.getCamera();
    const target = this.getCameraTarget();
    // Worked out where the scene is drawn, because the width is a distance on screen: the camera
    // stands that far from the pivot as drawn, and is then written back as the true height that
    // is drawn there.
    const pivot = {
      lon: target?.longitude ?? camera.longitude,
      lat: target?.latitude ?? camera.latitude,
      // The middle of the screen is showing sky. The ground below the camera is the honest
      // substitute: it is where a view that has lost the horizon is still standing over.
      height: this.drawnHeight(target?.height ?? this.groundHeightAt(camera.longitude, camera.latitude)),
    };
    const eye = eyeLookingAt(pivot, camera.heading, camera.pitch, widthMeters);
    this.setCamera({
      longitude: eye.lon,
      latitude: eye.lat,
      height: this.trueHeight(eye.height),
      heading: camera.heading,
      pitch: camera.pitch,
      roll: camera.roll,
    });
  }

  /**
   * Stops the camera at the floor. With the engine's collision detection off there is nothing
   * else holding it: a viewer who keeps zooming in past the cave passes through the planet and
   * comes out looking at the sky from the inside, with no gesture that gets them back.
   */
  private clampCameraDepth(): void {
    const { camera } = this.widget.scene;
    const carto = Cartographic.fromCartesian(camera.positionWC);
    // The floor is as deep as the data, and the data is drawn stretched: so is the floor.
    const floor = this.drawnHeight(this.cameraFloorHeight);
    if (!carto || carto.height >= floor) {
      return;
    }
    camera.setView({
      destination: Cartesian3.fromDegrees(
        CesiumMath.toDegrees(carto.longitude),
        CesiumMath.toDegrees(carto.latitude),
        floor,
      ),
      orientation: { heading: camera.heading, pitch: camera.pitch, roll: camera.roll },
    });
  }

  // ---- heights across the seam ----
  //
  // The one place the vertical exaggeration is applied. Everything handed to this object and
  // everything it hands back is in true metres; everything the library draws is stretched. Each
  // height that crosses between the two goes through one of these two, so at a factor of one they
  // are the identity — a multiplication and a division by one, exact in floating point — and
  // nothing drawn or reported differs from a scene that had never heard of a factor.
  //
  // What the library stretches by itself is not stretched here a second time: the ground, models
  // and point-cloud tiles are handed over at their true heights and stretched by the library's own
  // factor, which is set to the same number. Everything else it draws at the position it is given
  // — lines, markers, the excavation's walls, a scan's centreline, the camera — so those go in
  // through `drawnHeight`, and anything read back out of a drawn picture comes out through
  // `trueHeight`.

  /** A true height, in metres above the ellipsoid, as the scene draws it. */
  private drawnHeight(height: number): number {
    return height * this.exaggeration;
  }

  /**
   * A drawn height as true metres. `factor` is the one it was drawn at: the factor in force for
   * where this object put something itself, and the last frame's for a height read back out of
   * the picture — the ground under a point, the depth under a pixel — which is the library's own.
   */
  private trueHeight(drawn: number, factor: number = this.exaggeration): number {
    return drawn / factor;
  }

  /** A contract position as the engine's own world coordinate, at the height it is drawn at. */
  private toDrawnCartesian(position: Scene3DPosition): Cartesian3 {
    return Cartesian3.fromDegrees(position.longitude, position.latitude, this.drawnHeight(position.height));
  }

  /**
   * Height of the drawn ground at a point, in true metres, or the ellipsoid where no elevation
   * model says.
   *
   * The answer is bounded because the globe does not only answer about the ground: it answers from
   * whatever surface tile it is holding, and for a moment after the camera arrives somewhere new
   * that is a very coarse one. A coarse tile's mesh is a flat chord across many degrees of a curved
   * planet, and the middle of a chord that wide sits TENS OF KILOMETRES below the surface it stands
   * for — measured here, -35,966 m under a camera that was 900 m over a cave. Taken as terrain, it
   * makes the camera believe it is 37 km up, which is a different map zoom: the view then asks the
   * server for a region's worth of aggregated data, and because nothing moves the camera afterwards
   * it never asks again. A view opened on a shared position sits there naming "a few entrances in
   * this area" over ground it is close enough to name each of them on.
   *
   * The earth's own ground runs from about eleven kilometres below the ellipsoid to about nine
   * above it. Anything outside that is the globe describing a tile rather than the ground, and for
   * that the ellipsoid is the better answer — no elevation model is wanted here, only a refusal to
   * believe an impossible one.
   */
  private groundHeightAt(longitude: number, latitude: number): number {
    return this.drawnGroundHeightAt(longitude, latitude) ?? 0;
  }

  /** The same, or undefined where the globe has no answer or an impossible one. */
  private drawnGroundHeightAt(longitude: number, latitude: number): number | undefined {
    const { globe } = this.widget.scene;
    let drawn = globe.getHeight(Cartographic.fromDegrees(longitude, latitude));
    for (const [east, north] of GROUND_EDGE_STEPS) {
      if (drawn !== undefined) {
        break;
      }
      drawn = globe.getHeight(
        Cartographic.fromDegrees(
          longitude + east * GROUND_EDGE_STEP_DEGREES,
          latitude + north * GROUND_EDGE_STEP_DEGREES,
        ),
      );
    }
    // The globe answers from the surface it drew, which was stretched by the factor of that frame.
    // The bound is on the true height: it is about what the earth has, not about how it is drawn.
    const height = drawn === undefined ? undefined : this.trueHeight(drawn, this.lastFrameExaggeration);
    return height !== undefined && Math.abs(height) <= GROUND_HEIGHT_LIMIT_METERS ? height : undefined;
  }

  /** Builds the pointer handler the first time anything subscribes, and not before. */
  private ensureInputHandler(): void {
    if (this.inputHandler || this.widget.isDestroyed()) {
      return;
    }
    const surface = this.widget.canvas;
    const handler = new ScreenSpaceEventHandler(surface);

    handler.setInputAction((event: { position: Cartesian2 }) => {
      // A click is worth a depth read: knowing where on the ground it landed is what lets a
      // caller act on empty ground rather than only on the things drawn over it.
      const pick = this.pickAt(event.position, true);
      for (const listener of [...this.clickListeners]) {
        listener(pick);
      }
    }, ScreenSpaceEventType.LEFT_CLICK);

    handler.setInputAction((event: { endPosition: Cartesian2 }) => {
      this.scheduleHoverPick(event.endPosition);
    }, ScreenSpaceEventType.MOUSE_MOVE);

    // The pointer leaving the drawing surface has to be reported, and the engine's own handler
    // cannot do it: every one of its pointer listeners is bound to that surface, so the moment the
    // pointer is off it no further move arrives and the last thing hovered stays the last thing
    // hovered for ever. What that looks like is a name pinned over the middle of the scene, and a
    // pointer cursor stuck on it, after the viewer has moved onto a label, onto the controls, onto
    // the browser's own chrome or into another window entirely — until they happen to come back
    // over empty ground. Reported as a hover that found nothing, which is the same answer as
    // moving onto empty ground and needs no second path through the callers.
    const onPointerLeave = () => this.clearHover();
    surface.addEventListener('pointerleave', onPointerLeave);
    this.removeSurfaceListeners = () => surface.removeEventListener('pointerleave', onPointerLeave);

    this.inputHandler = handler;
  }

  /** Says the pointer is over nothing, and forgets any hit test still waiting for a frame. */
  private clearHover(): void {
    if (this.hoverFrame !== undefined) {
      // Otherwise the pick queued from the last move inside the surface lands after this and puts
      // the name straight back.
      window.cancelAnimationFrame(this.hoverFrame);
      this.hoverFrame = undefined;
    }
    this.hoverPosition = undefined;
    for (const listener of [...this.hoverListeners]) {
      listener(null);
    }
  }

  /**
   * Hit tests at most once per drawn frame, against the latest place the pointer has been.
   *
   * A pointer emits moves far faster than the scene draws, and a hit test costs a render pass of
   * its own — measured at up to fifty milliseconds under a camera below ground, which is several
   * frames' entire budget. Testing the newest position once per frame and discarding the
   * positions in between answers the only question hover asks: what is under the pointer now.
   *
   * On a touch device it answers nothing at all, so it is not asked. Hover describes what a
   * pointer is resting on, and a finger rests on nothing: the engine synthesises pointer moves
   * from a one-finger drag, so without the guard every frame of every pan on a phone would buy an
   * extra render pass to compute something the device cannot show. The pointer type is read here
   * rather than remembered, matching the hit-test tolerance, so a tablet that gains a mouse gets
   * hover from its next movement.
   */
  private scheduleHoverPick(windowPosition: Cartesian2): void {
    if (this.hoverListeners.size === 0) {
      return; // Nobody is listening; a click-only caller must not pay for hit tests it ignores.
    }
    if (coarsePointer()) {
      return;
    }
    this.hoverPosition = new Cartesian2(windowPosition.x, windowPosition.y);
    if (this.hoverFrame !== undefined) {
      return;
    }
    this.hoverFrame = window.requestAnimationFrame(() => {
      this.hoverFrame = undefined;
      const position = this.hoverPosition;
      if (!position || this.widget.isDestroyed()) {
        return;
      }
      // No depth read on hover: what is under the pointer is the whole question, and the ground
      // beneath it would cost a second pass per frame to answer something nobody asked.
      const pick = this.pickAt(position, false);
      for (const listener of [...this.hoverListeners]) {
        listener(pick);
      }
    });
  }

  private pickAt(windowPosition: Cartesian2, includeGround: boolean): Scene3DPick | null {
    const { scene } = this.widget;
    const tolerance = coarsePointer() ? TOUCH_PICK_TOLERANCE_PIXELS : MOUSE_PICK_TOLERANCE_PIXELS;
    const picked = scene.pick(windowPosition, tolerance, tolerance) as
      | { id?: unknown }
      | undefined;
    const id = picked?.id;
    const screen: Scene3DScreenPosition = { x: windowPosition.x, y: windowPosition.y };
    const ground = includeGround ? this.screenToPosition(screen) : undefined;
    if (id !== undefined && id !== null) {
      return ground ? { id, position: ground, screen } : { id, screen };
    }
    // The hit test never reports the globe itself, so "did this land on the ground?" is a
    // separate question and only the depth read can answer it.
    return ground ? { id: undefined, position: ground, screen } : null;
  }

  /**
   * Ground metres one pixel covers at the point the camera is aimed at. Height above the ground
   * being looked at, not above the ellipsoid: on a smooth globe they are the same number, but with
   * terrain loaded a camera 500 m over a 1500 m ridge is showing the ground detail of 500 m, not
   * of 2000 m.
   */
  private groundSampleDistance(camera: Scene3DCameraState): number {
    // An orthographic view is a box, not a cone: its width is the whole answer, and the camera's
    // distance from the ground contributes nothing. Feeding the perspective arithmetic a camera
    // that has switched projection would report a zoom the view is not at, and both the data
    // loader's requests and the box it asks for would then describe a different view than the one
    // on screen.
    const halfWidth = this.getOrthoHalfWidth();
    if (halfWidth !== undefined) {
      return orthographicGroundSampleDistance(halfWidth * 2, this.viewportWidthPixels());
    }
    return cameraGroundSampleDistance({
      // The distance the ground is drawn at, which is what decides how much of it a pixel covers:
      // under a stretched scene the camera stands as many times higher over the stretched ground.
      heightMeters: Math.max(
        Math.abs(
          this.drawnHeight(camera.height) -
            this.drawnHeight(this.groundHeightAt(camera.longitude, camera.latitude)),
        ),
        MINIMUM_SAMPLE_HEIGHT_METERS,
      ),
      latitudeDegrees: camera.latitude,
      fieldOfViewRadians: this.fieldOfViewRadians(),
      viewportHeightPixels: this.viewportHeightPixels(),
    });
  }

  private fieldOfViewRadians(): number {
    const { frustum } = this.widget.scene.camera;
    return frustum instanceof PerspectiveFrustum && frustum.fovy !== undefined && frustum.fovy > 0
      ? frustum.fovy
      : DEFAULT_FOVY_RADIANS;
  }

  private viewportHeightPixels(): number {
    // Before the first layout the canvas has no CSS size; any positive number keeps the zoom
    // arithmetic finite, and the next camera move recomputes it against the real one.
    const { canvas } = this.widget;
    return canvas.clientHeight || canvas.height || 1;
  }

  private viewportWidthPixels(): number {
    const { canvas } = this.widget;
    return canvas.clientWidth || canvas.width || 1;
  }
}

/**
 * Whether two excavations describe the same hole. Compared point by point rather than by identity,
 * because the outline is recomputed from the survey after every camera move and a viewer looking
 * at one cave gets an equal-but-new object each time.
 */
function sameFootprint(
  left: Scene3DCutawayFootprint | undefined,
  right: Scene3DCutawayFootprint | undefined,
): boolean {
  if (left === right) {
    return true;
  }
  if (!left || !right || left.floorHeight !== right.floorHeight) {
    return false;
  }
  if (left.ring.length !== right.ring.length) {
    return false;
  }
  return left.ring.every((position, index) => {
    const other = right.ring[index];
    return (
      position.longitude === other.longitude &&
      position.latitude === other.latitude &&
      position.height === other.height
    );
  });
}

/** A compass bearing folded into [0, 360). */
function wrapDegrees(degrees: number): number {
  const wrapped = degrees % 360;
  return wrapped < 0 ? wrapped + 360 : wrapped;
}

/** A hold on the shared scene. Release it exactly once, from the same place that acquired it. */
/**
 * What every point cloud is read with. Attenuation makes a point's drawn size follow the tile's
 * geometric error, so a coarse tile far away is a wash of larger points rather than a sieve; eye
 * dome lighting shades each point by the depth of its neighbours, which is what turns a cloud
 * into a surface the eye can read. The second does nothing without the first, so they are set
 * together and never separately.
 */
function pointCloudTilesetOptions(
  modelMatrix: Matrix4,
  detail: Scene3DPointCloudDetail,
  show: boolean,
): Cesium3DTileset.ConstructorOptions {
  return {
    modelMatrix,
    show,
    maximumScreenSpaceError: detail.maximumScreenSpaceError,
    cacheBytes: detail.cacheBytes,
    pointCloudShading: { attenuation: true, eyeDomeLighting: true },
  };
}

function applyPointCloudDetail(tileset: Cesium3DTileset, detail: Scene3DPointCloudDetail): void {
  tileset.maximumScreenSpaceError = detail.maximumScreenSpaceError;
  tileset.cacheBytes = detail.cacheBytes;
}

/**
 * The scene that shows one scan on its own.
 *
 * Built without a globe, a sky or a basemap: the cloud is the only thing in it, at a synthetic
 * origin on the ellipsoid — the Greenwich meridian on the equator, chosen so that the cloud's own
 * x, y and z read as east, north and up in the frame the camera orbits in. The camera is locked
 * to orbit the cloud's centre, because the engine's default navigation orbits the planet, and a
 * planet is exactly what this scene does not have.
 */
class CesiumLocalScan3D implements Scene3DLocalScan {
  private readonly widget: CesiumWidget;
  private readonly frame: Matrix4;
  private entry: LoadedPointCloud | undefined;
  private detail: Scene3DPointCloudDetail = DEFAULT_POINT_CLOUD_DETAIL;
  private readonly renderErrorListeners = new Set<(message: string) => void>();
  private removeRenderErrorHandler: (() => void) | undefined;
  // The measure: its pointer handler lives only while measuring, the segment is drawn in a
  // collection of its own so the cloud is untouched, and the points taken so far are kept in
  // the scene's own coordinates, where the distance between them is the one the scanner recorded.
  private measureHandler: ScreenSpaceEventHandler | undefined;
  private measureLines: PolylineCollection | undefined;
  private measurePoints: Cartesian3[] = [];
  private measurementState: Scene3DMeasurement | undefined;
  private readonly measurementListeners = new Set<(measurement: Scene3DMeasurement | undefined) => void>();
  // Picking: a handler of its own while on, and the marks drawn in a collection of their own, so
  // neither the cloud nor the measure is touched by what a placement session draws.
  private pickHandler: ScreenSpaceEventHandler | undefined;
  private readonly pickListeners = new Set<(point: Scene3DScanPoint) => void>();
  private markLines: PolylineCollection | undefined;
  private centreline: PolylineCollection | undefined;
  // The survey: its legs, a mark at each station and the few names asked for, all under the frame
  // the tiles are drawn in; and a handler of its own, which lives while a survey is drawn.
  private survey: Scene3DScanSurvey | null = null;
  private surveyLegs: PolylineCollection | undefined;
  private surveyMarks: PointPrimitiveCollection | undefined;
  private surveyNames: LabelCollection | undefined;
  private surveyLabelled: readonly string[] = [];
  private surveyHandler: ScreenSpaceEventHandler | undefined;
  private readonly surveyListeners = new Set<(station: string) => void>();

  constructor(container: HTMLElement) {
    this.widget = new CesiumWidget(container, {
      globe: false,
      skyBox: false,
      skyAtmosphere: false,
      baseLayer: false,
      showRenderLoopErrors: false,
      requestRenderMode: true,
      maximumRenderTimeChange: 0,
      shouldAnimate: false,
      msaaSamples: 1,
    });
    const { scene } = this.widget;
    scene.backgroundColor = Color.fromCssColorString('#101014');
    scene.postProcessStages.fxaa.enabled = true;
    // Nothing to collide with, and a scan is read from inside as much as from outside.
    scene.screenSpaceCameraController.enableCollisionDetection = false;
    scene.screenSpaceCameraController.minimumZoomDistance = 0.2;
    this.frame = Transforms.eastNorthUpToFixedFrame(Cartesian3.fromDegrees(0, 0, 0));
    const onRenderError = (_scene: unknown, error: unknown) => {
      const message = error instanceof Error ? error.message : String(error);
      for (const listener of this.renderErrorListeners) {
        listener(message);
      }
    };
    scene.renderError.addEventListener(onRenderError);
    this.removeRenderErrorHandler = () => scene.renderError.removeEventListener(onRenderError);
  }

  isDestroyed(): boolean {
    return this.widget.isDestroyed();
  }

  destroy(): void {
    if (this.widget.isDestroyed()) {
      return;
    }
    this.removeRenderErrorHandler?.();
    this.removeRenderErrorHandler = undefined;
    this.renderErrorListeners.clear();
    this.setMeasuring(false);
    this.setPicking(false);
    this.surveyHandler?.destroy();
    this.surveyHandler = undefined;
    this.measurementListeners.clear();
    this.pickListeners.clear();
    this.surveyListeners.clear();
    this.entry = undefined;
    this.widget.destroy();
  }

  requestRender(): void {
    if (!this.widget.isDestroyed()) {
      this.widget.scene.requestRender();
    }
  }

  setMeasuring(on: boolean): void {
    if (this.widget.isDestroyed()) {
      return;
    }
    if (on) {
      if (this.measureHandler) {
        return;
      }
      this.setPicking(false);
      const handler = new ScreenSpaceEventHandler(this.widget.canvas);
      handler.setInputAction((event: { position: Cartesian2 }) => this.takeMeasurePoint(event.position), ScreenSpaceEventType.LEFT_CLICK);
      this.measureHandler = handler;
      return;
    }
    this.measureHandler?.destroy();
    this.measureHandler = undefined;
    this.clearMeasure();
  }

  measurement(): Scene3DMeasurement | undefined {
    return this.measurementState;
  }

  setPicking(on: boolean): void {
    if (this.widget.isDestroyed()) {
      return;
    }
    if (on) {
      if (this.pickHandler) {
        return;
      }
      this.setMeasuring(false);
      const handler = new ScreenSpaceEventHandler(this.widget.canvas);
      handler.setInputAction((event: { position: Cartesian2 }) => this.takePick(event.position), ScreenSpaceEventType.LEFT_CLICK);
      this.pickHandler = handler;
      return;
    }
    this.pickHandler?.destroy();
    this.pickHandler = undefined;
  }

  subscribePick(listener: (point: Scene3DScanPoint) => void): () => void {
    this.pickListeners.add(listener);
    return () => {
      this.pickListeners.delete(listener);
    };
  }

  /**
   * One click of picking: the depth under the pointer, as for the measure, turned back from the
   * scene's world into the tiles' own frame. The tiles are drawn untransformed under this
   * scene's fixed frame, so undoing that one frame gives exactly the offsets from the tiles' zero
   * point the tiles were written with — the frame a placement is fitted in.
   */
  private takePick(windowPosition: Cartesian2): void {
    if (this.widget.isDestroyed() || !this.entry?.tileset) {
      return;
    }
    const world = this.widget.scene.pickPosition(windowPosition);
    if (!world) {
      return;
    }
    const local = Matrix4.multiplyByPoint(Matrix4.inverse(this.frame, new Matrix4()), world, new Cartesian3());
    const point: Scene3DScanPoint = { x: local.x, y: local.y, z: local.z };
    for (const listener of [...this.pickListeners]) {
      listener(point);
    }
  }

  setMarks(points: readonly Scene3DScanPoint[]): void {
    if (this.widget.isDestroyed()) {
      return;
    }
    this.markLines ??= new PolylineCollection();
    if (!this.widget.scene.primitives.contains(this.markLines)) {
      this.widget.scene.primitives.add(this.markLines);
    }
    this.markLines.removeAll();
    // A small cross along the three axes, half a metre across: a cloud has no surface to pin a
    // flat marker to, and a cross reads the same from every side the scan is orbited from.
    const half = 0.25;
    const material = Material.fromType(Material.ColorType, { color: Color.fromCssColorString('#ff4d6d') });
    points.forEach((point, index) => {
      for (const [dx, dy, dz] of [
        [half, 0, 0],
        [0, half, 0],
        [0, 0, half],
      ] as const) {
        const from = Matrix4.multiplyByPoint(this.frame, new Cartesian3(point.x - dx, point.y - dy, point.z - dz), new Cartesian3());
        const to = Matrix4.multiplyByPoint(this.frame, new Cartesian3(point.x + dx, point.y + dy, point.z + dz), new Cartesian3());
        this.markLines!.add({ positions: [from, to], width: 2, material, id: `mark-${index}` });
      }
    });
    this.requestRender();
  }

  setCentreline(points: readonly Scene3DScanPoint[]): void {
    if (this.widget.isDestroyed()) {
      return;
    }
    if (this.centreline) {
      this.widget.scene.primitives.remove(this.centreline);
      this.centreline = undefined;
    }
    // The tiles are drawn untransformed under this scene's fixed frame, so the line, in the same
    // tiles' metres, goes under that same frame and lies exactly through the cloud.
    const drawn = centrelineCollection(points, this.frame);
    if (drawn) {
      this.centreline = this.widget.scene.primitives.add(drawn);
    }
    this.requestRender();
  }

  setSurvey(survey: Scene3DScanSurvey | null): void {
    if (this.widget.isDestroyed()) {
      return;
    }
    const { primitives } = this.widget.scene;
    if (this.surveyLegs) {
      primitives.remove(this.surveyLegs);
      this.surveyLegs = undefined;
    }
    if (this.surveyMarks) {
      primitives.remove(this.surveyMarks);
      this.surveyMarks = undefined;
    }
    this.survey = survey;
    if (survey) {
      const at = survey.stations.map((station) => new Cartesian3(station.x, station.y, station.z));
      const legs = new PolylineCollection({ modelMatrix: this.frame });
      for (const leg of survey.legs) {
        const color = Color.fromCssColorString(leg.color ?? SURVEY_COLOR);
        // One each: a line owns its material and destroys it when it goes. The collection draws all
        // the lines whose materials say the same in one call, so a large survey costs no more by it.
        const material = Material.fromType(Material.ColorType, {
          color: leg.surface ? color.withAlpha(SURVEY_SURFACE_ALPHA) : color,
        });
        legs.add({ positions: [at[leg.from], at[leg.to]], width: SURVEY_WIDTH, material, id: 'scan-survey' });
      }
      this.surveyLegs = primitives.add(legs);
      const marks = new PointPrimitiveCollection({ modelMatrix: this.frame });
      const markColour = Color.fromCssColorString('#ffffff');
      const rim = Color.fromCssColorString('#101014');
      for (const position of at) {
        marks.add({ position, pixelSize: SURVEY_STATION_PIXELS, color: markColour, outlineColor: rim, outlineWidth: 1, id: 'scan-survey' });
      }
      this.surveyMarks = primitives.add(marks);
    }
    if (survey && !this.surveyHandler) {
      const handler = new ScreenSpaceEventHandler(this.widget.canvas);
      handler.setInputAction((event: { position: Cartesian2 }) => this.takeSurveyPick(event.position), ScreenSpaceEventType.LEFT_CLICK);
      this.surveyHandler = handler;
    } else if (!survey) {
      this.surveyHandler?.destroy();
      this.surveyHandler = undefined;
    }
    this.drawSurveyNames();
    this.requestRender();
  }

  setSurveyLabels(stations: readonly string[]): void {
    this.surveyLabelled = stations;
    if (!this.widget.isDestroyed()) {
      this.drawSurveyNames();
      this.requestRender();
    }
  }

  private drawSurveyNames(): void {
    const { primitives } = this.widget.scene;
    if (this.surveyNames) {
      primitives.remove(this.surveyNames);
      this.surveyNames = undefined;
    }
    const wanted = new Set(this.surveyLabelled);
    const stations = this.survey?.stations.filter((station) => wanted.has(station.name)) ?? [];
    if (stations.length === 0) {
      return;
    }
    const names = new LabelCollection({ modelMatrix: this.frame });
    for (const station of stations) {
      names.add({
        position: new Cartesian3(station.x, station.y, station.z),
        text: station.name,
        font: '14px sans-serif',
        style: LabelStyle.FILL_AND_OUTLINE,
        fillColor: Color.fromCssColorString('#ffffff'),
        outlineColor: Color.fromCssColorString('#101014'),
        outlineWidth: 4,
        pixelOffset: new Cartesian2(10, -10),
        // A name somebody asked for is read through the rock: hiding it behind the points it was
        // asked about would answer nothing.
        disableDepthTestDistance: Number.POSITIVE_INFINITY,
        id: 'scan-survey',
      });
    }
    this.surveyNames = primitives.add(names);
    this.drawUntilNamed(names);
  }

  /**
   * Keeps the scene drawing until the letters of the names are there to be drawn.
   *
   * The engine makes the picture of each letter after the first frame that wants it and asks for no
   * frame when it has: in a scene that draws only when asked, the names would stay away until
   * something else moved. It ends with the names it was started for, and after a number of frames
   * whatever they say, so that a letter that never comes does not keep the machine drawing.
   */
  private drawUntilNamed(names: LabelCollection): void {
    const { scene } = this.widget;
    // The engine's own account of it, which its type declarations leave out.
    const letters = names as unknown as { readonly ready: boolean };
    let framesLeft = NAME_FRAMES;
    const onDrawn = () => {
      framesLeft -= 1;
      const replaced = this.surveyNames !== names;
      if (replaced || framesLeft <= 0 || letters.ready) {
        scene.postRender.removeEventListener(onDrawn);
      }
      if (!replaced) {
        // Once more when they are ready too: that frame is the first that has them all.
        this.requestRender();
      }
    };
    scene.postRender.addEventListener(onDrawn);
  }

  subscribeSurveyPick(listener: (station: string) => void): () => void {
    this.surveyListeners.add(listener);
    return () => {
      this.surveyListeners.delete(listener);
    };
  }

  /**
   * One click while a survey is drawn: the station that lies nearest under the pointer. Found by
   * where each one falls on the screen rather than by what was drawn there, so that a station the
   * points of a wall cover can be asked about as well as one in the open.
   */
  private takeSurveyPick(windowPosition: Cartesian2): void {
    // Picking and the measure own the click while either is on.
    if (this.widget.isDestroyed() || !this.survey || this.pickHandler || this.measureHandler) {
      return;
    }
    let nearest: string | undefined;
    let nearestPixels = SURVEY_PICK_PIXELS;
    const world = new Cartesian3();
    for (const station of this.survey.stations) {
      Matrix4.multiplyByPoint(this.frame, new Cartesian3(station.x, station.y, station.z), world);
      const screen = SceneTransforms.worldToWindowCoordinates(this.widget.scene, world);
      if (!screen) {
        continue;
      }
      const pixels = Math.hypot(screen.x - windowPosition.x, screen.y - windowPosition.y);
      if (pixels < nearestPixels) {
        nearest = station.name;
        nearestPixels = pixels;
      }
    }
    if (nearest !== undefined) {
      for (const listener of [...this.surveyListeners]) {
        listener(nearest);
      }
    }
  }

  goToSurveyStation(station: string): void {
    const found = this.survey?.stations.find((s) => s.name === station);
    if (this.widget.isDestroyed() || !found) {
      return;
    }
    const world = Matrix4.multiplyByPoint(this.frame, new Cartesian3(found.x, found.y, found.z), new Cartesian3());
    this.widget.scene.camera.lookAtTransform(
      Transforms.eastNorthUpToFixedFrame(world),
      new HeadingPitchRange(0, CesiumMath.toRadians(-30), SURVEY_STATION_RANGE_M),
    );
    this.requestRender();
  }

  subscribeMeasurement(listener: (measurement: Scene3DMeasurement | undefined) => void): () => void {
    this.measurementListeners.add(listener);
    return () => {
      this.measurementListeners.delete(listener);
    };
  }

  /**
   * One click of the measure. The depth buffer says where on the drawn cloud the click landed,
   * which is the only way a tiled cloud can be pointed at: its points have no identity to pick
   * by, but the scene drew them, and the depth under the pointer is the nearest one. The void
   * between points, and the background, have no depth and take nothing.
   */
  private takeMeasurePoint(windowPosition: Cartesian2): void {
    if (this.widget.isDestroyed() || !this.entry?.tileset) {
      return;
    }
    const world = this.widget.scene.pickPosition(windowPosition);
    if (!world) {
      return;
    }
    if (this.measurePoints.length === 2) {
      // A third click begins again rather than extending: a measure is a width, not a path.
      this.clearMeasure();
    }
    this.measurePoints.push(Cartesian3.clone(world));
    if (this.measurePoints.length === 2) {
      const [a, b] = this.measurePoints;
      this.measureLines ??= new PolylineCollection();
      if (!this.widget.scene.primitives.contains(this.measureLines)) {
        this.widget.scene.primitives.add(this.measureLines);
      }
      this.measureLines.add({
        positions: [a, b],
        width: 3,
        material: Material.fromType(Material.ColorType, { color: Color.fromCssColorString('#ffd166') }),
        id: 'measure',
      });
      this.measurementState = { points: 2, distanceM: Cartesian3.distance(a, b) };
    } else {
      this.measurementState = { points: 1 };
    }
    this.requestRender();
    this.reportMeasurement();
  }

  private clearMeasure(): void {
    this.measurePoints = [];
    if (this.measureLines && !this.widget.isDestroyed()) {
      this.measureLines.removeAll();
      this.requestRender();
    }
    if (this.measurementState !== undefined) {
      this.measurementState = undefined;
      this.reportMeasurement();
    }
  }

  private reportMeasurement(): void {
    for (const listener of [...this.measurementListeners]) {
      listener(this.measurementState);
    }
  }

  async load(options: Pick<Scene3DPointCloudOptions, 'url' | 'detail' | 'style'>): Promise<void> {
    if (this.widget.isDestroyed()) {
      return;
    }
    this.unload();
    this.clearMeasure();
    this.detail = options.detail;
    const entry: LoadedPointCloud = {
      url: options.url,
      anchor: { longitude: 0, latitude: 0, altitudeM: 0, headingDeg: 0 },
      placement: { absolute: true, offsetM: 0 },
      style: options.style ?? { colorBy: 'height' },
      visible: true,
      status: 'loading',
    };
    this.entry = entry;
    let tileset: Cesium3DTileset;
    try {
      tileset = await Cesium3DTileset.fromUrl(
        options.url,
        pointCloudTilesetOptions(this.frame, options.detail, true),
      );
    } catch (error) {
      if (this.entry === entry) {
        entry.status = 'failed';
        if (!this.widget.isDestroyed()) {
          reportDrawFault('A scan', error);
        }
      }
      throw error;
    }
    if (this.widget.isDestroyed() || this.entry !== entry) {
      tileset.destroy();
      return;
    }
    entry.tileset = tileset;
    entry.status = 'loaded';
    this.widget.scene.primitives.add(tileset);
    applyPointCloudDetail(tileset, this.detail);
    this.applyStyle();
    this.viewAll();
  }

  status(): Scene3DPointCloudStatus | undefined {
    return this.entry?.status;
  }

  setStyle(style: Scene3DPointCloudStyle): void {
    if (!this.entry) {
      return;
    }
    this.entry.style = style;
    this.applyStyle();
    this.requestRender();
  }

  setDetail(detail: Scene3DPointCloudDetail): void {
    this.detail = detail;
    if (!this.widget.isDestroyed() && this.entry?.tileset) {
      applyPointCloudDetail(this.entry.tileset, detail);
      this.requestRender();
    }
  }

  viewAll(): void {
    const tileset = this.entry?.tileset;
    if (this.widget.isDestroyed() || !tileset) {
      return;
    }
    const { center, radius } = tileset.boundingSphere;
    // Orbit the cloud's centre: with a transform set, the engine's default drag rotates about
    // that transform's origin instead of the planet's. Looking down at about thirty degrees from
    // two and a half radii away puts the whole cloud in a landscape frame.
    const about = Transforms.eastNorthUpToFixedFrame(center);
    this.widget.scene.camera.lookAtTransform(
      about,
      new HeadingPitchRange(0, CesiumMath.toRadians(-30), Math.max(2, radius * 2.5)),
    );
    this.requestRender();
  }

  subscribeRenderError(listener: (message: string) => void): () => void {
    this.renderErrorListeners.add(listener);
    return () => {
      this.renderErrorListeners.delete(listener);
    };
  }

  private unload(): void {
    const entry = this.entry;
    this.entry = undefined;
    if (!entry?.tileset || this.widget.isDestroyed()) {
      return;
    }
    this.widget.scene.primitives.remove(entry.tileset);
    entry.tileset = undefined;
  }

  private applyStyle(): void {
    const entry = this.entry;
    if (!entry?.tileset || this.widget.isDestroyed()) {
      return;
    }
    entry.tileset.style = pointCloudTileStyle(
      entry.style,
      frameOf(this.frame),
      entry.style.heightRangeM ?? heightRangeOf(entry.tileset),
    );
  }
}

/**
 * Creates a scene showing one scan on its own inside `container`. Not shared and not counted:
 * each caller owns its scene and destroys it, and the caller is expected to keep at most one
 * alive, since every one of these is a drawing context from the browser's small budget.
 */
export function createLocalScan3D(container: HTMLElement): Scene3DLocalScan {
  return new CesiumLocalScan3D(container);
}

export interface Scene3DSession {
  engine: Scene3DCore;
  release(): void;
}

// One scene per window, deliberately. A 3D drawing context is an expensive, limited resource — a
// browser will drop the oldest one once a handful are alive — so a route and a workspace panel
// showing the same scene share this one rather than each building their own.
let scene: CesiumScene3D | null = null;
let holders = 0;
/** Takes the scripted-recording handle off the window again; set only under automation. */
let hidePresenter: (() => void) | undefined;

/**
 * Creates the scene inside `container`, or joins the one already there, and returns a hold on it.
 * The scene is torn down when the last hold is released.
 *
 * Reference counted with a latched release for the same reason the rest of the application does
 * it: React invokes an effect's setup and cleanup twice in development to surface exactly this
 * class of bug, and a second view of the same scene may legitimately be open at the same time.
 * Counting holds keeps the drawing context alive across the double invoke instead of destroying
 * and rebuilding it, and the latch means a cleanup that runs twice cannot drive the count
 * negative and strand the context forever.
 */
export function acquireScene3D(container: HTMLElement): Scene3DSession {
  if (scene && scene.container !== container) {
    throw new Error('a 3D scene is already attached to a different container');
  }
  if (!scene) {
    scene = new CesiumScene3D(container);
    hidePresenter = presenterWanted() ? exposeScene3dToPresenter(scene) : undefined;
  }
  holders += 1;

  const held = scene;
  let released = false;
  return {
    engine: held,
    release() {
      if (released) {
        return;
      }
      released = true;
      holders -= 1;
      // Only tear down the scene this hold was actually taken on: if it was already replaced,
      // destroying now would take out a scene somebody else is holding.
      if (holders === 0 && scene === held) {
        scene = null;
        hidePresenter?.();
        hidePresenter = undefined;
        held.destroy();
      }
    },
  };
}
