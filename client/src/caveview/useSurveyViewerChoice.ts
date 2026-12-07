// SPDX-License-Identifier: AGPL-3.0-or-later
import { useCallback, useMemo, useState } from 'react';
import { useUiPrefsStore } from '../stores/uiPrefsStore.ts';
import type { SurveyViewerId } from './surveyViewerHost.ts';
import {
  storedSurveyViewer,
  viewerToShow,
  viewersOfferedAt,
  type SurveyViewerPlace,
} from './surveyViewerPlaces.ts';

export interface SurveyViewerChoice {
  /** The viewer this place shows now. Exactly one is mounted. */
  viewer: SurveyViewerId;
  /** The viewers this place can show, in the order a choice lists them. One: draw no choice. */
  offered: readonly SurveyViewerId[];
  /** The reader chose: this place shows it, and it is the one the next place opens in. */
  choose(viewer: SurveyViewerId): void;
  /**
   * The viewer on screen turned out unable to serve this place — what it reported when it started
   * is less than was expected of it. This place goes back to the embedded viewer; nothing is
   * remembered, because the reader chose nothing.
   */
  fallBack(): void;
}

/**
 * Which viewer one place shows, and the reader's choice between the two.
 *
 * <b>The remembered choice is where a place starts, not something it follows.</b> It is read once,
 * as the place is mounted. A choice made in one place changes the viewer there and is kept for the
 * next place opened; a place already on screen — the pane beside the map, under the model's window
 * the choice was made in — keeps the viewer it has. Following it live would take down and rebuild a
 * viewer nobody is looking at, reading its file again and spending a drawing context to do it.
 *
 * `opened` is what the place is showing, for a place that stays mounted while what it shows comes
 * and goes — the model's window, open on one model and then on another. When it changes, the place
 * starts again from the remembered choice.
 */
export function useSurveyViewerChoice(place: SurveyViewerPlace, opened: unknown = null): SurveyViewerChoice {
  const offered = useMemo(() => viewersOfferedAt(place), [place]);
  const remember = useUiPrefsStore((state) => state.setSurveyViewer);
  const start = () => viewerToShow(storedSurveyViewer(useUiPrefsStore.getState().surveyViewer), offered);
  const [held, setHeld] = useState<{ opened: unknown; viewer: SurveyViewerId }>(() => ({ opened, viewer: start() }));
  // Another model opened in the same place is the place opened again: it starts where the
  // remembered choice says, wherever it was last chosen.
  let viewer = held.viewer;
  if (!Object.is(held.opened, opened)) {
    viewer = start();
    setHeld({ opened, viewer });
  }
  const choose = useCallback(
    (next: SurveyViewerId) => {
      if (!offered.includes(next)) {
        return;
      }
      setHeld((current) => ({ ...current, viewer: next }));
      remember(next);
    },
    [offered, remember],
  );
  const fallBack = useCallback(() => setHeld((current) => ({ ...current, viewer: 'caveview' })), []);
  // A place's offer is fixed for its life, but the answer is held to it anyway: a viewer that is
  // not offered is never the one shown.
  return { viewer: viewerToShow(viewer, offered), offered, choose, fallBack };
}
