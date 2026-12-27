// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Alert, App, Flex, Popconfirm, Skeleton, Table, Tag, Typography, type ButtonProps } from 'antd';
import { BuildOutlined } from '@ant-design/icons';
import { useTranslation } from 'react-i18next';
import { hasAccessAction, useCapabilities, useMe } from '../../api/hooks.ts';
import {
  usePipelineWorkerActions,
  usePipelineWorkers,
  type PipelineWorker,
  type PipelineWorkerPerson,
  type PipelineWorkerToken,
} from '../../api/hooks/pipelineWorkers.ts';
import Button from '../../components/Button.tsx';
import ReadFailedAlert from '../../components/ReadFailedAlert.tsx';
import HiddenTitle from '../../components/a11y/HiddenTitle.tsx';
import {
  capabilityText,
  notOfferedReasons,
  openings,
  reasonText,
  WORKER_STATE_COLOURS,
  workerRefusalText,
  workerState,
} from '../../components/pipelines/admin/pipelineWorkerWords.ts';
import { EditWorkerDrawer, IssueWorkerDialog } from '../../components/pipelines/admin/WorkerForm.tsx';
import WithdrawWorkerDialog from '../../components/pipelines/admin/WithdrawWorkerDialog.tsx';
import WorkerTokenDialog from '../../components/pipelines/admin/WorkerTokenDialog.tsx';
import { useIsFullAdmin } from '../../components/reslinks/permissions.ts';
import { labelledCells, STACKED_TABLE_CLASS } from '../../components/table/stackedOnPhone.ts';
import { useIsMobile } from '../../hooks/useIsMobile.ts';

/** The setting of the server that lets builds go to workers at all. */
const SWITCH_SETTING = 'SILEXGIS__Pipeline__Workers__Enabled=true';

/**
 * The build workers: machines that compile linked repositories for this server. Issuing one makes its
 * token, shown once; a worker is sent what the person who answers for it could download, and builds of
 * protected caves only when it is let have them. Nothing here starts anything on a machine: a worker
 * calls in.
 *
 * Read by whoever may read the settings; changed by whoever may change them, and of those only a full
 * administrator gives a machine more than its administrator could open themselves. The server says of
 * each worker whether the caller may change it; what they may not is shown and is off, with the reason
 * beside it. Switching a worker off and withdrawing it only take trust away, and are never off.
 */
export default function PipelineWorkersPage() {
  const { t } = useTranslation();
  const { data: capabilities } = useCapabilities();
  if (!capabilities) {
    return null;
  }
  if (!hasAccessAction(capabilities.domains.settings, 'read')) {
    return <Alert type="error" showIcon title={t('admin.forbidden')} style={{ margin: 16 }} />;
  }
  return <Workers canWrite={hasAccessAction(capabilities.domains.settings, 'write')} />;
}

/** The offer of a new token stands above the list, which may be scrolled past it when a change makes it. */
function bringIntoView(offer: HTMLElement | null) {
  offer?.scrollIntoView?.({ block: 'nearest' });
}

