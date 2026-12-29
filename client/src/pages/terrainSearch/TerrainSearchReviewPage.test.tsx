// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { App as AntApp } from 'antd';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { TerrainCandidate, TerrainSearchInfo } from '../../api/hooks/terrainSearch.ts';
import { inventedCandidate, inventedSearch } from './invented.ts';

const state = vi.hoisted(() => ({
  mayReadTerrain: true,
  canCreate: true,
  search: null as unknown,
  candidates: [] as unknown[],
  recordedChecked: true,
  drawn: null as null | { focusedId: string | null; candidates: { id: string }[] },
  review: vi.fn(),
  accept: vi.fn(),
  undo: vi.fn(),
}));

vi.mock('../../api/hooks/access.ts', () => ({
  useCan: () => state.mayReadTerrain,
  useCreateDoor: () => ({ canCreate: state.canCreate, unbound: state.canCreate, cavingGroups: [] }),
}));
vi.mock('../../api/hooks/people.ts', () => ({
  useCavingGroups: () => ({ data: [{ id: 'g-1', name: 'Speo Club' }] }),
}));
vi.mock('../../api/hooks/terrain.ts', () => ({ useTerrainDerivatives: () => ({ data: [] }) }));
vi.mock('./CandidateReviewMap.tsx', () => ({
  default: (props: { focusedId: string | null; candidates: { id: string }[] }) => {
    state.drawn = props;
    return null;
  },
}));
vi.mock('../../api/hooks/terrainSearch.ts', () => ({
  useTerrainSearch: () => ({ data: state.search ?? undefined, isLoading: false, isError: state.search === null }),
  useTerrainCandidates: (_id: string, enabled: boolean) => ({
    data: enabled
      ? { candidates: state.candidates, recordedChecked: state.recordedChecked, recordedWithinM: 10 }
      : undefined,
    isError: false,
  }),
  useReviewTerrainCandidates: () => ({ mutateAsync: state.review, isPending: false }),
  useAcceptTerrainCandidates: () => ({ mutateAsync: state.accept, isPending: false }),
  useUndoTerrainCandidates: () => ({ mutateAsync: state.undo, isPending: false }),
}));

const { default: TerrainSearchReviewPage } = await import('./TerrainSearchReviewPage.tsx');

function show(search: TerrainSearchInfo | null, candidates: TerrainCandidate[] = []) {
  state.search = search;
  state.candidates = candidates;
  return render(
    <AntApp>
      <MemoryRouter initialEntries={['/terrain-searches/s-1']}>
        <Routes>
          <Route path="/terrain-searches/:id" element={<TerrainSearchReviewPage />} />
        </Routes>
      </MemoryRouter>
    </AntApp>,
  );
}

const three = () => [inventedCandidate(1), inventedCandidate(2), inventedCandidate(3)];

beforeEach(async () => {
  await i18n.changeLanguage('en');
  Object.assign(state, { mayReadTerrain: true, canCreate: true, recordedChecked: true, drawn: null });
  for (const spy of [state.review, state.accept, state.undo]) {
    spy.mockReset().mockResolvedValue({ changed: 1, candidates: [], search: inventedSearch() });
  }
});
afterEach(cleanup);

