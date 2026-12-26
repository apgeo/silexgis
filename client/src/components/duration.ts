// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * A length of time in whole seconds, minutes, or hours and minutes.
 *
 * The units are written as symbols rather than words because what is timed ranges from seconds to
 * several hours and the row it stands in has to stay narrow either way; "s", "min" and "h" read the
 * same in every language this application ships in, which is why this one string is not translated.
 */
export function formatDuration(length: number): string {
  const seconds = Math.max(0, Math.round(length));
  if (seconds < 60) {
    return `${seconds} s`;
  }
  if (seconds < 3600) {
    return `${Math.floor(seconds / 60)} min`;
  }
  const hours = Math.floor(seconds / 3600);
  const minutes = Math.floor((seconds % 3600) / 60);
  return minutes === 0 ? `${hours} h` : `${hours} h ${minutes} min`;
}
