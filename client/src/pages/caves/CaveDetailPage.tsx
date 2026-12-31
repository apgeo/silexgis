// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import {
  AimOutlined,
  CodeSandboxOutlined,
  DeleteOutlined,
  EditOutlined,
  EnvironmentOutlined,
  LockOutlined,
  PlusOutlined,
  QrcodeOutlined,
  ShareAltOutlined,
} from '@ant-design/icons';
import {
  Alert,
  App,
  Breadcrumb,
  Card,
  Descriptions,
  Flex,
  Popconfirm,
  Spin,
  Table,
  Tag,
  Tooltip,
  Typography,
} from 'antd';
import Button from '../../components/Button.tsx';
import ReadFailedAlert from '../../components/ReadFailedAlert.tsx';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams, useSearchParams } from 'react-router-dom';
import {
  useCave,
  useCaveSummary,
  useCaveTypes,
  useFeatureTypes,
  useDeleteCave,
  useDeleteEntrance,
  useEntranceTypes,
  useEntrances,
  useCan,
  useRockTypes,
  type Entrance,
} from '../../api/hooks.ts';
import { useCoordinateFormatter } from '../../hooks/useCoordinateFormat.ts';
import OtherFormats from '../../components/coordinates/OtherFormats.tsx';
import { APPROXIMATE_MAX_ZOOM, fitGeoJsonGeometry } from '../../map/mapContext.ts';
import { requestReveal3d } from '../../scene3d/pendingReveal3d.ts';
import { useWorkspaceStore } from '../../stores/workspaceStore.ts';
import AttachmentSection from '../../components/attachments/AttachmentSection.tsx';
import HistoryPanel, { type HistoryRestore } from '../../components/history/HistoryPanel.tsx';
import PermissionsModal from '../../components/permissions/PermissionsModal.tsx';
import LinksSection from '../../components/reslinks/LinksSection.tsx';
import CaveCrossSectionPanel from '../../components/statistics/CaveCrossSectionPanel.tsx';
import CavePatternPanel from '../../components/statistics/CavePatternPanel.tsx';
import CaveHypsometryPanel from '../../components/statistics/CaveHypsometryPanel.tsx';
import CaveAltitudePanel from '../../components/statistics/CaveAltitudePanel.tsx';
import CaveSystemFiguresPanel from '../../components/statistics/CaveSystemFiguresPanel.tsx';
import CaveDepthProfilePanel from '../../components/statistics/CaveDepthProfilePanel.tsx';
import CaveOverburdenPanel from '../../components/statistics/CaveOverburdenPanel.tsx';
import CaveStructurePanel from '../../components/statistics/CaveStructurePanel.tsx';
import CaveOrientationPanel from '../../components/statistics/CaveOrientationPanel.tsx';
import CaveStatisticsPanel from '../../components/statistics/CaveStatisticsPanel.tsx';
import CaveTopologyPanel from '../../components/statistics/CaveTopologyPanel.tsx';
import KarstAnalysesPanel from '../../components/statistics/KarstAnalysesPanel.tsx';
import TripStatisticsPanel from '../../components/statistics/TripStatisticsPanel.tsx';
import ShareLinksModal from '../../components/shares/ShareLinksModal.tsx';
import QrPublicationModal from '../../components/qr/QrPublicationModal.tsx';
import { parsePropertiesSchema } from '../../components/typedProperties/propertiesSchema.ts';
import { printedCode } from '../../components/qr/printedCode.ts';
import TagChips from '../../components/tags/TagChips.tsx';
import CaveClosestApproachSection from './CaveClosestApproachSection.tsx';
import CaveDepthPlacesSection from './CaveDepthPlacesSection.tsx';
import CaveExternalIdsSection from './CaveExternalIdsSection.tsx';
import CaveRecordingsSection from './CaveRecordingsSection.tsx';
import CaveTripsSection from './CaveTripsSection.tsx';
import CenterlineSection from './CenterlineSection.tsx';
import EntranceEditorModal from '../../components/caves/EntranceEditorModal.tsx';
import PageHeader from '../../components/PageHeader.tsx';
import CaveWatchButton from '../../components/caves/CaveWatchButton.tsx';
import { entranceWriteProblem } from '../../components/caves/entranceWriteProblems.ts';
import { featureProblemMessage } from '../../components/features/featureProblems.ts';
import ReadFailedResult from '../../components/ReadFailedResult.tsx';
import { readFailureEndsPage } from '../../components/readFailure.ts';
import { isConcurrencyConflict } from '../../api/client.ts';
import CaveSurveysSection from './CaveSurveysSection.tsx';
import CaveRepositoriesSection from './CaveRepositoriesSection.tsx';
import SurveyModelSection from './SurveyModelSection.tsx';
import SurveySourceSection from './SurveySourceSection.tsx';
import SurveyQualityPanel from './SurveyQualityPanel.tsx';
import HiddenTitle from '../../components/a11y/HiddenTitle.tsx';
import FeatureDeletionNotice from '../../components/features/FeatureDeletionNotice.tsx';

