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
    /** Upper limit of the drawing pixel ratio. */
    pixelRatioCap?: number;
    powerPreference?: 'default' | 'high-performance' | 'low-power';
    /** 'dark', 'light', or either with colours replaced. */
    theme?: Theme;
    /** The options the first model is shown with. */
    view?: Partial<ViewOptions>;
    /** Which controls the compact strip holds, in order. */
    compactControls?: readonly CompactControl[];
    toolbarPlacement?: 'top' | 'bottom';
    /** What the viewer's fullscreen control does. */
    fullscreen?: 'self' | 'host' | 'off';
    /** Whether a click on a station also shows the viewer's own small station card. */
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
    colors?: Partial<Record<'background' | 'legs' | 'splays' | 'stations' | 'stationLabels' | 'scraps' | 'box', string>>;
};
export type CompactControl = 'stations' | 'stationLabels' | 'splays' | 'walls' | 'scraps' | 'entrances' | 'viewPlan' | 'viewNorth' | 'viewEast' | 'viewSouth' | 'viewWest' | 'projection' | 'shading' | 'fullscreen';
/** Level views are named by the way the camera faces: 'north' looks north. */
export type ViewName = 'plan' | 'north' | 'east' | 'south' | 'west' | 'below' | 'iso';
export type Shading = 'height' | 'single' | 'survey' | 'length' | 'inclination' | 'depth';
/** What `setOptions` takes. A build honours the keys it lists in `ready.options`. */
export interface ViewOptions {
    legs: boolean;
    splays: boolean;
    surfaceLegs: boolean;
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
    close(): void;
    getOptions(): ViewOptions;
    setOptions(options: Partial<ViewOptions>): {
        ignored: string[];
    };
    setTheme(theme: Theme): void;
    setView(name: ViewName, options?: {
        animate?: boolean;
    }): Promise<void>;
    resetView(options?: {
        animate?: boolean;
    }): Promise<void>;
    getCamera(): CameraPose | null;
    setCamera(pose: Partial<CameraPose>): boolean;
    setFullscreen(on: boolean): Promise<boolean>;
    getSurveyTree(): SurveyNode | null;
    getStations(): readonly StationInfo[];
    getStation(ref: StationRef): StationInfo | null;
    resolveRef(text: string): {
        kind: 'station' | 'survey';
        ref: string;
        path: string[];
    } | null;
    focusStation(ref: StationRef, options?: {
        mark?: boolean;
        closeUp?: boolean;
        span?: number;
        keepView?: boolean;
    }): Promise<StationInfo>;
    focusSurvey(ref: StationRef): Promise<SurveyNode>;
    markStation(ref: StationRef): boolean;
    clearMark(): void;
    setSectionVisible(ref: StationRef, visible: boolean): boolean;
    showAllSections(ref?: StationRef): boolean;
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
    /** A station was clicked or tapped; never on a press alone, never at the end of a drag. */
    station: StationPick;
    progress: {
        openId: number;
        phase: 'reading' | 'parsing' | 'building';
    };
    closed: Record<string, never>;
    leg: {
        from: string;
        to: string;
        fromPath: string[];
        toPath: string[];
        pointer: Pointer;
    };
    entrance: {
        ref: string;
        path: string[];
        label: string;
        x: number;
        y: number;
        z: number;
        pointer: Pointer;
    };
    view: {
        pose: CameraPose;
        reason: 'user' | 'view' | 'focus';
    };
    options: {
        changed: Partial<ViewOptions>;
    };
    fullscreen: {
        on: boolean;
        requested?: boolean;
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
export interface ReadyInfo {
    /** `API_VERSION`. */
    api: number;
    viewer: 'dankez-caveview';
    /** For a log line, never for a decision. */
    version: string;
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
export interface LoadedInfo {
    openId: number;
    name: string;
    /** '.lox', '.3d', '.plt', '.ply', '.stl'. */
    format: string;
    /** Named stations. */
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
