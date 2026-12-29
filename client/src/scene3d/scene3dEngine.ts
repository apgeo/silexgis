// SPDX-License-Identifier: AGPL-3.0-or-later

import type { Altitude3DPlacement } from './altitude3d.ts';
import type { EstimatedPassagesDisplay } from './estimatedPassages.ts';
import type { Scene3DContextLossState } from './contextLoss.ts';

// The contract between the application and whatever draws the 3D scene.
//
// Exactly one module in this application talks to a 3D engine library, and everything else talks
// to the types below. That is enforced by a lint rule rather than left to discipline, because the
// cost of an engine leaking into pages, stores and data modules is only ever discovered when it is
// too late to pay. The interface is not an abstraction layer with two implementations behind it —
// there is one implementation and there is no plan to write a second today. It exists so that a
// second one *could* be written against a written contract instead of by archaeology, and so that
// the sibling modules (data loaders, view state, presets, selection) stay unit-testable with a
// plain object standing in for the engine and no GPU anywhere near the test runner.
//
// Two deliberate non-goals:
//
//   * The coordinate model is NOT abstracted. Every position below is WGS84 longitude/latitude in
//     degrees plus metres above the ellipsoid, and that is stated as a fact about this application
//     rather than as one option among several. An engine that models the world as a plane cannot
//     be hidden behind a coordinate abstraction without either lying or costing more than the
//     switch it is meant to cheapen.
//   * There is no `applyPreset`/`applyView` member. A camera preset or a saved view is a
//     `Scene3DCameraState` plus a flag, computed by engine-free code and handed to `setCamera` —
//     putting it in the engine contract would move product policy behind the seam.
//
// Members are grouped so that an implementation can honestly declare which groups it satisfies.
// `Scene3DCore` names the groups something really provides, and today that is all of them:
// lifecycle, imagery, camera, coordinates, picking, vector sources, the ground surface, its
// elevation, how much taller than true the scene is drawn, loaded models, a picture of what is
// drawn, and the machine it is drawn on.

/** A position on the globe: degrees, plus metres above the WGS84 ellipsoid. */
export interface Scene3DPosition {
  longitude: number;
  latitude: number;
  /** Metres above the WGS84 ellipsoid — not above terrain, and not an orthometric height. */
  height: number;
}

/** Where the camera is and which way it points; angles in degrees. */
export interface Scene3DCameraState extends Scene3DPosition {
  /** Compass direction the camera faces: 0 = north, increasing clockwise. */
  heading: number;
  /** Angle below the horizon: -90 looks straight down, 0 looks at the horizon. */
  pitch: number;
  roll: number;
}

/**
 * A position that may belong on the ground rather than at a height of its own.
 *
 * The distinction cannot be recovered from the numbers. A marker dropped onto the ground has no
 * height until something says how high the ground under it is, and until an elevation model is
 * loaded that answer is zero everywhere — so an anchor written as "zero" and an anchor written as
 * "wherever the ground is" are the same object, right up to the moment they stop being. Whatever
 * projects one of these has to resolve it against the ground first; `height` is what to use when
 * there is no better answer.
 */
export interface Scene3DAnchor extends Scene3DPosition {
  onGround?: boolean;
}

/** A screen position in CSS pixels relative to the scene's drawing surface. */
export interface Scene3DScreenPosition {
  x: number;
  y: number;
}

/** Longitude/latitude bounds in degrees, west, south, east, north. */
export type Scene3DBounds = [number, number, number, number];

/** The coordinate system a map service is asked in — the scene's tiling follows it. */
export type Scene3DServiceCrs = 'EPSG:3857' | 'EPSG:4326';

/**
 * A tiled basemap, by the kind of source behind it: tiles on a z/x/y template, a Web Map Service
 * asked for one picture per tile, or a Web Map Tile Service's ready-cut tiles. `kind` may be left
 * out for a z/x/y template, which is what every source was before the other two existed.
 */
export type Scene3DImageryOptions =
  | Scene3DXyzImagery
  | Scene3DWmsImagery
  | Scene3DWmtsImagery
  | Scene3DRenderedImagery;

export interface Scene3DXyzImagery extends Scene3DImageryCommon {
  kind?: 'xyz';
  /** Tile URL with `{z}`/`{x}`/`{y}` placeholders, exactly as the layer catalog stores it. */
  urlTemplate: string;
  /**
   * The ground the tiles cover; absent means the whole world. No tile that lies wholly outside it
   * is asked for, which is what a set of tiles cut for one area needs. The lowest layer of the
   * stack still colours the rest of the globe, with the pixels along its own edge drawn out.
   */
  bounds?: Scene3DBounds;
}

export interface Scene3DWmsImagery extends Scene3DImageryCommon {
  kind: 'wms';
  /** The service address; the scene adds the requests to it. */
  url: string;
  layers: string;
  styles: string;
  format: string;
  version: string;
  transparent: boolean;
  crs: Scene3DServiceCrs;
}

export interface Scene3DWmtsImagery extends Scene3DImageryCommon {
  kind: 'wmts';
  /** The key-value address, or the REST template naming `{TileMatrix}`, `{TileRow}`, `{TileCol}`. */
  url: string;
  layer: string;
  matrixSet: string;
  format: string;
  style: string;
  crs: Scene3DServiceCrs;
  /** The service's name for each level from 0 up. */
  matrixIds: string[];
}

/**
 * Tiles this application draws itself, for a source the engine has no reader for: a
 * cloud-optimised GeoTIFF read by range requests, a vector style drawn by the flat map's own
 * renderer. The engine asks the source for each tile it needs and drapes what comes back.
 */
export interface Scene3DRenderedImagery extends Scene3DImageryCommon {
  kind: 'rendered';
  source: Scene3DTileSource;
}

/** What a self-drawn source tells the engine once it has opened. */
export interface Scene3DTileSourceInfo {
  /** The ground it covers, west, south, east, north in degrees; absent means the whole world. */
  bounds?: Scene3DBounds;
  /** The deepest web-mercator level it has detail for; the engine enlarges that level past it. */
  maximumLevel: number;
  /** Side of a tile in pixels. */
  tileSize: number;
}

/** A tile as the engine takes it: a canvas or a decoded bitmap, `tileSize` square. */
export type Scene3DTileImage = HTMLCanvasElement | ImageBitmap;

/**
 * A source of tiles on the web-mercator pyramid (z/x/y, as every tile template counts them),
 * drawn by this application rather than fetched ready-made.
 */
export interface Scene3DTileSource {
  /**
   * Reads whatever the source needs before it can draw (a file's header, a style). Rejects when it
   * cannot draw at all; the source has said why through its own channel by then, so the engine
   * only stops asking it for tiles.
   */
  open(): Promise<Scene3DTileSourceInfo>;
  /**
   * One tile. Undefined means "busy, ask again later" — how a source bounds the work in flight —
   * and the engine does ask again on a later frame.
   */
  renderTile(x: number, y: number, level: number): Promise<Scene3DTileImage> | undefined;
  /** Stops everything in flight and lets go of what is held. Called when its layer goes. */
  destroy(): void;
}

