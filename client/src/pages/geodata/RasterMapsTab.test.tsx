// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useSearchParams } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { RasterMapInfo } from '../../api/hooks.ts';
import { worldToken } from '../../filters/worldList.ts';
import type { FilterNode } from '../../filters/types.ts';

const { queryCalls, updateSpy, deleteSpy, replaceSpy, listCalls, can } = vi.hoisted(() => ({
  queryCalls: [] as { body: unknown; enabled: boolean }[],
  updateSpy: vi.fn(),
  deleteSpy: vi.fn(),
  replaceSpy: vi.fn(),
  listCalls: [] as Record<string, unknown>[],
  can: { value: true },
}));

const hit = (id: string, title: string) =>
  ({ world: 'feature', id, title, subtitle: 'Cave', symbol: null, placeable: false });

const raster = (caveFeatureId: string | null): RasterMapInfo => ({
  id: 'map-1',
  name: 'Harta 1',
  description: null,
  mapKind: 'caveMap',
  fileId: 'file-1',
  status: 'ready',
  processingError: null,
  bbox: null,
  minZoom: null,
  maxZoom: null,
  attribution: null,
  defaultOpacity: 0.8,
  caveFeatureId,
  ownerUserId: 'user-1',
  cavingGroupId: null,
  visibility: 'private',
  cogUrl: null,
  createdAt: '2026-01-01T00:00:00Z',
  updatedAt: '2026-01-01T00:00:00Z',
  hasEmbeddedPlacement: false,
});

let rows: RasterMapInfo[] = [];

// Where the reader may upload, when a test sets it apart from the right over maps as such; and who they are.
const door: { value: { canCreate: boolean; unbound: boolean; cavingGroups: { id: string; name: string }[] } | null } = {
  value: null,
};
const me = { id: 'somebody-else' };
const uploadSpy = vi.fn();

// Which repository writes a thing, by `kind/id`, as the slot question answers it.
const writtenBy: Record<string, { projectName: string; lastRelease: number | null }> = {};

vi.mock('../../api/hooks.ts', () => ({
  usePipelineSlotByEntity: (kind: string, id: string) => ({ data: writtenBy[`${kind}/${id}`] ?? null }),
  useCan: () => can.value,
  useCreateDoor: () => door.value ?? { canCreate: can.value, unbound: can.value, cavingGroups: [] },
  useMe: () => ({ data: { id: me.id } }),
  useRasterMaps: (params: Record<string, unknown>) => (listCalls.push(params), { data: { items: rows, page: 1, pageSize: 20, totalItems: rows.length }, isFetching: false, isError: false }),
  useUploadRasterMap: () => ({ mutateAsync: uploadSpy }),
  useDeleteRasterMap: () => ({ mutateAsync: deleteSpy }),
  useUpdateRasterMap: () => ({ mutateAsync: updateSpy, isPending: false }),
  // The editor reads the map afresh when it opens; here that read answers with the row itself.
  useRasterMapForEdit: (id: string | undefined) => {
    const value = rows.find((row) => row.id === id);
    return value ? { data: { value, version: '"3"' }, isLoading: false, isError: false } : { isLoading: false, isError: false };
  },
  useRenderRasterMap: () => ({ mutateAsync: vi.fn(), isPending: false }),
  useReplaceRasterSource: () => ({ mutateAsync: replaceSpy, isPending: false }),
  useFilterVocabulary: () => ({ data: { worlds: [{ world: 'feature', labelKey: 'x', fields: [], sorts: [] }] } }),
  useFilterQuery: (body: unknown, enabled: boolean) => {
    queryCalls.push({ body, enabled });
    return enabled
      ? {
          data: {
            worlds: [{ world: 'feature', hits: [hit('cave-1', 'Peștera 1'), hit('cave-2', 'Peștera 2')], total: null }],
            page: 1, pageSize: 8, counted: false,
          },
          isFetching: false,
        }
      : { data: undefined, isFetching: false };
  },
  // The stored cave is named the way the route names it; one this account cannot read is not.
  useFilterResolve: (_world: string, ids: readonly string[]) => ({
    data: ids.filter((id) => id === 'cave-1').map((id) => hit(id, 'Peștera 1')),
  }),
}));

