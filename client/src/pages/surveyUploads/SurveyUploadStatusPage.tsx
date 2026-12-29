// SPDX-License-Identifier: AGPL-3.0-or-later
import { BarChartOutlined, DownloadOutlined, ExportOutlined, ReloadOutlined, StopOutlined } from '@ant-design/icons';
import { Alert, App, Breadcrumb, Card, Descriptions, Empty, Flex, Popconfirm, Skeleton, Table, Tag, Typography } from 'antd';
import { useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import Button from '../../components/Button.tsx';
import { formatSize } from '../../components/attachments/fileFormat.ts';
import { ApiError } from '../../api/client.ts';
import {
  displayRequestOf,
  surveyUploadAwaitingExternal,
  surveyUploadIsPointCloud,
  surveyUploadIsRecording,
  surveyUploadLinkHref,
  surveyUploadPublicLinkRefusal,
  useCaveSurveys,
  surveyUploadStageStates,
  surveyUploadUnsettled,
  surveyUploadViewerPath,
  useCaveSummary,
  usePipelineStatus,
  useRefreshCaveWhenUploadSettles,
  useRerunSurveyUpload,
  useRevokeSurveyUploadPublicLink,
  useStopSurveyUpload,
  useSurveyUpload,
  useSurveyUploadPreferences,
  type PointCloudDisplayChoice,
  type SurveyUpload,
  type SurveyUploadFile,
} from '../../api/hooks.ts';
import PointCloudCard from '../../components/surveyUploads/PointCloudCard.tsx';
import ScanStepsTable from '../../components/surveyUploads/ScanStepsTable.tsx';
import StorageRoomSummary from '../../components/storage/StorageRoomSummary.tsx';
import { originalBytesOf, runAddsBytes } from '../../components/storage/storageFigures.ts';
import SurveyUploadProgressPanel from '../../components/surveyUploads/SurveyUploadProgress.tsx';
import MakePublicLinkDialog from '../../components/surveyUploads/MakePublicLinkDialog.tsx';
import { JoinUploadButton } from '../../components/pipelines/joins/StartJoin.tsx';
import OlderVersionsWarning from '../../components/surveyUploads/OlderVersionsWarning.tsx';
import { surveyUploadRequestErrorText } from '../../components/surveyUploads/surveyUploadProblems.ts';
import { DOWNLOAD_BUTTON, FONT_SIZE } from '../../theme.ts';

/**
 * The place a run is watched: where it is, what it said, what it produced, and what can be done
 * about it.
 *
 * The address carries a cave and a survey as well as the upload, for the reader's sake (the
 * breadcrumb) — they decide nothing. The page asks for the upload by its id alone and the server
 * decides whether this account may see it, so a made-up or foreign address gets the same "not
 * found" as one that never existed.
 *
 * Stages are drawn with their state only: the upload's answer carries no time per stage, so none
 * can be shown. What a scan's last run did is listed under them step by step, with times: its steps
 * run for hours, and are what somebody who thinks of stopping it wants to know. Stopping is offered
 * for scans alone — a survey's run is over in minutes — and to those who may run it again.
 *
 * The log tail, the files' download links and the artefacts' addresses are drawn only when the
 * server sent them. It sends the log to people who may write the cave; to the person who sent the
 * upload but has since lost sight of the cave's exact position it sends the run's progress and
 * nothing that places the cave, and the page simply has less to draw. There is no *delete this upload* here: the server has no way to take back a finished
 * upload yet, and a button that could only fail is worse than no button.
 */
export default function SurveyUploadStatusPage() {
  const { t } = useTranslation();
  const { uploadId } = useParams<{ caveId: string; surveyId: string; uploadId: string }>();
  const { data: upload, isPending, error, refetch } = useSurveyUpload(uploadId);
  useRefreshCaveWhenUploadSettles(upload);
  const { data: summary } = useCaveSummary(upload?.cave.id);
  const canWrite = summary?.permissions.canWrite ?? false;

  if (isPending && !error) {
    return (
      <div style={{ padding: 24, maxWidth: 1000 }}>
        <Skeleton active paragraph={{ rows: 6 }} />
      </div>
    );
  }
  if (error || !upload) {
    const missing = error instanceof ApiError && error.status === 404;
    return (
      <div style={{ padding: 24, maxWidth: 1000 }}>
        <Alert
          type={missing ? 'warning' : 'error'}
          showIcon
          data-testid="survey-upload-unavailable"
          title={missing ? t('surveyUploads.page.notFound') : t('surveyUploads.page.loadFailed')}
          action={
            missing ? undefined : (
              <Button onClick={() => void refetch()}>{t('common.retry')}</Button>
            )
          }
        />
      </div>
    );
  }

  return <StatusBody upload={upload} canWrite={canWrite} />;
}

function StatusBody({ upload, canWrite }: { upload: SurveyUpload; canWrite: boolean }) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const rerun = useRerunSurveyUpload();
  const stop = useStopSurveyUpload();
  const { data: pipelines } = usePipelineStatus();
  const when = (value: string | null) => (value ? new Date(value).toLocaleString(i18n.language) : '—');
  const unsettled = surveyUploadUnsettled(upload.status);
  const ended = upload.status === 'succeeded' || upload.status === 'failed';
  // A version a repository's build made is run again by running the build again, on the cave's
  // repositories: its compile and its import are steps of that build, not of the upload alone.
  const canRerun = canWrite && ended && !upload.repositoryBuild;
  // The log is drawn in two places: in full among the results, to every reader the server lists it
  // to, and its tail in a card of its own to those who may write the cave.
  const logShown =
    upload.artefacts.some((a) => a.kind === 'log' && a.contentUrl !== null) ||
    (canWrite && !!upload.logTail);

  // A point cloud has stages of its own, and no line-survey viewer: its picture is the 3D scene's,
  // reached from the scan on the cave page, so the viewer button of a survey archive is not drawn.
  const pointCloud = surveyUploadIsPointCloud(upload);
  const recording = pointCloud && surveyUploadIsRecording(upload);
  // Asked only for a survey that can be joined to a project at all, and only where joining is
  // offered. An empty answer gives no reason, and neither does the page.
  const joinable =
    pipelines?.joinsOffered === true && canWrite && upload.files.some((file) => file.role === 'therionSource' && file.status === 'stored');
  const canStop = canWrite && pointCloud && (upload.status === 'queued' || upload.status === 'running');
  const stopping = upload.stopRequested === true;

  const view = {
    status: upload.status,
    progress: upload.progress,
    message: upload.message,
    error: upload.error,
    stages: surveyUploadStageStates({ status: upload.status, stage: upload.stage, compile: upload.compile, pointCloud, recording }),
    artefacts: upload.artefacts,
    awaitingExternal: surveyUploadAwaitingExternal(upload),
    stopping,
  };

  const onRerun = async () => {
    try {
      await rerun.mutateAsync({ id: upload.id });
      message.success(t('surveyUploads.page.rerunStarted'));
    } catch (error) {
      message.error(surveyUploadRequestErrorText(error, t));
    }
  };

  const onStop = async () => {
    try {
      await stop.mutateAsync(upload.id);
    } catch (error) {
      message.error(surveyUploadRequestErrorText(error, t));
    }
  };

  const onChooseDisplay = async (choice: PointCloudDisplayChoice) => {
    try {
      await rerun.mutateAsync({ id: upload.id, display: displayRequestOf(choice) });
      message.success(t('surveyUploads.pointCloud.tilingStarted'));
    } catch (error) {
      message.error(surveyUploadRequestErrorText(error, t));
    }
  };

  return (
    <div style={{ padding: 24, maxWidth: 1000 }}>
      <Breadcrumb
        style={{ marginBottom: 8 }}
        items={[
          { title: <Link to="/caves">{t('caves.title')}</Link> },
          { title: <Link to={`/caves/${upload.cave.id}`}>{upload.cave.name}</Link> },
          { title: upload.caveSurvey.title },
        ]}
      />

      <Flex justify="space-between" align="center" wrap gap={8} style={{ marginBottom: 12 }}>
        <Flex vertical>
          <Typography.Title level={1} className="page-title-3" style={{ margin: 0 }}>
            {upload.survey.title}
          </Typography.Title>
          <Typography.Text type="secondary">
            {t('surveyUploads.page.version', { when: when(upload.version) })}
          </Typography.Text>
        </Flex>
        <Flex gap={8} wrap>
        {!unsettled && !pointCloud && (
          <Link to={surveyUploadViewerPath(upload.statusPageUrl)} data-testid="survey-upload-open-viewer">
            <Button type="primary" icon={<BarChartOutlined />}>
              {t('surveyViewer.open')}
            </Button>
          </Link>
        )}
        <JoinUploadButton uploadId={upload.id} enabled={joinable} />
        {canWrite && ended && upload.repositoryBuild && (
          <Link to={`${upload.cave.url}#repositories`} data-testid="survey-upload-rerun-repository">
            <Button icon={<ReloadOutlined />}>{t('surveyUploads.page.rerunInRepositories')}</Button>
          </Link>
        )}
        {canStop &&
          (stopping ? (
            <Button icon={<StopOutlined />} loading disabled data-testid="survey-upload-stop">
              {t('surveyUploads.stop.stopping')}
            </Button>
          ) : (
            <Popconfirm
              title={t('surveyUploads.stop.confirm')}
              description={t('surveyUploads.stop.explain')}
              okText={t('surveyUploads.stop.button')}
              onConfirm={() => void onStop()}
            >
              <Button icon={<StopOutlined />} loading={stop.isPending} data-testid="survey-upload-stop">
                {t('surveyUploads.stop.button')}
              </Button>
            </Popconfirm>
          ))}
        {canRerun && !pointCloud && (
          <Button
            icon={<ReloadOutlined />}
            loading={rerun.isPending}
            onClick={() => void onRerun()}
            data-testid="survey-upload-rerun"
          >
            {t('surveyUploads.page.rerun')}
          </Button>
        )}
        {canRerun && pointCloud && (
          // A point cloud's run can take gigabytes, so the room it needs is shown before it starts.
          // A cloud already tiled keeps its tiles on a plain rerun, which then adds nothing.
          <Popconfirm
            title={t('surveyUploads.page.rerunConfirm')}
            description={
              <StorageRoomSummary
                addingBytes={
                  upload.pointCloud?.tilesetUrl
                    ? 0
                    : runAddsBytes(false, originalBytesOf(upload.files), upload.pointCloud?.estimate?.full.estimatedTileBytes)
                }
                scan
                processing
              />
            }
            okText={t('surveyUploads.page.rerun')}
            onConfirm={() => void onRerun()}
          >
            <Button icon={<ReloadOutlined />} loading={rerun.isPending} data-testid="survey-upload-rerun">
              {t('surveyUploads.page.rerun')}
            </Button>
          </Popconfirm>
        )}
        </Flex>
      </Flex>

      <Flex vertical gap={16}>
        {upload.modelTakenOver && (
          // The model this version made is now a repository's, written by its publications; the
          // version keeps its sources and its log, and no longer lists the model.
          <Alert type="info" showIcon title={t('pipelines.publish.adoptedOnVersion')} data-testid="survey-upload-model-taken-over" />
        )}
        <Card size="small" title={t('surveyUploads.page.progressTitle')}>
          <Flex vertical gap={16}>
            <SurveyUploadProgressPanel view={view} logShown={logShown} canRerun={canRerun} />
            {upload.steps && upload.steps.length > 0 && <ScanStepsTable steps={upload.steps} />}
          </Flex>
        </Card>

        {pointCloud && (
          <PointCloudCard
            upload={upload}
            name={upload.caveSurvey.title}
            canWrite={canWrite}
            onChoose={onChooseDisplay}
            choosing={rerun.isPending}
          />
        )}

        <PublicLinkCard upload={upload} canWrite={canWrite} />

        <OlderVersionsWarning olderVersions={upload.olderVersions} />

        <VersionsCard upload={upload} />

        {canWrite && upload.logTail !== null && (
          <Card size="small" title={t('surveyUploads.page.logTitle')}>
            {upload.logTail.length === 0 ? (
              <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('surveyUploads.page.noLog')} />
            ) : (
              <pre
                data-testid="survey-upload-log-tail"
                style={{ margin: 0, fontSize: FONT_SIZE.sm, whiteSpace: 'pre-wrap', maxHeight: 240, overflow: 'auto' }}
              >
                {upload.logTail}
              </pre>
            )}
          </Card>
        )}

        <Card size="small" title={t('surveyUploads.page.filesTitle')}>
          <Table<SurveyUploadFile>
            scroll={{ x: 'max-content' }}
            rowKey="name"
            size="small"
            pagination={false}
            dataSource={upload.files}
            locale={{ emptyText: t('surveyUploads.page.noFiles') }}
            columns={[
              { title: t('caves.name'), dataIndex: 'name' },
              {
                title: t('surveyUploads.page.fileRole'),
                dataIndex: 'role',
                render: (role: SurveyUploadFile['role']) => <Tag>{t(`surveyUploads.fileRoles.${role}`)}</Tag>,
              },
              {
                title: t('surveyUploads.page.fileStatus'),
                dataIndex: 'status',
                render: (status: SurveyUploadFile['status']) => t(`surveyUploads.fileStates.${status}`),
              },
              {
                title: t('surveySources.size'),
                align: 'right',
                render: (_, file) => formatSize(file.receivedSize ?? file.declaredSize),
              },
              {
                key: 'download',
                render: (_, file) =>
                  file.contentUrl ? (
                    <Button size="small" {...DOWNLOAD_BUTTON} icon={<DownloadOutlined />} href={file.contentUrl} target="_blank" rel="noreferrer">
                      {t('surveyUploads.artefacts.download')}
                    </Button>
                  ) : null,
              },
            ]}
          />
        </Card>

        <Card size="small" title={t('surveyUploads.page.detailsTitle')}>
          <Descriptions size="small" column={1} data-testid="survey-upload-details">
            <Descriptions.Item label={t('surveyUploads.page.cave')}>
              <Link to={`/caves/${upload.cave.id}`}>{upload.cave.name}</Link>
              {upload.caveCreated && <Tag style={{ marginInlineStart: 8 }}>{t('surveyUploads.page.caveCreated')}</Tag>}
            </Descriptions.Item>
            {upload.survey.name && (
              <Descriptions.Item label={t('surveyUploads.page.surveyName')}>{upload.survey.name}</Descriptions.Item>
            )}
            {upload.survey.date && (
              <Descriptions.Item label={t('surveyUploads.page.surveyDate')}>
                {new Date(upload.survey.date).toLocaleDateString(i18n.language)}
              </Descriptions.Item>
            )}
            {upload.survey.team && (
              <Descriptions.Item label={t('surveyUploads.page.surveyTeam')}>{upload.survey.team}</Descriptions.Item>
            )}
            <Descriptions.Item label={t('surveyUploads.page.uploaded')}>{when(upload.createdAt)}</Descriptions.Item>
            <Descriptions.Item label={t('surveyUploads.page.started')}>{when(upload.startedAt)}</Descriptions.Item>
            <Descriptions.Item label={t('surveyUploads.page.finished')}>
              {unsettled ? t('surveyUploads.page.notFinished') : when(upload.finishedAt)}
            </Descriptions.Item>
            <Descriptions.Item label={t('surveyUploads.page.outputsAsked')}>
              {upload.compile && upload.outputs.length > 0
                ? upload.outputs.map((o) => t(`surveyUploads.outputs.${o}`, { defaultValue: o })).join(', ')
                : t('surveyUploads.page.noCompile')}
            </Descriptions.Item>
          </Descriptions>
        </Card>
      </Flex>
    </div>
  );
}

