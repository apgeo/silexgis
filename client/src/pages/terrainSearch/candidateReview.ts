// SPDX-License-Identifier: AGPL-3.0-or-later
import type { TerrainCandidate, TerrainCandidateState } from '../../api/hooks/terrainSearch.ts';

/** What the list can be ordered by. `length` is the long axis. */
export type CandidateOrder = 'score' | 'depth' | 'area' | 'length' | 'number';

/** Which candidates are listed: all, those in one state, or those with nothing recorded there yet. */
export type CandidateFilter = 'all' | TerrainCandidateState | 'unrecorded';

export type ReviewAction = 'next' | 'previous' | 'accept' | 'reject' | 'unsure' | 'reopen';

const VALUE: Record<CandidateOrder, (candidate: TerrainCandidate) => number> = {
  score: (candidate) => candidate.score ?? -1,
  depth: (candidate) => candidate.depthM,
  area: (candidate) => candidate.areaM2,
  length: (candidate) => candidate.longAxisM ?? 0,
  number: (candidate) => -candidate.number,
};

/** The candidates to list, the largest first, equal ones in their own order. */
export function listedCandidates(
  candidates: readonly TerrainCandidate[],
  filter: CandidateFilter,
  order: CandidateOrder,
): TerrainCandidate[] {
  const value = VALUE[order];
  return candidates
    .filter((candidate) =>
      filter === 'all' || (filter === 'unrecorded' ? candidate.recorded.length === 0 : candidate.state === filter),
    )
    .sort((a, b) => value(b) - value(a) || a.number - b.number);
}

/**
 * Where to look after a decision: the next candidate nobody has decided, going down from the one
 * just decided and then round from the top, or that one itself when there is none left.
 */
export function nextUndecided(
  listed: readonly Pick<TerrainCandidate, 'id' | 'state'>[],
  currentId: string,
): string {
  const at = listed.findIndex((candidate) => candidate.id === currentId);
  for (let step = 1; step < listed.length; step++) {
    const candidate = listed[(at + step) % listed.length];
    if (candidate.state === 'new' && candidate.id !== currentId) {
      return candidate.id;
    }
  }
  return currentId;
}

/** The neighbour of a candidate in the list; stops at either end. */
export function neighbour(
  listed: readonly Pick<TerrainCandidate, 'id'>[],
  currentId: string | null,
  step: 1 | -1,
): string | null {
  if (listed.length === 0) {
    return null;
  }
  const at = listed.findIndex((candidate) => candidate.id === currentId);
  return at < 0 ? listed[0].id : listed[Math.min(listed.length - 1, Math.max(0, at + step))].id;
}

const KEYS: Record<string, ReviewAction> = {
  arrowdown: 'next',
  j: 'next',
  arrowup: 'previous',
  k: 'previous',
  a: 'accept',
  r: 'reject',
  u: 'unsure',
  n: 'reopen',
};

/**
 * What a key pressed on the page asks for, or null when it is not one of this page's. A key held
 * with a modifier is the browser's, one held down repeats only for moving, and one pressed in a
 * field, a menu or a dialog belongs to that.
 */
export function reviewActionOf(event: {
  key: string;
  ctrlKey: boolean;
  metaKey: boolean;
  altKey: boolean;
  repeat: boolean;
  target: EventTarget | null;
}): ReviewAction | null {
  if (event.ctrlKey || event.metaKey || event.altKey) {
    return null;
  }
  if (
    event.target instanceof Element &&
    event.target.closest(
      'input, textarea, select, [contenteditable="true"], [role="combobox"], [role="dialog"], [role="menu"], .ol-viewport',
    )
  ) {
    return null;
  }
  const action = KEYS[event.key.toLowerCase()] ?? null;
  return event.repeat && action !== 'next' && action !== 'previous' ? null : action;
}
