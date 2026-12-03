// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * Puts the application's main content area back at its top. That area, not the window, is what
 * scrolls, and it stays mounted while one page replaces another: a page opened from a scrolled
 * form would otherwise open as far down as the form had been read.
 */
export function scrollMainToTop(): void {
  const main = document.getElementById('main-content');
  if (main) {
    main.scrollTop = 0;
  }
}
