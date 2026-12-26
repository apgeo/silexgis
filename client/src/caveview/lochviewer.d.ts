// SPDX-License-Identifier: MIT
// The declarations of the dankez-caveview (LochViewer) library, copied unchanged from the
// `lochviewer.d.ts` of the release vendored under public/dankez-caveview/lib/ — everything below
// these lines is that file byte for byte, which `loadDankezCaveView.test.ts` checks. A new release
// replaces this file with its own copy.

/** Raised when the interface changes in a way a host must know about; additions do not raise it. */
export declare const API_VERSION = 1;
export type ChromeLevel = 'full' | 'compact' | 'none';
export interface MountOptions {
    /**
     * How much of the viewer's own interface is shown. Default 'none': a host that forgets the option
     * gets the 3D view alone.
     */
    chrome?: ChromeLevel;
    /**
     * Two-letter code. A code with no catalogue falls back to 'en', which is also the default. The
     * browser's language and any stored choice are never consulted.
     */
    language?: string;
    /**
     * The folder the viewer fetches its own workers, fonts and textures from. Default: the folder the
     * library file itself was loaded from. An http or https address on the page's own origin (workers
     * start from nowhere else), with no query and no fragment; anything else fails `mount` with
     * `invalid_argument`. The library file itself must also be served from the page's own origin,
     * whatever this says: its lazily loaded parts always come from beside it.
     */
    assetBase?: string;
    /** Needed only by a host that reads the canvas back itself. Default false. */
    preserveDrawingBuffer?: boolean;
    /**
     * Whether the full interface offers its own ways of opening a model (a file chooser, a file
     * dropped on it) and of closing the one on screen. Default false: in a host the model on screen
     * is the host's.
     */
    fileControls?: boolean;
    /**
     * Upper limit of the drawing pixel ratio, from 0.5 to 4. Default 1.5. The viewer draws at the
     * screen's ratio up to this, at 1 on a screen of 1.5 or less, and at 1 for a large model.
     */
    pixelRatioCap?: number;
    /** Default 'default'. */
    powerPreference?: 'default' | 'high-performance' | 'low-power';
    /** 'dark' (the default), 'light', or either with colours replaced. */
    theme?: Theme;
    /**
     * The options the viewer starts with, and the first model is shown with; keys this build does not
     * honour are left alone. Without `shading` a viewer starts in one colour ('single').
     */
    view?: Partial<ViewOptions>;
    /**
     * Which controls the compact strip holds, in order; a control the model has nothing behind is left
     * out. Left out: the viewer chooses by its width and the pointer, grouping the layers and the views
     * into two menus when a row of single buttons would not fit.
     */
    compactControls?: readonly CompactControl[];
    /**
     * Which row the compact interface starts with: 'strip' (the default), the small strip; or 'slim',
     * the slim toolbar grown from it, with all the views, more layers, measuring between stations, a
     * depth slice and a "More" panel of settings. The reader switches between the two with the
     * `slimToolbar` control (see `compactControls`), and `setCompactToolbar` does from the host. The
     * slim toolbar lays itself out by its width and the pointer; a host's `compactControls` list is
     * read there only for whether it names `slimToolbar`, which offers the way back to the strip.
     */
    compactToolbar?: CompactToolbar;
    /** Where the compact strip lies. Default 'top'. */
    toolbarPlacement?: 'top' | 'bottom';
    /**
     * What the viewer's fullscreen control and `setFullscreen` do. 'self' (the default): the mount
     * element goes fullscreen. 'host': only a `fullscreen` event with `requested: true` is raised,
     * asking for the other state than the screen is in (the mount element, or an element of the
     * host's it lies in, being in the whole screen counts as on). 'off': no control in the compact
     * strip or the full interface, and `setFullscreen` answers false.
     */
    fullscreen?: 'self' | 'host' | 'off';
    /**
     * Whether the compact strip offers to open the viewer's whole interface in a window of its own.
     * 'host': the strip shows the control (the strip chooses its place, or a host's `compactControls`
     * list does), and pressing it raises only a `fullInterface` event: the host opens the window and
     * mounts the viewer there with `chrome: 'full'`. The viewer itself never opens a window. 'off'
     * (the default): no control. Never shown in the full interface itself, nor with `chrome: 'none'`.
     */
    fullInterface?: 'host' | 'off';
    /**
     * Controls of the full interface a host leaves out, because its page cannot serve them (a phone's
     * web view that hands a download or a file chooser to no one, say). Each group left out or true
     * is offered; false takes its controls out of the toolbar, the side panel and their menus. A key
     * that is no group, or a value that is not true or false, fails `mount` with `invalid_argument`.
     * Read at every chrome level and acted on in 'full' only, so it holds after `setChrome('full')`.
     * A build that takes it lists the capability `fullControls`.
     */
    fullControls?: FullControls;
    /**
     * Whether a click on a station also shows the viewer's own small station card. Default true for
     * 'full' and 'compact', false for 'none'.
     */
    stationPopup?: boolean;
    /** The only way a feature may reach a network. */
    fetcher?: (request: {
        purpose: 'terrain' | 'mapTexture' | 'crs';
        url: string;
    }) => Promise<ArrayBuffer | null>;
    /** Who draws a clicked station picture. */
    stationMediaPopup?: 'viewer' | 'host';
}
export type Theme = 'dark' | 'light' | {
    base: 'dark' | 'light';
    /**
     * Each colour is `#rgb`, `#rrggbb`, a numeric `rgb()`/`rgba()`/`hsl()`/`hsla()` or a CSS colour
     * name; an alpha is dropped. Anything else (`var()`, `currentColor`, `color-mix()`, `oklch()`…)
     * fails with `invalid_argument`.
     */
    colors?: Partial<Record<'background' | 'legs' | 'splays' | 'stations' | 'stationLabels' | 'scraps' | 'box', string>>;
};
export interface FullControls {
    /** Everything that saves a file through a download: the PNG screenshot, the WebM recording, a saved plan map. */
    export?: boolean;
    /** Adding an image or a terrain file to the surface, and every other file chooser of the full interface but the model's own (`fileControls`). */
    surfaceImage?: boolean;
    /** The interface language buttons of the toolbar and of the side panel; the host's `language` and `setLanguage` still apply. */
    languages?: boolean;
}
export type CompactControl = 'stations' | 'stationLabels' | 'splays' | 'walls' | 'scraps' | 'entrances' | 'viewPlan' | 'viewNorth' | 'viewEast' | 'viewSouth' | 'viewWest' | 'projection' | 'shading' | 'fullscreen' | 'fullInterface' | 'about' | 'slimToolbar';
export type CompactToolbar = 'strip' | 'slim';
/** Level views are named by the way the camera faces: 'north' looks north. */
export type ViewName = 'plan' | 'north' | 'east' | 'south' | 'west' | 'below' | 'iso';
export type Shading = 'height' | 'single' | 'survey' | 'length' | 'inclination' | 'depth';
/** What `setOptions` takes. A build honours the keys it lists in `ready.options`. */
export interface ViewOptions {
    legs: boolean;
    splays: boolean;
    surfaceLegs: boolean;
    /** The station squares. They only draw: a station is clicked, and reported, with them off too. */
    stations: boolean;
    stationLabels: boolean;
    entrances: boolean;
    /** Passage walls built from the survey. */
    walls: boolean;
    /** The drawn walls a .lox carries. */
    scraps: boolean;
    box: boolean;
    grid: boolean;
    /** Compass and scale bar. */
    hud: boolean;
    shading: Shading;
    projection: 'perspective' | 'orthographic';
    autoRotate: boolean;
    /** -1 to 1; the sign is the direction. */
    autoRotateSpeed: number;
    stationLabelScale: number;
    verticalScale: number;
    lineWidth: number;
    terrain: boolean;
    liveMarkerLabels: boolean;
    liveMarkerLabelSize: number | null;
    liveMarkerLabelBacking: boolean;
    /** Milliseconds. */
    liveMarkerMoveTime: number;
    liveMarkerClusterLabel: 'count' | 'labels';
}
/**
 * A station or a survey, named by its full path: the names of the surveys it lies in, from the
 * outermost, then its own. Either the path joined with full stops or its parts.
 */
