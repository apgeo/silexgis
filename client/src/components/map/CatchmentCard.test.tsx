// SPDX-License-Identifier: AGPL-3.0-or-later
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { App as AntApp } from 'antd';
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { TerrainCatchmentInfo } from '../../api/hooks/terrainFlow.ts';
import type { FeatureAttributeValues } from '../features/FeatureEditModal.tsx';
import { useWorkspaceStore } from '../../stores/workspaceStore.ts';

const state = vi.hoisted(() => ({
  answer: { data: undefined as unknown, error: null as unknown, isPending: false },
  mutate: vi.fn(),
  reset: vi.fn(),
  create: vi.fn(),
  draw: vi.fn(),
  fit: vi.fn(),
  mayCreate: true,
  form: { props: null as null | { initial: Record<string, unknown>; onSubmit: (values: unknown) => void } },
}));

vi.mock('../../api/hooks/terrainFlow.ts', () => ({
  useTerrainCatchment: () => ({ mutate: state.mutate, reset: state.reset, ...state.answer }),
}));
vi.mock('../../api/hooks/access.ts', () => ({ useCreateDoor: () => ({ unbound: state.mayCreate }) }));
vi.mock('../../api/hooks/features.ts', () => ({
  useCreateFeature: () => ({ mutateAsync: state.create, isPending: false }),
}));
vi.mock('../../api/hooks/taxonomies.ts', () => ({
  useGenericFeatureTypes: () => ({ data: [{ id: 3, code: 'karst_area' }, { id: 7, code: 'generic' }] }),
}));
vi.mock('../../map/catchmentLayer.ts', () => ({ showCatchment: state.draw }));
vi.mock('../../map/mapContext.ts', () => ({ fitGeoJsonGeometry: state.fit }));
vi.mock('../features/FeatureEditModal.tsx', () => ({
  default: (props: { open: boolean; initial: Record<string, unknown>; onSubmit: (values: unknown) => void }) => {
    state.form.props = props;
    return props.open ? <div data-testid="save-form" /> : null;
  },
}));

const { default: CatchmentCard } = await import('./CatchmentCard.tsx');

const catchment: TerrainCatchmentInfo = {
  resultId: 'r',
  featureId: null,
  outline: { type: 'Polygon', coordinates: [[[1, 1], [2, 1], [2, 2], [1, 1]]] as never },
  cells: 20,
  areaM2: 1_230_000,
  reachesEdge: false,
  endsHere: true,
  stopsAtEdge: false,
  longitude: 1.5,
  latitude: 1.5,
  movedMeters: 12,
  cellMeters: 25,
  depressions: 'keep',
  shallowMeters: 0,
  computedAt: '2026-12-01T10:00:00Z',
  sourceIsProtected: false,
};

const show = () => render(<AntApp><CatchmentCard /></AntApp>);
const ask = (question: Parameters<ReturnType<typeof useWorkspaceStore.getState>['askCatchment']>[0]) =>
  act(() => useWorkspaceStore.getState().askCatchment(question));

beforeAll(() => i18n.changeLanguage('en'));
beforeEach(() => {
  state.answer = { data: undefined, error: null, isPending: false };
  state.mayCreate = true;
  for (const spy of [state.mutate, state.reset, state.create, state.draw, state.fit]) spy.mockReset();
  useWorkspaceStore.setState({ catchmentQuestion: null });
});
afterEach(cleanup);

