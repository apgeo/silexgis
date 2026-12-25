// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * Whether a window of days ends before it begins, which every route that takes one refuses.
 * Calendar days written year first order as text. Half a window has nothing to compare.
 */
export function isInvertedWindow(from: string | undefined, to: string | undefined): boolean {
  return !!from && !!to && to < from;
}
