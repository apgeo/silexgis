// SPDX-License-Identifier: AGPL-3.0-or-later
import type { JoinSide } from '../../../api/hooks.ts';

/**
 * Between what a viewer calls a station and what the list of a join's stations calls it.
 *
 * Both viewers name a station by its path in the compiled model, the outermost survey first
 * (<code>system.north.12</code>), and each row of the list carries that path beside the name Therion
 * writes (<code>12@north.system</code>). The one difference: an upload is compiled inside a survey
 * the server puts around it, which its rows do not have.
 */

/** The survey an upload is compiled in. */
const UPLOAD_WRAPPER = 'upload.';

/** The path a row has for a station the viewer reported. */
export const rowPathOf = (side: JoinSide, viewerPath: string): string =>
  side === 'new' && viewerPath.startsWith(UPLOAD_WRAPPER) ? viewerPath.slice(UPLOAD_WRAPPER.length) : viewerPath;

/** The path of a station by the name Therion writes: its surveys follow the sign, the innermost first. */
export function pathOfName(name: string): string {
  const at = name.lastIndexOf('@');
  return at < 0 ? name : [...name.slice(at + 1).split('.').reverse(), name.slice(0, at)].join('.');
}

/** What the viewer calls a station of the list, among the stations of the model it has open; null when the model has none such. */
export function viewerPathOf(side: JoinSide, name: string, loaded: readonly string[]): string | null {
  const path = pathOfName(name);
  const wrapped = UPLOAD_WRAPPER + path;
  return side === 'new' && loaded.includes(wrapped) ? wrapped : loaded.includes(path) ? path : null;
}

/** The last part of a viewer's path: what to look for in the list when the whole path is no help. */
export const lastPartOf = (path: string): string => path.slice(path.lastIndexOf('.') + 1);

/** How many other stations are offered beside the one that was tapped. */
const NEARBY = 5;

/**
 * Stations of the same survey with the nearest numbers: a finger cannot tell a few pixels apart, and
 * the next stations along a survey are the likeliest to have been meant. By number, not by distance:
 * the page holds no coordinates to measure one with.
 */
export function nearbyPaths(path: string, loaded: readonly string[]): string[] {
  const cut = path.lastIndexOf('.') + 1;
  const survey = path.slice(0, cut);
  const own = numbered(path.slice(cut));
  if (own === null) {
    return [];
  }
  return loaded
    .filter((other) => other !== path && other.startsWith(survey) && !other.slice(cut).includes('.'))
    .flatMap((other) => {
      const one = numbered(other.slice(cut));
      return one === null || one.before !== own.before ? [] : [{ other, by: Math.abs(one.number - own.number), number: one.number }];
    })
    .sort((a, b) => a.by - b.by || a.number - b.number)
    .slice(0, NEARBY)
    .map(({ other }) => other);
}

function numbered(station: string): { before: string; number: number } | null {
  const parts = /^(\D*)(\d+)/.exec(station);
  return parts === null ? null : { before: parts[1]!, number: Number(parts[2]) };
}