export type StationRef = string | readonly string[];
export interface Controller {
    /** Resolves once the viewer may be used; rejects when it cannot start (`webgl_unavailable`). */
    whenReady(): Promise<ReadyInfo>;
    /** Null before `ready`. */
    getCapabilities(): ReadyInfo | null;
    /** Subscribes; the answer unsubscribes. */
    on<K extends keyof ControllerEvents>(type: K, listener: (event: ControllerEvents[K]) => void): () => void;
    /**
     * Shows a model. The extension of `name` picks the reader. Resolves with what `loaded` carries,
     * rejects with a `ControllerError`; an open replaced by a newer one rejects with `superseded`.
     * An open made before `ready` is held and started at `ready`.
     */
    open(file: {
        name: string;
        bytes: ArrayBuffer | Uint8Array;
    }): Promise<LoadedInfo>;
    setChrome(level: ChromeLevel): void;
    /**
     * Shows the small strip or the slim toolbar in the compact interface; kept while another chrome
     * level is shown, and applied when it is 'compact' again. Raises no `compactToolbar` event.
     */
    setCompactToolbar(toolbar: CompactToolbar): void;
    /** Which of the two rows the compact interface shows, or would show at the level 'compact'. */
    getCompactToolbar(): CompactToolbar;
    setLanguage(code: string): void;
    /**
     * Sizes the drawing surface to the mount element as it is now. The viewer also watches the
     * element itself; this is for a host that restyles and must not wait a frame.
     */
    resize(): void;
    /**
     * Ends workers, gives the drawing context back at once, takes everything out of the mount
     * element's shadow root and removes every listener. Safe to call twice. Afterwards every other
     * call fails with `destroyed`.
     */
    destroy(): void;
    /**
     * Resolves when the first frame of the model on screen (or of the one being opened) has been
     * drawn, with its `openId`; at once when that has happened already. Rejects `no_model` with no
     * model and no open under way, `superseded` when another open replaces it, `cancelled` when it is
     * taken off first. The same moment raises the `drawn` event.
     */
    whenDrawn(): Promise<{
        openId: number;
    }>;
    /** Takes the model off (raising `closed`), and ends an open under way (it rejects `cancelled`). */
    close(): void;
    /** The options as they are now. Answers without a model too. */
    getOptions(): ViewOptions;
    /**
     * Keys this build does not honour, and keys that are no option, are left alone and named in the
     * answer. A value of the wrong kind fails `invalid_argument`, and nothing is changed.
     */
    setOptions(options: Partial<ViewOptions>): {
        ignored: string[];
    };
    setTheme(theme: Theme): void;
    /**
     * Turns to a named view of the whole model. `animate` (default true) moves there over about two
     * thirds of a second. Resolves when the camera is at rest; rejects `superseded` (a later view or
     * focus, or `setCamera`), `cancelled` (the reader moved the model meanwhile), `no_model`.
     */
    setView(name: ViewName, options?: {
        animate?: boolean;
    }): Promise<void>;
    /** The view a freshly loaded model opens in: 'iso', framing the model. */
    resetView(options?: {
        animate?: boolean;
    }): Promise<void>;
    /** Null with no model, and while the mount element is not displayed. */
    getCamera(): CameraPose | null;
    /**
     * At once, with no animation, ending a move in flight. A part left out stays. Raises no `view`
     * event. `projection` is the `projection` option, and raises no `options` event either; a pose
     * given with it is set on the camera of that projection, which is in place from the next frame.
     * A zoom is brought within 0.001 to 100,000. False where `getCamera()` would answer null; a pose
     * that is not an object, or a value that is not a finite number, fails `invalid_argument`.
     */
    setCamera(pose: Partial<CameraPose>): boolean;
    /**
     * Resolves true when the state asked for was reached. Under `fullscreen: 'host'` it raises the
     * request event, only for a state the screen is not in and not again while a request made within
     * the last second waits for its answer, and resolves false; under 'off' it resolves false. A browser grants the whole
     * screen only during a press by the reader, so a call from elsewhere may resolve false.
     */
    setFullscreen(on: boolean): Promise<boolean>;
    /** Null with no model, and for a format with no hierarchy. The root is the file's, `ref` ''. */
    getSurveyTree(): SurveyNode | null;
    /** The model's stations (see above). Empty with no model, and for a format without station names. */
    getStations(): readonly StationInfo[];
    /** The station with exactly this path, case and spaces as they are. */
    getStation(ref: StationRef): StationInfo | null;
    /**
     * Reads a name a person or another program wrote — a full path, Therion's `name@inner.outer`, or a
     * path written against a survey inside or outside the one loaded — and answers the one station or
     * survey it names. Of a text of several names at least two must match: the last alone does not.
     * Null for none, and for more than one.
     */
    resolveRef(text: string): {
        kind: 'station' | 'survey';
        ref: string;
        path: string[];
    } | null;
    /**
     * Flies to a station, looking from where the camera looks now: the model is never turned, so
     * `keepView` changes nothing. `mark` (default true) also puts the mark on it. `closeUp` moves in
     * until about 15 metres are in view, `span` until about that many metres are (brought within
     * 0.01 to 10,000,000); neither moves out.
     * Rejects `not_found`, `no_model`, `superseded`, `cancelled`, `invalid_argument` (a span that is
     * not a number above 0).
     */
    focusStation(ref: StationRef, options?: {
        mark?: boolean;
        closeUp?: boolean;
        span?: number;
        keepView?: boolean;
        animate?: boolean;
    }): Promise<StationInfo>;
    /** Frames a named survey with everything in it, from where the camera looks now. */
    focusSurvey(ref: StationRef, options?: {
        animate?: boolean;
    }): Promise<SurveyNode>;
    /** One mark at a time, without moving the camera. False for a name the model lacks. */
    markStation(ref: StationRef): boolean;
    clearMark(): void;
    /**
     * Hides or shows a named survey with everything inside it: its legs, stations, labels, entrances
     * and scraps. Showing a survey inside a hidden one shows it and leaves the rest of that one hidden,
     * the legs and stations of its own included.
     * False for a name that is no survey.
     */
    setSectionVisible(ref: StationRef, visible: boolean): boolean;
    /** Shows every survey, or every survey in the one named. False for a name that is no survey. */
    showAllSections(ref?: StationRef): boolean;
    /** The paths of the surveys hidden, each named once: a survey inside a hidden one is not listed. */
    getHiddenSections(): string[][];
    addLiveMarker(id: string, at: MarkerPlace, options?: LiveMarkerOptions): LiveMarker | null;
    moveLiveMarker(id: string, at: MarkerPlace, options?: LiveMarkerOptions): LiveMarker | null;
    removeLiveMarker(id: string): boolean;
    clearLiveMarkers(): void;
    getLiveMarkers(): readonly LiveMarker[];
    setLiveMarkerClusterLabel(label: ((markers: readonly LiveMarker[]) => string | string[] | null) | null): void;
    addTrail(id: string, refs: readonly StationRef[], options?: TrailOptions): Trail | null;
    updateTrail(id: string, refs: readonly StationRef[] | null, options?: TrailOptions): Trail | null;
    setTrailProgress(id: string, fraction: number): Trail | null;
    removeTrail(id: string): boolean;
    clearTrails(): void;
    getTrails(): readonly Trail[];
    setStationMedia(media: Record<string, readonly MediaEntry[]>): void;
    setStationMediaSource(source: (station: StationInfo) => readonly MediaEntry[] | null): void;
    clearStationMedia(): void;
    setStationMediaMarkers(on: boolean): void;
    openMany(files: readonly {
        name: string;
        bytes: ArrayBuffer | Uint8Array;
        label?: string;
        color?: string;
    }[]): Promise<LoadedInfo>;
    getSectionBounds(ref: StationRef): {
        min: Xyz;
        max: Xyz;
    } | null;
    getSectionColor(ref: StationRef): string | null;
    beginCapture(options: {
        width: number;
        height: number;
        background?: string;
    }): {
        width: number;
        height: number;
    };
    captureFrame(options?: {
        azimuth?: number;
        polar?: number;
        advance?: number;
        into?: CanvasRenderingContext2D;
    }): CapturedFrame;
    endCapture(): void;
    isCapturing(): boolean;
    getStationSplays(ref: StationRef): Xyz[];
    getScreenPosition(ref: StationRef, offset?: Xyz): {
        x: number;
        y: number;
    } | null;
}
export interface Xyz {
    x: number;
    y: number;
    z: number;
}
/**
 * Azimuth and polar are radians: azimuth about the vertical through the point looked at, -π to π;
 * polar from looking straight down, 0 is a plan view. `zoom` is 1 where the plan of the model just
 * fits the mount element. `target` is in the file's own coordinates.
 */
