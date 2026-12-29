// SPDX-License-Identifier: AGPL-3.0-or-later
import { useCallback, useState } from 'react';
import type { JoinSide } from '../../../api/hooks.ts';

/** The three models of a join. Only the first two are pointed at; the third is there to look at. */
export type JoinModel = JoinSide | 'joined';

/** What the page asks of the models, and which of them is on screen. */
export interface JoinModelsView {
  shown: JoinModel;
  /** On a phone the model covers the window and is read only when asked for. */
  opened: boolean;
  /** A station to fly to; a new object asks again. */
  focus: { model: JoinModel; name: string } | null;
  turnTo: (model: JoinModel) => void;
  /** Turns to a model, opens it, and flies to the station when one is named. */
  show: (model: JoinModel, name?: string) => void;
  /** Flies there when that model is the one on screen; opens nothing. */
  follow: (model: JoinModel, name: string) => void;
  close: () => void;
}

/** Where the models are on the page, for a button elsewhere on it to bring them into sight. */
export const MODELS_ID = 'join-models';

export function useJoinModels(): JoinModelsView {
  const [state, setState] = useState<Pick<JoinModelsView, 'shown' | 'opened' | 'focus'>>({ shown: 'new', opened: false, focus: null });
  const turnTo = useCallback((shown: JoinModel) => setState((now) => ({ ...now, shown })), []);
  const show = useCallback(
    (shown: JoinModel, name?: string) => setState((now) => ({ shown, opened: true, focus: name ? { model: shown, name } : now.focus })),
    [],
  );
  const follow = useCallback((model: JoinModel, name: string) => setState((now) => ({ ...now, focus: { model, name } })), []);
  const close = useCallback(() => setState((now) => ({ ...now, opened: false })), []);
  return { ...state, turnTo, show, follow, close };
}
