// SPDX-License-Identifier: AGPL-3.0-or-later
import type {
  Controller,
  LoadedInfo,
  MountOptions,
  ReadyInfo,
  StationInfo,
  StationPick,
  ViewOptions,
} from './lochviewer';
import { dankezErrorCode, dankezViewerFailure, dankezViewerLanguage } from './loadDankezCaveView.ts';
import { FORMATS_WITH_AGREED_NAMES, SECOND_VIEWER_DECLARED } from './secondViewerRelease.ts';
import {
  featuresWithModel,
  type SurveyCameraPose,
  type SurveyFocusOutcome,
  type SurveyModelFacts,
  type SurveyStation,
  type SurveyViewerControls,
  type SurveyViewerEvents,
  type SurveyViewerFeature,
  type SurveyViewerHost,
  type SurveyViewerOpened,
  type SurveyViewerResume,
  type SurveyViewerSetup,
} from './surveyViewerHost.ts';

/**
 * The second viewer (dankez-caveview, LochViewer) behind the interface a place drives a survey
 * viewer through.
 *
 * The library answers `mount()` with a controller and says what its build can do when it is ready.
 * This turns that into the features the places ask in, maps its stations into the one name this
 * application stores, and turns its error codes into outcomes — so a place holds no knowledge of
 * the library's own vocabulary, and nothing outside this file reads its capability names.
 */

/**
 * What each feature needs of the library: the capability names it reports when ready, all of them,
 * and for some an option key it must also honour. A feature absent from this table is one the
 * second viewer does not have in any build this application has been written against.
 *
 * `compare` needs several files drawn as one model and a survey's extent, on top of what linked
 * views need; `stationMedia`, `liveMarkers`, `trails` and `capture` each name the library's own
 * group of the same purpose. None of those is in the build vendored today, and each arrives by the
 * library reporting it — not by a change here.
 */
const FEATURE_NEEDS: Partial<
  Record<SurveyViewerFeature, { capabilities: readonly string[]; option?: string }>
> = {
  view: { capabilities: ['open'] },
  toolbar: { capabilities: ['chrome.compact'] },
  stationPick: { capabilities: ['stationPick'] },
  legPick: { capabilities: ['legPick'] },
  entrancePick: { capabilities: ['entrancePick'] },
  stationList: { capabilities: ['stationList'] },
  surveyTree: { capabilities: ['surveyTree'] },
  focus: { capabilities: ['focus'] },
  mark: { capabilities: ['mark'] },
  sections: { capabilities: ['sections'] },
  camera: { capabilities: ['camera'] },
  labelScale: { capabilities: ['options'], option: 'stationLabelScale' },
  theme: { capabilities: ['theme'] },
  language: { capabilities: ['language'] },
  fullscreen: { capabilities: ['fullscreen'] },
  stationMedia: { capabilities: ['stationMedia'] },
  compare: { capabilities: ['multiFile', 'sectionBounds', 'camera', 'sections'] },
  liveMarkers: { capabilities: ['liveMarkers'] },
  trails: { capabilities: ['trails'] },
  capture: { capabilities: ['capture'] },
  // The strip's own control, the whole interface to show in the window, and the view and the
  // options to read where the reader is and set them again there.
  fullView: { capabilities: ['fullInterface', 'chrome.full', 'camera', 'options'] },
  // The whole interface in the place itself: the library switches its level on the viewer as it
  // stands, so nothing is handed over and only the level is needed.
  wholeInterface: { capabilities: ['chrome.full'] },
};

/** What a build of the library can do, from what it reports when it is ready. */
export function secondViewerFeatures(ready: {
  capabilities: readonly string[];
  options: readonly string[];
}): ReadonlySet<SurveyViewerFeature> {
  const reported = new Set(ready.capabilities);
  const honoured = new Set<string>(ready.options);
  const features = new Set<SurveyViewerFeature>();
  for (const [feature, needs] of Object.entries(FEATURE_NEEDS) as [
    SurveyViewerFeature,
    { capabilities: readonly string[]; option?: string },
  ][]) {
    if (
      needs.capabilities.every((name) => reported.has(name)) &&
      (needs.option === undefined || honoured.has(needs.option))
    ) {
      features.add(feature);
    }
  }
  return features;
}

export { FORMATS_WITH_AGREED_NAMES, SECOND_VIEWER_DECLARED };

/** What the second viewer is expected to be able to do, before one is mounted. */
export const SECOND_VIEWER_FEATURES: ReadonlySet<SurveyViewerFeature> = secondViewerFeatures(SECOND_VIEWER_DECLARED);