export interface CameraPose {
    azimuth: number;
    polar: number;
    zoom: number;
    target: Xyz;
    projection: 'perspective' | 'orthographic';
}
export interface StationInfo {
    /** The name a host stores and passes back. */
    ref: string;
    /** The same, split: survey names from the outermost, then the station. */
    path: string[];
    /** The last component. */
    name: string;
    /** The file's own coordinates, metres: east, north, up. */
    x: number;
    y: number;
    z: number;
    entrance?: boolean;
    fixed?: boolean;
    comment?: string;
}
export interface SurveyNode {
    name: string;
    ref: string;
    path: string[];
    /** Named stations in it and below it. */
    stations: number;
    children: SurveyNode[];
}
/** A station, or a point offset from one. */
export type MarkerPlace = StationRef | {
    station: StationRef;
    offset: Xyz;
};
export interface LiveMarkerOptions {
    label?: string | readonly string[];
    sublabel?: string | readonly string[];
    color?: string;
    duration?: number;
    /** JSON-serialisable, handed back untouched. */
    payload?: unknown;
}
export interface LiveMarker {
    id: string;
    ref: string;
    label: string | readonly string[];
    sublabel?: string | readonly string[];
    color?: string;
    payload?: unknown;
    resolved: boolean;
    labelShift?: number;
}
export interface TrailOptions {
    color?: string;
    width?: number;
    style?: 'solid' | 'dashed';
    visible?: boolean;
    progress?: number;
    payload?: unknown;
}
export interface Trail {
    id: string;
    resolved: boolean;
    points: readonly {
        ref: string;
        resolved: boolean;
        atLength: number | null;
    }[];
    gaps: number;
    lengthM: number;
    progress: number;
    visible: boolean;
    payload?: unknown;
}
export interface MediaEntry {
    url: string;
    thumbnailUrl?: string;
    caption?: string;
    documentId?: string;
}
export interface CapturedFrame {
    canvas: HTMLCanvasElement;
    azimuth: number;
    polar: number;
    moving: boolean;
}
export interface ControllerEvents {
    /** The viewer may be used. Never raised inside `mount()`: it comes in a later task. */
    ready: ReadyInfo;
    loaded: LoadedInfo;
    error: ErrorInfo;
    /**
     * A station was clicked or tapped; never on a press alone, never at the end of a drag. For a file
     * whose `stationRefs` is true, only one of `getStations()`. Whether the station squares are shown
     * (`stations`) does not matter.
     */
    station: StationPick;
    /**
     * Which part of an open is under way: the bytes being read, the reader at work, the scene being
     * built. `fraction` (0 to 1) comes with some of the reader's, where it knows how far it is.
     */
    progress: {
        openId: number;
        phase: 'reading' | 'parsing' | 'building';
        fraction?: number;
    };
    /** The model was taken off: `close()`, or a new open starting while one was shown. */
    closed: Record<string, never>;
    /** The first frame of a model has been drawn: what is on screen now is the model. */
    drawn: {
        openId: number;
    };
    /**
     * A passage leg was clicked, where no station was near enough. Raised for a file whose
     * `stationRefs` is true, for a leg CaveView.js also takes for a passage leg, when both its ends are
     * stations of `getStations()`. `survey` is the survey it was measured in.
     */
    leg: {
        from: string;
        to: string;
        fromPath: string[];
        toPath: string[];
        survey: string;
        surveyPath: string[];
        pointer: Pointer;
    };
    /** An entrance marker the file flags was clicked, at a station of `getStations()`. `label` is what the marker says. */
    entrance: {
        ref: string;
        path: string[];
        label: string;
        x: number;
        y: number;
        z: number;
        pointer: Pointer;
    };
    /**
     * The view changed other than by `setCamera`: the reader moved the model ('user'), a named view
     * ended ('view', the viewer's own view controls included), a focus ended ('focus'). Raised when
     * the camera comes to rest, never per frame, never by the slow turn.
     */
    view: {
        pose: CameraPose;
        reason: 'user' | 'view' | 'focus';
    };
    /**
     * The reader changed options with the viewer's own controls (never by `setOptions`), or an open
     * changed them (a point cloud turns stations off, the next survey model turns them back on): told
     * once the open has ended, after `loaded`.
     */
    options: {
        changed: Partial<ViewOptions>;
    };
    /** The mount element went fullscreen or came out; `requested` is the control pressed under 'host'. */
    fullscreen: {
        on: boolean;
        requested?: boolean;
    };
    /**
     * The reader pressed the compact strip's "open the full viewer" control (`fullInterface: 'host'`).
     * Carries what a viewer mounted with `chrome: 'full'` in the host's new window needs to continue
     * from the same place; the host hands it the same model's bytes itself. Raises no `view`.
     */
    fullInterface: FullInterfaceRequest;
    /**
     * The reader switched the compact interface between the small strip and the slim toolbar, with
     * the `slimToolbar` control; never raised by `setCompactToolbar`. A host that wants the reader's
     * choice kept passes it as `compactToolbar` the next time it mounts a viewer.
     */
    compactToolbar: {
        toolbar: CompactToolbar;
    };
    liveMarker: {
        ids: string[];
        pointer: Pointer;
    };
    mediaOpen: {
        ref: string;
        index: number;
        entry: MediaEntry;
    };
}
export type Pointer = 'mouse' | 'touch' | 'pen';
/**
 * Where the reader is, for a viewer in another window to continue from. To resume: mount with
 * `chrome: 'full'`, `open` the same bytes, then `setOptions(options)` and `markStation(mark)`, and
 * once the model is drawn (`whenDrawn()`) `setCamera(camera)`.
 */
