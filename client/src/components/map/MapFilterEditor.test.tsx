// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, expect, it, vi } from 'vitest';
import '../../i18n';
import { emptyDocument, withWhere } from '../../filters/document.ts';
import type { FilterDocument } from '../../filters/types.ts';
import type { SpatialSources } from '../filters/spatialSources.ts';
import type { MapFilter } from '../../map/mapFilters.ts';
import { afterRejectionsAreReported } from '../../testEventLoop.ts';

const createSpy = vi.hoisted(() => vi.fn());
const savedFilterId = '0e6f2c4a-5b1d-4c39-9b7e-2f8a1d3c4e5f';
const otherWorldId = '1f7a3d5b-6c2e-4d4a-8c8f-3a9b2e4d5f60';
const storedDocument: FilterDocument = withWhere(emptyDocument(['feature']), 'feature', {
  node: 'condition', field: 'name', op: 'contains', values: [{ type: 'text', value: 'urs' }],
});

vi.mock('../../api/hooks/savedFilters.ts', () => ({
  useSavedFilters: () => ({
    data: [
      { id: savedFilterId, name: 'Winter leads', state: 'ok', document: storedDocument },
      { id: otherWorldId, name: 'About trips', state: 'ok', document: emptyDocument(['tripLog']) },
    ],
  }),
  useCreateSavedFilter: () => ({ mutateAsync: createSpy, isPending: false }),
  documentOf: (f: { document: unknown }) => f.document ?? null,
  appliesTo: (f: { state: string; document: FilterDocument | null }, world: string) =>
    f.state !== 'unreadable' && f.document !== null && f.document.scope.some((s) => s.world === world),
}));

let editorProps: { document: FilterDocument; hiddenFields?: readonly string[]; world: string } | null = null;
let sourcesSeen: SpatialSources | null = null;
vi.mock('../filters/FilterEditor.tsx', async () => {
  const { useSpatialSources } = await import('../filters/spatialSources.ts');
  return { default: function StubEditor(props: {
    document: FilterDocument; hiddenFields?: readonly string[]; world: string;
    onApply: (d: FilterDocument) => void;
  }) {
    editorProps = props;
    sourcesSeen = useSpatialSources();
    return (
      <button type="button" data-testid="stub-apply" onClick={() => props.onApply(
        withWhere(props.document, 'feature', { node: 'condition', field: 'depth', op: 'greaterThan', values: [{ type: 'number', value: 50 }] }),
      )}>apply</button>
    );
  } };
});
vi.mock('../filters/useSavedFilterAudienceChoice.ts', () => ({
  useSavedFilterAudienceChoice: () => ({ groups: [], otherGroups: [], defaultAudience: { kind: 'private' } }),
  savedFilterSaveFailedKey: () => 'savedFilters.saveFailed',
}));

let selection: unknown = null;
vi.mock('../../stores/workspaceStore.ts', () => ({
  useWorkspaceStore: (select: (s: { selection: unknown }) => unknown) => select({ selection }),
}));
vi.mock('../../map/mapContext.ts', () => ({
  getWorkspaceMap: () => ({}),
  mapLonLatExtent: () => [24, 45, 25, 46],
}));

const { default: MapFilterEditor } = await import('./MapFilterEditor.tsx');

afterEach(() => {
  cleanup();
  editorProps = null;
  sourcesSeen = null;
  selection = null;
});

function open(filter: MapFilter | null) {
  const onChange = vi.fn();
  render(<MapFilterEditor filter={filter} onChange={onChange} />);
  fireEvent.click(screen.getByTestId('map-filter-edit'));
  return onChange;
}

it('opens the editor on the map world with every field on offer, and applies a document filter', () => {
  const onChange = open(null);

  expect(editorProps?.world).toBe('feature');
  expect(editorProps?.hiddenFields).toBeUndefined();
  fireEvent.click(screen.getByTestId('stub-apply'));

  expect(onChange).toHaveBeenCalledWith({
    kind: 'document',
    document: withWhere(emptyDocument(['feature']), 'feature', {
      node: 'condition', field: 'depth', op: 'greaterThan', values: [{ type: 'number', value: 50 }],
    }),
  });
});

it("starts from a copy of the saved filter's conditions when the map draws through one", () => {
  open({ kind: 'saved', savedFilterId });
  expect(editorProps?.document).toEqual(storedDocument);
});

