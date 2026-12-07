// SPDX-License-Identifier: AGPL-3.0-or-later
/** The chosen set with every row that may be chosen flipped, and the rest left as they were. */
export function invertedChoice<T>(chosen: ReadonlySet<T>, choosable: readonly T[]): Set<T> {
  const next = new Set(chosen);
  for (const item of choosable) {
    if (next.has(item)) {
      next.delete(item);
    } else {
      next.add(item);
    }
  }
  return next;
}