/**
 * The upload's public link: copy it, open it, withdraw it, replace it.
 *
 * Whether a link exists is the server's word (`publicLink`), and it shows the address to everyone
 * who may read the upload; only somebody who may write the cave withdraws it or makes another.
 * Without one the page says why when the server gave a reason (`publicLinkRefusal`), and offers to
 * make one — except when the installation's switch is the reason, or the upload is a scan, which has
 * no public page: no press of the button can change either. A protected cave can be given a link, but only through the dialog's explicit
 * acknowledgement. With no reason given it falls back to a sentence naming the possible ones.
 */
function PublicLinkCard({ upload, canWrite }: { upload: SurveyUpload; canWrite: boolean }) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const revoke = useRevokeSurveyUploadPublicLink();
  const { data: preferences } = useSurveyUploadPreferences();
  const [dialogOpen, setDialogOpen] = useState(false);
  const link = upload.publicLink;
  const refusal = surveyUploadPublicLinkRefusal(upload);
  const caveProtected = link ? link.protectedAcknowledged : refusal === 'protected-cave';
  const initialAudience = link?.audience ?? preferences?.defaultLinkAudience ?? 'public';

  const withdraw = async () => {
    try {
      await revoke.mutateAsync(upload.id);
      message.success(t('surveyUploads.link.revoked'));
    } catch (error) {
      message.error(surveyUploadRequestErrorText(error, t));
    }
  };

  const dialog = canWrite && (
    <MakePublicLinkDialog
      uploadId={upload.id}
      open={dialogOpen}
      onClose={() => setDialogOpen(false)}
      initialAudience={initialAudience}
      caveProtected={caveProtected}
      replacing={!!link}
    />
  );

  return (
    <Card size="small" title={t('surveyUploads.link.title')} data-testid="survey-upload-link-card">
      {link ? (
        <Flex vertical gap={8}>
          <Typography.Text
            code
            copyable={{ text: surveyUploadLinkHref(link.url, window.location.origin) }}
            data-testid="survey-upload-link"
          >
            {surveyUploadLinkHref(link.url, window.location.origin)}
          </Typography.Text>
          <Flex gap={8} wrap align="center">
            <Tag data-testid="survey-upload-link-audience-tag">{t(`surveyUploads.link.audience.${link.audience}`)}</Tag>
            {link.protectedAcknowledged && (
              <Tag color="warning" data-testid="survey-upload-link-protected">
                {t('surveyUploads.link.protectedTag')}
              </Tag>
            )}
            <Typography.Text type="secondary">
              {t('surveyUploads.link.madeAt', { when: new Date(link.createdAt).toLocaleString(i18n.language) })}
            </Typography.Text>
          </Flex>
          <Flex gap={8} wrap>
            <Button
              size="small"
              icon={<ExportOutlined />}
              href={surveyUploadLinkHref(link.url, window.location.origin)}
              target="_blank"
              rel="noreferrer"
              data-testid="survey-upload-link-open"
            >
              {t('surveyUploads.link.open')}
            </Button>
            {canWrite && (
              <>
                <Button size="small" onClick={() => setDialogOpen(true)} data-testid="survey-upload-link-remint">
                  {t('surveyUploads.link.remint')}
                </Button>
                <Popconfirm title={t('surveyUploads.link.revokeConfirm')} onConfirm={() => void withdraw()}>
                  <Button size="small" danger loading={revoke.isPending} data-testid="survey-upload-link-revoke">
                    {t('surveyUploads.link.revoke')}
                  </Button>
                </Popconfirm>
              </>
            )}
          </Flex>
        </Flex>
      ) : (
        <Flex vertical gap={8}>
          <Typography.Text type="secondary" data-testid="survey-upload-no-link">
            {refusal ? t(`surveyUploads.link.refusal.${refusal}`) : t('surveyUploads.link.none')}
          </Typography.Text>
          {canWrite && refusal !== 'installation-off' && refusal !== 'no-public-page' && (
            <Flex>
              <Button size="small" onClick={() => setDialogOpen(true)} data-testid="survey-upload-link-make">
                {t('surveyUploads.link.make')}
              </Button>
            </Flex>
          )}
        </Flex>
      )}
      {dialog}
    </Card>
  );
}