export interface Scene3DImageryCommon {
  /** Attribution text; shown by the scene because the licence of the tiles requires it. */
  attribution?: string;
  visible?: boolean;
  /** 0..1; 1 is fully opaque. */
  opacity?: number;
  /**
   * The lowest tile zoom the source publishes; below it the layer is not drawn. Absent or 0 means
   * from the start.
   */
  minimumLevel?: number;
  /**
   * The highest tile zoom the source publishes. Closer than that, the scene stretches the last
   * level it has instead of asking for tiles that do not exist. Absent means no ceiling.
   */
  maximumLevel?: number;
}

/**
 * One already-rendered picture draped over a stated patch of ground — a scanned survey sheet, an
 * old cadastral map, anything the 2D view calls a georeferenced map.
 *
 * A single image rather than a tile template, because that is what these are: the source is one
 * cloud-optimised GeoTIFF, and the 2D map reads it directly with a WebGL tile layer that has no
 * counterpart in a globe engine. What is handed over here is that raster already flattened to a
 * picture, with the ground it covers stated in degrees.
 */
export interface Scene3DImageOverlayOptions {
  /** The picture, as anything an `<img>` accepts — including a `data:` or `blob:` URL. */
  imageUrl: string;
  /** The ground it covers: west, south, east, north, in degrees. */
  bounds: Scene3DBounds;
  attribution?: string;
  visible?: boolean;
  /** 0..1; 1 is fully opaque. */
  opacity?: number;
}

// ---- lifecycle --------------------------------------------------------------

export interface Scene3DLifecycle {
  /** True once `destroy` has run. A destroyed scene must never be used again. */
  isDestroyed(): boolean;
  /**
   * Releases the drawing surface and every GPU resource behind it. Calling it twice is a no-op:
   * a browser allows only a handful of live 3D drawing contexts, so leaking one is fatal to the
   * next scene, while a double teardown is an ordinary consequence of a component remounting.
   */
  destroy(): void;
  /**
   * Draws one frame. The scene renders on demand rather than continuously — an idle 3D view then
   * costs nothing on a phone — so anything that changes what should be on screen without moving
   * the camera has to ask for the redraw itself.
   */
  requestRender(): void;
  /**
   * Fires immediately before each frame the scene actually draws, with the camera already moved to
   * where that frame will be seen from. Returns an unsubscribe function.
   *
   * It exists for chrome pinned to a place in the world — a label over a cave entrance has to be
   * repositioned on every frame of a drag and every frame of an animated flight, and there is no
   * other moment at which that is both necessary and sufficient. Doing it from an animation frame
   * loop instead would work and would also destroy the property that makes this view affordable on
   * a phone: a still scene draws nothing, so a listener here costs nothing while nothing is
   * happening, whereas a loop of one's own runs at the display's refresh rate for ever.
   *
   * The corollary is that it is silent while the scene is idle, so it must never be the only thing
   * that positions something: whatever it drives has to be placed once when it appears as well.
   */
  onBeforeRender(listener: () => void): () => void;
  /**
   * Reports that rendering has stopped because the graphics context failed (a lost GPU context, a
   * driver reset). Returns an unsubscribe function. The message is engine text for a diagnostic
   * detail line, never a user-facing sentence — the caller supplies the translated wording.
   */
  subscribeRenderError(listener: (message: string) => void): () => void;
  /**
   * Reports that the browser has taken the graphics context away, and whether the scene should be
   * rebuilt or the viewer told. Returns an unsubscribe function.
   *
   * Separate from a render error because it is not the scene's fault and is usually not permanent:
   * a browser revokes a context on its own initiative — a phone backgrounded and returned to, a
   * driver reset, memory pressure, too many live contexts across tabs. The GPU resources do not
   * survive it, so recovery means building a new scene rather than repairing this one.
   * `recovering` asks the caller to do exactly that; `lost` means that has already been tried and
   * the viewer should be told, rather than left with a blank globe on a page that looks alive.
   */
  subscribeContextLoss(listener: (state: Scene3DContextLossState) => void): () => void;
  /**
   * Tells the scene that a rebuild has drawn successfully, which is what arms the next recovery.
   * Without it a scene that recovered cleanly would refuse to recover from a later, unrelated loss.
   *
   * Not to be called for a rebuild during which a second loss was reported as `lost`: that scene is
   * dead, and calling it recovered tells the viewer it works and lets the next loss start the
   * rebuilding over again. A host that waits for the rebuilt scene to settle before reporting has
   * to check, once the wait is over, that no `lost` arrived in the meantime — a dead scene can
   * look settled.
   */
  reportContextRecovered(): void;
}

// ---- imagery ----------------------------------------------------------------

/**
 * Raster basemaps draped over the globe. Layers are addressed by a caller-chosen string id, the
 * same convention the 2D map uses, so nothing outside the engine module ever holds an engine
 * object. Adding an id that already exists is a no-op.
 */
export interface Scene3DImagery {
  addImageryLayer(id: string, options: Scene3DImageryOptions): void;
  /**
   * Adds a single picture pinned to a rectangle of ground. Same id space as the tiled layers, so
   * a caller holds one list and the ordering rules are the same for both.
   */
  addImageOverlayLayer(id: string, options: Scene3DImageOverlayOptions): void;
  removeImageryLayer(id: string): void;
  /**
   * Puts a different source under an existing id, in the same place in the stack and with the
   * same visibility and opacity — for a layer that has to fall back to another way of drawing
   * after it was added, without being moved over the layers added after it. No-op for an unknown id.
   */
  replaceImageryLayer(id: string, options: Scene3DImageryOptions): void;
  hasImageryLayer(id: string): boolean;
  /** Ids of the imagery layers currently in the scene, bottom→top. */
  getImageryLayerIds(): string[];
  setImageryLayerVisible(id: string, visible: boolean): void;
  /** 0..1; 1 is fully opaque. */
  setImageryLayerOpacity(id: string, opacity: number): void;
}

// ---- camera -----------------------------------------------------------------

export interface Scene3DCameraOptions {
  /** Animate the move instead of jumping. Defaults to false. */
  animate?: boolean;
}

/**
 * How the scene projects the world onto the screen.
 *
 * `perspective` is the ordinary one: things further away are drawn smaller, which is how a view
 * of a landscape is read. `orthographic` removes that convergence, so two passages the same width
 * are drawn the same width however far apart they are — which is what makes a plan or an elevation
 * of a survey measurable off the screen, and is why a cave viewer needs both.
 */
export type Scene3DProjection = 'perspective' | 'orthographic';

