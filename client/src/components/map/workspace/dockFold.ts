// SPDX-License-Identifier: AGPL-3.0-or-later

/** The part of a resizable dock pane's handle the workspace folds and unfolds it through. */
export interface FoldablePane {
  isCollapsed(): boolean;
  collapse(): void;
  expand(): void;
}

/**
 * The layout library's answer for a pane it does not hold yet. A handle can outlive its pane, and
 * a new pane is taken in only after the effects that see it first: the docks turn from drawers
 * into panes as a window widens past a phone's width, and from panes into drawers as it narrows,
 * with the page open throughout. Asked in that moment, the library throws rather than answering.
 */
const NOT_TAKEN_IN = /(constraints|Layout) not found for Panel/;

/**
 * Whether the dock pane is folded, or null while the layout library does not hold it. Null means
 * "nothing to read yet", not "unfolded": a pane being taken in is drawn at the size the stored
 * state gave it, so there is nothing to correct and nothing a caller should store.
 */
export function foldedOrUnknown(pane: FoldablePane | null | undefined): boolean | null {
  if (!pane) {
    return null;
  }
  try {
    return pane.isCollapsed();
  } catch (error) {
    if (error instanceof Error && NOT_TAKEN_IN.test(error.message)) {
      return null;
    }
    throw error;
  }
}

/** Folds or unfolds the dock pane to match `hidden`; a pane the library does not hold is left alone. */
export function matchFold(pane: FoldablePane | null | undefined, hidden: boolean): void {
  const folded = foldedOrUnknown(pane);
  if (pane && folded !== null && folded !== hidden) {
    if (hidden) {
      pane.collapse();
    } else {
      pane.expand();
    }
  }
}
