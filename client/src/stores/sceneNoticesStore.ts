// SPDX-License-Identifier: AGPL-3.0-or-later
import { create } from 'zustand';

/**
 * The 3D scene's notices a reader has put away, by kind. Kept for the visit only — held in memory,
 * never in the browser or with the account — so a notice dismissed once does not come back each
 * time the scene is reopened or its count changes, and a fresh visit still says it once.
 */
interface DismissedSceneNoticesState {
  dismissed: ReadonlySet<string>;
  dismiss: (id: string) => void;
  reset: () => void;
}

export const dismissedSceneNotices = create<DismissedSceneNoticesState>((set) => ({
  dismissed: new Set<string>(),
  dismiss: (id) => set((state) => ({ dismissed: new Set(state.dismissed).add(id) })),
  reset: () => set({ dismissed: new Set<string>() }),
}));
