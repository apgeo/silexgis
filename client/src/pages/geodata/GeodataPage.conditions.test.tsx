// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { emptyDocument, withWhere } from '../../filters/document.ts';
import type { FilterDocument, FilterNode } from '../../filters/types.ts';
import { readWorldFilter } from '../../filters/worldList.ts';
import { lateRouter } from '../../testLateRouter.ts';

/**
 * The conditions of the two geodata lists while the page is not yet drawn from the address it has
 * just written: what the editor opens on, what becomes of a row being written in it, and which
 * list a condition set right after changing tabs lands on.
 */

const GEOFILE_WORLD = 'geofile';
const RASTER_WORLD = 'georeferencedMap';

const isOf = (field: string, value: string): FilterNode => ({
  node: 'condition',
  field,
  op: 'equals',
  values: [{ type: 'id', value }],
});
const GPX = isOf('format', 'gpx');
const CAVE_MAPS = isOf('mapKind', 'caveMap');

const { listCalls, editorSpy, saved } = vi.hoisted(() => ({
  listCalls: { files: [] as (string | undefined)[], maps: [] as (string | undefined)[] },
  editorSpy: vi.fn(),
  saved: { current: [] as unknown[] },
}));

vi.mock('../../api/hooks.ts', () => {
  const mutation = () => ({ mutateAsync: vi.fn(), isPending: false });
  const listed = (calls: (string | undefined)[]) => (params: { filter?: string }) => {
    calls.push(params.filter);
    return { data: { items: [], page: 1, pageSize: 20, totalItems: 0 }, isFetching: false, isError: false };
  };
  return {
    usePipelineSlotByEntity: () => ({ data: null }),
    useCan: () => true,
    useCreateDoor: () => ({ canCreate: true, unbound: true, cavingGroups: [] }),
    useMe: () => ({ data: { id: 'user-1' } }),
    useGeofiles: listed(listCalls.files),
    useUploadGeofile: mutation,
    useUpdateGeofile: mutation,
    useReplaceGeofileFile: mutation,
    useDeleteGeofile: mutation,
    useGeofileForEdit: () => ({ isLoading: false, isError: false }),
    useRasterMaps: listed(listCalls.maps),
    useUploadRasterMap: mutation,
    useDeleteRasterMap: mutation,
    useUpdateRasterMap: mutation,
    useRasterMapForEdit: () => ({ isLoading: false, isError: false }),
    useRenderRasterMap: mutation,
    useReplaceRasterSource: mutation,
    useFilterVocabulary: () => ({ data: { worlds: [] } }),
    useFilterQuery: () => ({ data: undefined, isFetching: false }),
    useFilterResolve: () => ({ data: [] }),
  };
});

vi.mock('../../api/hooks/savedFilters.ts', () => ({
  useSavedFilters: () => ({ isSuccess: true, data: saved.current }),
  useCreateSavedFilter: () => ({ mutateAsync: vi.fn(), isPending: false }),
  documentOf: (f: { document: unknown }) => f.document,
  appliesTo: (f: { document: FilterDocument }, world: string) => f.document.scope.some((s) => s.world === world),
}));
vi.mock('../../components/filters/useSavedFilterAudienceChoice.ts', () => ({
  useSavedFilterAudienceChoice: () => ({ groups: [], otherGroups: [], defaultAudience: { kind: 'private' } }),
  savedFilterSaveFailedKey: () => 'savedFilters.saveFailed',
}));

// The editor has its own tests; here only what it is opened on, and that a draft in it lives on.
vi.mock('../../components/filters/FilterEditor.tsx', () => ({
  default: (props: { document: FilterDocument }) => {
    editorSpy(props);
    return <input data-testid="stub-draft" />;
  },
}));

vi.mock('./ImportBatchesTab.tsx', () => ({ default: () => null }));
vi.mock('./WithheldLayers.tsx', () => ({ default: () => null }));
vi.mock('./GeofileEncodingDialog.tsx', () => ({ default: () => null }));
vi.mock('../../components/geodata/UploadDropzone.tsx', () => ({ default: () => null }));
vi.mock('../../components/geodata/placement/PlacementEditorModal.tsx', () => ({ default: () => null }));
vi.mock('../../components/cavingGroups/CavingGroupPicker.tsx', () => ({ default: () => null }));
vi.mock('../../map/mapContext.ts', () => ({ fitGeoJsonGeometry: vi.fn() }));

const { default: GeodataPage } = await import('./GeodataPage.tsx');

function show(start: string) {
  const { LateRouter, written, arrive } = lateRouter(start);
  render(
    <App>
      <LateRouter>
        <GeodataPage />
      </LateRouter>
    </App>,
  );
  return { arrive, address: () => new URLSearchParams(written.at(-1)!.split('?')[1]) };
}

async function applySaved(list: 'geodata' | 'raster', name: string) {
  fireEvent.mouseDown(within(screen.getByTestId(`${list}-apply-saved`)).getByRole('combobox'));
  // The other list's own choices may still be on the page, closed; the ones just opened come last.
  fireEvent.click((await screen.findAllByText(name)).at(-1)!);
}

function writeADraft(list: 'geodata' | 'raster') {
  fireEvent.click(screen.getByTestId(`${list}-advanced`));
  fireEvent.change(screen.getByTestId('stub-draft'), { target: { value: 'a row being written' } });
}

const openedOn = () => (editorSpy.mock.lastCall![0] as { document: FilterDocument }).document.scope[0].where;

beforeEach(async () => {
  await i18n.changeLanguage('en');
  listCalls.files.length = 0;
  listCalls.maps.length = 0;
  editorSpy.mockReset();
  saved.current = [
    { id: 'f-1', name: 'Tracks', state: 'ready', document: withWhere(emptyDocument([GEOFILE_WORLD]), GEOFILE_WORLD, GPX) },
    { id: 'f-2', name: 'Cave maps', state: 'ready', document: withWhere(emptyDocument([RASTER_WORLD]), RASTER_WORLD, CAVE_MAPS) },
  ];
});
afterEach(cleanup);

it.each([
  { list: 'geodata' as const, start: '/geodata', name: 'Tracks', where: GPX },
  { list: 'raster' as const, start: '/geodata?tab=raster', name: 'Cave maps', where: CAVE_MAPS },
])('keeps a row being written in the $list conditions when a saved filter applied before it arrives', async ({ list, start, name, where }) => {
  const { arrive } = show(start);
  await applySaved(list, name);
  writeADraft(list);
  arrive();

  expect(screen.getByTestId('stub-draft')).toHaveValue('a row being written');
  // Opened over the saved filter, not over the list from before it.
  expect(openedOn()).toEqual(where);
});

it('puts a condition set right after changing tabs on the list of that tab', async () => {
  const { arrive, address } = show('/geodata');
  await applySaved('geodata', 'Tracks');
  fireEvent.click(screen.getByRole('tab', { name: i18n.t('geodata.tabRaster') }));
  // The other list's conditions stay behind with it, rather than being refused as unreadable here.
  expect(screen.queryByTestId('raster-unreadable-link')).toBeNull();
  expect(listCalls.maps.at(-1)).toBeUndefined();

  await applySaved('raster', 'Cave maps');
  expect(address().get('tab')).toBe('raster');
  expect(readWorldFilter(address(), RASTER_WORLD).where).toEqual(CAVE_MAPS);
  arrive();
  expect(screen.getByRole('tab', { name: i18n.t('geodata.tabRaster') })).toHaveAttribute('aria-selected', 'true');
  expect(listCalls.maps.at(-1)).toBeDefined();
});