/**
 * The other versions of this survey, newest first with this one marked, so a person who followed
 * a link to an older upload can see that a newer one exists and reach it. Drawn only when the
 * survey has more than one version.
 */
function VersionsCard({ upload }: { upload: SurveyUpload }) {
  const { t, i18n } = useTranslation();
  const { data: groups } = useCaveSurveys(upload.cave.id);
  const versions = groups?.find((g) => g.id === upload.caveSurvey.id)?.versions ?? [];
  if (versions.length < 2) {
    return null;
  }
  const newest = versions[0]!;
  return (
    <Card size="small" title={t('surveyUploads.page.versionsTitle')} data-testid="survey-upload-versions">
      {newest.id !== upload.id && (
        <Alert
          type="info"
          showIcon
          style={{ marginBottom: 8 }}
          data-testid="survey-upload-newer"
          title={t('surveyUploads.page.newerExists')}
        />
      )}
      <Flex vertical gap={4}>
        {versions.map((v) => (
          <Flex key={v.id} gap={8} align="center">
            {v.id === upload.id ? (
              <Typography.Text strong>{new Date(v.version).toLocaleString(i18n.language)}</Typography.Text>
            ) : (
              <Link to={v.statusPageUrl}>{new Date(v.version).toLocaleString(i18n.language)}</Link>
            )}
            <Tag>{t(`surveyUploads.status.${v.status}`)}</Tag>
            {v.id === upload.id && <Typography.Text type="secondary">{t('surveyUploads.page.thisVersion')}</Typography.Text>}
          </Flex>
        ))}
      </Flex>
    </Card>
  );
}