export interface FullInterfaceRequest {
    /** What `getCamera()` answers; null with no model drawn. */
    camera: CameraPose | null;
    /** The station the host marked (`markStation`, `focusStation`), or null. */
    mark: string | null;
    /** What `getOptions()` answers. */
    options: ViewOptions;
    /** The colouring, the same as `options.shading`. */
    shading: Shading;
}
export interface ReadyInfo {
    /** `API_VERSION`. */
    api: number;
    viewer: 'dankez-caveview';
    /** For a log line, never for a decision. */
    version: string;
    /** Which release of the fork this build is, and what it is based on: for a host's own "about" text. */
    build: BuildInfo;
    /** The groups of calls and events that work in this build. */
    capabilities: readonly string[];
    /**
     * By extension, with the dot: what this build can say about a file of that kind before one is
     * loaded. `stationRefs` answers "does this format give full station names".
     */
    formats: Record<string, {
        stations: boolean;
        stationRefs: boolean;
        surveyTree: boolean;
    }>;
    languages: readonly string[];
    shadings: readonly Shading[];
    options: readonly (keyof ViewOptions)[];
}
/**
 * Where a build comes from, as the viewer's "About" panel shows it. Addresses are written without
 * their scheme (`github.com/owner/name`); none of them is ever requested.
 */
