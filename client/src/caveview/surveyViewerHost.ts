// SPDX-License-Identifier: AGPL-3.0-or-later
import type { CaveViewer, Cv2Namespace } from './loadCaveView.ts';
import { pathOf, shortNameOf } from './modelParts.ts';
import type { CaveViewerFailure } from './viewerLifecycle.ts';

/**
 * One survey viewer as a place that shows a survey drives it, whichever viewer it is.
 *
 * This application shows a survey file in two viewers: the embedded one (CaveView.js), which has
 * every feature the application uses, and a second one (dankez-caveview, LochViewer), mounted in
 * the page as a library, which has some of them. A place that shows a survey — the model's own
 * window, the pane beside the map, the pop-out window, the page of an upload's results — offers
 * both where the second can do what that place cannot do without, and only one of the two is ever
 * mounted there: each holds a drawing context, out of a budget of a handful per page.
 *
 * <b>Nothing asks which viewer is mounted. It asks what the viewer can do.</b> Every decision a
 * place takes — offer the choice, show a control, answer a link — is read off a set of
 * {@link SurveyViewerFeature}s. The embedded viewer's set is stated here, because its build is
 * vendored and does not report one; the second viewer's is worked out from what it reports when it
 * starts, and narrowed by what the file on screen gives. A feature built for one viewer only is
 * then visibly missing from the other's set, instead of being a control that does nothing.
 *
 * <b>A station has one name, and it is the embedded viewer's.</b> Every anchor, pin, station
 * picture and reported position stores the dotted full path the embedded viewer uses. The second
 * viewer's readers produce the same path, and a browser test puts the same files through both to
 * hold them to it; where the two are not shown to agree for a format, the second viewer shows such
 * a file and names nothing in it (see {@link SurveyModelFacts.names}).
 */

/** Which of the two viewers. Used to choose what to mount and to remember a choice — never to decide a feature. */
export type SurveyViewerId = 'caveview' | 'lochviewer';

/** The viewers in the order a choice between them lists them: the embedded one first. */
export const SURVEY_VIEWERS: readonly SurveyViewerId[] = ['caveview', 'lochviewer'];

/**
 * What a viewer can do, in the terms the places ask in. Each names a whole behaviour a place
 * relies on, not a call:
 *
 * - `view` — a file is opened and drawn, turned, moved and zoomed.
 * - `toolbar` — the viewer's own row of controls over the model (layers, views, projection,
 *   colouring, whole screen).
 * - `stationPick`, `legPick`, `entrancePick` — a click on one is reported, by name.
 * - `stationList` — every station of the loaded file can be listed.
 * - `surveyTree` — the surveys of the file can be listed as a tree.
 * - `focus` — the camera flies to a named station or frames a named survey.
 * - `mark` — a named station is marked without moving the camera.
 * - `sections` — a named survey is hidden and shown again.
 * - `camera` — the view is read and set as a {@link SurveyCameraPose}.
 * - `labelScale` — how large station names are written can be set.
 * - `theme` — light or dark, following the application.
 * - `language` — the viewer's own words follow the application's language.
 * - `fullscreen` — the model can cover the screen.
 * - `stationMedia` — pictures linked to stations are marked and shown over the model.
 * - `compare` — several files are drawn as one model, or two viewers are kept in step.
 * - `liveMarkers`, `trails` — people and their routes are drawn on the model.
 * - `capture` — frames are rendered for a movie.
 * - `fullView` — the viewer's whole interface, with its own panels and toolbars, can be opened in a
 *   window of its own and continue there from where the reader is (see {@link SurveyViewerResume}).
 * - `wholeInterface` — the same whole interface shown in the place itself, over the same model, in
 *   place of the 3D view alone or its strip, and taken away again; what the reader set and where
 *   they were looking stay as they were (see {@link SurveyViewerControls}).
 */