export default function CaveDetailPage() {
  const { t } = useTranslation();
  const formatPosition = useCoordinateFormatter();
  const navigate = useNavigate();
  const { message } = App.useApp();
  const { id } = useParams<{ id: string }>();

  const { data: cave, isPending, isError, error, refetch } = useCave(id);
  const { data: summary } = useCaveSummary(id);
  const { data: entrances, isError: entrancesFailed, error: entrancesError, refetch: refetchEntrances } = useEntrances(id);
  const { data: caveTypes } = useCaveTypes();
  const { data: featureTypes } = useFeatureTypes();
  const { data: rockTypes } = useRockTypes();
  const { data: entranceTypes } = useEntranceTypes();
  const setSelection = useWorkspaceStore((s) => s.setSelection);
  const deleteCave = useDeleteCave();
  const deleteEntrance = useDeleteEntrance(id ?? '');
  // Per-object capabilities from the summary once loaded; the coarse domain-level
  // capability only bridges the first render (the server enforces regardless).
  const domainFallback = useCan('features', 'write');
  const canEdit = summary?.permissions.canWrite ?? domainFallback;
  const canDelete = summary?.permissions.canDelete ?? domainFallback;
  const canShare = summary?.permissions.canShare ?? domainFallback;
  const canManagePermissions = summary?.permissions.canManagePermissions ?? domainFallback;

  const [editorOpen, setEditorOpen] = useState(false);
  const [editingEntrance, setEditingEntrance] = useState<Entrance | null>(null);
  // The permissions dialog has an address of its own, `?permissions=1`, so that a notice saying
  // somebody asked on a trip cannot open this cave can link to the place where access is granted
  // rather than to a page with a lock button somewhere on it. The address opens the dialog only
  // for a caller who may manage this cave's permissions; for anybody else it is inert, never a
  // dialog they cannot use. That is asked of this cave's own answer and never of the coarse
  // capability the buttons are bridged with: holding a right over caves in general is not
  // holding it over this one, and a dialog that opened on the first and shut again on the
  // second would be exactly the dialog-they-cannot-use the address promises not to draw.
  //
  // `grantTo` rides with it and says which account the notice was about, so the dialog opens
  // with a rule for that account already drafted. It means nothing alone — it is read only
  // beside `permissions=1` — and it decides nothing: the dialog looks the account up under the
  // reader's own rights and saves through the ordinary route, or drafts nothing at all.
  //
  // Closing clears both with a history replace, so Back does not reopen the dialog, a reload
  // lands shut, and an address copied afterwards no longer carries somebody's account in it.
  const [searchParams, setSearchParams] = useSearchParams();
  const permissionsAddressed = searchParams.get('permissions') === '1';
  const grantTo = permissionsAddressed ? searchParams.get('grantTo') : null;
  const [permissionsClicked, setPermissionsClicked] = useState(false);
  const permissionsOpen =
    permissionsClicked || (permissionsAddressed && summary?.permissions.canManagePermissions === true);
  const closePermissions = () => {
    setPermissionsClicked(false);
    if (searchParams.has('permissions') || searchParams.has('grantTo')) {
      const next = new URLSearchParams(searchParams);
      next.delete('permissions');
      next.delete('grantTo');
      setSearchParams(next, { replace: true });
    }
  };
  const [shareOpen, setShareOpen] = useState(false);
  const [qrOpen, setQrOpen] = useState(false);

  // A deleted cave and one the reader may not see are refused alike and the refusal is not
  // retried, so without this the spinner below would stay for good. A read that never reached the
  // server says nothing about the cave and is worded as such, with a way to ask again.
  if (readFailureEndsPage(isError, cave, error)) {
    return (
      <ReadFailedResult
        error={error}
        onRetry={() => void refetch()}
        notFoundTitle={t('caves.notFound')}
        notFoundDetail={t('caves.notFoundDetail')}
        actions={
          <Button type="primary" onClick={() => void navigate('/caves')}>
            {t('common.back')}
          </Button>
        }
      />
    );
  }

  if (isPending || !cave) {
    return (
      <Flex align="center" justify="center" style={{ height: '100%' }}>
        <Spin size="large" />
      </Flex>
    );
  }

  const caveTypeName = caveTypes?.find((x) => x.id === cave.caveTypeId)?.name;
  // The club's own cave fields, shown beside the record's own; the ones the type ships with are
  // catalogue and device codes, read where they are used rather than listed here.
  const clubFields = parsePropertiesSchema(
    featureTypes?.find((type) => type.boundKind === 'cave')?.propertiesSchema,
  ).filter((field) => !field.readOnly);
  const storedProperties = (cave.properties as Record<string, unknown> | null) ?? {};
  const rockTypeName = rockTypes?.find((x) => x.id === cave.rockTypeId)?.name;
  const entranceTypeName = (typeId: number) => entranceTypes?.find((x) => x.id === typeId)?.name ?? '';

  const detailItem = (label: string, value: unknown) =>
    value == null || value === '' ? null : (
      <Descriptions.Item key={label} label={label}>
        {String(value)}
      </Descriptions.Item>
    );

  /**
   * Frames an entrance on the flat map and goes there.
   *
   * `fitGeoJsonGeometry` rather than `flyTo` because this page has no map on it: the workspace map
   * is a module-level object that exists unmounted, and only the fit path waits for it to acquire a
   * size before framing. A `flyTo` issued from here would animate a map nobody is looking at and
   * have finished by the time the viewer arrived.
   *
   * A row whose position is approximate is framed loosely rather than not at all. Refusing would
   * protect nothing — the coordinate is printed in the very cell the button sits in — while zooming
   * all the way in would dress a snapped point up as a surveyed one.
   */
  const showEntranceOnMap = (entrance: Entrance) => {
    setSelection({ kind: 'entrance', entranceId: entrance.id, caveId: entrance.caveId ?? id ?? '' });
    fitGeoJsonGeometry(entrance.geom, entrance.approximateLocation ? APPROXIMATE_MAX_ZOOM : undefined);
    navigate('/map');
  };

  /**
   * Opens the 3D scene on this cave.
   *
   * The scene draws the walls of the selected cave and of no other, so the selection is what makes
   * it load them. Where to put the camera cannot be sent the way a hyperlink sends it — the page
   * the scene lives on is not mounted yet, so there is no view control to answer — and is parked
   * for the scene to take once its engine is up. A cave is a feature on the wire, which is the
   * reference the scene knows how to frame.
   */
  const openIn3d = () => {
    setSelection({ kind: 'cave', caveId: cave.id });
    requestReveal3d({ targetType: 'feature', targetId: cave.id, label: cave.name });
    navigate('/map3d');
  };

  // The scene frames a cave by its entrances and draws its survey models; with neither there is
  // nothing for it to show. Unknown counts withhold nothing.
  const nothingIn3d = entrances?.length === 0 && summary?.surveyModelCount === 0;

  const parentCrumbs = [...cave.parents].sort((a, b) => Number(b.isPrimary) - Number(a.isPrimary));

  const onDeleteCave = async () => {
    try {
      await deleteCave.mutateAsync(cave.id);
      message.success(t('common.deleted'));
      navigate('/caves');
    } catch (error) {
      // A conflict is already spoken by the application's own notice.
      if (!isConcurrencyConflict(error)) {
        message.error(featureProblemMessage(error, t, 'common.deleteFailed'));
      }
    }
  };

  // A refused delete leaves the row where it was, so the reader is told why. A version conflict is
  // already reported by the application-wide handler; a second toast here would contradict it.
  // The delete is held to the version of the row the table showed.
  const onDeleteEntrance = async (entrance: Entrance) => {
    try {
      await deleteEntrance.mutateAsync({ id: entrance.id, ifMatch: entrance.version ?? undefined });
    } catch (e) {
      if (!isConcurrencyConflict(e)) {
        message.error(entranceWriteProblem(e, t, 'common.deleteFailed'));
      }
    }
  };

  return (
    <div style={{ padding: 24, maxWidth: 1100 }}>
      {/* Always from the register, so the way back to the list is one press from every cave. */}
      <Breadcrumb
        style={{ marginBottom: 4 }}
        items={[
          {
            title: <Typography.Link onClick={() => navigate('/caves')}>{t('nav.caves')}</Typography.Link>,
          },
          ...parentCrumbs.map((parent) => ({
            title: (
              <Typography.Link onClick={() => navigate(`/features/${parent.id}`)}>
                {parent.name ?? t('features.unnamed')}
              </Typography.Link>
            ),
          })),
          { title: cave.name },
        ]}
      />

      <PageHeader
        style={{ marginBottom: 12 }}
        title={cave.name}
        before={
          <>
            {/* The headline picture somebody chose, when there is one this reader may see. It sits
                beside the name rather than down among the attachments because that is what it is
                for: recognising the place at a glance. */}
            {summary?.headlinePicture && (
              <img
                src={summary.headlinePicture.thumbnailUrl}
                alt={summary.headlinePicture.caption ?? cave.name ?? ''}
                loading="lazy"
                style={{ width: 96, height: 72, objectFit: 'cover', borderRadius: 6 }}
              />
            )}
          </>
        }
        actions={
          <>
            <CaveWatchButton caveId={cave.id} />
            <Tooltip title={nothingIn3d ? t('caves.nothingIn3d') : undefined}>
              <Button icon={<CodeSandboxOutlined />} onClick={openIn3d} disabled={nothingIn3d}>
                {t('caves.openIn3d')}
              </Button>
            </Tooltip>
            {canShare && (
              <Button icon={<ShareAltOutlined />} onClick={() => setShareOpen(true)}>
                {t('shares.button')}
              </Button>
            )}
            {canShare && (
              <Button icon={<QrcodeOutlined />} onClick={() => setQrOpen(true)}>
                {t('qr.button')}
              </Button>
            )}
            {canManagePermissions && (
              <Button icon={<LockOutlined />} onClick={() => setPermissionsClicked(true)}>
                {t('permissions.button')}
              </Button>
            )}
            {canEdit && (
              <Button icon={<EditOutlined />} onClick={() => navigate(`/caves/${cave.id}/edit`)}>
                {t('caves.edit')}
              </Button>
            )}
            {canDelete && (
              <Popconfirm
                title={t('caves.deleteConfirm')}
                description={<FeatureDeletionNotice>{t('caves.deleteRestorable')}</FeatureDeletionNotice>}
                onConfirm={() => void onDeleteCave()}
              >
                <Button danger icon={<DeleteOutlined />} data-testid="cave-delete">
                  {t('caves.delete')}
                </Button>
              </Popconfirm>
            )}
          </>
        }
      />

      {summary && (
        <Flex gap={16} wrap style={{ marginBottom: 12 }}>
          <Typography.Text type="secondary">
            {t('caves.summary.entrances', { count: summary.entranceCount })}
          </Typography.Text>
          <Typography.Text type="secondary">
            {t('caves.summary.centerlines', { count: summary.centerlineCount })}
          </Typography.Text>
          <Typography.Text type="secondary">
            {t('caves.summary.surveyModels', { count: summary.surveyModelCount })}
          </Typography.Text>
          <Typography.Text type="secondary">
            {t('caves.summary.attachments', { count: summary.attachmentCount })}
          </Typography.Text>
          <Typography.Text type="secondary">
            {t('caves.summary.tripLogs', { count: summary.tripLogCount })}
          </Typography.Text>
        </Flex>
      )}

      {cave.approximateLocation && (
        <Alert type="warning" showIcon title={t('map.approximate')} style={{ marginBottom: 12 }} />
      )}

      {/* Said only to those who can do something about it: a reader who is not an editor never
          sees such a cave at all. */}
      {canEdit && cave.visibility === 'cavingGroup' && !cave.cavingGroupId && (
        <Alert
          type="warning"
          showIcon
          title={t('caves.unnamedGroup.pageWarning')}
          style={{ marginBottom: 12 }}
          data-testid="cave-unnamed-group-warning"
        />
      )}

      <Card style={{ marginBottom: 16 }}>
        {/* Three columns of label+value do not fit a phone: antd would keep them and let the
            values wrap to unreadable slivers. One column below sm, two through md. */}
        <Descriptions column={{ xs: 1, sm: 2, md: 3 }} size="small">
          {detailItem(t('caves.type'), caveTypeName)}
          {detailItem(t('caves.identificationCode'), cave.identificationCode)}
          {detailItem(t('caves.region'), cave.region)}
          {detailItem(t('caves.fields.otherToponyms'), cave.otherToponyms)}
          {detailItem(t('caves.fields.hydrographicBasin'), cave.hydrographicBasin)}
          {detailItem(t('caves.fields.valley'), cave.valley)}
          {detailItem(t('caves.fields.rockType'), rockTypeName)}
          {detailItem(t('caves.fields.surveyedLength'), cave.surveyedLength)}
          {detailItem(t('caves.depth'), cave.depth)}
          {detailItem(t('caves.fields.altitude'), cave.altitude)}
          {detailItem(t('caves.fields.discoveryDate'), cave.discoveryDate)}
          {detailItem(t('caves.fields.discoverer'), cave.discoverer)}
          {/* Nothing where nobody has said: "not stated" on every cave would be a row of noise. */}
          {detailItem(
            t('caves.fields.allEntrancesRecorded'),
            cave.allEntrancesRecorded == null
              ? null
              : t(cave.allEntrancesRecorded ? 'caves.allEntrances.yes' : 'caves.allEntrances.no'),
          )}
          <Descriptions.Item label={t('caves.visibility')}>
            <Tag>{t(`caves.visibilityValues.${cave.visibility}`)}</Tag>
          </Descriptions.Item>
          {clubFields.map((field) => detailItem(field.label, storedProperties[field.key]))}
        </Descriptions>
        {cave.description && (
          <Typography.Paragraph style={{ marginTop: 12, marginBottom: 0 }}>
            {cave.description}
          </Typography.Paragraph>
        )}
      </Card>

      <Card
        title={t('caves.entrances')}
        extra={
          // Offered once the list has been read: adding under a list that was never read invites
          // a second copy of something already there.
          canEdit && entrances !== undefined && (
            <Button
              size="small"
              icon={<PlusOutlined />}
              onClick={() => {
                setEditingEntrance(null);
                setEditorOpen(true);
              }}
            >
              {t('entrances.add')}
            </Button>
          )
        }
      >
        <ReadFailedAlert
          error={entrancesError}
          isError={entrancesFailed}
          held={entrances !== undefined}
          onRetry={refetchEntrances}
          title={t('entrances.loadFailed')}
          testId="cave-entrances-load-failed"
        />
        <Table<Entrance>
          scroll={{ x: 'max-content' }}
          rowKey="id"
          size="small"
          dataSource={entrances}
          pagination={false}
          // A failed read is named above and is not an empty list, so the table's own "no data"
          // picture is not drawn under it.
          locale={{
            emptyText:
              entrancesFailed && entrances === undefined ? (
                <span />
              ) : (
                <Typography.Text type="secondary">{t('entrances.emptyNoPosition')}</Typography.Text>
              ),
          }}
          columns={[
            { title: t('caves.name'), dataIndex: 'name' },
            { title: t('caves.type'), dataIndex: 'entranceTypeId', render: entranceTypeName, width: 160 },
            {
              title: t('entrances.coordinates'),
              key: 'coords',
              render: (_, e) => (
                <Flex vertical>
                  <Flex align="center" gap={4}>
                    <EnvironmentOutlined />
                    <span>
                      {formatPosition(
                        e.geom.coordinates[0],
                        e.geom.coordinates[1],
                        e.approximateLocation ? 'approximate' : undefined,
                      )}
                    </span>
                    {/* This table printed five decimals for every row, including the ones the server
                        had snapped to a 5 km grid before sending. Five decimals reads as one metre
                        whatever the provenance, so a snapped row is written no finer than the grid
                        and says so itself — the card-level warning above is about the cave, not
                        about which entrance. */}
                    {e.approximateLocation && (
                      <Tag color="orange" style={{ marginInlineEnd: 0 }}>
                        {t('map.approximateShort')}
                      </Tag>
                    )}
                    <Tooltip
                      title={
                        e.approximateLocation
                          ? t('entrances.showOnMapApproximate')
                          : t('entrances.showOnMap')
                      }
                    >
                      <Button
                        size="small"
                        type="text"
                        icon={<AimOutlined />}
                        aria-label={t('entrances.showOnMap')}
                        onClick={() => showEntranceOnMap(e)}
                      />
                    </Tooltip>
                  </Flex>
                  <OtherFormats
                    lon={e.geom.coordinates[0]}
                    lat={e.geom.coordinates[1]}
                    approximate={e.approximateLocation}
                  />
                </Flex>
              ),
            },
            { title: t('caves.fields.altitude'), dataIndex: 'altitude', width: 100, align: 'right' },
            {
              title: t('entrances.main'),
              dataIndex: 'isMain',
              width: 80,
              render: (isMain: boolean) => (isMain ? <Tag color="green">✓</Tag> : null),
            },
            {
              title: t('entrances.positionQuality'),
              dataIndex: 'positionQuality',
              width: 130,
              render: (value: string) => t(`entrances.qualityValues.${value}`),
            },
            // By what each row says and not by the cave: a rule written on one entrance may give that
            // one to somebody who may not edit the cave, or keep it from somebody who may.
            ...(entrances?.some((e) => e.canEdit || e.canDelete)
              ? [
                  {
                    title: <HiddenTitle>{t('a11y.actionsColumn')}</HiddenTitle>,
                    key: 'actions',
                    width: 110,
                    render: (_: unknown, e: Entrance) => (
                      <Flex gap={4}>
                        {e.canEdit && (
                          <Button
                            size="small"
                            type="text"
                            icon={<EditOutlined />}
                            aria-label={t('a11y.editEntrance', { name: e.name ?? '' })}
                            onClick={() => {
                              setEditingEntrance(e);
                              setEditorOpen(true);
                            }}
                          />
                        )}
                        {e.canDelete && (
                          <Popconfirm
                            title={t('entrances.deleteConfirm')}
                            description={<FeatureDeletionNotice>{t('entrances.deleteRestorable')}</FeatureDeletionNotice>}
                            onConfirm={() => void onDeleteEntrance(e)}
                          >
                            <Button
                              size="small"
                              type="text"
                              danger
                              icon={<DeleteOutlined />}
                              aria-label={t('a11y.deleteEntrance', { name: e.name ?? '' })}
                            />
                          </Popconfirm>
                        )}
                      </Flex>
                    ),
                  },
                ]
              : []),
          ]}
        />
      </Card>

      {id && (
        <div style={{ marginTop: 12 }}>
          <TagChips entityType="feature" entityId={id} canEdit={canEdit} />
        </div>
      )}

      {/* A cave is a feature to the link vocabulary — the same identity its map row carries. */}
      {id && <LinksSection entityType="feature" entityId={id} canAdd entityTitle={cave.name} />}

      {/* Which upload each piece of survey work came from, grouped by survey and version. The two
          lists below are the cave's whole set of models and sources and are left whole. */}
      {id && <CaveSurveysSection caveId={id} />}

      {/* Where the cave's survey is kept in a git repository, the repository its versions are built
          from; directly under the surveys those versions join. */}
      {id && <CaveRepositoriesSection caveId={id} caveProtected={cave?.locationProtected === true} />}

      {id && <SurveyModelSection caveId={id} caveName={cave.name} canEdit={canEdit} />}

      {/* Beside the compiled models rather than inside them: what was compiled and what it was
          compiled from are two different things, and only one of them can be re-compiled. */}
      {id && <SurveySourceSection caveId={id} canEdit={canEdit} />}

      {/* Under the surveys because that is what a declaration names: a depth, the station of this
          cave's survey it means, and what people call the place. Read by every path that turns a
          reported depth into a position — a report typed while a party is underground, a
          correction afterwards, and an imported sheet — so it belongs beside the survey those
          stations come from rather than among the cave's own identifiers. */}
      {id && <CaveDepthPlacesSection caveId={id} canEdit={canEdit} />}

      {/* Directly under the archive it is read from: these are the compiler's own figures about an
          archived log, not something this application worked out from the stored survey. Silent
          for a cave nobody has archived a log for. */}
      {id && <CaveExternalIdsSection caveId={id} canEdit={canEdit} />}

      {id && <SurveyQualityPanel caveId={id} />}

      {id && <CenterlineSection caveId={id} canEdit={canEdit} />}

      {/* Beside the line work they are measured from rather than beside the trips: these figures
          follow the survey, and a survey uploaded today changes them without any trip being
          written up. */}
      {id && <CaveStatisticsPanel caveId={id} />}

      {/* After the lengths and before the bearings: how much passage there is, then how it is put
          together, then which way it runs. All three are measured from the same line work. */}
      {id && <CaveTopologyPanel caveId={id} />}
      {id && <KarstAnalysesPanel caveId={id} caveName={cave.name} />}

      {id && <CaveOrientationPanel caveId={id} />}

      {/* Beside the lengths rather than beside the pattern below: how long the passage is and how
          big it is are the same reading of the same survey, and both are measurements rather than
          proposals. */}
      {id && <CaveCrossSectionPanel caveId={id} />}

      {/* Beside the trend rather than beside the map: which way the passages run and whether the
          rock around them runs the same way are one reading, and separating them puts the two
          roses on different screens. */}
      {id && <CaveStructurePanel caveId={id} />}

      {/* Before the heights of the passage: the entrances are where the cave's relief is measured
          from, and the depth and height below are taken between them and the survey. */}
      {id && <CaveSystemFiguresPanel caveId={id} />}

      {id && <CaveDepthProfilePanel caveId={id} />}

      {id && <CaveAltitudePanel caveId={id} canEdit={canEdit} />}

      {id && <CaveHypsometryPanel caveId={id} canEdit={canEdit} />}

      {/* After the heights it is measured against: how deep the passage lies is one reading and
          how much rock stands between it and the daylight is the next, and the second only makes
          sense once the first has said where the passage is. */}
      {id && <CaveOverburdenPanel caveId={id} />}

      {/* Last of the survey figures, because it is the only one that proposes rather than
          measures: it reads the shape, the trend and the profile above it and suggests what kind
          of cave they add up to. Putting it first would have a reader take the label and skip the
          measurements it was drawn from. */}
      {id && <CavePatternPanel caveId={id} />}
      {id && <CaveClosestApproachSection caveId={id} />}

      {id && <CaveTripsSection caveId={id} />}
      {id && <CaveRecordingsSection caveId={id} />}

      {/* Counted over the same trips the section above lists, so the number and the rows agree. */}
      {id && <TripStatisticsPanel subject="cave" id={id} />}

      {id && (
        <AttachmentSection
          entityType="feature"
          entityId={id}
          canEdit={canEdit}
          defaultPhotoRole="photoEntrance"
        />
      )}

      {id && (
        <HistoryPanel
          entityType="feature"
          entityId={id}
          restore={
            canEdit
              ? ([
                  // Cave events carry the kind-qualified feature audit identity. Entrance events
                  // surface in the cave timeline (audit root = the cave feature) but are changes
                  // to the entrance, which the server finds by the event's own entity id.
                  { entityType: 'Feature:Cave' },
                  { entityType: 'Feature:CaveEntrance' },
                ] satisfies HistoryRestore[])
              : undefined
          }
        />
      )}

      {id && (
        <PermissionsModal
          entityType="feature"
          entityId={id}
          open={permissionsOpen}
          onClose={closePermissions}
          grantTo={grantTo}
        />
      )}

      {id && <ShareLinksModal featureId={id} open={shareOpen} onClose={() => setShareOpen(false)} />}

      {id && (
        <QrPublicationModal
          caveId={id}
          code={printedCode(cave.properties)}
          open={qrOpen}
          onClose={() => setQrOpen(false)}
        />
      )}

      {id && (
        <EntranceEditorModal
          caveId={id}
          entrance={editingEntrance}
          // With no cave position the map still opens over the region, but the coordinates
          // start empty: a new entrance's position is only ever one somebody gave. A caller who
          // may not see the cave exactly is sent a grid stand-in, which may centre the map but
          // must never be offered as a position: saved untouched it would become a real entrance
          // row at an invented point, labelled with the default quality.
          defaultCenter={
            cave.geom ? [cave.geom.coordinates[0], cave.geom.coordinates[1]] : [25.3, 45.7]
          }
          startPosition={
            cave.geom && !cave.approximateLocation
              ? [cave.geom.coordinates[0], cave.geom.coordinates[1]]
              : null
          }
          open={editorOpen}
          onClose={() => setEditorOpen(false)}
        />
      )}
    </div>
  );
}
