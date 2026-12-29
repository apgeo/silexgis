// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { App as AntApp } from 'antd';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { TerrainSearchOptions } from '../../api/hooks/terrainSearch.ts';
import { inventedSearch } from './invented.ts';

const state = vi.hoisted(() => ({
  mayReadTerrain: true,
  searches: [] as unknown[],
  options: null as unknown,
  run: vi.fn(),
  remove: vi.fn(),
}));

vi.mock('../../api/hooks/access.ts', () => ({ useCan: () => state.mayReadTerrain }));
vi.mock('../../hooks/useDebouncedValue.ts', () => ({ useDebouncedValue: (value: string) => value }));
vi.mock('../../api/hooks/features.ts', () => ({
  useFeatures: () => ({
    data: { items: [{ id: 'a-1', name: 'Invented plateau', geometry: { type: 'Polygon', coordinates: [] } }] },
    isFetching: false,
  }),
}));
vi.mock('../../api/hooks/terrainSearch.ts', () => ({
  useTerrainSearches: (enabled: boolean) => ({ data: enabled ? state.searches : undefined, isLoading: false }),
  useTerrainSearchOptions: (id: string | null) => ({
    data: id === null ? undefined : state.options,
    isFetching: false,
    isError: false,
  }),
  useRunTerrainSearch: () => ({ mutateAsync: state.run, isPending: false }),
  useDeleteTerrainSearch: () => ({ mutateAsync: state.remove, isPending: false }),
}));

const { default: TerrainSearchPage } = await import('./TerrainSearchPage.tsx');

function show() {
  return render(
    <AntApp>
      <MemoryRouter>
        <TerrainSearchPage />
      </MemoryRouter>
    </AntApp>,
  );
}

const depressions = {
  minDepthM: 1, minAreaM2: 100, maxAreaM2: null, minRoundness: 0.3, minSideSteepnessDegrees: 0, minDropSteepnessDegrees: 0,
};

function options(over: Partial<TerrainSearchOptions> = {}): TerrainSearchOptions {
  return {
    available: true,
    unavailableReason: null,
    resolutionM: 30,
    resolutionStated: true,
    coarse: true,
    verticalAccuracyM: null,
    minCellMeters: 0.25,
    maxCellMeters: 100,
    maxCells: 4_000_000,
    starts: [
      { kind: 'depressions', cellMeters: 30, parameters: depressions, refusal: null },
      { kind: 'entrances', cellMeters: null, parameters: null, refusal: 'too_coarse' },
    ],
    ...over,
  };
}

async function chooseArea() {
  fireEvent.click(screen.getByTestId('terrain-search-new'));
  const field = await screen.findByRole('combobox', { name: i18n.t('terrainSearch.form.area') });
  fireEvent.mouseDown(field);
  fireEvent.change(field, { target: { value: 'Inv' } });
  fireEvent.click(await screen.findByTitle('Invented plateau'));
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  Object.assign(state, { mayReadTerrain: true, searches: [], options: options() });
  state.run.mockReset().mockResolvedValue(inventedSearch({ status: 'queued' }));
  state.remove.mockReset().mockResolvedValue(undefined);
});
afterEach(cleanup);

describe('the searches', () => {
  it('are not asked for by an account without the right to read the terrain', () => {
    state.mayReadTerrain = false;
    show();
    expect(screen.getByTestId('terrain-search-needs-terrain')).toBeInTheDocument();
    expect(screen.queryByTestId('terrain-search-new')).toBeNull();
  });

  it('say why one failed in the reader\'s words, and warn of a coarse one', () => {
    state.searches = [
      inventedSearch({ id: 's-1', status: 'failed', errorCode: 'terrain_search.no_elevation', message: 'server words' }),
      inventedSearch({ id: 's-2', coarse: true }),
    ];
    show();
    expect(screen.getByTestId('terrain-search-failure')).toHaveTextContent(i18n.t('terrainSearch.failures.no_elevation'));
    expect(screen.queryByText('server words')).toBeNull();
    expect(screen.getAllByTestId('terrain-search-coarse-tag')).toHaveLength(1);
    expect(screen.getAllByTestId('terrain-search-open')).toHaveLength(1);
  });

  it('offer one over a deleted area to be deleted and for nothing else', () => {
    state.searches = [inventedSearch({ areaDeleted: true, areaName: null })];
    show();
    expect(screen.getByTestId('terrain-search-area-deleted')).toHaveTextContent(i18n.t('terrainSearch.areaDeletedTag'));
    expect(screen.queryByTestId('terrain-search-open')).toBeNull();
    expect(screen.queryByRole('link')).toBeNull();
    expect(screen.getByTestId('terrain-search-delete')).toBeInTheDocument();
  });
});

describe('asking for a search', () => {
  it('refuses entrances on coarse elevation with the reason, and starts from the server\'s figures', async () => {
    show();
    await chooseArea();
    expect(await screen.findByTestId('terrain-search-coarse')).toBeInTheDocument();
    expect(screen.getByText(i18n.t('terrainSearch.cannot.too_coarse'))).toBeInTheDocument();
    expect(screen.getByRole('radio', { name: /entrances/i })).toBeDisabled();
    fireEvent.click(screen.getByTestId('terrain-search-start'));
    await waitFor(() =>
      expect(state.run).toHaveBeenCalledWith({
        kind: 'depressions', areaFeatureId: 'a-1', cellMeters: 30, parameters: depressions,
      }),
    );
  });

  it('cannot be started where the program is missing', async () => {
    state.options = options({ available: false, unavailableReason: 'disabled' });
    show();
    await chooseArea();
    expect(await screen.findByTestId('terrain-search-unavailable')).toBeInTheDocument();
    expect(screen.getByTestId('terrain-search-start')).toBeDisabled();
  });

  it('stays open with the reason when the server refuses', async () => {
    state.run.mockRejectedValue(new ApiError(409, 'terrain_search.cell_too_coarse', 'The cell is too coarse.'));
    show();
    await chooseArea();
    fireEvent.click(await screen.findByTestId('terrain-search-start'));
    expect(await screen.findByTestId('terrain-search-refusal')).toHaveTextContent('The cell is too coarse.');

    // The limits have words in the reader's language.
    state.run.mockRejectedValue(new ApiError(409, 'terrain_search.too_many_kept', 'server words'));
    fireEvent.click(screen.getByTestId('terrain-search-start'));
    await waitFor(() =>
      expect(screen.getByTestId('terrain-search-refusal')).toHaveTextContent(i18n.t('terrainSearch.form.refusals.too_many_kept')),
    );
  });
});