export const SURVEY_VIEWER_FEATURES = [
  'view',
  'toolbar',
  'stationPick',
  'legPick',
  'entrancePick',
  'stationList',
  'surveyTree',
  'focus',
  'mark',
  'sections',
  'camera',
  'labelScale',
  'theme',
  'language',
  'fullscreen',
  'stationMedia',
  'compare',
  'liveMarkers',
  'trails',
  'capture',
  'fullView',
  'wholeInterface',
] as const;

export type SurveyViewerFeature = (typeof SURVEY_VIEWER_FEATURES)[number];

/**
 * What a viewer shows over its model: nothing (the 3D view alone), its small strip (`toolbar`), or
 * its whole interface with its panels and toolbars (`whole`, with the `wholeInterface` feature).
 */
export type SurveyViewerControls = 'none' | 'toolbar' | 'whole';

/**
 * What the embedded viewer can do. Stated rather than asked: its build is vendored with this
 * application, and every entry is a behaviour some page already relies on.
 *
 * <b>`camera` and `theme` are absent, and neither is an oversight.</b> The embedded viewer reads
 * and sets its view in units of its own — the point looked at as an offset from the model's centre
 * in heights of its container — which is what lets two of its own viewers be kept in step, and is
 * not the {@link SurveyCameraPose} of this seam; until its adapter converts between the two, it
 * does not claim the feature. And it takes its colours when it is built, not from the
 * application's light or dark.
 */
export const CAVEVIEW_FEATURES: ReadonlySet<SurveyViewerFeature> = new Set<SurveyViewerFeature>([
  'view',
  'toolbar',
  'stationPick',
  'legPick',
  'entrancePick',
  'stationList',
  'surveyTree',
  'focus',
  'mark',
  'sections',
  'labelScale',
  'language',
  'fullscreen',
  'stationMedia',
  'compare',
  'liveMarkers',
  'trails',
  'capture',
]);

/**
 * The features that are about station names: with a file whose stations a viewer cannot name the
 * way this application stores them, each of these is gone for that file, and the file is still
 * shown.
 */
export const FEATURES_NEEDING_NAMES: readonly SurveyViewerFeature[] = [
  'stationPick',
  'legPick',
  'stationList',
  'focus',
  'mark',
];

/** The features that are about the surveys of a file: gone for a file that has none to list. */
export const FEATURES_NEEDING_TREE: readonly SurveyViewerFeature[] = ['surveyTree', 'sections'];

/**
 * What a viewer can do with one file on screen: what its build can do, less what the file takes
 * away. A file never adds a feature.
 */
export function featuresWithModel(
  features: ReadonlySet<SurveyViewerFeature>,
  model: Pick<SurveyModelFacts, 'names' | 'tree'>,
): ReadonlySet<SurveyViewerFeature> {
  const left = new Set(features);
  if (!model.names) {
    FEATURES_NEEDING_NAMES.forEach((feature) => left.delete(feature));
  }
  if (!model.names || !model.tree) {
    FEATURES_NEEDING_TREE.forEach((feature) => left.delete(feature));
  }
  return left;
}

/**
 * A station, named the way every anchor, pin, station picture and reported position names it.
 *
 * <b>No coordinates, deliberately.</b> Both viewers can say where a station is in the file's own
 * coordinates, and nothing a place does with a station needs it: a station is linked, listed,
 * flown to and marked by its name. Leaving the position out keeps a referenced survey's
 * coordinates inside the viewer that already holds the whole file, rather than in the state of
 * every page that hears of a click.
 */
export interface SurveyStation {
  /**
   * The dotted full path — the names of the surveys the station lies in, from the outermost, then
   * its own — in the embedded viewer's spelling. The one string that is stored and passed back.
   */
  ref: string;
  /**
   * The same, split into its names, where the viewer knows the split: a name inside a path may
   * itself hold a full stop, so the split cannot be recovered from `ref`. Null where only the
   * string is known. Never stored.
   */
  path: readonly string[] | null;
  /** The station's own short name, for showing where the survey is understood. */
  name: string;
}