describe('going through a search', () => {
  it('rejects with one key and moves to the next undecided', async () => {
    show(inventedSearch(), three());
    expect(state.drawn?.focusedId).toBe('c-1');
    fireEvent.keyDown(document.body, { key: 'r' });
    await waitFor(() => expect(state.drawn?.focusedId).toBe('c-2'));
    expect(state.review).toHaveBeenCalledWith({ candidateIds: ['c-1'], state: 'rejected' });
  });

  it('accepts one candidate at a time, private until somebody chooses otherwise', async () => {
    show(inventedSearch(), three());
    fireEvent.keyDown(document.body, { key: 'ArrowDown' });
    await waitFor(() => expect(state.drawn?.focusedId).toBe('c-2'));
    fireEvent.click(screen.getByTestId('terrain-accept'));
    await waitFor(() =>
      expect(state.accept).toHaveBeenCalledWith({
        candidateIds: ['c-2'], visibility: 'private', cavingGroupId: null, locationProtected: false,
      }),
    );
  });

  it('takes an accepted one back before it can be decided otherwise', async () => {
    show(inventedSearch(), [inventedCandidate(1, { state: 'accepted', featureId: 'f-1' })]);
    fireEvent.keyDown(document.body, { key: 'r' });
    expect(await screen.findByText(i18n.t('terrainSearch.undoFirst'))).toBeInTheDocument();
    expect(state.review).not.toHaveBeenCalled();
    fireEvent.keyDown(document.body, { key: 'n' });
    await waitFor(() => expect(state.undo).toHaveBeenCalledWith(['c-1']));
  });

  it('says why a decision was refused, in the reader\'s words, and stays where it was', async () => {
    state.accept.mockRejectedValue(new ApiError(409, 'terrain_search.changed', 'server words'));
    show(inventedSearch(), three());
    fireEvent.keyDown(document.body, { key: 'a' });
    expect(await screen.findByText(i18n.t('terrainSearch.refusals.changed'))).toBeInTheDocument();
    expect(state.drawn?.focusedId).toBe('c-1');
  });

  it('asks nothing of the server for an account that may not create features', async () => {
    state.canCreate = false;
    show(inventedSearch(), three());
    fireEvent.keyDown(document.body, { key: 'a' });
    expect(await screen.findByText(i18n.t('terrainSearch.accept.notAllowed'))).toBeInTheDocument();
    expect(state.accept).not.toHaveBeenCalled();
  });

  it('lets an administrator read another person\'s list and decide nothing in it', () => {
    show(inventedSearch({ mine: false }), three());
    expect(screen.queryByTestId('terrain-accept')).toBeNull();
    fireEvent.keyDown(document.body, { key: 'r' });
    expect(state.review).not.toHaveBeenCalled();
  });
});

describe('what the list says', () => {
  it('marks only what the server said is recorded', () => {
    show(inventedSearch(), [
      inventedCandidate(1, { recorded: [{ id: 'f-7', name: 'Invented hollow', isEntrance: false }] }),
      inventedCandidate(2),
    ]);
    expect(screen.getAllByTestId('terrain-candidate-recorded')).toHaveLength(1);
    expect(screen.getByRole('link', { name: 'Invented hollow' })).toHaveAttribute('href', '/features/f-7');
  });

  it('says when nothing could be marked, and when the elevation is coarse or the list was cut', () => {
    state.recordedChecked = false;
    show(inventedSearch({ coarse: true, foundCount: 5000 }), three());
    expect(screen.getByText(i18n.t('terrainSearch.recordedUnchecked'))).toBeInTheDocument();
    expect(screen.getByTestId('terrain-review-coarse')).toBeInTheDocument();
    expect(screen.getByTestId('terrain-review-summary')).toHaveTextContent('5000');
  });

  it('shows the parts of a score beside it, and that it has not been checked against known caves', () => {
    show(inventedSearch({ kind: 'entrances' }), [
      inventedCandidate(1, { kind: 'drop', score: 72, depthScore: 0.9, steepnessScore: 0.5, drainageScore: 0.25, drainedM2: 400 }),
    ]);
    expect(screen.getByTestId('terrain-candidate-card')).toHaveTextContent('72 — depth 90 %, steepness 50 %, drainage 25 %');
    expect(screen.getByText(i18n.t('terrainSearch.entrancesCaveat'))).toBeInTheDocument();
  });

  it('says before everything is undone that later changes and what lies inside go too', async () => {
    show(inventedSearch({ canUndo: true }), three());
    fireEvent.click(screen.getByTestId('terrain-review-undo-all'));
    expect(await screen.findByText(/changed in them since, and anything filed inside them/)).toBeInTheDocument();
  });

  it('says what a protected sinkhole is accepted without', () => {
    show(inventedSearch(), three());
    expect(screen.queryByTestId('terrain-accept-protected-hint')).toBeNull();
    fireEvent.click(screen.getByTestId('terrain-accept-protected'));
    expect(screen.getByTestId('terrain-accept-protected-hint')).toHaveTextContent('Depth and diameter are then left empty');
  });

  it('shows no list of a search whose area was deleted', () => {
    show(inventedSearch({ areaDeleted: true, areaName: null }), three());
    expect(screen.getByTestId('terrain-review-area-deleted')).toBeInTheDocument();
    expect(screen.queryByTestId('terrain-accept')).toBeNull();
  });

  it('says a search is not there without saying whose it is', () => {
    show(null);
    expect(screen.getByTestId('terrain-review-missing')).toBeInTheDocument();
  });
});