function Workers({ canWrite }: { canWrite: boolean }) {
  const { t } = useTranslation();
  const { message, modal } = App.useApp();
  const phone = useIsMobile();
  const isFullAdmin = useIsFullAdmin();
  const { data: me } = useMe();
  const workers = usePipelineWorkers(true);
  const { issue, renew, change, withdraw } = usePipelineWorkerActions();
  const [issuing, setIssuing] = useState(false);
  const [editing, setEditing] = useState<PipelineWorker | null>(null);
  const [withdrawing, setWithdrawing] = useState<PipelineWorker | null>(null);
  const [handedOut, setHandedOut] = useState<{ token: PipelineWorkerToken; renewed: boolean } | null>(null);
  // Each worker as it was before a change here opened more to it, for as long as its token is the
  // one handed out before that change.
  const [before, setBefore] = useState<Record<string, PipelineWorker>>({});

  const failed = (error: unknown) => void message.error(workerRefusalText(error, t));

  const forgetToken = () => {
    setHandedOut(null);
    issue.reset();
    renew.reset();
  };

  const save = async (worker: PipelineWorker, body: Parameters<typeof change.mutateAsync>[0]['body']) => {
    if (Object.keys(body).length === 0) {
      setEditing(null);
      return;
    }
    try {
      const now = await change.mutateAsync({ id: worker.id, body });
      setEditing(null);
      message.success(t('pipelineWorkers.saved'));
      if (openings(worker, now).length > 0) {
        setBefore((held) => (held[worker.id]?.tokenSetAt === worker.tokenSetAt ? held : { ...held, [worker.id]: worker }));
      }
    } catch (error) {
      failed(error);
    }
  };

  const askNewToken = (worker: PipelineWorker) =>
    void modal.confirm({
      title: t('pipelineWorkers.newToken.title', { name: worker.name }),
      content: t('pipelineWorkers.newToken.explanation'),
      okText: t('pipelineWorkers.newToken.ok'),
      cancelText: t('common.cancel'),
      onOk: async () => {
        try {
          setHandedOut({ token: await renew.mutateAsync(worker.id), renewed: true });
        } catch (error) {
          failed(error);
        }
      },
    });

  const keepToken = (worker: PipelineWorker) =>
    setBefore((held) => Object.fromEntries(Object.entries(held).filter(([id]) => id !== worker.id)));

  if (workers.isPending) {
    return <Skeleton active paragraph={{ rows: 6 }} style={{ padding: 16 }} />;
  }
  if (workers.isError) {
    return (
      <ReadFailedAlert
        isError
        error={workers.error}
        held={false}
        onRetry={() => void workers.refetch()}
        title={t('pipelineWorkers.loadFailed')}
      />
    );
  }

  // On a phone each row is a card as wide as the page, and a column's width would narrow the card.
  const wide = (width: number) => (phone ? undefined : width);
  const list = workers.data;
  // Read off the rows as they are now: a permission taken back, or a token replaced, ends the offer.
  const openedMore = list.workers.flatMap((worker) => {
    const was = before[worker.id];
    const more = was && !worker.revokedAt && worker.mayEdit && was.tokenSetAt === worker.tokenSetAt ? openings(was, worker) : [];
    return more.length > 0 ? [{ worker, more }] : [];
  });

  return (
    <Flex vertical gap={16} style={{ padding: 16 }} data-testid="pipeline-workers-page">
      <Typography.Title level={1} className="page-title-4" style={{ margin: 0 }}>
        <BuildOutlined /> {t('pipelineWorkers.title')}
      </Typography.Title>
      <Typography.Paragraph type="secondary" style={{ margin: 0, maxWidth: 900 }}>
        {t('pipelineWorkers.intro')} {t(`pipelineWorkers.prefer.${list.prefer}`)}
      </Typography.Paragraph>
      {!list.enabled && (
        <Alert
          type="info"
          showIcon
          title={t('pipelineWorkers.off')}
          description={
            <>
              {t('pipelineWorkers.offHow')} <Typography.Text code>{SWITCH_SETTING}</Typography.Text>
            </>
          }
          data-testid="pipeline-workers-off"
        />
      )}
      <Alert type="info" showIcon title={t('pipelineWorkers.whatIsSent')} data-testid="pipeline-workers-what-is-sent" />
      {openedMore.map(({ worker, more }) => (
        <div key={worker.id} ref={bringIntoView}>
          <Alert
            type="warning"
            showIcon
            title={t('pipelineWorkers.opened.title', { name: worker.name })}
            description={
              <Flex vertical gap={8}>
                <ul style={{ margin: 0, paddingInlineStart: 18 }}>
                  {more.map((opening) => (
                    <li key={opening}>{t(`pipelineWorkers.opened.what.${opening}`)}</li>
                  ))}
                </ul>
                <span>{t('pipelineWorkers.opened.offer')}</span>
                <Flex gap={8} wrap>
                  <Button size="small" type="primary" onClick={() => askNewToken(worker)} data-testid={`pipeline-worker-opened-renew-${worker.name}`}>
                    {t('pipelineWorkers.newToken.action')}
                  </Button>
                  <Button size="small" onClick={() => keepToken(worker)} data-testid={`pipeline-worker-opened-keep-${worker.name}`}>
                    {t('pipelineWorkers.opened.keep')}
                  </Button>
                </Flex>
              </Flex>
            }
            data-testid={`pipeline-worker-opened-${worker.name}`}
          />
        </div>
      ))}
      {canWrite && me && (
        <div>
          <Button type="primary" onClick={() => setIssuing(true)} data-testid="pipeline-worker-issue">
            {t('pipelineWorkers.issueAction')}
          </Button>
        </div>
      )}
      <Table<PipelineWorker>
        rowKey="id"
        size="small"
        pagination={false}
        className={phone ? STACKED_TABLE_CLASS : undefined}
        // The words wrap, so that what can be done to a worker is in reach beside them on a desktop.
        scroll={phone ? undefined : { x: 1100 }}
        onRow={() => ({ style: { verticalAlign: 'top' } })}
        dataSource={list.workers}
        locale={{ emptyText: t('pipelineWorkers.empty') }}
        data-testid="pipeline-workers-table"
        columns={labelledCells<PipelineWorker>([
          { key: 'machine', width: wide(210), title: t('pipelineWorkers.columns.machine'), render: (_, worker) => <Machine worker={worker} /> },
          { key: 'state', width: wide(190), title: t('pipelineWorkers.columns.state'), render: (_, worker) => <State worker={worker} /> },
          { key: 'operator', width: wide(160), title: t('pipelineWorkers.columns.operator'), render: (_, worker) => <Operator worker={worker} /> },
          { key: 'trust', width: wide(240), title: t('pipelineWorkers.columns.trust'), render: (_, worker) => <Trust worker={worker} /> },
          { key: 'notOffered', width: wide(280), title: t('pipelineWorkers.columns.notOffered'), render: (_, worker) => <NotOffered worker={worker} /> },
          ...(canWrite
            ? [
                {
                  key: 'actions',
                  width: wide(230),
                  title: <HiddenTitle>{t('pipelineWorkers.columns.actions')}</HiddenTitle>,
                  render: (_: unknown, worker: PipelineWorker) =>
                    worker.revokedAt ? (
                      // Withdrawn without it, its results still stand in for later builds: the second thought.
                      !worker.reuseStoppedAt && (
                        <Popconfirm
                          title={t('pipelineWorkers.stopReuse.confirm', { name: worker.name })}
                          description={<div style={{ maxWidth: 320 }}>{t('pipelineWorkers.stopReuse.explanation')}</div>}
                          okText={t('pipelineWorkers.stopReuse.ok')}
                          okButtonProps={{ danger: true, 'data-testid': 'pipeline-worker-stop-reuse-confirm' } as ButtonProps}
                          cancelText={t('common.cancel')}
                          onConfirm={() =>
                            withdraw
                              .mutateAsync({ id: worker.id, stopReuse: true })
                              .then(() => void message.success(t('pipelineWorkers.stopReuse.done')))
                              .catch(failed)
                          }
                        >
                          <Button size="small" danger data-testid={`pipeline-worker-stop-reuse-${worker.name}`}>
                            {t('pipelineWorkers.stopReuse.action')}
                          </Button>
                        </Popconfirm>
                      )
                    ) : (
                      <Flex vertical gap={4} style={{ maxWidth: 260 }}>
                        <Flex gap={4} wrap>
                          <Button
                            size="small"
                            disabled={!worker.mayEdit}
                            onClick={() => setEditing(worker)}
                            data-testid={`pipeline-worker-edit-${worker.name}`}
                          >
                            {t('pipelineWorkers.edit')}
                          </Button>
                          <Button
                            size="small"
                            disabled={!worker.mayEdit}
                            onClick={() => askNewToken(worker)}
                            data-testid={`pipeline-worker-renew-${worker.name}`}
                          >
                            {t('pipelineWorkers.newToken.action')}
                          </Button>
                          {worker.enabled ? (
                            <Popconfirm
                              title={t('pipelineWorkers.switchOffConfirm', { name: worker.name })}
                              description={worker.mayEdit ? undefined : t('pipelineWorkers.switchOffForGood')}
                              okText={t('pipelineWorkers.switchOff')}
                              okButtonProps={{ 'data-testid': 'pipeline-worker-off-confirm' } as ButtonProps}
                              cancelText={t('common.cancel')}
                              onConfirm={() => void save(worker, { enabled: false })}
                            >
                              <Button size="small" data-testid={`pipeline-worker-off-${worker.name}`}>
                                {t('pipelineWorkers.switchOff')}
                              </Button>
                            </Popconfirm>
                          ) : (
                            <Button
                              size="small"
                              disabled={!worker.mayEdit}
                              onClick={() => void save(worker, { enabled: true })}
                              data-testid={`pipeline-worker-on-${worker.name}`}
                            >
                              {t('pipelineWorkers.switchOn')}
                            </Button>
                          )}
                          <Button size="small" danger onClick={() => setWithdrawing(worker)} data-testid={`pipeline-worker-withdraw-${worker.name}`}>
                            {t('pipelineWorkers.withdraw.action')}
                          </Button>
                        </Flex>
                        {!worker.mayEdit && (
                          <Typography.Text type="secondary" data-testid={`pipeline-worker-why-not-${worker.name}`}>
                            {worker.exactLocations ? t('pipelineWorkers.mayNotEdit.protected') : t('pipelineWorkers.mayNotEdit.operator')}
                          </Typography.Text>
                        )}
                      </Flex>
                    ),
                },
              ]
            : []),
        ])}
      />
      {issuing && me && (
        <IssueWorkerDialog
          known={list.capabilities}
          me={{ id: me.id, label: me.displayName ?? me.userName }}
          isFullAdmin={isFullAdmin}
          saving={issue.isPending}
          onClose={() => setIssuing(false)}
          onIssue={(body) =>
            void issue
              .mutateAsync(body)
              .then((token) => {
                setIssuing(false);
                setHandedOut({ token, renewed: false });
              })
              .catch(failed)
          }
        />
      )}
      {editing && (
        <EditWorkerDrawer
          worker={editing}
          known={list.capabilities}
          isFullAdmin={isFullAdmin}
          saving={change.isPending}
          onClose={() => setEditing(null)}
          onChange={(body) => void save(editing, body)}
        />
      )}
      {withdrawing && (
        <WithdrawWorkerDialog
          name={withdrawing.name}
          withdrawing={withdraw.isPending}
          onClose={() => setWithdrawing(null)}
          onWithdraw={(stopReuse) =>
            void withdraw
              .mutateAsync({ id: withdrawing.id, stopReuse })
              .then(() => {
                setWithdrawing(null);
                message.success(t('pipelineWorkers.withdraw.done'));
              })
              .catch(failed)
          }
        />
      )}
      {/* Unmounted the moment it is closed: a dialog that animates out keeps its last content on the
          page until the animation ends, and the token is not to outlive the dialog. */}
      {handedOut && (
        <WorkerTokenDialog
          issued={handedOut.token}
          renewed={handedOut.renewed}
          serverUrl={window.location.origin}
          onClose={forgetToken}
        />
      )}
    </Flex>
  );
}

