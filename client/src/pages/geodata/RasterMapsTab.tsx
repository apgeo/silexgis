// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useMemo, useState } from 'react';
import {
  AimOutlined,
  DeleteOutlined,
  EditOutlined,
  EnvironmentOutlined,
  ReloadOutlined,
  SwapOutlined,
} from '@ant-design/icons';
import {
  Alert,
  App,
  Flex,
  Form,
  Input,
  InputNumber,
  Modal,
  Popconfirm,
  Select,
  Spin,
  Table,
  Tag,
  Tooltip,
  Upload,
} from 'antd';
import Button from '../../components/Button.tsx';
import UploadDropzone from '../../components/geodata/UploadDropzone.tsx';
import { rasterUploadLine } from '../../components/geodata/uploadFollowUp.ts';
import { uploadErrorText } from '../../components/geodata/uploadErrorText.ts';
import CavingGroupPicker from '../../components/cavingGroups/CavingGroupPicker.tsx';
import OwningClubChoice from '../../components/cavingGroups/OwningClubChoice.tsx';
import { useOwningClub } from '../../components/cavingGroups/useOwningClub.ts';
import { refusalText } from '../../components/geodata/refusalText.ts';
import { isConcurrencyConflict } from '../../api/client.ts';
import { useTranslation } from 'react-i18next';
import { useNavigate, type NavigateOptions } from 'react-router-dom';
import {
  useCan,
  useMe,
  useDeleteRasterMap,
  useRasterMapForEdit,
  useRasterMaps,
  useReplaceRasterSource,
  useUpdateRasterMap,
  useUploadRasterMap,
  type RasterMapInfo,
} from '../../api/hooks.ts';
import WorldFilterBar from '../../components/filters/WorldFilterBar.tsx';
import CaveLinkWarning from '../../components/geodata/CaveLinkWarning.tsx';
import PlacementEditorModal from '../../components/geodata/placement/PlacementEditorModal.tsx';
import RedrawSheetModal from '../../components/geodata/RedrawSheetModal.tsx';
import { readWorldFilter, worldToken, writeWorldFilter } from '../../filters/worldList.ts';
import ObjectSelector from '../../components/selector/ObjectSelector.tsx';
import type { SelectorScope } from '../../filters/selection.ts';
import { fitGeoJsonGeometry } from '../../map/mapContext.ts';
import { useWorkspaceStore } from '../../stores/workspaceStore.ts';
import HiddenTitle from '../../components/a11y/HiddenTitle.tsx';
import ReplaceFileTooltip from './ReplaceFileTooltip.tsx';
import { EntityWrittenBy } from '../../components/pipelines/WrittenByRepository.tsx';

const statusColor: Record<string, string> = {
  uploaded: 'default',
  processing: 'processing',
  ready: 'success',
  failed: 'error',
  unplaced: 'warning',
};

/** Why a row's status is what it is: the failure, and whatever the drawing warned about. */
function statusTooltip(raster: RasterMapInfo): string | undefined {
  const parts = [raster.processingError, raster.renderWarnings].filter(
    (part): part is string => typeof part === 'string' && part.trim() !== '',
  );
  return parts.length > 0 ? parts.join('\n') : undefined;
}

/** A sheet drawn from a document, which can be drawn again and placed by hand. */
const isSheet = (raster: RasterMapInfo) => raster.sourceFileId != null;
const isBusy = (raster: RasterMapInfo) => raster.status === 'uploaded' || raster.status === 'processing';

/**
 * What a sheet's file may be replaced with. The server takes a PDF for a PDF and a picture for a
 * picture and says so when the kinds differ; the list does not know which kind a sheet was drawn from.
 */
const SHEET_FILES = '.pdf,.png,.jpg,.jpeg,.tif,.tiff';

/** The filter world this list is about. */
const RASTER_WORLD = 'georeferencedMap';

/** A georeferenced map is linked to a cave, never to an entrance or any other feature. */
const LINKED_CAVE_SCOPES: readonly SelectorScope[] = [
  { id: 'caves', labelKey: 'filters.scopes.caves', world: 'feature', where: { field: 'kind', value: 'cave' } },
];

interface EditFormValues {
  name: string;
  description?: string;
  mapKind: RasterMapInfo['mapKind'];
  attribution?: string;
  defaultOpacity: number;
  caveFeatureId?: string | null;
  visibility: RasterMapInfo['visibility'];
  cavingGroupId?: string | null;
}

interface Props {
  /**
   * The address, as the page has it. The page mounts this tab the moment it is chosen, which can be
   * before the router says so; reading the address here would be reading the tab before it.
   */
  searchParams: URLSearchParams;
  onSearchParams: (next: URLSearchParams, options?: NavigateOptions) => void;
}