export interface Scene3DCamera {
  getCamera(): Scene3DCameraState;
  setCamera(state: Scene3DCameraState, options?: Scene3DCameraOptions): void;
  /**
   * The ground the middle of the screen is showing, or undefined when the camera is not pointed
   * at the globe at all.
   *
   * It is the pivot a camera preset turns around and the point a saved view is really about — a
   * view is remembered as "this place, from this direction", and only the place is stable when the
   * window it is reopened in is a different shape. Computing it outside the engine would mean
   * knowing the size of the drawing surface, which is the engine's to know.
   */
  getCameraTarget(): Scene3DPosition | undefined;
  /** Which projection the scene is drawing with. */
  getProjection(): Scene3DProjection;
  /**
   * Switches projection. `halfWidthMeters` sets how much ground an orthographic view spans from
   * the middle of the screen to its edge; omitted, the scene keeps the framing the perspective
   * camera had. It is ignored for `perspective`, which is framed by distance alone.
   *
   * Asking for a width may move the camera. How wide an orthographic view is and how far back it
   * stands are one fact and not two — a renderer is free to derive either from the other, and the
   * one behind this contract derives the width from the distance, recomputing it on every camera
   * move — so a width that is meant to outlive the next move has to be expressed as the distance
   * it comes from. Restoring a camera this application wrote down moves nothing, because the width
   * it carries was read off that same camera.
   */
  setProjection(projection: Scene3DProjection, halfWidthMeters?: number): void;
  /**
   * Half the ground an orthographic view spans horizontally, in metres, or undefined under a
   * perspective projection where the question has no answer.
   */
  getOrthoHalfWidth(): number | undefined;
  /**
   * Widens or narrows the lens: the field of view, in degrees across the wider side of the
   * picture; undefined gives the scene its own (60°). Held through a switch of projection and back.
   *
   * A flyby needs it: a narrow lens from far off flattens a mountain into a wall standing behind a
   * cave, a wide one from close by takes in a whole valley, and a lens that changes while the camera
   * stays put is the one zoom a camera path cannot give. An orthographic view has no angle and is not
   * changed by it until it is perspective again. Values are held to between 10° and 100°.
   */
  setFieldOfView(degrees: number | undefined): void;
  /** The field of view in force under a perspective projection, degrees across the wider side. */
  getFieldOfView(): number;
  /**
   * How high above the ellipsoid this camera has to be to show the same ground detail a 2D map at
   * `zoom` would, at the given latitude.
   *
   * The answer depends on the projection in force: under an orthographic one a camera's distance
   * is what sets how much ground is on screen, so the same zoom asks for a different height.
   *
   * The inverse of `getPseudoZoom`, and the one part of "put this box on the screen" that depends
   * on the frustum and on the size of the drawing surface. Exposing it is what lets a caller frame
   * a box without also handing the engine its own idea of where the camera should end up pointing.
   */
  cameraHeightForZoom(zoom: number, latitude: number): number;
  /**
   * Places the camera looking straight down at a point, framed so that the ground covers the same
   * area a 2D map at `zoom` would. This is the currency the two views share: the map endpoints are
   * keyed by an integer zoom, and a camera has none of its own.
   */
  flyToZoom(longitude: number, latitude: number, zoom: number, options?: Scene3DCameraOptions): void;
  /** Frames a longitude/latitude box; a degenerate (point) box gets a sane close-up instead. */
  fitBounds(bounds: Scene3DBounds, options?: Scene3DCameraOptions): void;
  /**
   * The fractional map zoom currently showing the same amount of ground as this camera — what a
   * caller rounds and sends to an endpoint that only speaks in zoom levels.
   */
  getPseudoZoom(): number;
  /**
   * The longitude/latitude box a data loader should request for the current view, or undefined
   * when the camera is not looking at the globe at all.
   *
   * This is deliberately "what to ask the server for" rather than "exactly what is on screen":
   * a camera pointed near the horizon technically sees ground all the way to the limb, and
   * requesting that box at a close-up zoom would ask for a country's worth of survey geometry.
   * The box is therefore sized from the ground the middle of the screen is showing.
   */
  getVisibleBounds(): Scene3DBounds | undefined;
  /**
   * Fires once the camera has finished moving, which is when a bbox-driven loader should refetch.
   * Returns an unsubscribe function. It is the counterpart of the 2D map's move-end event and
   * carries no payload for the same reason: the listener reads the camera it wants to read.
   *
   * It reports user navigation and animated flights. A caller that jumps the camera itself
   * already knows it moved and can reload directly, so no event is synthesised for that.
   */
  onViewChanged(listener: () => void): () => void;
  /**
   * How deep the camera may descend, in metres above the ellipsoid.
   *
   * The camera is allowed below the surface — a cave view that cannot go underground is not a
   * cave view — and the moment that is allowed, the engine's own "stop at the ground" behaviour
   * stops applying and nothing at all limits the descent: a viewer who keeps zooming ends up at
   * the centre of the earth with the whole world behind them. This is that limit, and it is the
   * caller's to set because only the caller knows how deep the data being shown goes.
   *
   * An implementation may lower a floor it is given but must never raise one above its own safe
   * default, so a caller that guesses badly cannot lock a viewer out of a cave.
   */
  setCameraFloorHeight(height: number): void;
}

// ---- coordinates ------------------------------------------------------------

export interface Scene3DCoordinates {
  /**
   * Screen pixel for a position, measured from the top left of the drawing surface.
   *
   * Undefined means the question has no answer at all: the position is behind the camera. That
   * must hold under every projection — a renderer whose box frustum places a point from where it
   * is sideways alone will happily answer with an ordinary-looking pixel, usually near the middle
   * of the view, for something the viewer has already descended past, and chrome placed from it
   * would name a cave that is nowhere on the screen.
   *
   * It does **not** mean "not visible". A point off the sides of the screen projects to a pixel
   * outside the surface rather than to nothing, and a point on the far side of the globe projects
   * to an ordinary pixel because no occlusion is tested — which is right rather than a
   * shortcoming, since the cave data is drawn without depth testing too, so a marker there is
   * drawn and a label naming it agrees with what is on the screen. Anything placing chrome from
   * this still has to decide for itself what is within the surface.
   */
  positionToScreen(position: Scene3DPosition): Scene3DScreenPosition | undefined;
  /** Where a screen pixel meets the ground, or undefined when it points at the sky. */
  screenToPosition(screen: Scene3DScreenPosition): Scene3DPosition | undefined;
}

// ---- picking ----------------------------------------------------------------

/**
 * What a click or hover found. `id` is the payload the caller attached to the item when it was
 * added to a source, handed back by reference and untouched by the engine; `position` is where the
 * ray met the ground, present when nothing was hit or when the hit sits on the surface.
 *
 * A click that found only ground reports `id: undefined` with a position; a click that found
 * nothing at all — the sky above the horizon — reports `null` instead of a pick.
 */