function useWhen() {
  const { i18n } = useTranslation();
  return (value: string) => new Date(value).toLocaleString(i18n.language);
}

/** Who did something and when, as one quiet line; an account that is gone is said to be. */
function ByWhom({ person, at }: { person: PipelineWorkerPerson | null | undefined; at: string | null | undefined }) {
  const { t } = useTranslation();
  const when = useWhen();
  return at ? (
    <Typography.Text type="secondary">
      {t('pipelineWorkers.by', { who: person?.displayName ?? t('pipelineWorkers.operator.gone'), when: when(at) })}
    </Typography.Text>
  ) : null;
}

function Machine({ worker }: { worker: PipelineWorker }) {
  const { t } = useTranslation();
  const tools = [...new Set(worker.reported?.steps.map((step) => step.toolVersion).filter(Boolean))];
  return (
    <Flex vertical gap={2} style={{ maxWidth: 260 }}>
      <Typography.Text strong>{worker.name}</Typography.Text>
      {(worker.software || tools.length > 0) && <span>{[worker.software, ...tools].filter(Boolean).join(' · ')}</span>}
      <span>
        {t('pipelineWorkers.tokenLabel')} <Typography.Text code>{worker.tokenPrefix}…</Typography.Text>
      </span>
      <ByWhom person={worker.tokenSetBy} at={worker.tokenSetAt} />
    </Flex>
  );
}