// The condition editor and saved filters have their own tests; here only what the tab asks of the list.
vi.mock('../../components/cavingGroups/CavingGroupPicker.tsx', () => ({
  default: ({ value, onChange }: { value?: string | null; onChange?: (v: string | undefined) => void }) => (
    <input data-testid="caving-group-picker" value={value ?? ''} onChange={(e) => onChange?.(e.target.value || undefined)} />
  ),
}));

vi.mock('../../components/filters/WorldFilterBar.tsx', () => ({
  default: ({ world, where }: { world: string; where: unknown }) => (
    <div data-testid="world-filter-bar" data-world={world} data-on={where === null ? 'no' : 'yes'} />
  ),
}));

// The placement editor has its own test and draws a map; here only which sheet the tab opens it for.
vi.mock('../../components/geodata/placement/PlacementEditorModal.tsx', () => ({
  default: ({ raster }: { raster: RasterMapInfo | null }) =>
    raster ? <div data-testid="fake-placement-editor" data-raster={raster.id} /> : null,
}));

const { default: RasterMapsTab } = await import('./RasterMapsTab.tsx');

/** The tab as the geodata page holds it: the page has the address, and hands it down. */
function Tab() {
  const [searchParams, setSearchParams] = useSearchParams();
  return <RasterMapsTab searchParams={searchParams} onSearchParams={setSearchParams} />;
}

function openEditor(caveFeatureId: string | null) {
  rows = [raster(caveFeatureId)];
  const { container } = render(
    <MemoryRouter>
      <App>
        <Tab />
      </App>
    </MemoryRouter>,
  );
  const edit = container.querySelector('.anticon-edit')?.closest('button');
  fireEvent.click(edit!);
}

function sentBody() {
  const [request] = updateSpy.mock.lastCall as [{ body: { caveFeatureId: string | null } }];
  return request.body;
}

afterEach(cleanup);
beforeEach(() => {
  queryCalls.length = 0;
  listCalls.length = 0;
  updateSpy.mockReset();
  updateSpy.mockResolvedValue({});
  deleteSpy.mockReset();
});

describe('RasterMapsTab — saving and deleting', () => {
  it('saves with the version, zoom range and caving group of the map as read when the editor opened', async () => {
    rows = [{ ...raster(null), minZoom: 3, maxZoom: 18, cavingGroupId: 'group-1', visibility: 'cavingGroup' }];
    const { container } = render(
      <MemoryRouter>
        <App>
          <Tab />
        </App>
      </MemoryRouter>,
    );
    fireEvent.click(container.querySelector('.anticon-edit')!.closest('button')!);
    fireEvent.click(screen.getByRole('button', { name: /OK/i }));

    await waitFor(() => expect(updateSpy).toHaveBeenCalled());
    const [request] = updateSpy.mock.lastCall as [{ version?: string; body: Record<string, unknown> }];
    expect(request.version).toBe('"3"');
    expect(request.body).toMatchObject({
      minZoom: 3,
      maxZoom: 18,
      cavingGroupId: 'group-1',
      visibility: 'cavingGroup',
    });
  });

  it('says why a delete was refused', async () => {
    deleteSpy.mockRejectedValue(new ApiError(409, 'georeferenced_map.busy'));
    rows = [raster(null)];
    const { container } = render(
      <MemoryRouter>
        <App>
          <Tab />
        </App>
      </MemoryRouter>,
    );
    fireEvent.click(container.querySelector('.anticon-delete')!.closest('button')!);
    fireEvent.click(await screen.findByRole('button', { name: /^ok$/i }));

    expect(await screen.findByText(i18n.t('geodata.refusals.busy'))).toBeInTheDocument();
  });
});

