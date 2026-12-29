// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import { applyDecision } from '../../api/hooks/terrainSearch.ts';
import { listedCandidates, neighbour, nextUndecided, reviewActionOf } from './candidateReview.ts';
import { inventedCandidate as candidate, inventedSearch } from './invented.ts';

const ids = (list: { id: string }[]) => list.map((item) => item.id);

describe('the list of candidates', () => {
  const three = [candidate(1), candidate(2), candidate(3, { state: 'rejected' })];

  it('puts the largest first by whichever figure is asked for', () => {
    expect(ids(listedCandidates(three, 'all', 'depth'))).toEqual(['c-1', 'c-2', 'c-3']);
    expect(ids(listedCandidates(three, 'all', 'area'))).toEqual(['c-3', 'c-2', 'c-1']);
  });

  it('keeps equal ones in their own order', () => {
    expect(ids(listedCandidates([three[1], three[0]], 'all', 'length'))).toEqual(['c-1', 'c-2']);
  });

  it('leaves the list it was given as it was', () => {
    listedCandidates(three, 'all', 'area');
    expect(ids(three)).toEqual(['c-1', 'c-2', 'c-3']);
  });

  it('narrows to a state, or to what carries no mark', () => {
    expect(ids(listedCandidates(three, 'rejected', 'depth'))).toEqual(['c-3']);
    const marked = [candidate(1, { recorded: [{ id: 'f', name: null, isEntrance: false }] }), candidate(2)];
    expect(ids(listedCandidates(marked, 'unrecorded', 'depth'))).toEqual(['c-2']);
  });
});

describe('moving through the list', () => {
  it('goes to the next undecided, round from the top, and stays when none is left', () => {
    const list = [candidate(1), candidate(2, { state: 'unsure' }), candidate(3)];
    expect(nextUndecided(list, 'c-1')).toBe('c-3');
    expect(nextUndecided(list, 'c-3')).toBe('c-1');
    expect(nextUndecided([candidate(1), candidate(2, { state: 'rejected' })], 'c-1')).toBe('c-1');
  });

  it('stops at either end, and starts at the top when nothing listed is being looked at', () => {
    const list = [candidate(1), candidate(2)];
    expect(neighbour(list, 'c-2', 1)).toBe('c-2');
    expect(neighbour(list, 'c-1', -1)).toBe('c-1');
    expect(neighbour(list, 'gone', 1)).toBe('c-1');
    expect(neighbour([], null, 1)).toBeNull();
  });
});

describe('the keys', () => {
  const press = (key: string, over: Partial<Parameters<typeof reviewActionOf>[0]> = {}) =>
    reviewActionOf({ key, ctrlKey: false, metaKey: false, altKey: false, repeat: false, target: document.body, ...over });

  it('reads one key for each decision', () => {
    expect(['a', 'R', 'u', 'n', 'ArrowDown', 'k', 'x'].map((key) => press(key))).toEqual([
      'accept', 'reject', 'unsure', 'reopen', 'next', 'previous', null,
    ]);
  });

  it('leaves the browser its own shortcuts', () => {
    expect(press('a', { ctrlKey: true })).toBeNull();
    expect(press('r', { metaKey: true })).toBeNull();
  });

  it('decides once for a key held down, and moves for as long as it is held', () => {
    expect(press('a', { repeat: true })).toBeNull();
    expect(press('j', { repeat: true })).toBe('next');
  });

  it('leaves what is typed in a field to the field', () => {
    const field = document.createElement('input');
    expect(press('a', { target: field })).toBeNull();
  });
});

describe('a decision answered', () => {
  it('changes the candidates it names and nothing else about them', () => {
    const list = { candidates: [candidate(1), candidate(2)], recordedChecked: true, recordedWithinM: 10 };
    const after = applyDecision(list, {
      changed: 1,
      candidates: [{ id: 'c-2', state: 'accepted', decidedAt: '2026-12-02T00:00:00Z', featureId: 'f-9' }],
      search: inventedSearch(),
    });
    expect(after.candidates[0]).toBe(list.candidates[0]);
    expect(after.candidates[1]).toEqual({
      ...list.candidates[1], state: 'accepted', decidedAt: '2026-12-02T00:00:00Z', featureId: 'f-9',
    });
  });
});
