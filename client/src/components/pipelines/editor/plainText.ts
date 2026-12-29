// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * Whether this browser shows code in a plain text box instead of the code editor: a choice somebody
 * made here, kept for the browser because it is about the keyboard, the screen reader or the phone
 * they use it with.
 */
export const PLAIN_TEXT_KEY = 'silexgis.plain-text-code';

export function plainTextChosen(): boolean {
  try {
    return window.localStorage.getItem(PLAIN_TEXT_KEY) === '1';
  } catch {
    return false;
  }
}

export function rememberPlainText(plain: boolean): void {
  try {
    if (plain) window.localStorage.setItem(PLAIN_TEXT_KEY, '1');
    else window.localStorage.removeItem(PLAIN_TEXT_KEY);
  } catch {
    // Nothing to keep it in; it holds for as long as the box is open.
  }
}