/** A station from a full path alone: its short name is what follows the last full stop. */
export function stationFromRef(ref: string): SurveyStation {
  return { ref, path: null, name: shortNameOf(ref) };
}

/**
 * The station an object of the embedded viewer stands for — what a click reports, or what its walk
 * over every station hands over — or null when it will not name itself.
 *
 * The embedded viewer hands over one dotted string and no split, so `path` is null and the short
 * name is read off the string; for a name holding a full stop of its own that short name is its
 * last part only. Nothing is keyed on it.
 */
export function stationFromCaveView(node: unknown): SurveyStation | null {
  const ref = pathOf(node);
  return ref === null ? null : stationFromRef(ref);
}

/** What is known of the file a viewer is showing. */
export interface SurveyModelFacts {
  /** The file's name as it was handed to the viewer. */
  name: string;
  /** The extension the reader was chosen by, lower case, with its full stop: `.lox`, `.3d`. */
  format: string;
  /** How many named stations it holds. */
  stations: number;
  /**
   * Whether its stations carry the names this application stores. False means viewing only: a
   * click names nothing, there is no list of stations, and a link to a station of the model cannot
   * be answered by this viewer.
   */
  names: boolean;
  /** Whether it has surveys to list, frame and hide. */
  tree: boolean;
}

/**
 * Where the camera looks from, how closely, at what, and with which projection — in units both
 * viewers can be asked in.
 *
 * Azimuth and polar are radians: azimuth about the vertical through the point looked at, from −π
 * to π, 0 looking north and −π/2 looking east; polar from looking straight down, so 0 is a plan.
 * `zoom` is 1 where the plan of the model just fits the viewer's element. `target` is the point
 * looked at in the file's own coordinates, metres east, north and up.
 */
export interface SurveyCameraPose {
  azimuth: number;
  polar: number;
  zoom: number;
  target: { x: number; y: number; z: number };
  projection: 'perspective' | 'orthographic';
}

/**
 * Where the reader is in a viewer, for the same viewer's whole interface to continue from in a
 * window of its own: the view, the station the place marked, and the viewer's own display options.
 *
 * Plain data, handed from one window of the application to another and never through an address:
 * the camera's `target` is a point in the file's own coordinates, and a marked station is a name
 * from a survey whose position may be withheld from whoever is shown the address. `options` is the
 * viewer's own and is handed back to it as it was read, unread by this application.
 */
export interface SurveyViewerResume {
  /** Null with no model drawn. */
  camera: SurveyCameraPose | null;
  /** The station the place marked (a link followed, a station asked for), else null. A reader's click is not a mark. */
  mark: string | null;
  options: Readonly<Record<string, unknown>>;
}

/** How a viewer is set up where it is mounted. Read when it is built; the setters follow changes. */
export interface SurveyViewerSetup {
  /**
   * The viewer's own row of controls over the model, and which edge it lies along — or null for
   * the 3D view alone. Asked for only of a viewer with the `toolbar` feature.
   */
  toolbar: { placement: 'top' | 'bottom' } | null;
  /** The application's language, as it names it (`ro`, `en-GB`). The viewer falls back by itself. */
  language: string;
  /** The application's light or dark. Ignored by a viewer without the `theme` feature. */
  theme: 'light' | 'dark';
  /** How large station names are written, as a multiple of the viewer's own size. */
  labelScale: number;
  /** Whether a click on a station also shows the viewer's own small card for it. */
  stationCard: boolean;
  /**
   * Whether the viewer's own row of controls offers its whole interface in a window, which the
   * place then opens on the `fullView` event. Asked for only of a viewer with the `fullView` feature
   * and a row of controls; a place showing the 3D view alone draws a button of its own and asks
   * {@link SurveyViewerHost.resumeState}.
   */
  fullView?: boolean;
}

