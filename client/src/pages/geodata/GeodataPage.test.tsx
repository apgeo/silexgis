// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { MemoryRouter } from 'react-router-dom';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import { DownloadError } from '../../api/download.ts';
import type { GeofileInfo } from '../../api/hooks.ts';

const listCalls: { page?: number; pageSize?: number; search?: string }[] = [];
const updateMutate = vi.fn();
const deleteMutate = vi.fn();
const downloadFile = vi.fn();
const replaceMutate = vi.fn();
let writtenBy: { projectName: string; lastRelease: number } | null = null;
let rows: ((page: number) => GeofileInfo[]) | null = null;
let forEdit: { data?: { value: GeofileInfo; version?: string }; isLoading: boolean; isError: boolean; refetch?: () => void } = {
  isLoading: true,
  isError: false,
};
const forEditCalls: (string | undefined)[] = [];

const row = (n: number): GeofileInfo =>
  ({
    id: `geo-${n}`,
    name: `Fișier ${n}`,
    description: null,
    format: 'gpx',
    importStatus: 'imported',
    replacementPending: false,
    replacementError: null,
    visibility: 'private',
    cavingGroupId: null,
    style: null,
    bbox: null,
    featureCount: 1,
    sourceOptions: null,
  }) as unknown as GeofileInfo;

vi.mock('../../api/hooks.ts', () => ({
  usePipelineSlotByEntity: () => ({ data: writtenBy }),
  useReplaceGeofileFile: () => ({ mutateAsync: replaceMutate, isPending: false }),
  useCan: () => true,
  useCreateDoor: () => ({ canCreate: true, unbound: true, cavingGroups: [] }),
  useMe: () => ({ data: { id: 'user-1' } }),
  useGeofiles: (params: { page?: number; pageSize?: number; search?: string }) => {
    listCalls.push(params);
    const page = params.page ?? 1;
    return {
      data: {
        items: rows ? rows(page) : [row(page * 10 + 1), row(page * 10 + 2)],
        page,
        pageSize: params.pageSize ?? 20,
        totalItems: 100,
      },
      isFetching: false,
      isError: false,
    };
  },
  useUploadGeofile: () => ({ mutateAsync: vi.fn() }),
  useUpdateGeofile: () => ({ mutateAsync: updateMutate, isPending: false }),
  useDeleteGeofile: () => ({ mutateAsync: deleteMutate }),
  useGeofileForEdit: (id: string | undefined) => {
    forEditCalls.push(id);
    return id ? forEdit : { isLoading: false, isError: false };
  },
}));

vi.mock('../../api/download.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/download.ts')>('../../api/download.ts');
  return { ...actual, downloadFile: (url: string) => downloadFile(url) };
});

// The directory behind the picker has tests of its own; here it only has to hold a value.
vi.mock('../../components/cavingGroups/CavingGroupPicker.tsx', () => ({
  default: ({ value, onChange }: { value?: string | null; onChange?: (v: string | undefined) => void }) => (
    <input
      data-testid="caving-group-picker"
      value={value ?? ''}
      onChange={(e) => onChange?.(e.target.value || undefined)}
    />
  ),
}));

// The neighbours of the list are covered by their own tests; this file is about the list.
vi.mock('../../components/filters/WorldFilterBar.tsx', () => ({ default: () => null }));
vi.mock('./ImportBatchesTab.tsx', () => ({ default: () => null }));
vi.mock('./WithheldLayers.tsx', () => ({ default: () => null }));
vi.mock('./RasterMapsTab.tsx', () => ({ default: () => null }));
vi.mock('./GeofileEncodingDialog.tsx', () => ({ default: () => null }));
vi.mock('../../components/geodata/UploadDropzone.tsx', () => ({ default: () => null }));
vi.mock('../../map/mapContext.ts', () => ({ fitGeoJsonGeometry: vi.fn() }));

const { default: GeodataPage } = await import('./GeodataPage.tsx');