describe('RasterMapsTab — the linked cave', () => {
  it('names the linked cave without searching for it', () => {
    openEditor('cave-1');
    expect(screen.getByTestId('raster-map-cave-picker').textContent).toContain('Peștera 1');
  });

  it('shows a linked cave this account may not read as not shown, never as its identifier', () => {
    openEditor('cave-hidden');
    const trigger = screen.getByTestId('raster-map-cave-picker');
    expect(trigger.textContent).not.toContain('cave-hidden');
    fireEvent.click(trigger);
    expect(screen.getByTestId('raster-map-cave-picker-restricted')).toBeTruthy();
  });

  it('searches caves only and saves the one picked', async () => {
    openEditor(null);
    fireEvent.click(screen.getByTestId('raster-map-cave-picker'));
    fireEvent.change(screen.getByTestId('raster-map-cave-picker-input'), { target: { value: 'pe' } });
    // The search is debounced; a loaded machine can take longer than the default second to answer.
    fireEvent.click(await screen.findByRole('button', { name: /Peștera 2/ }, { timeout: 3000 }));

    const asked = [...queryCalls].reverse().find((c) => c.enabled)?.body;
    expect(JSON.stringify(asked)).toContain('"kind"');
    expect(JSON.stringify(asked)).toContain('"cave"');

    fireEvent.click(screen.getByRole('button', { name: /OK/i }));
    await waitFor(() => expect(updateSpy).toHaveBeenCalled());
    expect(sentBody().caveFeatureId).toBe('cave-2');
  });

  it('can unlink the cave', async () => {
    openEditor('cave-1');
    fireEvent.click(screen.getByTestId('raster-map-cave-picker'));
    fireEvent.click(screen.getByTestId('raster-map-cave-picker-clear'));

    fireEvent.click(screen.getByRole('button', { name: /OK/i }));
    await waitFor(() => expect(updateSpy).toHaveBeenCalled());
    expect(sentBody().caveFeatureId).toBeNull();
  });
});

describe('RasterMapsTab — the list filter', () => {
  const kindIs = (value: string): FilterNode => ({
    node: 'condition', field: 'mapKind', op: 'equals', values: [{ type: 'id', value }],
  });

  function mountAt(search: string) {
    rows = [raster(null)];
    render(
      <MemoryRouter initialEntries={[`/geodata?tab=raster${search}`]}>
        <App>
          <Tab />
        </App>
      </MemoryRouter>,
    );
  }

  it('asks the list with no filter when the address holds none', () => {
    mountAt('');
    expect(listCalls.at(-1)?.filter).toBeUndefined();
    expect(screen.getByTestId('world-filter-bar').dataset.world).toBe('georeferencedMap');
    expect(screen.getByTestId('world-filter-bar').dataset.on).toBe('no');
  });

  it('asks the list with the conditions a link carries', () => {
    const token = worldToken('georeferencedMap', kindIs('caveMap'))!;
    mountAt(`&filter=${token}`);
    expect(listCalls.at(-1)?.filter).toBe(token);
    expect(screen.getByTestId('world-filter-bar').dataset.on).toBe('yes');
  });

  it('does not take a filter about geodata files as its own', () => {
    const wrongWorld = worldToken('geofile', kindIs('gpx'))!;
    mountAt(`&filter=${wrongWorld}`);
    expect(listCalls.at(-1)?.filter).toBeUndefined();
  });
});