export interface Scene3DPick {
  id: unknown;
  position?: Scene3DPosition;
  /**
   * The pixel the hit test was made at — where the pointer was, not where the thing it found is.
   *
   * A tooltip that follows the pointer needs it and cannot recover it: the item's own position
   * projects to the middle of an icon the pointer is merely somewhere within, and a hit test
   * reaches several pixels further than that again.
   */
  screen?: Scene3DScreenPosition;
}

export interface Scene3DPicking {
  /** Subscribes to clicks; the listener gets null when the click hit nothing at all. */
  onClick(listener: (pick: Scene3DPick | null) => void): () => void;
  /**
   * Subscribes to hover. Implementations must throttle to at most one hit test per drawn frame:
   * an unthrottled hit test on every pointer move costs more than a frame's whole budget.
   */
  onHover(listener: (pick: Scene3DPick | null) => void): () => void;
}

// ---- vector sources ----------------------------------------------------------

/**
 * A screen-aligned icon on the globe. There is deliberately no colour, outline or label field:
 * a marker is an image, and everything a caller wants to vary about how one looks — fill, ring,
 * a count printed inside a bubble — is decided by producing a different image URL. That keeps the
 * styling vocabulary out of the engine contract, where a second implementation would have to
 * reproduce it exactly, and in engine-free code that can be unit-tested character by character.
 *
 * Implementations must make markers hittable even when the ground in front of them is nearer to
 * the camera than they are: a marker standing in a valley is drawn but, without that, cannot be
 * clicked, which reads as an unresponsive map rather than as a depth problem.
 */
export interface Scene3DMarker {
  position: Scene3DPosition;
  /** Drops the marker onto the terrain surface, ignoring `position.height`. */
  clampToGround?: boolean;
  /** URL of the icon image. */
  image: string;
  scale?: number;
  /** Round-tripped by reference to `Scene3DPick.id`. */
  id: unknown;
}

/**
 * A line through a list of positions, drawn as straight segments between them. Straight is the
 * only option on purpose: the positions are survey legs of a few metres each, and bending them
 * along a constant compass bearing — which is what a mapping library does by default — would
 * subdivide every one of tens of thousands of legs into vertices that describe nothing.
 */
export interface Scene3DPolyline {
  positions: Scene3DPosition[];
  widthPixels: number;
  /** CSS colour string. */
  color: string;
  /**
   * Lays the line on the ground along its whole length, ignoring `position.height`.
   *
   * This is the line equivalent of a marker dropped onto the terrain, and it exists for the same
   * reason: some geometry describes a place on the surface rather than a height above it — the
   * outline of a karst area, the plan of a cave whose depths were never surveyed — and a height of
   * its own is exactly what it does not have. While the globe is the bare ellipsoid the two are
   * the same thing, because the ellipsoid IS the ground and these positions are already on it;
   * with an elevation model loaded they are a whole hillside apart, which in the Carpathian karst
   * this application is for is around eleven hundred metres.
   *
   * An implementation that cannot drape a line on this browser is expected to fall back to drawing
   * it at the positions given rather than to drop it: that is the bare-ellipsoid rendering, which
   * is exactly right until an elevation model is attached and legible even then.
   *
   * Where the ground has been cut away, a line that lies on it has nothing left to lie on and is
   * not drawn across the opening. That is the honest consequence of removing the ground rather
   * than something to work around.
   */
  clampToGround?: boolean;
  /** Round-tripped by reference to `Scene3DPick.id`. */
  id: unknown;
}

/**
 * A named, replaceable batch of like items — one GPU batch, not one object per item.
 *
 * Every method here changes what should be on screen, so every one of them also asks the scene to
 * draw a frame. That is the implementation's job rather than the caller's: the scene draws only on
 * demand, and a source that left the redraw to whoever mutated it would work perfectly whenever
 * the camera happened to be moving and appear to do nothing whenever it was not.
 */
export interface Scene3DVectorSource<TItem> {
  replace(items: readonly TItem[]): void;
  clear(): void;
  setVisible(visible: boolean): void;
  /**
   * Fades the whole batch, 0..1, 1 being fully opaque. It multiplies whatever transparency the
   * items carry themselves rather than replacing it, and it survives `replace`: a source faded
   * to a quarter and then reloaded is still faded to a quarter, because the viewer set that and
   * the camera moving is not a reason to undo it.
   */
  setOpacity(opacity: number): void;
  /** Removes the source from the scene; the handle is unusable afterwards. */
  remove(): void;
}

export interface Scene3DVectorSources {
  createMarkerSource(id: string): Scene3DVectorSource<Scene3DMarker>;
  createPolylineSource(id: string): Scene3DVectorSource<Scene3DPolyline>;
}

// ---- the ground surface -------------------------------------------------------

/**
 * How the ground is drawn in relation to the cave underneath it.
 *
 * `overlay` draws the survey over the ground: the whole cave is legible from every camera angle
 * and the basemap stays whole. It is the default, and it is honest about what it is — an X-ray
 * view with no depth cue at all, in which a passage under four hundred metres of rock looks
 * exactly like one under ten.
 *
 * `cutaway` removes the ground over the cave instead, so the survey is seen down a shaft cut into
 * the surface. That reads as depth, and it costs: the shaft is vertical, so a camera looking along
 * the ground rather than down into it sees only the shaft's near wall and almost none of the cave.
 * An implementation is therefore expected to keep drawing the overlay whenever the cutaway would
 * not show the cave, and to report that through `Scene3DSurfaceState.effective` so the chrome can
 * say why the viewer is not seeing what they asked for.
 */
export type Scene3DSurfaceMode = 'overlay' | 'cutaway';

/** The patch of ground a cutaway is cut out of, and how far down the excavation goes. */
export interface Scene3DCutawayFootprint {
  /**
   * The outline, in order, first point not repeated at the end. Heights are ignored: the cut is
   * a vertical shaft through the ground wherever the outline encloses, at every altitude.
   */
  ring: Scene3DPosition[];
  /** Metres above the ellipsoid for the bottom of the excavation — below the deepest passage. */
  floorHeight: number;
}

/**
 * Why a cutaway that was asked for, is possible and has ground to cut is still not on screen.
 *
 * The two reasons need different words, because they need different actions from the viewer and
 * the advice for one is wrong for the other. `angle` means the camera is too near the horizon and
 * is looking at the near wall of the opening rather than into it, which tilting down fixes.
 * `belowSurface` means the camera is under the ground, where there is no ground left between it
 * and the cave to remove — no tilt in any direction brings the cutaway back, only climbing above
 * the surface again.
 */
export type Scene3DCutawayPause = 'angle' | 'belowSurface';