/**
 * Georeferenced raster maps: upload GeoTIFFs, map sheets in PDF or scanned maps, watch them processed,
 * place a sheet that carries no position of its own, manage, show on map.
 */
export default function RasterMapsTab({ searchParams, onSearchParams }: Props) {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const { message } = App.useApp();
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(20);
  // The tab owns the conditions in the address while it is the active one (the page mounts it only
  // then), so a link to this tab carries them.
  const rasterFilter = useMemo(() => readWorldFilter(searchParams, RASTER_WORLD), [searchParams]);
  const { data, isFetching, isError } = useRasterMaps(
    { page, pageSize, filter: worldToken(RASTER_WORLD, rasterFilter.where) },
    /* pollWhileProcessing */ true,
  );
  const upload = useUploadRasterMap();
  const update = useUpdateRasterMap();
  const remove = useDeleteRasterMap();
  const replace = useReplaceRasterSource();
  const setRasterVisible = useWorkspaceStore((s) => s.setRasterVisible);
  const [editing, setEditing] = useState<RasterMapInfo | null>(null);
  const [placing, setPlacing] = useState<RasterMapInfo | null>(null);
  const [redrawing, setRedrawing] = useState<RasterMapInfo | null>(null);
  const [form] = Form.useForm<EditFormValues>();
  // Watched rather than read on save, so the warning appears the moment a cave is picked.
  const linkedCave = Form.useWatch('caveFeatureId', form);

  const canWrite = useCan('georeferencedMaps', 'write');
  const { data: me } = useMe();
  // The right over the kind, or the row being one's own: what somebody uploaded is theirs to
  // correct and remove, and the server settles either way.
  const canEdit = (row: { ownerUserId?: string | null }) =>
    canWrite || (me !== undefined && row.ownerUserId === me.id);
  // Somebody may upload only for their caving group; then the page says which one, or asks.
  const club = useOwningClub('georeferencedMaps');

  const showOnMap = (raster: RasterMapInfo) => {
    setRasterVisible(raster.id, true);
    if (raster.bbox) {
      fitGeoJsonGeometry(raster.bbox);
    }
    navigate('/map');
  };

  // The form starts from the map as the server holds it now, not from the list row: the update
  // replaces every field, the zoom range and the group included, so a value changed since the list
  // was read would otherwise be written back over. The read's version goes with the save, so a
  // change made meanwhile is refused rather than overwritten.
  const editRead = useRasterMapForEdit(editing?.id);
  const [filled, setFilled] = useState<{ value: RasterMapInfo; version?: string } | null>(null);
  const editVisibility = Form.useWatch('visibility', form);

  useEffect(() => {
    const read = editRead.data;
    if (!editing || !read || read.value.id !== editing.id || filled?.value.id === editing.id) {
      return;
    }
    form.setFieldsValue({
      name: read.value.name,
      description: read.value.description ?? undefined,
      mapKind: read.value.mapKind,
      attribution: read.value.attribution ?? undefined,
      defaultOpacity: Number(read.value.defaultOpacity),
      caveFeatureId: read.value.caveFeatureId ?? undefined,
      visibility: read.value.visibility,
      cavingGroupId: read.value.cavingGroupId ?? undefined,
    });
    setFilled({ value: read.value, version: read.version });
  }, [editing, editRead.data, filled, form]);

  const onEditOpen = (raster: RasterMapInfo) => {
    setFilled(null);
    form.resetFields();
    setEditing(raster);
  };

  const onEditClose = () => {
    setEditing(null);
    setFilled(null);
  };

  const onEditSubmit = async () => {
    if (!editing || filled?.value.id !== editing.id) {
      return;
    }
    let values: EditFormValues;
    try {
      values = await form.validateFields();
    } catch {
      // The form shows what is missing beside the field itself.
      return;
    }
    try {
      await update.mutateAsync({
        id: editing.id,
        version: filled.version,
        body: {
          name: values.name,
          description: values.description ?? null,
          mapKind: values.mapKind,
          minZoom: filled.value.minZoom,
          maxZoom: filled.value.maxZoom,
          attribution: values.attribution ?? null,
          defaultOpacity: values.defaultOpacity,
          caveFeatureId: values.caveFeatureId ?? null,
          cavingGroupId: values.cavingGroupId ?? null,
          visibility: values.visibility,
        },
      });
      onEditClose();
      message.success(t('common.saved'));
    } catch (error) {
      // A version that moved is told by the application-wide notice that it changed since it was
      // opened; a second message here would say it twice.
      if (!isConcurrencyConflict(error)) {
        message.error(refusalText(error, t, 'common.saveFailed'));
      }
    }
  };

  const onReplace = async (raster: RasterMapInfo, file: File) => {
    try {
      await replace.mutateAsync({ id: raster.id, file });
      message.success(t('geodata.replaceQueued'));
    } catch (error) {
      message.error(uploadErrorText(error, t));
    }
  };

  const onDelete = async (id: string) => {
    try {
      await remove.mutateAsync(id);
      setRasterVisible(id, false);
      message.success(t('common.deleted'));
    } catch (error) {
      message.error(refusalText(error, t, 'geodata.deleteFailed'));
    }
  };

  return (
    <>
      {club.canCreate && (
        <>
          <OwningClubChoice club={club} what="files" />
          <UploadDropzone
            accept=".tif,.tiff,.pdf,.png,.jpg,.jpeg"
            prompt={t('geodata.rasterUploadPrompt')}
            hint={t('geodata.rasterUploadHint')}
            disabled={club.waiting}
            upload={(file, onProgress) => upload.mutateAsync({ file, onProgress, cavingGroupId: club.groupId })}
            doneText={(created) => rasterUploadLine(t, created, data?.items)}
          />
        </>
      )}

      <WorldFilterBar
        world={RASTER_WORLD}
        testIdPrefix="raster"
        titleKey="worldFilter.rasterTitle"
        where={rasterFilter.where}
        savedFilterId={rasterFilter.savedFilterId}
        unreadableLink={rasterFilter.unreadableLink}
        refused={isError}
        onChange={(where, savedFilterId) => {
          onSearchParams(writeWorldFilter(searchParams, RASTER_WORLD, { where, savedFilterId }), { replace: true });
          setPage(1);
        }}
      />

      <Table<RasterMapInfo>
        scroll={{ x: 'max-content' }}
        rowKey="id"
        size="middle"
        loading={isFetching && !data}
        dataSource={data?.items}
        onChange={(pagination) => {
          setPage(pagination.current ?? 1);
          setPageSize(pagination.pageSize ?? 20);
        }}
        pagination={{
          current: data?.page,
          pageSize: data?.pageSize,
          total: data?.totalItems,
          showSizeChanger: true,
        }}
        columns={[
          {
            title: t('geodata.name'),
            dataIndex: 'name',
            render: (name: string, record) => (
              <Flex vertical gap={0}>
                <span>{name}</span>
                {isSheet(record) && <EntityWrittenBy kind="map-sheet" id={record.id} />}
              </Flex>
            ),
          },
          {
            title: t('geodata.mapKind'),
            dataIndex: 'mapKind',
            width: 140,
            render: (kind: string) => <Tag>{t(`geodata.mapKinds.${kind}`)}</Tag>,
          },
          {
            title: t('geodata.status'),
            dataIndex: 'status',
            width: 140,
            render: (status: string, record) => (
              <Tooltip title={statusTooltip(record)}>
                <Tag color={statusColor[status]}>{t(`geodata.rasterStatusValues.${status}`)}</Tag>
              </Tooltip>
            ),
          },
          {
            title: t('features.visibility'),
            dataIndex: 'visibility',
            width: 130,
            render: (value: string) => <Tag>{t(`caves.visibilityValues.${value}`)}</Tag>,
          },
          {
            title: t('features.updatedAt'),
            dataIndex: 'updatedAt',
            width: 170,
            render: (value: string) => new Date(value).toLocaleString(i18n.resolvedLanguage),
          },
          {
            title: <HiddenTitle>{t('a11y.actionsColumn')}</HiddenTitle>,
            key: 'actions',
            width: 232,
            render: (_, record) => (
              <Flex gap={4}>
                <Tooltip title={t('geodata.showOnMap')}>
                  <Button
                    size="small"
                    icon={<AimOutlined />}
                    aria-label={t('geodata.showOnMap')}
                    disabled={record.status !== 'ready'}
                    onClick={() => showOnMap(record)}
                  />
                </Tooltip>
                {canEdit(record) && (
                  <>
                    {isSheet(record) && (
                      <Tooltip
                        title={record.status === 'ready' ? t('geodata.placement.adjust') : t('geodata.placement.place')}
                      >
                        <Button
                          size="small"
                          icon={<EnvironmentOutlined />}
                          aria-label={
                            record.status === 'ready' ? t('geodata.placement.adjust') : t('geodata.placement.place')
                          }
                          disabled={record.status !== 'unplaced' && record.status !== 'ready'}
                          onClick={() => setPlacing(record)}
                        />
                      </Tooltip>
                    )}
                    {isSheet(record) && (
                      <ReplaceFileTooltip kind="map-sheet" id={record.id}>
                        <Upload
                          accept={SHEET_FILES}
                          showUploadList={false}
                          disabled={isBusy(record)}
                          beforeUpload={(file) => {
                            void onReplace(record, file);
                            return false;
                          }}
                        >
                          <Button
                            size="small"
                            icon={<SwapOutlined />}
                            aria-label={t('geodata.replaceFile')}
                            disabled={isBusy(record)}
                            data-testid="raster-replace-file"
                          />
                        </Upload>
                      </ReplaceFileTooltip>
                    )}
                    {isSheet(record) && (
                      <Tooltip title={t('geodata.redraw.action')}>
                        <Button
                          size="small"
                          icon={<ReloadOutlined />}
                          aria-label={t('geodata.redraw.action')}
                          disabled={isBusy(record)}
                          onClick={() => setRedrawing(record)}
                        />
                      </Tooltip>
                    )}
                    <Tooltip title={t('geodata.editRaster')}>
                      <Button size="small" icon={<EditOutlined />} aria-label={t('geodata.editRaster')} onClick={() => onEditOpen(record)} />
                    </Tooltip>
                    <Popconfirm
                      title={t('geodata.deleteRasterConfirm')}
                      onConfirm={() => void onDelete(record.id)}
                      okButtonProps={{ danger: true }}
                    >
                      <Button size="small" icon={<DeleteOutlined />} aria-label={t('iconButtons.delete')} danger />
                    </Popconfirm>
                  </>
                )}
              </Flex>
            ),
          },
        ]}
      />

      <PlacementEditorModal raster={placing} onClose={() => setPlacing(null)} />
      <RedrawSheetModal raster={redrawing} onClose={() => setRedrawing(null)} />

      <Modal
        title={t('geodata.editRaster')}
        open={editing !== null}
        onCancel={onEditClose}
        onOk={() => void onEditSubmit()}
        confirmLoading={update.isPending}
        okButtonProps={{ disabled: filled === null || filled.value.id !== editing?.id }}
        forceRender
      >
        {editRead.isError && (
          <Alert
            type="error"
            showIcon
            style={{ marginBottom: 16 }}
            title={refusalText(editRead.error, t, 'geodata.editLoadFailed')}
            action={
              <Button size="small" onClick={() => void editRead.refetch()}>
                {t('common.retry')}
              </Button>
            }
          />
        )}
        {/* Until the form has reported its first value the stored link stands for it. */}
        {editing !== null && isSheet(editing) && (linkedCave !== undefined ? linkedCave : editing.caveFeatureId) != null && (
          <CaveLinkWarning />
        )}
        <Spin spinning={editRead.isLoading}>
        <Form<EditFormValues> form={form} layout="vertical" style={{ marginTop: 12 }}>
          <Form.Item name="name" label={t('geodata.name')} rules={[{ required: true }]}>
            <Input maxLength={200} />
          </Form.Item>
          <Form.Item name="mapKind" label={t('geodata.mapKind')} rules={[{ required: true }]}>
            <Select
              options={(['geological', 'topographic', 'tourist', 'caveMap', 'other'] as const).map((k) => ({
                value: k,
                label: t(`geodata.mapKinds.${k}`),
              }))}
            />
          </Form.Item>
          <Form.Item name="visibility" label={t('features.visibility')} rules={[{ required: true }]}>
            <Select
              options={(['private', 'cavingGroup', 'authenticated', 'public'] as const).map((v) => ({
                value: v,
                label: t(`caves.visibilityValues.${v}`),
              }))}
            />
          </Form.Item>
          {/* Caving-group visibility admits the members of one group, so it needs the group
              named; without one the server refuses the save. */}
          <Form.Item
            name="cavingGroupId"
            label={t('geodata.cavingGroup')}
            rules={[{ required: editVisibility === 'cavingGroup', message: t('geodata.cavingGroupRequired') }]}
          >
            <CavingGroupPicker files />
          </Form.Item>
          <Form.Item name="caveFeatureId" label={t('features.linkedCave')}>
            {/* The linked cave is named by the filter model's resolve, so a cave this account may no
                longer read shows as "not shown" rather than as its identifier. Whether the map may
                be linked to the cave chosen is decided by the server when the form is saved. */}
            <ObjectSelector
              scopes={LINKED_CAVE_SCOPES}
              presentation="dropdown"
              allowClear
              pageSize={8}
              sorts={[]}
              placeholder={t('features.linkedCavePlaceholder')}
              aria-label={t('features.linkedCave')}
              data-testid="raster-map-cave-picker"
            />
          </Form.Item>
          <Form.Item name="defaultOpacity" label={t('geodata.defaultOpacity')} rules={[{ required: true }]}>
            <InputNumber min={0} max={1} step={0.05} style={{ width: '100%' }} />
          </Form.Item>
          <Form.Item name="attribution" label={t('geodata.attribution')}>
            <Input maxLength={300} />
          </Form.Item>
          <Form.Item name="description" label={t('features.description')}>
            <Input.TextArea rows={2} />
          </Form.Item>
        </Form>
        </Spin>
      </Modal>
    </>
  );
}