/**
 * What is known of a file the library has loaded. Its stations have names this application may
 * store only when the library says so for this file <em>and</em> the format is one the two viewers
 * were shown to agree on.
 */
export function modelFacts(
  loaded: Pick<LoadedInfo, 'name' | 'format' | 'stations' | 'stationRefs' | 'surveyTree'>,
  agreed: ReadonlySet<string> = FORMATS_WITH_AGREED_NAMES,
): SurveyModelFacts {
  const format = loaded.format.toLowerCase();
  return {
    name: loaded.name,
    format,
    stations: loaded.stations,
    names: loaded.stationRefs && agreed.has(format),
    tree: loaded.surveyTree,
  };
}

/**
 * The station a click in the library reported, or null for one it cannot name. The library's
 * `ref` is already the stored spelling; nothing is rebuilt from its other names — its Therion
 * spelling (`name@inner.outer`) differs in which surveys it includes and cannot be reversed.
 */
export function stationFromPick(pick: Pick<StationPick, 'ref' | 'path' | 'name'>): SurveyStation | null {
  return pick.ref === null || pick.ref.length === 0
    ? null
    : { ref: pick.ref, path: pick.path, name: pick.name };
}

/** A station of the library's list. */
export function stationFromInfo(info: Pick<StationInfo, 'ref' | 'path' | 'name'>): SurveyStation {
  return { ref: info.ref, path: info.path, name: info.name };
}

/**
 * How a move the library refused ended, from its code. Only the codes that mean "not there" are
 * `missing` — the name is not in the model, there is no model, or this file's stations have no
 * names; every other code, known or not, is `abandoned` and passes in silence.
 */
export function focusOutcome(code: string | undefined): Exclude<SurveyFocusOutcome, 'shown'> {
  return code === 'not_found' || code === 'no_model' || code === 'unsupported' ? 'missing' : 'abandoned';
}

/**
 * What the library is mounted with for a place's setup.
 *
 * - The controls over the model are the library's small strip, or nothing. Its whole interface is
 *   a page of words and is not asked for here.
 * - Which controls the strip holds is left to the library: it leaves out what the model has
 *   nothing behind, and folds the rest into menus by the width it is given and by whether a finger
 *   is pointing — the choice this application makes by hand for the embedded viewer's toolbar.
 * - Its own ways of opening and closing a file stay off: the model on screen is the page's.
 * - The whole screen is asked of the page (`host`), not taken by the viewer's element: what the
 *   page draws over the model — its own controls, a notice — lives outside that element and would
 *   be left behind.
 * - The viewer starts in one colour, as it does by itself; the reader picks a colouring from the
 *   strip.
 * - Where the place asks for it, the strip offers the whole interface in a window: the library
 *   only says so when pressed, and the place opens the window.
 */
export function secondViewerMountOptions(
  setup: SurveyViewerSetup,
  features: ReadonlySet<SurveyViewerFeature> = SECOND_VIEWER_FEATURES,
): MountOptions {
  const toolbar = features.has('toolbar') ? setup.toolbar : null;
  return {
    chrome: toolbar === null ? 'none' : 'compact',
    ...(toolbar === null ? {} : { toolbarPlacement: toolbar.placement }),
    ...(toolbar !== null && setup.fullView === true && features.has('fullView') ? { fullInterface: 'host' as const } : {}),
    language: dankezViewerLanguage(setup.language, null),
    fileControls: false,
    fullscreen: 'host',
    stationPopup: setup.stationCard,
    ...(features.has('theme') ? { theme: setup.theme } : {}),
    ...(features.has('labelScale') ? { view: { stationLabelScale: setup.labelScale } } : {}),
  };
}

/**
 * What the library is mounted with in a window of its own, opened to show its whole interface: its
 * panels and toolbars, filling the window, its whole-screen control taking the screen itself (the
 * window holds nothing else to take along), and the station card on, since only a signed-in reader
 * reaches the window. Opening and closing files stays off: the window shows the survey it was
 * opened for.
 */
export function secondViewerWindowOptions(setup: Pick<SurveyViewerSetup, 'language' | 'theme'>): MountOptions {
  return {
    chrome: 'full',
    fullscreen: 'self',
    fileControls: false,
    language: dankezViewerLanguage(setup.language, null),
    theme: setup.theme,
    stationPopup: true,
  };
}