export interface Scene3DSurfaceState {
  /** What was asked for. */
  requested: Scene3DSurfaceMode;
  /** What is on screen right now, which is the overlay whenever a cutaway would not show much. */
  effective: Scene3DSurfaceMode;
  /** False when this browser or graphics driver cannot cut a hole in the ground at all. */
  cutawayAvailable: boolean;
  /** False when nothing has said which patch of ground to cut away. */
  hasFootprint: boolean;
  /**
   * Set only when a cutaway was asked for and could have been drawn, but the camera is somewhere
   * it would not show the cave. Absent whenever the effective mode is the requested one, and
   * absent when the cutaway is unavailable or has no ground to cut — those have their own fields
   * and their own explanations.
   */
  pausedBy?: Scene3DCutawayPause;
}

export interface Scene3DSurface {
  setSurfaceMode(mode: Scene3DSurfaceMode): void;
  getSurfaceState(): Scene3DSurfaceState;
  /**
   * Reports every change to the surface state, including the ones the camera causes rather than
   * the viewer. Returns an unsubscribe function.
   */
  onSurfaceStateChanged(listener: (state: Scene3DSurfaceState) => void): () => void;
  /** Sets, or with `undefined` clears, the ground a cutaway is cut out of. */
  setCutawayFootprint(footprint: Scene3DCutawayFootprint | undefined): void;
  /**
   * What is drawn where there is no ground: above the horizon, and around the globe from far off.
   * The scene draws no sky of its own — that is black — and a camera low over a ridge shows a band
   * of it. A CSS colour fills that band; undefined puts the black back.
   */
  setBackgroundColor(css: string | undefined): void;
}

// ---- the ground's elevation ---------------------------------------------------

/**
 * An elevation model for the globe's surface: a pre-baked pyramid of terrain tiles served by this
 * installation, named by the URL its `layer.json` sits under.
 *
 * Deliberately not a layer in the imagery catalog. There is one ground and it has one shape, so
 * this is not something a viewer chooses between or fades: it is either configured for the
 * installation or the globe is the smooth reference ellipsoid, which is what an installation that
 * has not baked one draws.
 */
export interface Scene3DTerrainSource {
  /** Directory holding `layer.json`, with a trailing slash. */
  url: string;
  /** Credit the elevation data's licence requires; shown on the scene, not hidden behind a link. */
  attribution?: string;
}

export interface Scene3DTerrain {
  /**
   * Draws the ground from this elevation model, or with `undefined` from the reference ellipsoid.
   *
   * Resolves once the model has been read and the globe is drawing from it; rejects when it could
   * not be read at all, which the caller is expected to turn into a visible explanation rather
   * than a globe that quietly has no ground on it. Calling it again with a source already in force
   * does nothing — attaching one discards every surface tile the globe is holding.
   */
  setTerrainSource(source: Scene3DTerrainSource | undefined): Promise<void>;
  /** True while an elevation model is in force rather than the bare ellipsoid. */
  hasTerrain(): boolean;
  /**
   * Height of the drawn ground at a point, in metres above the ellipsoid, or the ellipsoid itself
   * where nothing says otherwise.
   *
   * The answer is what is on the screen now and not what the elevation model ultimately holds:
   * before the tiles covering a point have been fetched and refined, the globe answers from a
   * coarser surface than it will a second later. Callers that place something once must therefore
   * be prepared to place it again, and callers that place something on every frame get that for
   * free.
   */
  groundHeight(longitude: number, latitude: number): number;
  /**
   * The same height, or undefined where the drawn ground does not say: no surface tile is drawn
   * there yet, or the one that is drawn is too coarse to be believed. For a caller to whom "not
   * known" and "at the ellipsoid" are different answers, `groundHeight` being 0 for both.
   *
   * An answer may still come from a coarser surface than the final one, as with `groundHeight`.
   * With no elevation model the ground is the ellipsoid, and a drawn point answers about 0.
   */
  groundHeightIfDrawn(longitude: number, latitude: number): number | undefined;
}

// ---- vertical exaggeration ------------------------------------------------------

/**
 * How much taller than it is the whole scene is drawn.
 *
 * Every height is stretched together, about the ellipsoid: the ground, the walls of caves, survey
 * lines, scans, markers placed at a height, the opening cut over a cave, the limit on how deep the
 * camera goes, and the camera itself. The picture is what the world would look like if it were
 * that much taller — an entrance still on the ground, a survey line still inside its walls, a cave
 * in the same proportion to the mountain over it.
 *
 * None of that is visible through the rest of this contract. Every height that crosses it, in
 * either direction and at every factor, is in true metres: a camera written down at one factor is
 * the same camera at any other, a marker handed over at 1000 m is read back at 1000 m, and an
 * altitude shown to a person is the altitude of the place. The stretching happens behind the seam
 * and nowhere else, so nothing that places, reads or writes down a position has to know a factor
 * exists.
 */
export interface Scene3DVerticalExaggeration {
  /**
   * Draws the scene at this factor, clamped to the range the setting allows; a value that is not a
   * number is ignored. Asks for a frame.
   *
   * It may be called on every frame — a flyby ramps it over time — so setting the factor already
   * in force does nothing and costs nothing. A change redraws everything that carries a height,
   * without anything being handed over again; the camera keeps its place over the ground and its
   * true height, and so stands as high above the stretched ground as the ground is stretched.
   */
  setVerticalExaggeration(factor: number): void;
  /** The factor the scene is drawn at; 1 is true height. */
  getVerticalExaggeration(): number;
}

// ---- models -------------------------------------------------------------------

/**
 * Where a model's own origin sits, in the terms a survey states rather than the terms the scene
 * draws in.
 *
 * A converted survey mesh holds nothing but metres offset from a single point, so this is the
 * whole of what places it. Two things about the numbers matter:
 *
 *   * `altitudeM` is a SURVEYED altitude — metres above the datum the survey was recorded against
 *     — and not a height above the ellipsoid. What height it is drawn at is the altitude placement
 *     rule's answer, which changes when an elevation model is attached or dropped, so it is
 *     resolved by the scene on every placement rather than baked in by the caller.
 *   * There is no heading. A converted mesh has already had the turn from its source grid's north
 *     onto true north applied to its vertices, and turning it a second time here would be a second
 *     rotation, not a correction. The model is drawn with its own up along the local up and its own
 *     north along true north, and that is the whole of its orientation.
 */
export interface Scene3DModelAnchor {
  longitude: number;
  latitude: number;
  /** Surveyed altitude of the model's own zero point, in metres above the survey's datum. */
  altitudeM: number;
  /**
   * Surveyed altitude of the highest point of the cave this model belongs to — what the anchored
   * rendering hangs the whole cave from, so that the mesh and the survey lines of one cave stay
   * together. Omitted when the cave's top is not known, in which case the model's own origin is
   * what hangs from the surface.
   */
  surveyTopAltitudeM?: number;
}