/** How an open ended. `failure` null: it was replaced by a newer open, or called off — say nothing. */
export type SurveyViewerOpened =
  | { ok: true; model: SurveyModelFacts }
  | { ok: false; failure: CaveViewerFailure | null };

/**
 * How a move of the camera to a named part ended.
 *
 * - `shown` — the camera is there.
 * - `missing` — the model on screen does not hold what was named, or no model is on screen, or
 *   this file's stations cannot be named by this viewer. The reader who followed a link is owed
 *   this answer.
 * - `abandoned` — a later move replaced it, or the reader moved the model meanwhile. Ordinary use;
 *   it passes in silence. Anything a viewer fails with that is not recognised is this one, so that
 *   a reworded failure costs a notice not shown, never a notice that a working link is broken.
 */
export type SurveyFocusOutcome = 'shown' | 'missing' | 'abandoned';

export interface SurveyViewerEvents {
  /**
   * A station was clicked or tapped. `station` is null when the viewer cannot name it the way this
   * application stores names; the click happened and there is nothing to link or pin.
   */
  station: { station: SurveyStation | null };
  /** A passage leg between two named stations was clicked. Never raised for a splay. */
  leg: { from: SurveyStation; to: SurveyStation };
  /** An entrance marker was clicked; `label` is what the marker says. */
  entrance: { label: string };
  /**
   * The viewer stopped being able to show the model it had shown — its drawing context was taken
   * away. A failure of an open is that open's own answer and is not repeated here.
   */
  failed: { failure: CaveViewerFailure };
  /**
   * The reader pressed the viewer's own whole-screen control, and the viewer leaves the doing to
   * the page: `on` is the state asked for. Raised only by a viewer that does not cover the screen
   * by itself — the page then puts the element holding the viewer, with whatever it draws over the
   * model, over the whole screen, or takes it back. A browser grants the whole screen only inside
   * a press, so the listener asks for it at once, not after anything it has to wait for.
   */
  fullscreen: { on: boolean };
  /**
   * The reader pressed the viewer's own control for its whole interface (asked for with
   * {@link SurveyViewerSetup.fullView}); `resume` is where the reader is. Raised inside the press, and
   * a browser opens a window only then, so the listener opens it at once, before anything it would
   * have to wait for.
   */
  fullView: { resume: SurveyViewerResume };
}

/**
 * A mounted viewer, as a place drives it. Every member is safe to call whatever the viewer can do:
 * one it lacks the feature for answers as "nothing there" — an empty list, null, false, `missing`
 * — and never throws. A place still reads {@link SurveyViewerHost.features} first, because a
 * control that would do nothing must not be drawn.
 */
