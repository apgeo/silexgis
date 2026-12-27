// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import {
  CheckCircleOutlined,
  ColumnWidthOutlined,
  DeleteOutlined,
  EnvironmentOutlined,
  ExportOutlined,
  EyeOutlined,
  PictureOutlined,
  ReloadOutlined,
  UploadOutlined,
  VideoCameraOutlined,
} from '@ant-design/icons';
import { App, Card, Flex, Popconfirm, Table, Tag, Tooltip, Typography } from 'antd';
import Button from '../../components/Button.tsx';
import ReadFailedAlert from '../../components/ReadFailedAlert.tsx';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router-dom';
import {
  isPointCloudModel,
  surveyModelReadableByViewer,
  surveyModelUnsettled,
  surveyModelWorkOutstanding,
  useDeleteSurveyModel,
  useMakeSurveyModelCurrent,
  useReadSurveyModelAgain,
  useSurveyModels,
  type SurveyModelInfo,
} from '../../api/hooks.ts';
import { formatSize } from '../../components/attachments/fileFormat.ts';
import SurveyModelViewerModal from '../../components/caveview/SurveyModelViewerModal.tsx';
import LazyTrackingMovieDialog from '../../components/caveview/movie/LazyTrackingMovieDialog.tsx';
import { openModelWindow } from '../../caveview/openModelWindow.ts';
import SurveyModelUploadModal from './SurveyModelUploadModal.tsx';
import PointCloudUploadModal from './PointCloudUploadModal.tsx';
import ScanPlacementControl from './ScanPlacementControl.tsx';
import SurveyModelPlacementModal, { type PlacementChange } from './SurveyModelPlacementModal.tsx';
import SurveyModelEstimatedPassagesModal from './SurveyModelEstimatedPassagesModal.tsx';
import { formatKm, formatPassageLength, hasPlacementSuggestion } from './surveyPlacement.ts';
import { surveyModelProblemMessage } from './surveyModelProblems.ts';
import { FONT_SIZE } from '../../theme.ts';
import HiddenTitle from '../../components/a11y/HiddenTitle.tsx';
import { EntityWrittenBy } from '../../components/pipelines/WrittenByRepository.tsx';

/**
 * What each format is called in the list. The two line-plot names are product names and read the
 * same in every language; what a wall mesh is called is an ordinary word and is translated, so a
 * Romanian reader is not shown one English noun in a column beside three translated ones.
 */
const FORMAT_LABEL_KEYS: Record<SurveyModelInfo['format'], string> = {
  lox: 'surveyModels.formats.lox',
  survex3d: 'surveyModels.formats.survex3d',
  stl: 'surveyModels.formats.stl',
  laz: 'surveyModels.formats.laz',
  las: 'surveyModels.formats.las',
};

/**
 * 3D survey models of a cave: list, upload and the embedded viewer. The server already withholds
 * models of location-protected caves from callers without the exact-location permission, so an
 * empty list here needs no special casing.
 *
 * A wall mesh is not drawable when it lands — a conversion runs after the upload returns and can
 * fail — so this list says where each one has got to, and keeps asking until nothing is left to
 * wait for.
 */
