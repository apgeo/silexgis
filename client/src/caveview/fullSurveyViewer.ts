// SPDX-License-Identifier: AGPL-3.0-or-later
import type { SurveyCameraPose, SurveyViewerResume } from './surveyViewerHost.ts';

/**
 * A survey viewer's whole interface — its panels and toolbars — in a browser window of its own,
 * opened from a place that shows the 3D view alone or with its small strip, and continuing there
 * from where the reader was.
 *
 * <b>The address names the survey and nothing else.</b> The window reads the survey file itself,
 * from the same id the pop-out window's address already carries, so a reader who may not see the
 * survey gets nothing from the window either. Where the reader was — the view, whose target is a
 * point in the file's own coordinates, and a marked station's name — is handed from the window
 * that opened it to that one window, by a message between two pages of this origin, and is never
 * written into an address, a history entry or storage. A window reloaded, or opened with no
 * window behind it, opens at the model's own view.
 *
 * <b>Why a message, and not something shared.</b> Each window is its own copy of the application,
 * so nothing held in memory reaches the other. A channel every window of the origin listens on
 * would tell every open tab where this reader is looking; storage would keep it after the window
 * is gone and hand it to a reload. A message to the one window just opened, accepted only from that
 * window and this origin, reaches exactly the page it is for, once.
 */

/**
 * What the window shows: a survey model, the model an upload's run produced, or that model read
 * through the upload's public link, for a reader without an account (`id` is then the link's token).
 */
export interface FullSurveyViewerSource {
  kind: 'model' | 'upload' | 'publicUpload';
  id: string;
}

/** The window's first word to the window that opened it: it is listening, and may be sent the state. */
export const FULL_VIEWER_LISTENING = 'silexgis-survey-viewer:listening';
/** The opener's answer: where the reader was. */
export const FULL_VIEWER_RESUME = 'silexgis-survey-viewer:resume';

/** How long an opener waits for its window to say it is listening — long enough for a slow start. */
const OPENER_WAITS_MS = 60_000;
/** How long a window waits for the state before it opens at the model's own view. */
const WINDOW_WAITS_MS = 5_000;

/** The window's address. */
export function fullSurveyViewerPath(source: FullSurveyViewerSource): string {
  // A public link's window is a page of that link, opened by the same token and answered by the
  // same rules as the link's other pages; the signed-in window's route asks for an account.
  if (source.kind === 'publicUpload') {
    return `/p/survey/${encodeURIComponent(source.id)}/full`;
  }
  return `/survey-viewer/${source.kind}/${encodeURIComponent(source.id)}`;
}

/**
 * The window's name, which brings the same window back when the same survey is asked for again. A
 * public link's token is left out: a window's name can outlive the page it was given for.
 */
function windowName(source: FullSurveyViewerSource): string {
  return source.kind === 'publicUpload' ? 'silexgis-survey-viewer-public' : `silexgis-survey-viewer-${source.kind}-${source.id}`;
}

/** The hand-over still waiting for each window, by its name: a window opened again is handed only the latest. */
const waiting = new Map<string, () => void>();

/**
 * Opens the window for `source` and hands it `resume` once it says it is listening.
 *
 * Called from the reader's press, and nothing may be awaited before it: a browser opens a window
 * only within a press. The window is named after what it shows, so asking again for the same
 * survey brings that window back, reloaded at where the reader is now, rather than piling up
 * windows. False when the browser opened none (a blocker).
 */
export function openFullSurveyViewer(source: FullSurveyViewerSource, resume: SurveyViewerResume | null): boolean {
  const name = windowName(source);
  waiting.get(name)?.();
  const opened = window.open(fullSurveyViewerPath(source), name, 'popup,width=1280,height=860');
  if (opened === null) {
    return false;
  }
  if (resume === null) {
    return true;
  }
  const origin = window.location.origin;
  const answer = (event: MessageEvent) => {
    if (event.source !== opened || event.origin !== origin || !isMessage(event.data, FULL_VIEWER_LISTENING)) {
      return;
    }
    stop();
    opened.postMessage({ type: FULL_VIEWER_RESUME, resume }, origin);
  };
  const timer = window.setTimeout(() => stop(), OPENER_WAITS_MS);
  const stop = () => {
    window.removeEventListener('message', answer);
    window.clearTimeout(timer);
    if (waiting.get(name) === stop) {
      waiting.delete(name);
    }
  };
  waiting.set(name, stop);
  window.addEventListener('message', answer);
  return true;
}

/**
 * In the window: says to the window that opened it that it is listening, and answers with the
 * state that window hands back — or null with no opener, an answer that is not a state, or none in
 * time.
 */
export function resumeFromOpener(own: Window = window, waitMs = WINDOW_WAITS_MS): Promise<SurveyViewerResume | null> {
  const opener = own.opener as Window | null;
  if (opener === null || opener === undefined) {
    return Promise.resolve(null);
  }
  const origin = own.location.origin;
  return new Promise((resolve) => {
    const settle = (resume: SurveyViewerResume | null) => {
      own.removeEventListener('message', heard);
      own.clearTimeout(timer);
      resolve(resume);
    };
    const heard = (event: MessageEvent) => {
      if (event.source !== opener || event.origin !== origin || !isMessage(event.data, FULL_VIEWER_RESUME)) {
        return;
      }
      settle(parseResume((event.data as { resume?: unknown }).resume));
    };
    const timer = own.setTimeout(() => settle(null), waitMs);
    own.addEventListener('message', heard);
    try {
      opener.postMessage({ type: FULL_VIEWER_LISTENING }, origin);
    } catch {
      // An opener that has gone, or navigated elsewhere, answers nothing; the wait ends on its own.
    }
  });
}

function isMessage(data: unknown, type: string): boolean {
  return typeof data === 'object' && data !== null && (data as { type?: unknown }).type === type;
}

const finite = (value: unknown): value is number => typeof value === 'number' && Number.isFinite(value);

function parseCamera(value: unknown): SurveyCameraPose | null | undefined {
  if (value === null) {
    return null;
  }
  if (typeof value !== 'object') {
    return undefined;
  }
  const pose = value as Partial<Record<keyof SurveyCameraPose, unknown>>;
  const target = pose.target as Partial<Record<'x' | 'y' | 'z', unknown>> | null | undefined;
  if (
    !finite(pose.azimuth) ||
    !finite(pose.polar) ||
    !finite(pose.zoom) ||
    typeof target !== 'object' ||
    target === null ||
    !finite(target.x) ||
    !finite(target.y) ||
    !finite(target.z) ||
    (pose.projection !== 'perspective' && pose.projection !== 'orthographic')
  ) {
    return undefined;
  }
  return {
    azimuth: pose.azimuth,
    polar: pose.polar,
    zoom: pose.zoom,
    target: { x: target.x, y: target.y, z: target.z },
    projection: pose.projection,
  };
}

/**
 * A handed-over state, or null for anything that is not one — refused whole rather than used in
 * part, so a window never lands at a view half of which is somebody else's.
 */
export function parseResume(value: unknown): SurveyViewerResume | null {
  if (typeof value !== 'object' || value === null) {
    return null;
  }
  const { camera, mark, options } = value as Record<string, unknown>;
  const pose = parseCamera(camera);
  if (
    pose === undefined ||
    (mark !== null && typeof mark !== 'string') ||
    typeof options !== 'object' ||
    options === null ||
    Array.isArray(options)
  ) {
    return null;
  }
  return { camera: pose, mark: mark as string | null, options: { ...(options as Record<string, unknown>) } };
}
