// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { App as AntApp } from 'antd';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { TerrainFlowAvailability, TerrainFlowResultInfo } from '../../api/hooks/terrainFlow.ts';
import { useWorkspaceStore } from '../../stores/workspaceStore.ts';

const state = vi.hoisted(() => ({
  mayRead: true,
  availability: undefined as unknown,
  results: [] as unknown[],
  enabled: [] as boolean[],
  run: vi.fn(),
  navigate: vi.fn(),
}));

vi.mock('../../api/hooks/access.ts', () => ({ useCan: () => state.mayRead }));
vi.mock('../../api/hooks/features.ts', () => ({
  useFeatures: (_: unknown, enabled: boolean) => ({
    data: enabled
      ? { items: [{ id: 'area-1', name: 'Invented plateau', geometry: { type: 'Polygon', coordinates: [] } }] }
      : undefined,
    isFetching: false,
  }),
}));
vi.mock('../../api/hooks/terrainFlow.ts', () => ({
  useTerrainFlowAvailability: (enabled: boolean) => {
    state.enabled.push(enabled);
    return { data: enabled ? state.availability : undefined };
  },
  useTerrainFlowResults: (enabled: boolean) => {
    state.enabled.push(enabled);
    return { data: enabled ? state.results : undefined, isLoading: false };
  },
  useDeleteTerrainFlow: () => ({ mutateAsync: vi.fn() }),
  useRunTerrainFlow: () => ({ mutateAsync: state.run, isPending: false }),
}));
vi.mock('react-router-dom', async () => ({
  ...(await vi.importActual<typeof import('react-router-dom')>('react-router-dom')),
  useNavigate: () => state.navigate,
}));

const { default: TerrainFlowPage } = await import('./TerrainFlowPage.tsx');

const available: TerrainFlowAvailability = {
  analysisAvailable: true, unavailableReason: null, hasElevation: true, maxCells: 4_000_000,
  minCellMeters: 1, maxCellMeters: 1000, defaultMarginMeters: 1000, maxMarginMeters: 20_000, maxShallowMeters: 50,
};

const ready = {
  id: 'r-1', areaFeatureId: 'area-1', areaName: 'Invented plateau', cellMeters: 10, marginMeters: 1000,
  depressions: 'keep', shallowMeters: 0, terrainBuildActive: false, status: 'ready', errorCode: null,
  west: 20, south: 45, east: 20.1, north: 45.1, areaCells: 1000, edgeFedCells: 120, sinks: 4, sourceMeters: 30,
  pictures: [], filesMissing: false, areaDeleted: false, mine: true, mayDelete: true, computedAt: '2026-12-01T10:00:00Z',
  createdAt: '2026-12-01T09:00:00Z',
} as unknown as TerrainFlowResultInfo;

const show = () => render(<MemoryRouter><AntApp><TerrainFlowPage /></AntApp></MemoryRouter>);

beforeAll(() => i18n.changeLanguage('en'));
beforeEach(() => {
  state.mayRead = true;
  state.availability = available;
  state.results = [];
  state.enabled = [];
  state.run.mockReset();
  state.navigate.mockReset();
  useWorkspaceStore.setState({ terrainFlowPictures: {} });
});
afterEach(cleanup);

describe('the water-flow page', () => {
  it('asks for nothing and says why when the reader may not read the terrain', () => {
    state.mayRead = false;
    show();
    expect(screen.getByTestId('terrain-flow-needs-terrain')).toBeTruthy();
    expect(state.enabled.every((enabled) => !enabled)).toBe(true);
  });

  it.each([
    [{ analysisAvailable: false }, 'WhiteboxTools'],
    [{ hasElevation: false }, 'No elevation has been built'],
  ])('takes no run where one could not be computed, and says which part is missing', (missing, words) => {
    state.availability = { ...available, ...missing };
    show();
    expect(screen.getByTestId('terrain-flow-unavailable').textContent).toContain(words);
    expect(screen.getByTestId('terrain-flow-new')).toHaveProperty('disabled', true);
  });

  it('shows what a run found, and warns of cells finer than the elevation and of replaced ground', () => {
    state.results = [ready];
    show();
    const table = screen.getByTestId('terrain-flow-results').textContent ?? '';
    expect(table).toContain('Places where water stops: 4');
    expect(table).toContain('12 %');
    expect(table).toContain('Older ground');
    expect(screen.getByTestId('terrain-flow-too-fine').textContent).toContain('30 m');
  });

  it('offers a run over a deleted area to be deleted and for nothing else', () => {
    state.results = [{ ...ready, areaDeleted: true, areaName: null, west: null, south: null, east: null, north: null }];
    show();
    expect(screen.getByTestId('terrain-flow-area-deleted').textContent).toBe('Area deleted');
    expect(screen.queryByTestId('terrain-flow-show')).toBeNull();
    expect(screen.queryByRole('link', { name: 'Unnamed area' })).toBeNull();
    expect(screen.getByTestId('terrain-flow-delete')).toBeTruthy();
  });

  it('switches the drained ground on and goes to the map there', () => {
    state.results = [ready];
    show();
    fireEvent.click(screen.getByTestId('terrain-flow-show'));
    expect(useWorkspaceStore.getState().terrainFlowPictures).toEqual({ 'r-1': 'accumulation' });
    expect(state.navigate.mock.lastCall![0]).toMatch(/^\/map#.*45\.05000\/20\.05000$/);
  });

  it('asks for a run that keeps the hollows unless told otherwise, and shows a refusal in its own words', async () => {
    show();
    fireEvent.click(screen.getByTestId('terrain-flow-new'));
    const area = await screen.findByRole('combobox', { name: 'Area' });
    fireEvent.mouseDown(area);
    fireEvent.change(area, { target: { value: 'plateau' } });
    fireEvent.click(await screen.findByText('Invented plateau'));
    state.run.mockRejectedValue(new ApiError(400, 'terrain_flow.too_many_cells', 'More than the limit.'));
    fireEvent.click(screen.getByTestId('terrain-flow-run-start'));

    await waitFor(() => expect(screen.getByTestId('terrain-flow-run-refusal').textContent).toContain('More than the limit.'));
    expect(state.run).toHaveBeenCalledWith({
      areaFeatureId: 'area-1', cellMeters: 25, marginMeters: 1000, depressions: 'keep', shallowMeters: 0,
    });

    state.run.mockRejectedValue(new ApiError(409, 'terrain_flow.too_many_waiting', 'server words'));
    fireEvent.click(screen.getByTestId('terrain-flow-run-start'));
    await waitFor(() =>
      expect(screen.getByTestId('terrain-flow-run-refusal').textContent).toBe(i18n.t('terrainFlow.run.refusals.too_many_waiting')),
    );
  });
});