function show() {
  return render(
    <MemoryRouter>
      <App>
        <GeodataPage />
      </App>
    </MemoryRouter>,
  );
}

afterEach(cleanup);

// Controls are found by their label or their text here, not by role. A query by role asks for the
// computed style of every button and of everything around it, and against the style rules this page
// brings jsdom needs seconds for each such query: the tests took ten seconds apiece and ran into
// their time limit on a busy machine. By label the same lookup takes a tenth of a second.
describe('GeodataPage', () => {
  beforeEach(() => {
    listCalls.length = 0;
    forEditCalls.length = 0;
    updateMutate.mockReset();
    deleteMutate.mockReset();
    downloadFile.mockReset();
    replaceMutate.mockReset();
    writtenBy = null;
    rows = null;
    forEdit = { isLoading: true, isError: false };
  });

  it('asks for the first page of a new search rather than the page the old list was on', async () => {
    show();
    fireEvent.click(screen.getByTitle('3'));
    await waitFor(() => expect(listCalls.at(-1)).toMatchObject({ page: 3 }));

    fireEvent.change(screen.getByPlaceholderText(/search/i), { target: { value: 'ursilor' } });

    // A narrower list on page 3 would read as "nothing matches" while two files do.
    await waitFor(() => expect(listCalls.at(-1)).toMatchObject({ search: 'ursilor' }));
    expect(listCalls.at(-1)).toMatchObject({ page: 1, search: 'ursilor' });
  });

  it('says why a delete was refused', async () => {
    deleteMutate.mockRejectedValue(new ApiError(403));
    show();

    fireEvent.click(screen.getAllByLabelText(i18n.t('iconButtons.delete'))[0]);
    // The edit dialog is in the page from the start, hidden, with an OK of its own.
    fireEvent.click(await screen.findByText('OK', { selector: '.ant-popconfirm *' }));

    expect(await screen.findByText(i18n.t('geodata.refusals.forbidden'))).toBeInTheDocument();
  });

  it('says why an export was refused', async () => {
    downloadFile.mockRejectedValue(new DownloadError(404));
    show();

    fireEvent.mouseEnter(screen.getAllByLabelText(i18n.t('iconButtons.download'))[0]);
    fireEvent.click(await screen.findByText('GPX', { selector: '[role="menuitem"] *' }));

    await waitFor(() => expect(downloadFile).toHaveBeenCalledTimes(1));
    expect(await screen.findByText(i18n.t('geodata.refusals.gone'))).toBeInTheDocument();
  });

  it('edits from a fresh read and sends the style, group and version that read returned', async () => {
    // The list row is older than the file: another edit has since given it a style and a group.
    forEdit = {
      isLoading: false,
      isError: false,
      data: {
        value: {
          ...row(11),
          name: 'Renamed elsewhere',
          style: { stroke: '#123456' },
          cavingGroupId: 'group-1',
          visibility: 'cavingGroup',
        } as unknown as GeofileInfo,
        version: '"7"',
      },
    };
    updateMutate.mockResolvedValue({});
    show();

    fireEvent.click(screen.getAllByLabelText(i18n.t('geodata.edit'))[0]);
    expect(await screen.findByDisplayValue('Renamed elsewhere')).toBeInTheDocument();
    expect(forEditCalls).toContain('geo-11');

    fireEvent.click(screen.getByText('OK'));

    await waitFor(() => expect(updateMutate).toHaveBeenCalledTimes(1));
    expect(updateMutate.mock.calls[0][0]).toMatchObject({
      id: 'geo-11',
      version: '"7"',
      body: {
        name: 'Renamed elsewhere',
        style: { stroke: '#123456' },
        cavingGroupId: 'group-1',
        visibility: 'cavingGroup',
      },
    });
  });

  it('asks for a caving group before saving caving-group visibility without one', async () => {
    forEdit = {
      isLoading: false,
      isError: false,
      data: { value: { ...row(11), visibility: 'cavingGroup', cavingGroupId: null } as unknown as GeofileInfo },
    };
    show();

    fireEvent.click(screen.getAllByLabelText(i18n.t('geodata.edit'))[0]);
    await screen.findByTestId('caving-group-picker');
    fireEvent.click(screen.getByText('OK'));

    expect(await screen.findByText(i18n.t('geodata.cavingGroupRequired'))).toBeInTheDocument();
    expect(updateMutate).not.toHaveBeenCalled();

    fireEvent.change(screen.getByTestId('caving-group-picker'), { target: { value: 'group-2' } });
    fireEvent.click(screen.getByText('OK'));
    await waitFor(() => expect(updateMutate).toHaveBeenCalledTimes(1));
    expect(updateMutate.mock.calls[0][0].body).toMatchObject({ cavingGroupId: 'group-2', visibility: 'cavingGroup' });
  });

  it('says why a save was refused', async () => {
    forEdit = { isLoading: false, isError: false, data: { value: row(11) } };
    updateMutate.mockRejectedValue(new ApiError(403, 'access.caving_group_binding_forbidden'));
    show();

    fireEvent.click(screen.getAllByLabelText(i18n.t('geodata.edit'))[0]);
    await screen.findByTestId('caving-group-picker');
    fireEvent.click(screen.getByText('OK'));

    expect(await screen.findByText(i18n.t('geodata.refusals.groupNotAllowed'))).toBeInTheDocument();
  });

  const chooseFile = async (id: string, file: File) => {
    const input = (await screen.findByTestId(`geodata-replace-file-${id}`)).closest('.ant-upload')?.querySelector('input[type="file"]');
    fireEvent.change(input as HTMLInputElement, { target: { files: [file] } });
    return input as HTMLInputElement;
  };

  const now = (over: Partial<GeofileInfo> = {}, version = '"7"') => {
    const refetch = vi.fn();
    forEdit = { data: { value: { ...row(1), ...over } as GeofileInfo, version }, isLoading: false, isError: false, refetch };
    return refetch;
  };

  it("asks before a layer's file is replaced, naming the file, the layer and who sees it, and sends the version it asked about", async () => {
    rows = () => [{ ...row(1), format: 'shapefile' } as GeofileInfo];
    now({ visibility: 'authenticated' });
    replaceMutate.mockResolvedValue(row(1));
    show();
    const file = new File(['x'], 'plan.zip');
    const input = await chooseFile('geo-1', file);
    expect(input.accept).toBe('.zip');
    const dialog = await screen.findByTestId('replace-layer-dialog');
    expect(dialog.textContent).toContain('plan.zip');
    expect(dialog.textContent).toContain('Fișier 1');
    expect(screen.getByTestId('replace-layer-audience').textContent).toBe(i18n.t('geodata.replaceLayer.seenBy.authenticated'));
    expect(dialog.textContent).toContain(i18n.t('geodata.replaceLayer.protected'));
    expect(replaceMutate).not.toHaveBeenCalled();
    fireEvent.click(screen.getByTestId('replace-layer-confirm'));
    await waitFor(() => expect(replaceMutate).toHaveBeenCalledWith({ id: 'geo-1', file, version: '"7"' }));
    expect(await screen.findByText(i18n.t('geodata.layerReplaceQueued', { name: 'Fișier 1' }))).toBeTruthy();
  });

  it('asks again about the layer as it is now when somebody changed it meanwhile', async () => {
    const refetch = now();
    replaceMutate.mockRejectedValue(new ApiError(412, 'concurrency.version_mismatch'));
    show();
    await chooseFile('geo-11', new File(['x'], 'a.gpx'));
    fireEvent.click(await screen.findByTestId('replace-layer-confirm'));
    await waitFor(() => expect(refetch).toHaveBeenCalled());
    expect(screen.getByTestId('replace-layer-dialog')).toBeTruthy();
    expect(screen.queryByTestId('replace-layer-failure')).toBeNull();
  });

  it.each([
    ['geofile.shapefile_no_crs', 'shapefileNoCrs'],
    ['geofile.shapefile_incomplete', 'shapefileIncomplete'],
    ['geofile.shapefile_not_accepted', 'shapefileNotAccepted'],
    ['geofile.format_changed', 'formatChanged'],
    ['geofile.columns_missing', 'columnsMissing'],
  ])('says in plain words why a file was not taken: %s', async (code, key) => {
    now();
    replaceMutate.mockRejectedValue(new ApiError(400, code));
    show();
    await chooseFile('geo-11', new File(['x'], 'a.gpx'));
    fireEvent.click(await screen.findByTestId('replace-layer-confirm'));
    expect((await screen.findByTestId('replace-layer-failure')).textContent).toContain(i18n.t(`geodata.upload.errors.${key}`));
  });

  it('says beside a layer still drawn that its file could not be read again', async () => {
    rows = () => [{ ...row(1), importError: 'No coordinate system.' } as GeofileInfo, row(2)];
    show();
    expect((await screen.findByTestId('geodata-reread-geo-1')).textContent).toBe(i18n.t('geodata.replacement.reread'));
    expect(screen.queryByTestId('geodata-reread-geo-2')).toBeNull();
  });

  it('says beside a layer that a new file is being read or was not taken, and goes on offering it to the map', async () => {
    rows = () => [
      { ...row(1), replacementPending: true } as GeofileInfo,
      { ...row(2), replacementError: 'No readable features.' } as GeofileInfo,
      row(3),
    ];
    show();
    expect((await screen.findByTestId('geodata-replacement-geo-1')).textContent).toBe(i18n.t('geodata.replacement.pending'));
    expect(screen.getByTestId('geodata-replacement-geo-2').textContent).toBe(i18n.t('geodata.replacement.failed'));
    expect(screen.queryByTestId('geodata-replacement-geo-3')).toBeNull();
    for (const button of screen.getAllByLabelText(i18n.t('geodata.showOnMap'))) {
      expect(button).toBeEnabled();
    }
    // One reading at a time; a file that was not taken may be followed by another at once.
    expect(screen.getByTestId('geodata-replace-file-geo-1')).toBeDisabled();
    expect(screen.getByTestId('geodata-replace-file-geo-2')).toBeEnabled();
  });

  it('holds the replacement back while the layer is being read, and says when a repository will replace the file again', async () => {
    rows = () => [{ ...row(1), importStatus: 'importing' } as GeofileInfo, row(2)];
    writtenBy = { projectName: 'Survey repository', lastRelease: 3 };
    show();
    expect(await screen.findByTestId('geodata-replace-file-geo-1')).toBeDisabled();
    fireEvent.mouseEnter(screen.getByTestId('geodata-replace-file-geo-2'));
    expect((await screen.findByTestId('replaced-by-repository')).textContent).toContain(i18n.t('geodata.replacedByRepository'));
  });

  it('offers the character encoding only on a delimited file that has finished being read', async () => {
    rows = () => [
      { ...row(1), id: 'csv-done', format: 'csv', importStatus: 'imported' } as unknown as GeofileInfo,
      { ...row(2), id: 'csv-busy', format: 'csv', importStatus: 'importing' } as unknown as GeofileInfo,
      { ...row(3), id: 'csv-queued', format: 'csv', importStatus: 'uploaded' } as unknown as GeofileInfo,
      { ...row(4), id: 'gpx-done', format: 'gpx', importStatus: 'imported' } as unknown as GeofileInfo,
    ];
    show();

    expect(await screen.findByTestId('geodata-encoding-open-csv-done')).toBeEnabled();
    expect(screen.getByTestId('geodata-encoding-open-csv-busy')).toBeDisabled();
    expect(screen.getByTestId('geodata-encoding-open-csv-queued')).toBeDisabled();
    // Every other format states its own encoding.
    expect(screen.queryByTestId('geodata-encoding-open-gpx-done')).toBeNull();
  });
});