export interface BuildInfo {
    /** The fork's release this build belongs to, as `v2.5.15-slx.10`. */
    release: string;
    /** The package's version, which is the upstream release the fork is based on. */
    version: string;
    /** The fork's commit the build was made from, short; null where the build did not come from a git checkout. */
    commit: string | null;
    /** The day that commit was made, YYYY-MM-DD: when the fork was last updated. Null with no commit. */
    commitDate: string | null;
    /** Where the fork is kept, and the branch its releases come from. */
    repository: string;
    branch: string;
    /** The upstream release the fork is based on: its commit and the day it was made. */
    upstream: {
        name: string;
        repository: string;
        branch: string;
        version: string;
        commit: string;
        date: string;
    };
    /** The project the upstream application itself grew out of. */
    origin: {
        name: string;
        repository: string;
    };
}
export interface LoadedInfo {
    openId: number;
    name: string;
    /** '.lox', '.3d', '.plt', '.ply', '.stl'. */
    format: string;
    /** The stations `getStations()` lists for this file; for a format without station names, the named points. */
    stations: number;
    /** Legs, splays included. */
    segments: number;
    /** Whether this file's stations carry a full name a host may store. False: viewing only. */
    stationRefs: boolean;
    surveyTree: boolean;
    /** The option keys this model has something behind, so a host hides a control with nothing to show. */
    layers: readonly (keyof ViewOptions)[];
    /** The file's own coordinates. */
    bounds: {
        min: Xyz;
        max: Xyz;
    };
}
export interface StationPick {
    /**
     * The station's full path joined with full stops: the name to store and pass back. Null for a
     * file whose `stationRefs` is false: the click is reported, but there is no name a host may store.
     */
    ref: string | null;
    /** The same, split; a name inside it may itself contain a full stop. */
    path: string[] | null;
    /** The station's own short name, for showing. */
    name: string;
    /** Therion's spelling, `name@inner.outer`, where the format keeps the surveys. For showing. */
    qualifiedName?: string;
    /** The file's own coordinates, metres: east, north, up. */
    x: number;
    y: number;
    z: number;
    pointer: Pointer;
}
export type ErrorCode = 'unsupported_format' | 'unreadable' | 'empty_model' | 'worker_failed' | 'superseded' | 'cancelled' | 'no_model' | 'not_found' | 'unsupported' | 'invalid_argument' | 'destroyed' | 'webgl_unavailable' | 'context_lost' | 'internal' | 'network_blocked' | 'capture_busy' | 'capture_size';
export interface ErrorInfo {
    code: ErrorCode;
    openId?: number;
    detail?: string;
}
/** What a failed call throws or rejects with. */
export declare class ControllerError extends Error {
    readonly code: ErrorCode;
    readonly detail?: string;
    constructor(code: ErrorCode, detail?: string);
}

/**
 * Mounts a viewer in an element of the host page and answers the controller the page drives it
 * with. The viewer fills the element, which the page gives a size; it lives in a shadow root on
 * the element, so the page's styles and the viewer's do not meet.
 */
export declare function mount(el: HTMLElement, options?: MountOptions): Controller;