export default function SurveyModelSection({
  caveId,
  caveName,
  canEdit,
}: {
  caveId: string;
  /** Titles the viewer dialog together with the model's own name. */
  caveName?: string;
  canEdit: boolean;
}) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const navigate = useNavigate();
  const { data: models, isError: modelsFailed, error: modelsError, refetch: refetchModels } = useSurveyModels(caveId);
  const remove = useDeleteSurveyModel();
  const makeCurrent = useMakeSurveyModelCurrent();
  const readAgain = useReadSurveyModelAgain();
  // Held by id and read off the list on every render, never kept as the row it was opened from:
  // the list is asked again every few minutes because each model's address is signed for only
  // ten, and a viewer left open past that reads the file again (another tab, a retry) through
  // whatever address it was handed. A model gone from the list closes the viewer.
  const [viewingId, setViewingId] = useState<string | null>(null);
  const viewing = viewingId === null ? null : (models?.find((m) => m.id === viewingId) ?? null);
  /** The model a movie is being made on, or null while the movie dialog is closed. */
  const [movieModelId, setMovieModelId] = useState<string | null>(null);
  const [uploading, setUploading] = useState(false);
  const [uploadingCloud, setUploadingCloud] = useState(false);
  /** The model whose placement is being said again, or null while that dialog is closed. */
  const [placing, setPlacing] = useState<PlacementChange | null>(null);
  /** The line plot whose estimated passages are being set, or null while that dialog is closed. */
  const [estimating, setEstimating] = useState<SurveyModelInfo | null>(null);

  // The passage a reading found no size for, and what was done about it. Drawn at an estimated
  // size, the warning is the louder of the two: those tubes look like measured passages on screen,
  // and this row is where anybody who might trust them is told that they are not.
  const estimateNote = (model: SurveyModelInfo) => {
    const drawn = typeof model.estimatedLegCount === 'number' ? model.estimatedLegCount : 0;
    const unsizedLegs = typeof model.unsizedLegCount === 'number' ? model.unsizedLegCount : 0;
    if (drawn === 0 && unsizedLegs === 0) {
      return null;
    }
    const length =
      typeof model.unsizedPassageM === 'number' ? formatPassageLength(model.unsizedPassageM) : '';
    const buttonLabel =
      drawn > 0 ? t('surveyModels.estimated.change') : t('surveyModels.estimated.offer');
    return (
      <Flex vertical gap={2} align="flex-start" data-testid={`survey-model-estimated-note-${model.id}`}>
        {drawn > 0 ? (
          <Typography.Text type="warning" className="hint-text">
            <span
              aria-hidden
              style={{
                display: 'inline-block',
                width: 10,
                height: 10,
                marginInlineEnd: 4,
                borderRadius: 2,
                // The colour is the datum: it is what these passages are drawn in.
                background: model.estimatedPassageColor,
              }}
            />
            {t('surveyModels.estimated.drawn', {
              count: drawn,
              diameter: model.estimatedPassageDiameterM,
            })}
          </Typography.Text>
        ) : (
          <Typography.Text type="secondary" className="hint-text">
            {t('surveyModels.estimated.unsized', { length, count: unsizedLegs })}
          </Typography.Text>
        )}
        {canEdit && !surveyModelWorkOutstanding(model) && (
          <Button
            size="small"
            icon={<ColumnWidthOutlined />}
            onClick={() => setEstimating(model)}
            data-testid={`survey-model-estimate-${model.id}`}
          >
            {buttonLabel}
          </Button>
        )}
      </Flex>
    );
  };

  // What a reading found about where the survey was declared to sit: how far from its cave it
  // landed, and the declaration that would put it there. Shown on a failed model and on a ready
  // one alike — a survey placed in the wrong zone reads perfectly well and is drawn hundreds of
  // kilometres away, which nothing else on this page would say. The fix is offered, never applied:
  // the person who knows the survey confirms it.
  const placementNote = (model: SurveyModelInfo) => {
    if (!hasPlacementSuggestion(model)) {
      return null;
    }
    const epsg = typeof model.suggestedSourceEpsg === 'number' ? model.suggestedSourceEpsg : null;
    const useLabel =
      epsg === null
        ? t('surveyModels.placement.useLocal')
        : t('surveyModels.placement.useEpsg', { epsg });
    return (
      <Flex vertical gap={2} align="flex-start" data-testid={`survey-model-placement-note-${model.id}`}>
        {typeof model.placementOffByKm === 'number' && (
          <Typography.Text type="warning" className="hint-text">
            {t('surveyModels.placement.far', { km: formatKm(model.placementOffByKm) })}
          </Typography.Text>
        )}
        <Typography.Text type="secondary" className="hint-text">
          {epsg === null
            ? t('surveyModels.placement.suggestLocal')
            : typeof model.suggestedOffByKm !== 'number'
              ? t('surveyModels.placement.suggestEpsgUnmeasured', { epsg })
              : t('surveyModels.placement.suggestEpsg', {
                  epsg,
                  km: formatKm(model.suggestedOffByKm),
                })}
        </Typography.Text>
        {canEdit && !surveyModelWorkOutstanding(model) && (
          <Button
            size="small"
            icon={<EnvironmentOutlined />}
            onClick={() => setPlacing({ model, fromSuggestion: true })}
            data-testid={`survey-model-use-suggestion-${model.id}`}
          >
            {useLabel}
          </Button>
        )}
      </Flex>
    );
  };

  const stateCell = (model: SurveyModelInfo) => {
    // Three kinds of upload have work waiting on them, and it is not the same work: walls are
    // converted into something the 3D scene can draw, a line plot is read into its stations and
    // shots, and a point cloud is tiled by a worker. The state names fit all three; the sentence
    // under them has to say which.
    const walls = model.format === 'stl';
    const scan = isPointCloudModel(model);
    if (model.status === 'failed') {
      return (
        <Flex vertical gap={2}>
          <Tag color="error">{t('surveyModels.statusValues.failed')}</Tag>
          {/* The server's own words: it knows why this file could not be read, and no phrase
              written here in advance could say it as precisely. */}
          <Typography.Text type="danger" className="hint-text">
            {model.processingError ??
              t(scan ? 'surveyModels.scanFailed' : walls ? 'surveyModels.conversionFailed' : 'surveyModels.readingFailed')}
          </Typography.Text>
          {placementNote(model)}
        </Flex>
      );
    }
    if (surveyModelUnsettled(model.status)) {
      return (
        <Flex vertical gap={2}>
          <Tag color="processing">{t(`surveyModels.statusValues.${model.status}`)}</Tag>
          <Typography.Text type="secondary" className="hint-text">
            {t(scan ? 'surveyModels.scanProcessing' : walls ? 'surveyModels.converting' : 'surveyModels.reading')}
          </Typography.Text>
        </Flex>
      );
    }
    return (
      <Flex vertical gap={2}>
        <Tag color="success">{t('surveyModels.statusValues.ready')}</Tag>
        {/* Still ready, and said to be so: what the last reading produced is all in use until
            the one now queued replaces it. This only says that the row is about to change. */}
        {model.readingAgain && (
          <Tag color="processing" data-testid={`survey-model-reading-again-${model.id}`}>
            {t(walls ? 'surveyModels.convertingAgain' : 'surveyModels.readingAgain')}
          </Tag>
        )}
        {/* Ready, from rows an older version of the reader produced: in use as they are, and
            worth reading again for what the present reader keeps. Not said while that reading
            is already on its way. */}
        {model.readByOlderReader && !model.readingAgain && (
          <Tooltip title={t('surveyModels.readByOlderReaderHint')}>
            <Tag color="warning" data-testid={`survey-model-read-by-older-reader-${model.id}`}>
              {t('surveyModels.readByOlderReader')}
            </Tag>
          </Tooltip>
        )}
        {model.triangleCount !== null && (
          <Flex gap={6}>
            <Typography.Text type="secondary" className="hint-text">
              {t('surveyModels.triangles', { count: model.triangleCount })}
            </Typography.Text>
            {/* The bytes the scene will download, which is what a viewer on a slow link wants
                to know; the triangle count alone says nothing about that. */}
            {model.meshSizeBytes !== null && (
              <Typography.Text type="secondary" className="hint-text">
                {formatSize(model.meshSizeBytes)}
              </Typography.Text>
            )}
          </Flex>
        )}
        {/* Triangles on a line plot are walls nobody uploaded: the reading built them. Said in
            words, because a mesh beside a plot otherwise looks like an export somebody made, and
            what it was made from decides how far it can be trusted — only what the survey
            itself measured or drew is in it. */}
        {!walls && model.triangleCount !== null && (
          <Typography.Text type="secondary" className="hint-text">
            {t('surveyModels.wallsBuilt')}
          </Typography.Text>
        )}
        {model.sourcePrecisionLost && (
          <Tooltip title={t('surveyModels.precisionLostHint')}>
            <Typography.Text type="warning" className="hint-text">
              {t('surveyModels.precisionLost')}
            </Typography.Text>
          </Tooltip>
        )}
        {placementNote(model)}
        {!walls && !scan && estimateNote(model)}
      </Flex>
    );
  };

  return (
    <Card
      title={t('surveyModels.title')}
      className="card-head-wraps"
      style={{ marginTop: 16 }}
      extra={
        // Offered once the list has been read: adding under a list that was never read invites
        // a second copy of something already there.
        canEdit && models !== undefined && (
          <Flex gap={8} wrap>
            <Button size="small" icon={<UploadOutlined />} onClick={() => setUploading(true)}>
              {t('surveyModels.upload')}
            </Button>
            {/* A point cloud goes through the survey-upload protocol, not the model upload: it is
                archived as a survey's original and tiled by a job with a progress page of its own. */}
            <Button
              size="small"
              icon={<UploadOutlined />}
              onClick={() => setUploadingCloud(true)}
              data-testid="survey-model-upload-point-cloud"
            >
              {t('surveyModels.uploadPointCloud')}
            </Button>
          </Flex>
        )
      }
    >
      <ReadFailedAlert
        error={modelsError}
        isError={modelsFailed}
        held={models !== undefined}
        onRetry={refetchModels}
        title={t('surveyModels.loadFailed')}
        testId="survey-models-load-failed"
      />
      <Table<SurveyModelInfo>
        scroll={{ x: 'max-content' }}
        rowKey="id"
        size="small"
        dataSource={models}
        pagination={false}
        // Said only after a read that landed: a failed one is named above, and is not an empty list.
        locale={{ emptyText: modelsFailed ? <span /> : t('surveyModels.empty') }}
        columns={[
          {
            title: t('caves.name'),
            dataIndex: 'name',
            render: (name: string, model) => (
              <Flex gap={6} align="center" wrap>
                <span>{name}</span>
                {/* One mark per kind: the line plot the map and the measurements read, and the
                    wall mesh the 3D scene draws. Shown to everybody, because a reader puzzled
                    by which of two plots the figures came from needs the answer as much as a
                    writer does. */}
                {model.isCurrent && <Tag color="blue">{t('surveyModels.current')}</Tag>}
                <EntityWrittenBy kind="survey-model" id={model.id} />
              </Flex>
            ),
          },
          {
            title: t('surveyModels.format'),
            dataIndex: 'format',
            width: 110,
            render: (format: SurveyModelInfo['format']) => <Tag>{t(FORMAT_LABEL_KEYS[format])}</Tag>,
          },
          { title: t('surveyModels.surveyedAt'), dataIndex: 'surveyedAt', width: 120 },
          {
            title: t('surveyModels.status'),
            key: 'status',
            width: 220,
            render: (_, model) => stateCell(model),
          },
          {
            title: <HiddenTitle>{t('a11y.actionsColumn')}</HiddenTitle>,
            key: 'actions',
            width: 320,
            render: (_, model) => (
              <Flex gap={4} wrap align="center">
                {/* Where a scan sits on the earth, and the way to say so. Only for a point cloud:
                    a line plot carries its own coordinates and a wall mesh is declared on upload. */}
                {isPointCloudModel(model) && (
                  <ScanPlacementControl model={model} caveId={caveId} canEdit={canEdit} />
                )}
                {surveyModelReadableByViewer(model) && (
                  <>
                    <Button size="small" icon={<EyeOutlined />} onClick={() => setViewingId(model.id)}>
                      {t('surveyModels.view')}
                    </Button>
                    {/* The same model in the two other places it can be looked at. Behind the same
                        readability check as the overlay: a format the viewer cannot parse is no
                        more openable beside the map than it is over this page. */}
                    <Tooltip title={t('surveyModels.openBesideMap')}>
                      <Button
                        size="small"
                        type="text"
                        icon={<PictureOutlined />}
                        aria-label={t('surveyModels.openBesideMap')}
                        onClick={() => navigate(`/map?model=${model.id}`)}
                      />
                    </Tooltip>
                    <Tooltip title={t('surveyModels.openInWindow')}>
                      <Button
                        size="small"
                        type="text"
                        icon={<ExportOutlined />}
                        aria-label={t('surveyModels.openInWindow')}
                        onClick={() => openModelWindow(model.id)}
                      />
                    </Tooltip>
                    {/* A movie of the trips tracked on this model; which of them is chosen in the
                        dialog, since nothing on this page says which trip is meant. */}
                    <Tooltip title={t('caveview.movie.makeHelp')}>
                      <Button
                        size="small"
                        type="text"
                        icon={<VideoCameraOutlined />}
                        aria-label={t('caveview.movie.make')}
                        onClick={() => setMovieModelId(model.id)}
                        data-testid={`survey-model-movie-${model.id}`}
                      />
                    </Tooltip>
                  </>
                )}
                {/* Only a model that has finished can be chosen: for a line plot the choice hands
                    the map its centerline, and a model still being read has none to hand over. */}
                {/* Not for a scan: the current model is the one the cave's centreline and
                    stations are read from, and a point cloud has neither. */}
                {canEdit && !isPointCloudModel(model) && !model.isCurrent && model.status === 'ready' && (
                  <Button
                    size="small"
                    type="text"
                    icon={<CheckCircleOutlined />}
                    onClick={async () => {
                      try {
                        await makeCurrent.mutateAsync({ id: model.id, caveId });
                      } catch (error) {
                        message.error(
                          surveyModelProblemMessage(error, t, 'surveyModels.makeCurrentFailed'),
                        );
                      }
                    }}
                  >
                    {t('surveyModels.makeCurrent')}
                  </Button>
                )}
                {/* Another reading of the file that is already stored, for a model that has been
                    read or could not be. Not offered while a reading is queued or running —
                    the first one, or another one of a model that stays ready meanwhile: the
                    server would refuse it, and a second reading of the same bytes behind the
                    first would tell nobody anything. Asked about first, because it replaces
                    what the last reading produced. Not for a scan either: a point cloud is not
                    read, it is tiled by its upload's run, and the server refuses the request. */}
                {canEdit && !isPointCloudModel(model) && !surveyModelWorkOutstanding(model) && (
                  <Popconfirm
                    title={t('surveyModels.readAgainConfirm')}
                    description={
                      <div style={{ maxWidth: 360 }}>{t('surveyModels.readAgainHint')}</div>
                    }
                    onConfirm={async () => {
                      try {
                        await readAgain.mutateAsync({ id: model.id, caveId });
                        message.success(t('surveyModels.readAgainStarted'));
                      } catch (error) {
                        message.error(
                          surveyModelProblemMessage(error, t, 'surveyModels.readAgainFailed'),
                        );
                      }
                    }}
                  >
                    <Tooltip title={t('surveyModels.readAgain')}>
                      <Button
                        size="small"
                        type="text"
                        icon={<ReloadOutlined />}
                        aria-label={t('surveyModels.readAgain')}
                        data-testid={`survey-model-read-again-${model.id}`}
                      />
                    </Tooltip>
                  </Popconfirm>
                )}
                {/* Where the file sits, said again, for a model that is not being read: the file
                    is read again under the new answer, so the same rule applies as to reading it
                    again. Offered on every model, not only on one a reading found fault with —
                    nothing can notice a wrong declaration on a cave with no position. */}
                {canEdit && !surveyModelWorkOutstanding(model) && (
                  <Tooltip title={t('surveyModels.placement.change')}>
                    <Button
                      size="small"
                      type="text"
                      icon={<EnvironmentOutlined />}
                      aria-label={t('surveyModels.placement.change')}
                      onClick={() => setPlacing({ model, fromSuggestion: false })}
                      data-testid={`survey-model-change-placement-${model.id}`}
                    />
                  </Tooltip>
                )}
                {canEdit && (
                  <Popconfirm
                    title={t('surveyModels.deleteConfirm')}
                    onConfirm={async () => {
                      try {
                        await remove.mutateAsync({ id: model.id, caveId });
                      } catch (error) {
                        // The server's own reason, where it has one. This delete can be refused
                        // because a trip's live tracking is armed on the model, and a person told
                        // only "could not be saved" would try again, then wonder — while the thing
                        // they have to do instead is on another page entirely.
                        message.error(
                          surveyModelProblemMessage(error, t, 'surveyModels.deleteFailed'),
                        );
                      }
                    }}
                  >
                    <Button size="small" type="text" danger icon={<DeleteOutlined />} aria-label={t('iconButtons.delete')} />
                  </Popconfirm>
                )}
              </Flex>
            ),
          },
        ]}
      />
      {(models?.length ?? 0) > 0 && (
        <Typography.Paragraph
          type="secondary"
          style={{ fontSize: FONT_SIZE.sm, marginTop: 8, marginBottom: 0 }}
        >
          {t('surveyModels.currentHint')}
        </Typography.Paragraph>
      )}

      {canEdit && (
        <SurveyModelUploadModal
          caveId={caveId}
          open={uploading}
          onClose={() => setUploading(false)}
        />
      )}
      {canEdit && (
        <PointCloudUploadModal
          caveId={caveId}
          open={uploadingCloud}
          onClose={() => setUploadingCloud(false)}
        />
      )}
      {canEdit && (
        <SurveyModelEstimatedPassagesModal
          caveId={caveId}
          model={estimating}
          onClose={() => setEstimating(null)}
        />
      )}
      {canEdit && (
        <SurveyModelPlacementModal
          caveId={caveId}
          change={placing}
          onClose={() => setPlacing(null)}
        />
      )}

      <SurveyModelViewerModal model={viewing} caveName={caveName} onClose={() => setViewingId(null)} />
      <LazyTrackingMovieDialog surveyModelId={movieModelId} onClose={() => setMovieModelId(null)} />
    </Card>
  );
}