function State({ worker }: { worker: PipelineWorker }) {
  const { t } = useTranslation();
  const when = useWhen();
  const state = workerState(worker);
  return (
    <Flex vertical gap={2} align="start" data-testid={`pipeline-worker-state-${worker.name}`}>
      <Tag color={WORKER_STATE_COLOURS[state]}>{t(`pipelineWorkers.states.${state}`)}</Tag>
      {!worker.revokedAt && <span>{t('pipelineWorkers.holding', { holding: worker.holding, most: worker.maxConcurrent })}</span>}
      <Typography.Text type="secondary">
        {worker.lastSeenAt ? t('pipelineWorkers.lastSeen', { when: when(worker.lastSeenAt) }) : t('pipelineWorkers.neverSeen')}
      </Typography.Text>
    </Flex>
  );
}

function Operator({ worker }: { worker: PipelineWorker }) {
  const { t } = useTranslation();
  return (
    <Flex vertical gap={2} align="start" data-testid={`pipeline-worker-operator-${worker.name}`}>
      {worker.operator?.displayName && <span>{worker.operator.displayName}</span>}
      {!worker.operator ? (
        <Tag color="warning">{t('pipelineWorkers.operator.nobody')}</Tag>
      ) : !worker.operator.displayName ? (
        <Tag color="warning">{t('pipelineWorkers.operator.gone')}</Tag>
      ) : (
        !worker.operatorActive && <Tag color="warning">{t('pipelineWorkers.operator.cannotSignIn')}</Tag>
      )}
    </Flex>
  );
}

