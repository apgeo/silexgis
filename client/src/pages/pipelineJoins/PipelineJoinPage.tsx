// SPDX-License-Identifier: AGPL-3.0-or-later
import { useCallback, useState } from 'react';
import { Alert, App, Breadcrumb, Card, Descriptions, Flex, Popconfirm, Select, Skeleton, Spin, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { ApiError } from '../../api/client.ts';
import {
  useCaveSummary,
  useDeletePipelineJoin,
  usePipelineJoin,
  useRefreshPipelineJoin,
  type JoinSide,
  type PipelineJoin,
} from '../../api/hooks.ts';
import Button from '../../components/Button.tsx';
import PageHeader from '../../components/PageHeader.tsx';
import FullForm from '../../components/pipelines/joins/FullForm.tsx';
import JoinChanges from '../../components/pipelines/joins/JoinChanges.tsx';
import JoinDownload from '../../components/pipelines/joins/JoinDownload.tsx';
import JoinFindings from '../../components/pipelines/joins/JoinFindings.tsx';
import JoinTrial from '../../components/pipelines/joins/JoinTrial.tsx';
import JoinModels from '../../components/pipelines/joins/JoinModels.tsx';
import SimpleTieForm from '../../components/pipelines/joins/SimpleTieForm.tsx';
import { isSendable } from '../../components/pipelines/joins/joinForm.ts';
import { fitsSimple, tieFor, tiedStations, withStation } from '../../components/pipelines/joins/joinRequest.ts';
import { GIVEN_UP_CODE, REPOSITORY_CHANGED_CODE, isRepositoryChanged, joinFailureText, joinRefusalText, joinRequestErrorText } from '../../components/pipelines/joins/joinTexts.ts';
import { useJoinDraft } from '../../components/pipelines/joins/useJoinDraft.ts';
import { MODELS_ID, useJoinModels, type JoinModel } from '../../components/pipelines/joins/useJoinModels.ts';
import { useNow } from '../../hooks/useNow.ts';

/** How often the page looks whether the branch may be read again, in milliseconds. */
const REFRESH_TICK_MS = 5000;

/**
 * Joining a new survey to a repository's Therion project: choose the station the two share, see
 * what would change, try it with one build, compare, take the files. It lives for days and is the
 * person's own; nothing on it writes to the repository.
 *
 * A join that is somebody else's, one that expired and one whose project the person may no longer
 * change are all answered as if they had never been, and the page cannot tell them apart either.
 */
export default function PipelineJoinPage() {
  const { t } = useTranslation();
  const { joinId } = useParams<{ joinId: string }>();
  const { data: join, isPending, error, refetch } = usePipelineJoin(joinId);
  const missing = error instanceof ApiError && error.status === 404;

  return (
    <div style={{ padding: 24, maxWidth: 1100 }}>
      {missing || (error && !join) ? (
        <Alert
          type={missing ? 'warning' : 'error'}
          showIcon
          title={t(missing ? 'pipelineJoin.notFound' : 'pipelineJoin.loadFailed')}
          action={missing ? undefined : <Button onClick={() => void refetch()}>{t('common.retry')}</Button>}
          data-testid="join-unavailable"
        />
      ) : isPending || !join ? (
        <Skeleton active paragraph={{ rows: 6 }} />
      ) : (
        <JoinBody key={join.id} join={join} />
      )}
    </div>
  );
}

function JoinBody({ join }: { join: PipelineJoin }) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const navigate = useNavigate();
  const { data: cave } = useCaveSummary(join.caveId);
  const remove = useDeletePipelineJoin(join);
  const refresh = useRefreshPipelineJoin(join.id);
  const draft = useJoinDraft(join, isSendable);
  const now = useNow(REFRESH_TICK_MS);
  const models = useJoinModels();
  // A text to look for in one of the station fields, from a station of the model the list alone can settle.
  const [proposals, setProposals] = useState<Partial<Record<JoinSide, { text: string }>>>({});

  const reading = join.reading;
  const preparing = join.state === 'preparing';
  const checking = join.state === 'checking' || draft.saving;
  // What stands below is of the last check. While a change is not at the server or is not checked
  // yet, it is about something else than what the form shows.
  const stale = draft.unsent || checking || !join.checkCurrent;
  // The project has several main surveys and no place is chosen: files can be made, but nobody chose
  // where they read the survey from.
  const placeMissing = join.check?.findings.some((finding) => finding.level === 'simpleStops') === true;
  // The link names another repository or branch than the one read, and any request may be refused for it:
  // it is said once, in one place, with the button that puts it right.
  const [refusedAt, setRefusedAt] = useState<string | null>(null);
  const noteRepositoryChanged = useCallback(() => setRefusedAt(join.refreshAfter), [join.refreshAfter]);
  const repositoryChanged =
    refusedAt === join.refreshAfter || join.cannotTryCode === REPOSITORY_CHANGED_CODE || isRepositoryChanged(draft.error);
  const held = stale || placeMissing || repositoryChanged;
  // A check of the very request that was checked before is made only because the cave was protected since:
  // every change and every reading makes a new revision. It is said until something is changed.
  const [checkedAnew, setCheckedAnew] = useState<number | null>(null);
  if (join.state === 'checking' && join.checkCurrent && checkedAnew !== join.revision) {
    setCheckedAnew(join.revision);
  }
  const givenUp = join.state === 'failed' && join.errorCode === GIVEN_UP_CODE;
  const refreshAfter = new Date(join.refreshAfter);
  const mayRefresh = refreshAfter.getTime() <= now && !preparing;

  const readAgain = async (targetId?: string) => {
    try {
      await refresh.mutateAsync(targetId);
    } catch (error) {
      message.error(joinRequestErrorText(error, t));
    }
  };

  const discard = async () => {
    try {
      await remove.mutateAsync();
      message.success(t('pipelineJoin.removed'));
      void navigate(`/caves/${join.caveId}#repositories`);
    } catch (error) {
      message.error(joinRequestErrorText(error, t));
    }
  };

  const [askedFull, setAskedFull] = useState(false);
  // Which tie of the full form a station pressed in the model goes into.
  const [atHand, setAtHand] = useState(0);

  const showStation = (model: JoinModel, name?: string) => {
    models.show(model, name);
    document.getElementById(MODELS_ID)?.scrollIntoView({ block: 'nearest' });
  };

  // Both forms edit the one request. What the short one cannot show opens in the full one.
  const shortEnough = fitsSimple(draft.request);
  if (!shortEnough && !askedFull) {
    // Stays open once open: taking back what the short one cannot show must not close it under the person's hands.
    setAskedFull(true);
  }
  const full = askedFull || !shortEnough;
  const stations = {
    join,
    proposals,
    onChosen: models.follow,
    extra: (side: JoinSide, name: string) => (
      <div>
        <Button size="small" onClick={() => showStation(side, name)} data-testid={`join-show-${side}`}>
          {t('pipelineJoin.show3dStation', { name })}
        </Button>
      </div>
    ),
  };

  const refreshButton = (label: string) => (
    <Flex vertical gap={4}>
      <Button size="small" loading={refresh.isPending} disabled={!mayRefresh} onClick={() => void readAgain()} data-testid="join-refresh">
        {label}
      </Button>
      {!mayRefresh && !preparing && (
        <Typography.Text type="secondary" data-testid="join-refresh-after">
          {t('pipelineJoin.refreshAfter', { time: refreshAfter.toLocaleTimeString(i18n.language) })}
        </Typography.Text>
      )}
    </Flex>
  );

  return (
    <>
      <Breadcrumb
        style={{ marginBottom: 8 }}
        items={[
          { title: <Link to="/caves">{t('caves.title')}</Link> },
          { title: <Link to={`/caves/${join.caveId}#repositories`}>{cave?.name ?? '…'}</Link> },
          { title: t('pipelineJoin.surveyInProject', { survey: join.uploadTitle, project: join.projectName }) },
        ]}
      />
      <PageHeader
        title={t('pipelineJoin.title')}
        destructive={
          <Popconfirm title={t('pipelineJoin.removeConfirm')} okText={t('pipelineJoin.remove')} onConfirm={() => void discard()}>
            <Button danger loading={remove.isPending} data-testid="join-remove">
              {t('pipelineJoin.remove')}
            </Button>
          </Popconfirm>
        }
      />
      <Typography.Paragraph type="secondary">{t('pipelineJoin.explain')}</Typography.Paragraph>

      <Flex vertical gap={16}>
        <Card size="small" data-testid="join-about">
          <Descriptions size="small" column={1}>
            <Descriptions.Item label={t('pipelineJoin.surveyLabel')}>{join.uploadTitle}</Descriptions.Item>
            <Descriptions.Item label={t('pipelineJoin.projectTitle')}>{join.projectName}</Descriptions.Item>
            <Descriptions.Item label={t('pipelineJoin.branch')}>{join.branch}</Descriptions.Item>
            {join.commit && (
              <Descriptions.Item label={t('pipelineJoin.commit')}>
                <Typography.Text code data-testid="join-commit">
                  {join.commit.slice(0, 12)}
                </Typography.Text>
              </Descriptions.Item>
            )}
            {reading && reading.targets.length > 1 && (
              <Descriptions.Item label={t('pipelineJoin.target')}>
                <Flex vertical gap={4}>
                  <Select
                    aria-label={t('pipelineJoin.target')}
                    value={reading.target ?? undefined}
                    disabled={!mayRefresh || refresh.isPending || givenUp}
                    onChange={(target: string) => void readAgain(target)}
                    options={reading.targets.map((target) => ({ value: target.id, label: `${target.id} (${target.thconfig})` }))}
                    popupMatchSelectWidth={false}
                    data-testid="join-target"
                  />
                  <Typography.Text type="secondary">{t('pipelineJoin.targetHint')}</Typography.Text>
                </Flex>
              </Descriptions.Item>
            )}
            <Descriptions.Item label={t('pipelineJoin.keptUntil')}>
              <span>
                {new Date(join.expiresAt).toLocaleDateString(i18n.language)}{' '}
                <Typography.Text type="secondary">{t('pipelineJoin.keptUntilHint')}</Typography.Text>
              </span>
            </Descriptions.Item>
          </Descriptions>
        </Card>

        {preparing && (
          <Alert
            type="info"
            showIcon
            icon={<Spin size="small" />}
            title={t('pipelineJoin.preparing')}
            description={t('pipelineJoin.preparingHint')}
            role="status"
            data-testid="join-preparing"
          />
        )}
        {join.state === 'failed' && (
          <Alert
            type="error"
            showIcon
            title={t('pipelineJoin.failed')}
            description={joinFailureText(join.errorCode ?? '', t)}
            action={givenUp ? undefined : refreshButton(t('pipelineJoin.prepareAgain'))}
            data-testid="join-failed"
          />
        )}
        {repositoryChanged && !preparing && join.state !== 'failed' && (
          <Alert
            type="warning"
            showIcon
            title={joinRefusalText(REPOSITORY_CHANGED_CODE, t)}
            action={refreshButton(t('pipelineJoin.prepareAgain'))}
            data-testid="join-repository-changed"
          />
        )}
        {join.moved && !repositoryChanged && !preparing && join.state !== 'failed' && (
          <Alert
            type="warning"
            showIcon
            title={t('pipelineJoin.moved')}
            action={refreshButton(t('pipelineJoin.refresh'))}
            data-testid="join-moved"
          />
        )}
        {checkedAnew === join.revision && !preparing && join.state !== 'failed' && (
          <Alert type="info" showIcon title={t('pipelineJoin.protectedSince')} role="status" data-testid="join-protected-since" />
        )}
        {draft.changedElsewhere && <Alert type="warning" showIcon title={t('pipelineJoin.changedElsewhere')} data-testid="join-changed-elsewhere" />}

        {reading && !preparing && !givenUp && (
          <>
            <Card
              size="small"
              title={t('pipelineJoin.stationsTitle')}
              extra={
                <Typography.Text type="secondary" role="status" data-testid="join-progress">
                  {draft.saving ? t('pipelineJoin.saving') : join.state === 'checking' ? t('pipelineJoin.checking') : ''}
                </Typography.Text>
              }
            >
              <Flex vertical gap={12}>
                {full ? (
                  <FullForm {...stations} draft={draft} atHand={atHand} onAtHand={setAtHand} />
                ) : (
                  <SimpleTieForm {...stations} draft={draft} />
                )}
                <Flex gap={8} align="center" wrap>
                  <Button size="small" disabled={full && !shortEnough} onClick={() => setAskedFull(!full)} data-testid="join-more-options">
                    {t(full ? 'pipelineJoin.fewerOptions' : 'pipelineJoin.moreOptions')}
                  </Button>
                  {full && !shortEnough && <Typography.Text type="secondary">{t('pipelineJoin.fewerOptionsOff')}</Typography.Text>}
                </Flex>
                {draft.error !== null && (
                  <Alert
                    type="error"
                    showIcon
                    title={t('pipelineJoin.saveFailed')}
                    description={joinRequestErrorText(draft.error, t)}
                    data-testid="join-save-failed"
                  />
                )}
              </Flex>
            </Card>
            <JoinModels
              join={join}
              request={draft.request}
              view={models}
              onUse={(side, name) => draft.edit(withStation(draft.request, tieFor(draft.request, full ? atHand : 0, side), side, name))}
              onSearch={(side, text) => setProposals({ [side]: { text } })}
            />
            <JoinFindings join={join} stale={stale && join.check !== null} />
            <JoinChanges join={join} stale={stale} onRepositoryChanged={noteRepositoryChanged} />
            <JoinTrial
              join={join}
              held={held}
              onRepositoryChanged={noteRepositoryChanged}
              model={
                join.trial?.modelArtefactId ? (
                  <div>
                    <Button onClick={() => showStation('joined', tiedStations(draft.request, 'project')[0])} data-testid="join-show-joined">
                      {t('pipelineJoin.showJoined')}
                    </Button>
                  </div>
                ) : undefined
              }
            />
            <JoinDownload join={join} held={held} onRepositoryChanged={noteRepositoryChanged} />
          </>
        )}
      </Flex>
    </>
  );
}
