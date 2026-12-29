// SPDX-License-Identifier: AGPL-3.0-or-later
import { SECOND_VIEWER_FEATURES } from './secondViewerHost.ts';
import {
  CAVEVIEW_FEATURES,
  SURVEY_VIEWERS,
  type SurveyViewerFeature,
  type SurveyViewerId,
} from './surveyViewerHost.ts';

/**
 * Which viewer a place that shows a survey may show it in, and which one it starts with.
 *
 * <b>One rule for every place, read off what a viewer can do.</b> Each place states what it cannot
 * do without and what else it uses. A viewer that lacks something of the first kind is not offered
 * there at all — the place keeps the embedded viewer and draws no choice. One that lacks something
 * of the second kind is offered, and the place leaves that control out, or says the other viewer
 * has it; a control is never drawn to do nothing.
 */

/**
 * The places that show a survey in either viewer:
 *
 * - `modelWindow` — the model over the whole window, opened from a cave's page or from the map.
 * - `mapPane` — the model docked beside the map.
 * - `popOutWindow` — the model in a browser window of its own, following the main window.
 * - `uploadResult` — the page of an upload's results, signed in or by its public link.
 * - `joinPick` — the two surveys of a join, where a station is chosen by pointing at it.
 *
 * A place that draws a party on the model, plays a trip back or renders a movie is not listed: it
 * mounts the embedded viewer, and is added here by the change that teaches it to mount either.
 */
export type SurveyViewerPlace = 'modelWindow' | 'mapPane' | 'popOutWindow' | 'uploadResult' | 'joinPick';

interface PlaceNeeds {
  /** What the place cannot do without: a viewer lacking any of it is not offered here. */
  required: readonly SurveyViewerFeature[];
  /** What the place also uses: under a viewer lacking it, that control is absent, and said to be. */
  used: readonly SurveyViewerFeature[];
}

/**
 * What each place needs of a viewer.
 *
 * - The model's window is where a part of the survey is linked by pointing at it, where a station
 *   is pressed to pin it on a scanned map, and where a link to a station of this model lands; it
 *   gives the viewer room for its own controls. Without picking a station, flying to one, or those
 *   controls, it is not that window. Picking a leg, the list a station is found in by name, the
 *   size of the names, the pictures linked to stations and a second survey beside the first are
 *   each one thing in it that can be missing.
 * - The pane beside the map and the pop-out window exist to be pointed at: a link to a station or
 *   a survey of the model flies there. The pop-out also flies the main window's map to an entrance
 *   clicked in it — an entrance that cannot be clicked leaves it a window that follows and never
 *   leads, which is half of what it is for, so that is required there too.
 * - The page of an upload's results only shows what a run produced. The viewer's controls are
 *   used where it has them.
 * - A join's models are there to be pointed at: a station pressed is offered as one end of the tie,
 *   and one chosen in the list is flown to. A viewer that can do neither helps nobody there, since
 *   the list does the whole job without it.
 */
export const PLACE_NEEDS: Readonly<Record<SurveyViewerPlace, PlaceNeeds>> = {
  modelWindow: {
    required: ['view', 'toolbar', 'stationPick', 'focus'],
    used: ['legPick', 'stationList', 'labelScale', 'fullscreen', 'stationMedia', 'compare'],
  },
  mapPane: {
    required: ['view', 'focus'],
    used: ['compare'],
  },
  popOutWindow: {
    required: ['view', 'focus', 'entrancePick'],
    used: ['compare'],
  },
  uploadResult: {
    required: ['view'],
    used: ['toolbar', 'labelScale', 'fullscreen'],
  },
  joinPick: {
    required: ['view', 'stationPick', 'focus'],
    used: ['toolbar', 'legPick', 'stationList', 'labelScale', 'fullscreen'],
  },
};

export interface SurveyViewerOffer {
  /** Whether the viewer may be shown at the place. */
  offered: boolean;
  /** What the place cannot do without and the viewer lacks. Empty when offered. */
  missing: readonly SurveyViewerFeature[];
  /** What the place also uses and the viewer lacks: each such control is left out, and said to be. */
  without: readonly SurveyViewerFeature[];
}

/** What a place makes of a viewer that can do `features`. */
export function surveyViewerOffer(
  place: SurveyViewerPlace,
  features: ReadonlySet<SurveyViewerFeature>,
): SurveyViewerOffer {
  const needs = PLACE_NEEDS[place];
  const missing = needs.required.filter((feature) => !features.has(feature));
  return {
    offered: missing.length === 0,
    missing,
    without: needs.used.filter((feature) => !features.has(feature)),
  };
}

/**
 * What a place does without for the file on screen, beyond what it already did without for the
 * viewer: the features the file took away. A file never withdraws the viewer — it was offered on
 * what its build can do, the reader chose it, and the file is still shown — so what the place
 * required and the file took away is listed here with the rest, to be left out and said.
 */
export function lostToTheFile(
  place: SurveyViewerPlace,
  built: ReadonlySet<SurveyViewerFeature>,
  withModel: ReadonlySet<SurveyViewerFeature>,
): readonly SurveyViewerFeature[] {
  const needs = PLACE_NEEDS[place];
  return [...needs.required, ...needs.used].filter(
    (feature) => built.has(feature) && !withModel.has(feature),
  );
}

/** What each viewer is taken to be able to do before one is mounted. */
export const EXPECTED_FEATURES: Readonly<Record<SurveyViewerId, ReadonlySet<SurveyViewerFeature>>> = {
  caveview: CAVEVIEW_FEATURES,
  lochviewer: SECOND_VIEWER_FEATURES,
};

/**
 * The viewers a place can show, in the order a choice lists them. One means there is no choice to
 * draw. The embedded viewer is always among them, whatever the rule says of it: it is what every
 * place was built on, and the one a place falls back to.
 */
export function viewersOfferedAt(
  place: SurveyViewerPlace,
  features: Readonly<Record<SurveyViewerId, ReadonlySet<SurveyViewerFeature>>> = EXPECTED_FEATURES,
): readonly SurveyViewerId[] {
  return SURVEY_VIEWERS.filter(
    (viewer) => viewer === 'caveview' || surveyViewerOffer(place, features[viewer]).offered,
  );
}

/**
 * The viewer somebody last chose, from whatever was stored: one of the two, or the embedded one.
 *
 * Storage is outside the application's control — an older version, a newer one, a hand in the
 * developer tools — so anything that is not one of the two names is no choice at all, and the
 * reader who never chose gets the embedded viewer.
 */
export function storedSurveyViewer(stored: unknown): SurveyViewerId {
  return SURVEY_VIEWERS.find((viewer) => viewer === stored) ?? 'caveview';
}

/** The viewer a place opens in: the one preferred where the place offers it, else the embedded one. */
export function viewerToShow(
  preferred: SurveyViewerId,
  offered: readonly SurveyViewerId[],
): SurveyViewerId {
  return offered.includes(preferred) ? preferred : 'caveview';
}