function Trust({ worker }: { worker: PipelineWorker }) {
  const { t } = useTranslation();
  if (worker.revokedAt) {
    // What it was trusted with is kept on its record and holds no more; the audit log says who gave it.
    return (
      <Typography.Text type="secondary" data-testid={`pipeline-worker-trust-${worker.name}`}>
        {t('pipelineWorkers.trustEnded')}
      </Typography.Text>
    );
  }
  return (
    <Flex vertical gap={6} style={{ maxWidth: 280 }} data-testid={`pipeline-worker-trust-${worker.name}`}>
      <span>{worker.capabilities.map((capability) => capabilityText(capability, t)).join(', ')}</span>
      <Flex vertical gap={2} align="start">
        <Tag color={worker.sandboxAttested ? 'green' : undefined}>
          {worker.sandboxAttested ? t('pipelineWorkers.sandbox.vouched') : t('pipelineWorkers.sandbox.notVouched')}
        </Tag>
        {worker.sandboxAttested && <ByWhom person={worker.sandboxAttestedBy} at={worker.sandboxAttestedAt} />}
        {worker.sandboxNote && <Typography.Text type="secondary">{worker.sandboxNote}</Typography.Text>}
      </Flex>
      <Flex vertical gap={2} align="start">
        <Tag color={worker.exactLocations ? 'gold' : undefined}>
          {worker.exactLocations ? t('pipelineWorkers.protected.on') : t('pipelineWorkers.protected.off')}
        </Tag>
        {worker.exactLocations && <ByWhom person={worker.exactLocationsSetBy} at={worker.exactLocationsSetAt} />}
      </Flex>
    </Flex>
  );
}

function NotOffered({ worker }: { worker: PipelineWorker }) {
  const { t } = useTranslation();
  const reasons = notOfferedReasons(worker);
  if (reasons.length === 0) {
    return '—';
  }
  return (
    <Flex vertical gap={4} style={{ maxWidth: 320, overflowWrap: 'anywhere' }} data-testid={`pipeline-worker-not-offered-${worker.name}`}>
      {reasons.map(({ reason, count }) => (
        <span key={reason}>
          {reasonText(reason, t)}
          {count !== null && <Typography.Text type="secondary"> {t('pipelineWorkers.buildsLeft', { n: count })}</Typography.Text>}
        </span>
      ))}
    </Flex>
  );
}