describe('the catchment card', () => {
  it('is not there until a place is asked about, and asks once it is', () => {
    show();
    expect(screen.queryByTestId('catchment-card')).toBeNull();

    ask({ longitude: 1.5, latitude: 1.5 });

    expect(screen.getByTestId('catchment-card')).toBeTruthy();
    expect(state.mutate).toHaveBeenLastCalledWith({ longitude: 1.5, latitude: 1.5 }, expect.anything());
  });

  it('draws the answer, frames one asked from a page, and ignores one that comes too late', () => {
    show();
    ask({ featureId: 'f' });
    const { onSuccess } = state.mutate.mock.lastCall![1] as { onSuccess: (answer: unknown) => void };

    act(() => onSuccess(catchment));
    expect(state.draw).toHaveBeenLastCalledWith(catchment);
    expect(state.fit).toHaveBeenCalledWith(catchment.outline);

    ask(null);
    expect(state.draw).toHaveBeenLastCalledWith(null);
    act(() => onSuccess(catchment));
    expect(state.draw).toHaveBeenLastCalledWith(null);
  });

  it('says the size, where it was taken from, and that it is surface water only', () => {
    state.answer.data = catchment;
    show();
    ask({ longitude: 1.5, latitude: 1.5 });

    const text = screen.getByTestId('catchment-card').textContent ?? '';
    expect(text).toContain('1.23 km²');
    expect(text).toContain('12 m from the place');
    expect(text).toContain('Water stops here');
    expect(screen.getByTestId('catchment-caveat').textContent).toContain('Surface water only');
    expect(screen.queryByTestId('catchment-edge')).toBeNull();
    expect(screen.queryByTestId('catchment-protected')).toBeNull();
  });

  it('does not say that water runs on where the edge of the elevation is why it stopped', () => {
    state.answer.data = { ...catchment, endsHere: false, stopsAtEdge: true };
    show();
    ask({ longitude: 1.5, latitude: 1.5 });
    const text = screen.getByTestId('catchment-card').textContent ?? '';
    expect(text).toContain(i18n.t('terrainFlow.catchment.stopsAtEdge'));
    expect(text).not.toContain(i18n.t('terrainFlow.catchment.runsOn'));
  });

  it('calls a catchment cut off by the edge the least it can be', () => {
    state.answer.data = { ...catchment, reachesEdge: true };
    show();
    ask({ longitude: 1.5, latitude: 1.5 });

    expect(screen.getByTestId('catchment-card').textContent).toContain('at least');
    expect(screen.getByTestId('catchment-edge')).toBeTruthy();
  });

  it('says what to do when no run covers the place', () => {
    state.answer.error = new ApiError(409, 'terrain_flow.not_covered');
    show();
    ask({ longitude: 1.5, latitude: 1.5 });

    expect(screen.getByTestId('catchment-refusal').textContent).toContain('No water-flow run covers this place');
  });

  it('saves the outline as an ordinary feature, protected when its place is', async () => {
    state.answer.data = { ...catchment, sourceIsProtected: true };
    state.create.mockResolvedValue({ id: 'new' });
    show();
    ask({ featureId: 'f' });
    expect(screen.getByTestId('catchment-protected')).toBeTruthy();

    fireEvent.click(screen.getByTestId('catchment-save'));
    expect(state.form.props!.initial.locationProtected).toBe(true);
    // The size would point whoever may read the feature at the place.
    expect(state.form.props!.initial.description).not.toMatch(/km²|1[.,]23|ha\b/);
    expect(state.form.props!.initial.description).toContain('hollows kept');
    expect(state.form.props!.initial.featureTypeId).toBe(7);
    const values: FeatureAttributeValues = {
      name: 'Kept', featureTypeId: 7, description: null, visibility: 'private',
      locationProtected: true, properties: {}, primaryParentId: null,
    };
    act(() => state.form.props!.onSubmit(values));

    await waitFor(() => expect(screen.queryByTestId('save-form')).toBeNull());
    expect(state.create).toHaveBeenCalledWith(
      expect.objectContaining({ kind: 'generic', featureTypeId: 7, geometry: catchment.outline, locationProtected: true }),
    );
  });

  it('writes the size into the description of an unprotected one', () => {
    state.answer.data = catchment;
    show();
    ask({ longitude: 1.5, latitude: 1.5 });
    expect(state.form.props!.initial.description).toContain('1.23 km²');
  });

  it('offers no saving to a reader who may not create features', () => {
    state.answer.data = catchment;
    state.mayCreate = false;
    show();
    ask({ longitude: 1.5, latitude: 1.5 });
    expect(screen.queryByTestId('catchment-save')).toBeNull();
  });
});
