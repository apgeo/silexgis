// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * Whether this browser has already shown the new-account greeting. Kept per browser rather than
 * per account: the greeting is about finding one's way around this installation, and a browser
 * that has shown it once has a reader who has read it. Kept in a module of its own, holding only
 * the key and the two calls around it, so the browser test suite can mark its fresh accounts as
 * greeted without loading the dialog.
 */
export const WELCOME_SEEN_KEY = 'silexgis.welcomed';

export function welcomeSeen(): boolean {
  try {
    return window.localStorage.getItem(WELCOME_SEEN_KEY) !== null;
  } catch {
    // Without storage the greeting would come back on every page load, which is worse than never.
    return true;
  }
}

export function rememberWelcome(): void {
  try {
    window.localStorage.setItem(WELCOME_SEEN_KEY, '1');
  } catch {
    // Nothing to keep it in; closing it still closes it for this visit.
  }
}