describe('RasterMapsTab — without the right to change maps', () => {
  afterEach(() => {
    cleanup();
    can.value = true;
    door.value = null;
    me.id = 'somebody-else';
    uploadSpy.mockReset();
  });

  const drop = (container: HTMLElement) =>
    fireEvent.change(container.querySelector('input[type="file"]')!, {
      target: { files: [new File(['x'], 'harta.pdf')] },
    });

  function mount() {
    rows = [raster(null)];
    const { container } = render(
      <MemoryRouter>
        <App>
          <Tab />
        </App>
      </MemoryRouter>,
    );
    return container;
  }

  it('offers the edit, delete and upload controls to an account that may use them', () => {
    const container = mount();
    expect(container.querySelector('.anticon-edit')).not.toBeNull();
    expect(container.querySelector('.anticon-delete')).not.toBeNull();
    expect(container.querySelector('.ant-upload-drag')).not.toBeNull();
  });

  it('offers none of them to an account that may only read', () => {
    can.value = false;
    const container = mount();
    expect(screen.getByText('Harta 1')).toBeTruthy();
    expect(container.querySelector('.anticon-edit')).toBeNull();
    expect(container.querySelector('.anticon-delete')).toBeNull();
    expect(container.querySelector('.ant-upload-drag')).toBeNull();
  });

  it('lets somebody correct a map of their own without the right over maps as such', () => {
    can.value = false;
    me.id = 'user-1';
    expect(mount().querySelector('.anticon-edit')).not.toBeNull();
  });

  it('says which group a map will belong to, and sends it, when the right comes from one group', async () => {
    can.value = false;
    door.value = { canCreate: true, unbound: false, cavingGroups: [{ id: 'g-1', name: 'Clubul Unu' }] };
    uploadSpy.mockResolvedValue(raster(null));
    const container = mount();

    expect(screen.getByTestId('owning-club').textContent).toContain('Clubul Unu');
    expect(screen.queryByTestId('owning-club-choice')).toBeNull();
    drop(container);
    await waitFor(() => expect(uploadSpy).toHaveBeenCalled());
    expect(uploadSpy.mock.lastCall![0]).toMatchObject({ cavingGroupId: 'g-1' });
  });

  it('takes no file until one of several groups is chosen', async () => {
    can.value = false;
    door.value = {
      canCreate: true,
      unbound: false,
      cavingGroups: [{ id: 'g-1', name: 'Clubul Unu' }, { id: 'g-2', name: 'Clubul Doi' }],
    };
    uploadSpy.mockResolvedValue(raster(null));
    const container = mount();

    expect(container.querySelector('.ant-upload-drag')!.className).toContain('ant-upload-disabled');
    fireEvent.mouseDown(within(screen.getByTestId('owning-club')).getByRole('combobox'));
    fireEvent.click(await screen.findByTitle('Clubul Doi'));
    expect(container.querySelector('.ant-upload-drag')!.className).not.toContain('ant-upload-disabled');
    drop(container);
    await waitFor(() => expect(uploadSpy).toHaveBeenCalled());
    expect(uploadSpy.mock.lastCall![0]).toMatchObject({ cavingGroupId: 'g-2' });
  });

  it('asks nothing about a group of somebody who holds the right over maps', () => {
    mount();
    expect(screen.queryByTestId('owning-club')).toBeNull();
  });
});