export interface Scene3DModelOptions {
  /** Address of a self-contained binary glTF; the scene fetches it, the caller does not. */
  url: string;
  anchor: Scene3DModelAnchor;
  /**
   * How surveyed altitudes become scene heights, as it stands at the moment of loading. It is
   * asked for here rather than defaulted because a model loaded into a scene that already has
   * relief must not appear at the anchored height first and jump afterwards.
   */
  placement: Altitude3DPlacement;
  /** Whether it is drawn once loaded; a model can be loaded hidden. Defaults to true. */
  visible?: boolean;
}

/**
 * What is happening to a model under an id.
 *
 * A survey mesh is tens of megabytes and takes a visible amount of time, so "asked for" and "on
 * screen" are genuinely different states and the chrome has to be able to tell them apart —
 * including telling them from the state where the file could not be read at all, which is a
 * sentence for the viewer rather than a silently empty scene.
 */
export type Scene3DModelStatus = 'loading' | 'loaded' | 'failed';

export interface Scene3DModels {
  /**
   * Loads a model under a caller-chosen id, replacing whatever that id held.
   *
   * Resolves once it is in the scene, and rejects when it could not be read — which the caller is
   * expected to turn into a visible explanation rather than a scene that quietly shows nothing.
   * Asking again for the URL already under that id does not fetch it a second time; it re-places
   * the model that is already there, because a survey mesh can be a hundred megabytes of graphics
   * memory and re-reading one to move it a few metres is not a thing to do by accident.
   */
  loadModel(id: string, options: Scene3DModelOptions): Promise<void>;
  /**
   * Takes a model out of the scene and releases its graphics memory. This is a genuine unload and
   * not a hidden object: the memory a survey mesh holds is the entire reason a viewer would turn
   * one off. An id that holds nothing is not an error, and a load still in flight under that id is
   * abandoned rather than allowed to land.
   */
  removeModel(id: string): void;
  /** Draws or stops drawing one model, keeping it loaded. Cheap, and not an unload. */
  setModelVisible(id: string, visible: boolean): void;
  /**
   * Re-places every model in the scene against a new answer to the altitude placement rule.
   *
   * The ground changing under a model is the one event that moves it without anything having
   * replaced it, and the answer is arithmetic on an anchor rather than anything in the file — so
   * this moves what is already loaded and never re-reads it.
   */
  setModelPlacement(placement: Altitude3DPlacement): void;
  /** What is happening to the model under an id, or undefined when that id holds nothing. */
  modelStatus(id: string): Scene3DModelStatus | undefined;
  /**
   * Shows or hides, and colours, the passages a survey's reading drew at an estimated size, in
   * every model the scene holds and every one it loads after. Models without any are untouched.
   */
  setEstimatedPassages(display: EstimatedPassagesDisplay): void;
  /**
   * Mixes one colour into every model the scene holds and every one it loads after, by `amount`
   * 0–1, the models' own shading kept; undefined, or an amount of 0, gives them back their own
   * colours. A flyby colours the caves' walls with it, and a recording of the scene does too.
   * Held by the scene rather than applied once, because walls go on arriving while a camera flies.
   */
  setModelTint(tint: Scene3DModelTint | undefined): void;
  /**
   * Gives the models under these ids a colour of their own, over the one `setModelTint` gives every
   * model — the models there now and any loaded under those ids later; undefined hands them back to
   * that common colour. An amount of 0 is a colour of its own too: these walls in their own colours
   * while the rest are tinted. A flyby lights the cave it is visiting and dims the others with it;
   * a model is named by the id it was loaded under because that is the one handle on it the scene
   * keeps — which cave a model belongs to is the caller's to know.
   */
  setModelTintFor(ids: readonly string[], tint: Scene3DModelTint | undefined): void;
}

/** A colour, each channel 0–1, and how much of it is mixed into a model's own, 0–1. */
export interface Scene3DModelTint {
  red: number;
  green: number;
  blue: number;
  amount: number;
}

// ---- point clouds -------------------------------------------------------------

/**
 * Where a scan's own origin sits and which way its own north points.
 *
 * The altitude members mean what they mean on a mesh anchor: a surveyed altitude, resolved by
 * the altitude placement rule when the scan is drawn, so that a scan placed at an entrance hangs
 * at the same height as the survey lines of the same cave. The one difference is the heading. A
 * scan's tiles are in the scanner's own frame — the recording started facing some way, and that
 * way is the cloud's +y — so unlike a converted mesh nothing has turned it onto true north yet,
 * and the bearing of its +y, clockwise from true north in degrees, is part of where it is.
 */
export interface Scene3DPointCloudAnchor extends Scene3DModelAnchor {
  /** Compass bearing of the cloud's own +y axis: 0 = true north, increasing clockwise. */
  headingDeg: number;
  /**
   * A small fitted tilt raising the cloud's +x end, degrees; absent or 0 for a level scan. Composed
   * after the heading the way the server's fit composed it.
   */
  pitchDeg?: number;
  /** A small fitted tilt raising the cloud's +y end, degrees; absent or 0 for a level scan. */
  rollDeg?: number;
}

/**
 * What each point is coloured by.
 *
 * `rgb` draws the colour the scanner recorded and is only meaningful when the tiles carry one;
 * `intensity` shades by the return strength the tiles carry under that name; `height` is a ramp
 * over the point's height above the cloud's own origin and needs nothing from the file.
 */
export type Scene3DPointCloudColoring = 'rgb' | 'intensity' | 'height';

export interface Scene3DPointCloudStyle {
  colorBy: Scene3DPointCloudColoring;
  /**
   * The intensity value that is drawn brightest; values above it clip. The tiler writes the
   * field as it found it in the file, so a cloud recorded in 16 bits wants a far larger figure
   * than one recorded in 8. Defaults to 255.
   */
  intensityMax?: number;
  /**
   * The heights, in metres above the cloud's own origin, drawn at the two ends of the height
   * ramp. Omitted, the scene spans the ramp over the cloud's own vertical extent once known.
   */
  heightRangeM?: [number, number];
}

/**
 * How much the scene asks of the machine for each cloud: the screen-space error a tile may show
 * before its children are fetched, and how many bytes of tiles are kept loaded. These are the
 * engine's two dials for point clouds — there is no point cap — and they are the facts about a
 * graphics card that a per-browser setting exists to state.
 */
export interface Scene3DPointCloudDetail {
  maximumScreenSpaceError: number;
  cacheBytes: number;
}

export interface Scene3DPointCloudOptions {
  /** Address of the tileset's root; the scene fetches it and every tile under it. */
  url: string;
  anchor: Scene3DPointCloudAnchor;
  /** How surveyed altitudes become scene heights, as it stands at the moment of loading. */
  placement: Altitude3DPlacement;
  detail: Scene3DPointCloudDetail;
  /** Defaults to colour by height, the one colouring every cloud can carry. */
  style?: Scene3DPointCloudStyle;
  /** Whether it is drawn once loaded; defaults to true. */
  visible?: boolean;
  /**
   * The scan's centreline, in the tiles' own metres, drawn as a line under the same transform as
   * the cloud so it moves with every re-placement. Left out on a re-load, the line drawn stays; an
   * empty list takes it away.
   */
  centreline?: readonly Scene3DScanPoint[];
}