it('offers saved filters about features, and not ones about something else', async () => {
  const onChange = open(null);

  fireEvent.mouseDown(within(screen.getByTestId('map-filter-apply-saved')).getByRole('combobox'));
  const other = await screen.findByText('About trips');
  expect(other.closest('.ant-select-item')?.getAttribute('aria-disabled')).toBe('true');
  fireEvent.click(screen.getByText('Winter leads'));

  expect(onChange).toHaveBeenCalledWith({ kind: 'saved', savedFilterId });
});

it('saves only conditions of its own: a saved filter in force has nothing new to save', () => {
  open({ kind: 'saved', savedFilterId });
  expect(screen.getByTestId('map-filter-save')).toBeDisabled();
});

it('calls itself a filter on the button and the drawer alike', () => {
  open(null);
  expect(screen.getByTestId('map-filter-edit').textContent).toBe('Filter…');
  expect(screen.getByText('Map filter')).toBeTruthy();
});

it('says why Save is off when there is nothing of its own to save', async () => {
  open(null);
  fireEvent.mouseEnter(screen.getByTestId('map-filter-save').parentElement!);
  expect(await screen.findByText('Apply some conditions first: there is nothing here yet to save.')).toBeTruthy();
});

it('says why Save is off while the map follows a saved filter', async () => {
  open({ kind: 'saved', savedFilterId });
  fireEvent.mouseEnter(screen.getByTestId('map-filter-save').parentElement!);
  expect(await screen.findByText('The map already follows a saved filter; change a condition to save a new one.')).toBeTruthy();
});

it('hands the editor the map view as an outline and the selected feature, and nothing else', () => {
  selection = { kind: 'feature', featureId: 'f-7' };
  open(null);

  expect(sourcesSeen?.selectedFeatureId).toBe('f-7');
  expect(sourcesSeen?.currentView()).toEqual([[[24, 45], [25, 45], [25, 46], [24, 46], [24, 45]]]);
});

it('has no selected feature to offer when a cluster or nothing is selected', () => {
  selection = { kind: 'cluster' };
  open(null);
  expect(sourcesSeen?.selectedFeatureId).toBeNull();
});

it('does not offer to store a filter that holds a view or a drawn outline, and still does for an object anchor', () => {
  const withPolygon: FilterDocument = withWhere(emptyDocument(['feature']), 'feature', {
    node: 'condition', field: 'position', op: 'inside',
    values: [{ type: 'polygon', coordinates: [[[24, 45], [25, 45], [25, 46], [24, 45]]] }],
  });
  const { unmount } = render(<MapFilterEditor filter={{ kind: 'document', document: withPolygon }} onChange={vi.fn()} />);
  fireEvent.click(screen.getByTestId('map-filter-edit'));
  expect(screen.getByTestId('map-filter-save')).toBeDisabled();
  unmount();

  const nearSelection: FilterDocument = withWhere(emptyDocument(['feature']), 'feature', {
    node: 'condition', field: 'position', op: 'within',
    values: [{ type: 'number', value: 500 }, { type: 'object', world: 'feature', id: 'f-7' }],
  });
  render(<MapFilterEditor filter={{ kind: 'document', document: nearSelection }} onChange={vi.fn()} />);
  fireEvent.click(screen.getByTestId('map-filter-edit'));
  expect(screen.getByTestId('map-filter-save')).not.toBeDisabled();
});

it('Save with no name marks the field, sends nothing and leaves no unhandled rejection', async () => {
  createSpy.mockReset();
  const unhandled: unknown[] = [];
  const record = (reason: unknown) => unhandled.push(reason);
  process.on('unhandledRejection', record);
  try {
    // The save dialog links to the saved-filter page, so it is drawn inside a router here.
    render(
      <MemoryRouter>
        <MapFilterEditor filter={{ kind: 'document', document: storedDocument }} onChange={vi.fn()} />
      </MemoryRouter>,
    );
    fireEvent.click(screen.getByTestId('map-filter-edit'));
    fireEvent.click(screen.getByTestId('map-filter-save'));
    const name = await screen.findByTestId('map-saved-filter-name');
    const dialog = name.closest('.ant-modal') as HTMLElement;
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(name.getAttribute('aria-invalid')).toBe('true'));
    await afterRejectionsAreReported();
    expect(createSpy).not.toHaveBeenCalled();
    expect(unhandled).toEqual([]);
  } finally {
    process.off('unhandledRejection', record);
  }
});