/**
 * Wraps a mounted, ready viewer of the library.
 *
 * `ready` is what that viewer reported — `await controller.whenReady()` — so the features are this
 * viewer's own, whatever {@link SECOND_VIEWER_DECLARED} predicted. `agreed` is the list of formats
 * whose names may be stored; a test passes its own.
 */
export function createSecondViewerHost(
  controller: Controller,
  ready: ReadyInfo,
  agreed: ReadonlySet<string> = FORMATS_WITH_AGREED_NAMES,
): SurveyViewerHost {
  const built = secondViewerFeatures(ready);
  let model: SurveyModelFacts | null = null;
  let stations: readonly SurveyStation[] | null = null;
  /** The station this host last marked on the model on screen, for {@link SurveyViewerHost.resumeState}. */
  let marked: string | null = null;
  /** What an open under way continues from, set on the model as the library says it is in. */
  let resuming: SurveyViewerResume | null = null;
  let opening = 0;
  let destroyed = false;
  const listeners: { [K in keyof SurveyViewerEvents]: Set<(event: SurveyViewerEvents[K]) => void> } = {
    station: new Set(),
    leg: new Set(),
    entrance: new Set(),
    failed: new Set(),
    fullscreen: new Set(),
    fullView: new Set(),
  };
  const emit = <K extends keyof SurveyViewerEvents>(type: K, event: SurveyViewerEvents[K]) => {
    if (!destroyed) {
      [...listeners[type]].forEach((listener) => listener(event));
    }
  };
  const has = (feature: SurveyViewerFeature) =>
    (model === null ? built : featuresWithModel(built, model)).has(feature);
  /** A call on a viewer that may have been ended, or may refuse: its answer, or the fallback. */
  const attempt = <T>(call: () => T, fallback: T): T => {
    if (destroyed) {
      return fallback;
    }
    try {
      return call();
    } catch {
      return fallback;
    }
  };

  const off = [
    controller.on('station', (pick) => {
      // Reported with no station where the file's names may not be stored, so a place can say
      // that this viewer only shows this file rather than seem to ignore the click.
      emit('station', { station: has('stationPick') ? stationFromPick(pick) : null });
    }),
    controller.on('leg', (leg) => {
      if (has('legPick') && leg.from.length > 0 && leg.to.length > 0) {
        emit('leg', {
          from: { ref: leg.from, path: leg.fromPath, name: leg.fromPath.at(-1) ?? leg.from },
          to: { ref: leg.to, path: leg.toPath, name: leg.toPath.at(-1) ?? leg.to },
        });
      }
    }),
    controller.on('entrance', (entrance) => {
      if (entrance.label.length > 0) {
        emit('entrance', { label: entrance.label });
      }
    }),
    controller.on('fullscreen', (state) => {
      // Mounted with the whole screen left to the page, the library only says what its control
      // asked for; a state it reports without `requested` is the screen's own news, not a request.
      //
      // HARD PART: the page has to ask the browser for the whole screen inside the reader's press.
      // The library raises this from its control's own press handler, so a listener that calls
      // `requestFullscreen()` straight away is still inside it; one that waits for a render is not.
      if (state.requested === true) {
        emit('fullscreen', { on: state.on });
      }
    }),
    controller.on('fullInterface', (request) => {
      // Passed on within the library's own press handler, so the listener can still open a window.
      emit('fullView', { resume: { camera: request.camera, mark: request.mark, options: { ...request.options } } });
    }),
    // HARD PART: the options and the mark have to be on the model before its first frame is drawn,
    // or the window shows a frame of the opening view first; the library raises `loaded` before its
    // open answers, which is the moment.
    controller.on('loaded', () => {
      if (resuming === null) {
        return;
      }
      const { options, mark } = resuming;
      attempt(() => controller.setOptions(options as Partial<ViewOptions>), undefined);
      if (mark !== null && attempt(() => controller.markStation(mark), false)) {
        marked = mark;
      }
    }),
    // The model on screen is gone the moment another is asked for, and so is everything said of it.
    controller.on('closed', () => {
      model = null;
      stations = null;
      marked = null;
    }),
    controller.on('error', (info) => {
      // A failure of an open is that open's own answer, given by its promise below. What arrives
      // with no open under way is the viewer losing the model it was showing.
      //
      // HARD PART: the library gives no way to tell, from the event alone, a failure of an open
      // from a failure beside one — its `openId` is only known to the caller once the open has
      // answered. Counting opens under way is right for one open at a time, which is all a place
      // makes; a drawing context lost while an open is under way is reported by that open failing.
      if (opening > 0) {
        return;
      }
      const failure = dankezViewerFailure(info.code);
      if (failure !== null) {
        model = null;
        stations = null;
        marked = null;
        emit('failed', { failure });
      }
    }),
  ];

  return {
    features: () => (model === null ? built : featuresWithModel(built, model)),
    model: () => model,
    on: (type, listener) => {
      listeners[type].add(listener);
      return () => {
        listeners[type].delete(listener);
      };
    },
    open: async (file, resume): Promise<SurveyViewerOpened> => {
      if (destroyed) {
        return { ok: false, failure: null };
      }
      opening += 1;
      resuming = resume ?? null;
      try {
        const loaded = await controller.open(file);
        // Ended while the file was being read: nobody is listening for the answer.
        if (destroyed) {
          return { ok: false, failure: null };
        }
        model = modelFacts(loaded, agreed);
        stations = null;
        if (resume?.camera) {
          // The view is set once the model is drawn: until then the library frames it afresh.
          try {
            await controller.whenDrawn();
          } catch {
            // Refused when the model went before a frame of it was drawn: the view below then sets nothing.
          }
          if (destroyed) {
            return { ok: false, failure: null };
          }
          attempt(() => controller.setCamera(resume.camera!), false);
        }
        return { ok: true, model };
      } catch (error) {
        return { ok: false, failure: destroyed ? null : dankezViewerFailure(dankezErrorCode(error)) };
      } finally {
        opening -= 1;
        resuming = null;
      }
    },
    stations: () => {
      if (model === null || !has('stationList')) {
        return [];
      }
      // The library answers one list per model; mapped once, for a place that asks on every render.
      stations ??= attempt(() => controller.getStations().map(stationFromInfo), []);
      return stations;
    },
    focus: async (target, options): Promise<SurveyFocusOutcome> => {
      if (destroyed) {
        return 'abandoned';
      }
      if (!has('focus') || (target.kind === 'survey' && !has('surveyTree'))) {
        return 'missing';
      }
      try {
        if (target.kind === 'survey') {
          await controller.focusSurvey(target.ref);
        } else {
          const mark = options?.mark ?? true;
          await controller.focusStation(target.ref, { mark });
          if (mark) {
            marked = target.ref;
          }
        }
        return 'shown';
      } catch (error) {
        return focusOutcome(dankezErrorCode(error));
      }
    },
    mark: (ref) => {
      if (!has('mark')) {
        return false;
      }
      if (ref === null) {
        attempt(() => controller.clearMark(), undefined);
        marked = null;
        return true;
      }
      const done = attempt(() => controller.markStation(ref), false);
      if (done) {
        marked = ref;
      }
      return done;
    },
    resumeState: (): SurveyViewerResume | null => {
      if (model === null || !has('fullView')) {
        return null;
      }
      return {
        camera: attempt(() => controller.getCamera(), null),
        mark: marked,
        options: attempt<Readonly<Record<string, unknown>>>(() => ({ ...controller.getOptions() }), {}),
      };
    },
    camera: (): SurveyCameraPose | null => (has('camera') ? attempt(() => controller.getCamera(), null) : null),
    setCamera: (pose) => (has('camera') ? attempt(() => controller.setCamera(pose), false) : false),
    setControls: (controls: SurveyViewerControls) => {
      const level = { none: 'none', toolbar: 'compact', whole: 'full' } as const;
      const needs = { none: null, toolbar: 'toolbar', whole: 'wholeInterface' } as const;
      const needed = needs[controls];
      if (needed === null || built.has(needed)) {
        attempt(() => controller.setChrome(level[controls]), undefined);
      }
    },
    setLabelScale: (scale) => {
      if (built.has('labelScale')) {
        attempt(() => controller.setOptions({ stationLabelScale: scale }), undefined);
      }
    },
    setLanguage: (language) => {
      attempt(() => controller.setLanguage(dankezViewerLanguage(language, ready.languages)), undefined);
    },
    setTheme: (theme) => {
      if (built.has('theme')) {
        attempt(() => controller.setTheme(theme), undefined);
      }
    },
    resize: () => attempt(() => controller.resize(), undefined),
    destroy: () => {
      if (destroyed) {
        return;
      }
      destroyed = true;
      off.forEach((unsubscribe) => unsubscribe());
      (Object.keys(listeners) as (keyof SurveyViewerEvents)[]).forEach((type) => listeners[type].clear());
      model = null;
      stations = null;
      marked = null;
      controller.destroy();
    },
  };
}