export type Scene3DPointCloudStatus = Scene3DModelStatus;

/**
 * Tiled point clouds in the scene — the same life cycle as models, kept as a group of its own
 * because a point cloud is not a model: it is fetched a tile at a time and never whole, it is
 * drawn as shaded points whose size and lighting are properties the scene sets on it, and its
 * placement carries a heading. Every member mirrors its `Scene3DModels` counterpart, and the
 * same discipline holds: a load lands only if its id still wants it, a remove is a genuine
 * release of the tiles, and `setModelPlacement` re-places clouds alongside models.
 */
export interface Scene3DPointClouds {
  /**
   * Loads a tileset under a caller-chosen id, replacing whatever that id held; resolves once its
   * root has been read, which is well before every tile has. Asking again for the same URL under
   * the same id re-places and re-styles what is already there without reading it again.
   */
  loadPointCloud(id: string, options: Scene3DPointCloudOptions): Promise<void>;
  /** Releases the cloud's tiles; an id that holds nothing is not an error. */
  removePointCloud(id: string): void;
  /** Draws or stops drawing one cloud, keeping its tiles. */
  setPointCloudVisible(id: string, visible: boolean): void;
  /** Recolours one loaded cloud, or decides how a cloud still being read is drawn when it lands. */
  setPointCloudStyle(id: string, style: Scene3DPointCloudStyle): void;
  /** Applies a detail budget to every cloud, loaded or loading, and to every cloud loaded after. */
  setPointCloudDetail(detail: Scene3DPointCloudDetail): void;
  pointCloudStatus(id: string): Scene3DPointCloudStatus | undefined;
}

// ---- a scan on its own, without the world -------------------------------------

/**
 * A scene that shows one point cloud by itself: no globe, no sky, no map, the cloud in its own
 * metres at a fixed synthetic origin, with the camera orbiting the cloud's centre.
 *
 * It exists because a scan is worth looking at before anybody has said where on earth it is —
 * and because showing an unplaced scan on the globe would put it somewhere, which is a statement
 * about the cave's location nobody has made. The tiles carry no coordinates, so this scene can
 * be shown to anyone who may read the cave's survey files, placed or not.
 */
export interface Scene3DLocalScan {
  isDestroyed(): boolean;
  destroy(): void;
  requestRender(): void;
  /**
   * Reads the tileset and puts the camera where the whole cloud is in view. Rejects when it
   * cannot be read. Loading again replaces the cloud shown.
   */
  load(options: Pick<Scene3DPointCloudOptions, 'url' | 'detail' | 'style'>): Promise<void>;
  status(): Scene3DPointCloudStatus | undefined;
  setStyle(style: Scene3DPointCloudStyle): void;
  setDetail(detail: Scene3DPointCloudDetail): void;
  /** Puts the camera back where the whole cloud is in view, orbiting its centre. */
  viewAll(): void;
  /**
   * Turns the two-point measure on or off. While it is on, a click on the cloud takes a point;
   * the second click closes the segment and the distance between the two is reported. A third
   * click starts a new measurement. Turning it off takes the drawn segment away.
   */
  setMeasuring(on: boolean): void;
  /** The measurement as it stands, or undefined when none is under way. */
  measurement(): Scene3DMeasurement | undefined;
  /** Reports every change of the measurement: a point taken, a segment closed, a clear. */
  subscribeMeasurement(listener: (measurement: Scene3DMeasurement | undefined) => void): () => void;
  /** Reports the engine's own message when rendering dies; the caller supplies the sentence. */
  subscribeRenderError(listener: (message: string) => void): () => void;
  /**
   * Turns point picking on or off. While it is on, a click on the drawn cloud reports the point
   * under the pointer, in the tiles' own metres; a click on the void reports nothing. Picking and
   * the measure share the click, so turning one on turns the other off.
   */
  setPicking(on: boolean): void;
  /** Reports each point picking takes. */
  subscribePick(listener: (point: Scene3DScanPoint) => void): () => void;
  /**
   * Marks points on the cloud, in the tiles' own metres, replacing whatever was marked before; an
   * empty list takes every mark away. A marked point is the one picked earlier, so the person can
   * see which places they have already paired.
   */
  setMarks(points: readonly Scene3DScanPoint[]): void;
  /**
   * Draws the scan's centreline — the scanner's path, simplified — through the cloud, in the
   * tiles' own metres, replacing the line drawn before; an empty list takes it away.
   */
  setCentreline(points: readonly Scene3DScanPoint[]): void;
  /**
   * Draws a cave's survey through the cloud, in the tiles' own metres, replacing the one drawn
   * before; null takes it away. While one is drawn, a click near one of its stations reports that
   * station — unless picking or the measure is on, which take the click for themselves.
   */
  setSurvey(survey: Scene3DScanSurvey | null): void;
  /**
   * Writes the names of these stations beside them, replacing the names written before. For the
   * few somebody asked about: the names of a whole survey cannot be read.
   */
  setSurveyLabels(stations: readonly string[]): void;
  /** Reports the station a click fell on. */
  subscribeSurveyPick(listener: (station: string) => void): () => void;
  /** Puts the camera a few metres from a station of the drawn survey, orbiting it. */
  goToSurveyStation(station: string): void;
}

/** A cave's survey as a scan's viewer draws it: stations, and the legs between them. */
export interface Scene3DScanSurvey {
  stations: readonly (Scene3DScanPoint & { name: string })[];
  /** The ends are places in the list of stations. */
  legs: readonly {
    from: number;
    to: number;
    /** Measured above ground; drawn weaker. */
    surface?: boolean;
    /** A colour of its own, as `#rrggbb`; the survey's own colour when left out. */
    color?: string;
  }[];
}

/**
 * A point of a scan in its own frame: metres from the tiles' zero point along the tiles' X, Y and
 * Z axes — the frame the tiles were written in, before anything said where on earth it is. This
 * is the frame a placement is fitted from, which is why a pick is reported in it and not in the
 * scene's synthetic world coordinates.
 */
export interface Scene3DScanPoint {
  x: number;
  y: number;
  z: number;
}

/**
 * A distance read off a scan: how many points have been taken, and the metres between them once
 * there are two. Points are taken on the depth the scene drew, so a click lands on the nearest
 * drawn point under the pointer — not on a point by identity, which a tiled cloud has no handle
 * for — and a click on the void takes nothing.
 */
export interface Scene3DMeasurement {
  points: 1 | 2;
  distanceM?: number;
}

// ---- a picture of the scene ---------------------------------------------------