export interface SurveyViewerHost {
  /**
   * What this viewer can do now: what its build can do, less what the file on screen takes away
   * (see {@link featuresWithModel}). A new set after every open; compare by contents.
   */
  features(): ReadonlySet<SurveyViewerFeature>;
  /** The file on screen, or null with none. */
  model(): SurveyModelFacts | null;
  /** Subscribes; the answer unsubscribes. Nothing is raised after `destroy()`. */
  on<K extends keyof SurveyViewerEvents>(
    type: K,
    listener: (event: SurveyViewerEvents[K]) => void,
  ): () => void;
  /**
   * Shows a file from its bytes; the extension of `name` chooses the reader. The viewer is never
   * given the file's address: a survey is read by a signed address whose token is the whole of its
   * protection, so the page reads it and hands over what it read. Never rejects.
   *
   * With `resume`, the file is shown as another viewer of the same file left it: its options and
   * mark as the model comes in, its view once the model is drawn — the open answers after both.
   */
  open(file: { name: string; bytes: ArrayBuffer }, resume?: SurveyViewerResume): Promise<SurveyViewerOpened>;
  /** Every named station of the file on screen; empty with none and without `stationList`. */
  stations(): readonly SurveyStation[];
  /**
   * Flies to a station, marking it unless `mark` is false, or frames a survey. `ref` is a stored
   * path, passed exactly as stored: the match is exact, and never looser in one viewer than in the
   * other, or the same link would land in one and miss in the other. Never rejects.
   */
  focus(
    target: { kind: 'station' | 'survey'; ref: string },
    options?: { mark?: boolean },
  ): Promise<SurveyFocusOutcome>;
  /** Marks a named station without moving the camera, or takes the mark off with null. False for a name the model lacks. */
  mark(ref: string | null): boolean;
  /** Null with no model, while the viewer is not displayed, and without `camera`. */
  camera(): SurveyCameraPose | null;
  /**
   * Where the reader is, for a place that opens the viewer's whole interface in a window with a
   * button of its own: null with no model and without `fullView`.
   */
  resumeState(): SurveyViewerResume | null;
  /** Sets the view at once; a part left out stays. False where `camera()` would answer null. */
  setCamera(pose: Partial<SurveyCameraPose>): boolean;
  /**
   * What is shown over the model, switched on the viewer as it stands: the model, the view and the
   * reader's settings stay. A level the viewer lacks the feature for is not asked of it.
   */
  setControls(controls: SurveyViewerControls): void;
  setLabelScale(scale: number): void;
  setLanguage(language: string): void;
  setTheme(theme: 'light' | 'dark'): void;
  /** Sizes the drawing to the viewer's element as it is now, for a page that has just laid itself out again. */
  resize(): void;
  /** Ends the viewer and gives its drawing context back at once. Safe to call twice. */
  destroy(): void;
}

/**
 * The embedded viewer behind the same interface: a viewer already built and loading through the
 * shared viewer lifecycle, wrapped — the lifecycle keeps the download, the build and the disposal,
 * so `destroy()` here is the function that lifecycle answered with.
 *
 * Not written yet, because nothing needs it: the embedded viewer's panel drives its viewer
 * directly and keeps doing so. It is what that panel's picking, listing and link answering move
 * onto if they are ever to be shared with the second viewer's panel. What each member is, for
 * whoever writes it:
 *
 * - `features()` — {@link CAVEVIEW_FEATURES}; the embedded viewer names the stations of every
 *   format it reads, so no file narrows it.
 * - `on('station' | 'leg' | 'entrance')` — its `station` event's `node` through
 *   {@link stationFromCaveView}; its `leg` event's `leg.start()` and `leg.end()` the same way, and
 *   nothing when either end will not name itself (a splay); its `entrance` event's `displayName`.
 *   `handled` is left alone on all three, so the viewer still selects what was clicked. It never
 *   raises `fullscreen`: its toolbar covers the screen with the viewer's own element.
 * - `open()` — a `File` made of the bytes handed to the viewer's UI, answered by `newCave` carrying
 *   a survey, or by `clear` with no `newCave` after it, which is the unreadable file.
 * - `stations()` — its walk over every station, each through {@link stationFromCaveView}.
 * - `focus()` — its two moves; a rejection that names nothing in the model is `missing`, any other
 *   is `abandoned` (the one rule for telling them apart lives beside the viewer's own types).
 * - `mark()` — its highlight, and its clearing.
 * - `camera()`, `setCamera()` — <b>the part that is not a rename.</b> Its viewpoint gives the point
 *   looked at as an offset from the model's centre in heights of the container at a zoom of 1;
 *   the pose here gives it in the file's coordinates. Converting needs the model's centre and how
 *   many metres one container height is at that zoom, and that the two viewers measure azimuth
 *   from the same direction — each to be shown by a test that sets one viewer from the other and
 *   compares what is drawn, before `camera` is added to the embedded viewer's features.
 * - `setLabelScale()`, `setLanguage()` — its label scale property; its language is an option of
 *   its construction, so a change of language is a new viewer, as it is today.
 * - `resumeState()` — null, and `fullView` never raised: it has no other interface to open.
 */
export type CreateCaveViewHost = (
  viewer: CaveViewer,
  cv2: Cv2Namespace,
  stop: () => void,
) => SurveyViewerHost;