describe('RasterMapsTab — map sheets drawn from a document', () => {
  afterEach(cleanup);

  const sheet = (status: RasterMapInfo['status']): RasterMapInfo => ({
    ...raster(null),
    id: 'sheet-1',
    name: 'Planșa 1',
    status,
    sourceFileId: 'pdf-1',
    sourcePage: 1,
    sourcePageCount: 2,
    sourceLayers: ['Contur', 'Text'],
    renderLayers: null,
    renderDpi: 300,
    renderWidth: 2400,
    renderHeight: 1680,
  });

  function mount(rowsNow: RasterMapInfo[]) {
    rows = rowsNow;
    return render(
      <MemoryRouter>
        <App>
          <Tab />
        </App>
      </MemoryRouter>,
    );
  }

  it('takes a PDF and a scanned picture as well as a GeoTIFF', () => {
    const { container } = mount([]);
    expect(container.querySelector('input[type=file]')?.getAttribute('accept')).toBe(
      '.tif,.tiff,.pdf,.png,.jpg,.jpeg',
    );
  });

  it('warns, in the editor, once a sheet is linked to a cave', () => {
    const { container } = mount([{ ...sheet('ready'), caveFeatureId: 'cave-1' }]);
    fireEvent.click(container.querySelector('.anticon-edit')!.closest('button')!);
    expect(screen.getByTestId('sheet-cave-warning')).toBeTruthy();
  });

  it('does not warn for a sheet linked to no cave, nor for a GeoTIFF linked to one', () => {
    const { container } = mount([sheet('ready'), { ...raster('cave-1'), id: 'tif-1', name: 'Harta 2' }]);
    const edits = container.querySelectorAll('.anticon-edit');
    fireEvent.click(edits[0].closest('button')!);
    expect(screen.queryByTestId('sheet-cave-warning')).toBeNull();
  });

  it('warns the moment a cave is picked for a sheet', async () => {
    const { container } = mount([sheet('ready')]);
    fireEvent.click(container.querySelector('.anticon-edit')!.closest('button')!);
    expect(screen.queryByTestId('sheet-cave-warning')).toBeNull();
    fireEvent.click(screen.getByTestId('raster-map-cave-picker'));
    fireEvent.change(screen.getByTestId('raster-map-cave-picker-input'), { target: { value: 'pe' } });
    fireEvent.click(await screen.findByRole('button', { name: /Peștera 2/ }, { timeout: 3000 }));
    expect(await screen.findByTestId('sheet-cave-warning')).toBeTruthy();
  });

  it('names an unplaced sheet as needing placement and opens the editor for it', () => {
    mount([sheet('unplaced')]);
    expect(screen.getByText('Needs placement')).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Show on map' })).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Place on map…' }));
    expect(screen.getByTestId('fake-placement-editor').dataset.raster).toBe('sheet-1');
  });

  it('offers to adjust a placed sheet, and to draw it again', () => {
    mount([sheet('ready')]);
    expect(screen.getByRole('button', { name: 'Adjust placement…' })).toBeEnabled();
    fireEvent.click(screen.getByRole('button', { name: 'Redraw…' }));
    expect(screen.getByTestId('redraw-page')).toBeTruthy();
  });

  it('holds both back while the sheet is being processed', () => {
    mount([sheet('processing')]);
    expect(screen.getByRole('button', { name: 'Place on map…' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Redraw…' })).toBeDisabled();
  });

  it('offers neither for a GeoTIFF', () => {
    mount([raster(null)]);
    expect(screen.queryByRole('button', { name: 'Place on map…' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Redraw…' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Replace file…' })).toBeNull();
  });

  /** The file input behind a sheet row's Replace file… button. */
  const replaceInput = () =>
    screen.getByRole('button', { name: 'Replace file…' }).closest('.ant-upload')!.querySelector('input[type=file]')!;

  it("replaces a sheet's file with the one chosen and says it is being drawn again", async () => {
    replaceSpy.mockReset();
    replaceSpy.mockResolvedValue(sheet('processing'));
    mount([sheet('ready')]);
    expect(replaceInput().getAttribute('accept')).toBe('.pdf,.png,.jpg,.jpeg,.tif,.tiff');
    const file = new File(['%PDF-1.4'], 'newer-plan.pdf', { type: 'application/pdf' });
    fireEvent.change(replaceInput(), { target: { files: [file] } });
    await waitFor(() => expect(replaceSpy).toHaveBeenCalledTimes(1));
    const [request] = replaceSpy.mock.lastCall as [{ id: string; file: File }];
    expect(request.id).toBe('sheet-1');
    expect(request.file.name).toBe('newer-plan.pdf');
    expect(await screen.findByText('The sheet is being drawn from the new file.')).toBeTruthy();
  });

  it('says why a replacement was refused', async () => {
    replaceSpy.mockReset();
    replaceSpy.mockRejectedValue(new ApiError(400, 'georeferenced_map.source_kind_changed'));
    mount([sheet('unplaced')]);
    fireEvent.change(replaceInput(), { target: { files: [new File(['x'], 'scan.png', { type: 'image/png' })] } });
    expect(await screen.findByText('Replace a PDF with a PDF, and a picture with a picture.')).toBeTruthy();
  });

  it('holds the replacement back while the sheet is being processed', () => {
    mount([sheet('processing')]);
    expect(screen.getByRole('button', { name: 'Replace file…' })).toBeDisabled();
  });

  it('says which repository writes a sheet, and warns on its replace button that the next publication puts the file back', async () => {
    writtenBy['map-sheet/sheet-1'] = { projectName: 'Survey repository', lastRelease: 3 };
    try {
      mount([sheet('ready')]);
      expect(screen.getByTestId('written-by-repository').textContent).toContain('Written by the repository Survey repository · release 3');
      fireEvent.mouseEnter(screen.getByRole('button', { name: 'Replace file…' }));
      expect((await screen.findByTestId('replaced-by-repository')).textContent).toContain(
        'A repository writes this. The next publication will replace it again.',
      );
    } finally {
      delete writtenBy['map-sheet/sheet-1'];
    }
  });

  it('names no repository for a sheet none writes, and its replace button warns of nothing', async () => {
    mount([sheet('ready')]);
    expect(screen.queryByTestId('written-by-repository')).toBeNull();
    fireEvent.mouseEnter(screen.getByRole('button', { name: 'Replace file…' }));
    await waitFor(() => expect(screen.getAllByText('Replace file…').length).toBeGreaterThan(0));
    expect(screen.queryByTestId('replaced-by-repository')).toBeNull();
  });
});