/**
 * Taking what the scene is showing out of it, as a picture a viewer can keep.
 *
 * Two members rather than one, because a picture of the drawing surface is not the whole of what
 * is on screen. The credits the tile sources' licences ask for are drawn beside the surface, as
 * page elements, and are in no frame the surface can be asked for — so whoever saves a picture
 * has to be able to ask for them as well and put them into it.
 */
export interface Scene3DCapture {
  /**
   * The frame the scene is showing now, as a PNG of the drawing surface at its own pixel size.
   *
   * An implementation has to draw a frame and read it back within the one task. A drawing surface
   * of this kind is not kept between frames: once the browser has shown a frame the surface may be
   * cleared, and reading it at any later moment answers with a blank picture and no error.
   *
   * Rejects when the surface cannot be read — the scene has been closed, or the graphics context
   * is gone — which the caller is expected to tell the viewer rather than save an empty file.
   */
  captureImage(): Promise<Blob>;
  /**
   * The credits of everything the scene is drawing now, bottom layer first: each visible imagery
   * layer that has one, then the elevation model's. As configured, so an entry may carry markup;
   * a layer that is hidden, or was given no attribution, contributes nothing.
   */
  getVisibleCredits(): string[];
  /**
   * True when nothing the present view needs is still on its way: every ground tile in view with
   * its imagery, every model, every point cloud's tiles. Something that failed to arrive counts as
   * settled — it will not arrive, and whoever is waiting would wait for ever.
   *
   * A frame taken while this is false shows a scene still filling itself in, so whatever takes
   * frames one at a time — or loads a camera path before flying it — asks this first. It describes
   * the frame last drawn: a caller that has just moved the camera asks for a frame, lets it be
   * drawn, and only then asks.
   */
  isSettled(): boolean;
  /**
   * Fixes the drawing surface at exactly this many pixels, for a run of frames taken one by one.
   *
   * The surface is otherwise as large as its element, a pixel of the page to a pixel drawn. A
   * movie's frame has a size of its own — often larger than the window it is made in — so while a
   * capture is open each pixel of the element is drawn as however many frame pixels it takes.
   * Nothing on the page changes size; only what is drawn into the surface does, and with it how
   * long a frame takes to draw.
   *
   * The element must already have the frame's shape, because a surface is drawn at its element's
   * shape and a frame taken off any other would be a stretched picture. Throws when it has not,
   * when a capture is already open, when the scene has been closed, or when the surface cannot be
   * made that large; nothing is changed when it throws.
   */
  beginCapture(size: { width: number; height: number }): void;
  /**
   * Draws a frame now and hands back the drawing surface holding it.
   *
   * To be read — drawn into another canvas, handed to an encoder — before anything is awaited:
   * the surface is not kept between frames, and a read in any later task finds it blank and
   * reports nothing wrong. Throws when no capture is open, and when the surface is no longer the
   * size the capture fixed, which is what a window resized half-way through a movie looks like —
   * better a movie that stops than one whose frames change size.
   */
  captureFrame(): HTMLCanvasElement;
  /**
   * Puts the surface back to its element's own size and asks for a frame at it. Safe to call when
   * no capture is open, so whoever opened one can always call it on the way out.
   */
  endCapture(): void;
}

// ---- the machine it runs on ----------------------------------------------------

/** What the browser gave the scene to draw with. */
export interface Scene3DGraphics {
  webglVersion: 1 | 2;
  /**
   * The graphics card or software renderer, in the browser's own words. A browser may shorten or
   * generalise it, so it is for a person to read and never for code to branch on.
   */
  renderer: string;
}

/**
 * How much the ground asks of the machine: how coarse it may be drawn and how much of it is kept.
 * A member left out, or given something that is not a usable number, is at the scene's own setting.
 */
export interface Scene3DGroundDetail {
  /**
   * How far, in pixels, the drawn ground may be from its finest form before finer tiles are
   * fetched. More than 0; a larger number is coarser ground, fewer tiles and less memory.
   */
  maximumScreenSpaceError?: number;
  /**
   * How many ground tiles may be held in all, 0 or more, though never fewer than the view needs.
   * Fewer take less memory and are fetched again when the camera comes back. Tiles over the number
   * go the next time others are loaded, not at the moment it is set.
   */
  tileCacheSize?: number;
}

/**
 * What lights the things in the scene that take light: models, and tiles that carry no colours of
 * their own. The ground and its pictures are not lit.
 *
 * - `sun`: the sun of the moment, so the same model looks different by the hour.
 * - `camera`: a light at the viewer's eye, facing where they look, the same at every hour.
 */
export type Scene3DLight = 'sun' | 'camera';

/** What the scene was given to draw with, and how much of it the ground may take. */
export interface Scene3DMachine {
  /**
   * Which graphics the scene is drawing with, for a diagnostics screen or a problem report.
   *
   * Undefined when the scene can no longer say: it has been destroyed, or its graphics context was
   * lost, before anyone asked. An answer given once is kept, so a host that wants it in a report
   * about a lost context asks while the scene is still drawing.
   */
  getGraphics(): Scene3DGraphics | undefined;
  /**
   * Trades the look of the ground against memory and tiles fetched, for a device that is short of
   * either; undefined puts the scene's own settings back. Each call states the whole of it, so a
   * member left out does not keep what an earlier call gave it. A scene rebuilt after a lost
   * graphics context starts at its own settings again.
   */
  setGroundDetail(detail: Scene3DGroundDetail | undefined): void;
  /**
   * Chooses the light. A scene starts with the sun, and one rebuilt after a lost graphics context
   * starts with it again.
   */
  setLight(light: Scene3DLight): void;
}

// ---- the whole surface, and the part that exists today -----------------------

/** Everything a fully featured 3D scene owes the application. */
export interface Scene3DEngine
  extends Scene3DLifecycle,
    Scene3DImagery,
    Scene3DCamera,
    Scene3DCoordinates,
    Scene3DPicking,
    Scene3DVectorSources,
    Scene3DSurface,
    Scene3DTerrain,
    Scene3DVerticalExaggeration,
    Scene3DModels,
    Scene3DPointClouds,
    Scene3DCapture,
    Scene3DMachine {}

/**
 * The part of the contract that is implemented. It is a separate name rather than a set of
 * optional members so the compiler keeps telling the truth about what a caller can rely on: code
 * written against `Scene3DCore` compiles against the real scene, and code that reaches for a group
 * that has not been built fails to compile rather than failing at runtime.
 *
 * It currently names every group, which is a statement that the implementation is complete rather
 * than a reason to delete the distinction: the next group added to the contract is declared here
 * only once something provides it.
 */
export type Scene3DCore = Scene3DLifecycle &
  Scene3DImagery &
  Scene3DCamera &
  Scene3DCoordinates &
  Scene3DPicking &
  Scene3DVectorSources &
  Scene3DSurface &
  Scene3DTerrain &
  Scene3DVerticalExaggeration &
  Scene3DModels &
  Scene3DPointClouds &
  Scene3DCapture &
  Scene3DMachine;
