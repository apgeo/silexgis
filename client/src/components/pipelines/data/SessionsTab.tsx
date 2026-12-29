// SPDX-License-Identifier: AGPL-3.0-or-later
import { App, Empty, Flex, Modal, Segmented, Space, Spin, Table, Typography } from 'antd';
import Button from '../../Button.tsx';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useCreateDoor } from '../../../api/hooks.ts';
import {
  useActOnPipelineDataSession,
  usePipelineDataSessions,
  usePipelineDataSessionTrips,
  type EvidenceFilter,
  type SessionAct,
  type SurveySession,
} from '../../../api/hooks/pipelineData.ts';
import { pipelineDataRequestErrorText } from '../pipelineDataProblems.ts';
import NewTripFromSession from './NewTripFromSession.tsx';
import { EVIDENCE_FILTERS } from './pipelineDataValues.ts';

/**
 * The sessions of a repository's survey, for a person to bind each to the trip it was surveyed on.
 * Only a trip that already lists the cave can be chosen: binding names the cave on the trip as
 * surveyed, and adding a cave to a trip is an edit of the trip, made where trips are edited. For a
 * session with no trip yet, the ordinary form for a new one opens filled in from it.
 */
export default function SessionsTab({ projectId, canBind }: { projectId: string; canBind: boolean }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const [filter, setFilter] = useState<EvidenceFilter | 'all'>('open');
  const [page, setPage] = useState(1);
  const [finding, setFinding] = useState<SurveySession | null>(null);
  const [creating, setCreating] = useState<SurveySession | null>(null);
  const mayRecordTrips = useCreateDoor('tripLogs').canCreate;
  const { data, isLoading } = usePipelineDataSessions(projectId, filter === 'all' ? undefined : filter, page);
  const act = useActOnPipelineDataSession(projectId);

  /** Sends one act; a refusal is said in place and answered as false. */
  const run = (session: SurveySession, body: SessionAct) =>
    act.mutateAsync({ sessionId: session.id, act: body }).then(
      () => true,
      (error: unknown) => {
        void message.error(pipelineDataRequestErrorText(error, t));
        return false;
      },
    );

  return (
    <div data-testid="pipeline-data-sessions">
      <Segmented
        value={filter}
        onChange={(value) => {
          setFilter(value as EvidenceFilter | 'all');
          setPage(1);
        }}
        options={EVIDENCE_FILTERS.map((value) => ({ value, label: t(`pipelineData.filter.${value}`) }))}
      />
      <Table<SurveySession>
        size="small"
        rowKey="id"
        loading={isLoading}
        dataSource={data?.items ?? []}
        pagination={{ current: page, pageSize: data?.pageSize ?? 50, total: data?.totalItems ?? 0, onChange: setPage }}
        columns={[
          { key: 'date', title: t('pipelineData.sessions.date'), render: (_, row) => row.topoDate ?? t('pipelineData.sessions.undated') },
          {
            key: 'survey',
            title: t('pipelineData.sessions.survey'),
            render: (_, row) => (
              <Space orientation="vertical" size={0}>
                <span>{row.surveyTitle ?? (row.surveyPath || t('pipelineData.sessions.wholeProject'))}</span>
                {row.title && <Typography.Text type="secondary">{row.title}</Typography.Text>}
                {!row.present && <Typography.Text type="secondary">{t('pipelineData.gone')}</Typography.Text>}
              </Space>
            ),
          },
          {
            key: 'length',
            title: t('pipelineData.sessions.length'),
            render: (_, row) => (row.lengthM == null ? '' : t('pipelineData.sessions.metres', { value: Number(row.lengthM).toFixed(1) })),
          },
          {
            key: 'team',
            title: t('pipelineData.sessions.team'),
            render: (_, row) => row.team.map((member) => member.bound?.label ?? member.text).join(', '),
          },
          {
            key: 'trip',
            title: t('pipelineData.sessions.trip'),
            render: (_, row) =>
              row.trip ? (
                <span>{row.trip.title}</span>
              ) : row.tripHidden ? (
                <Typography.Text type="secondary">{t('pipelineData.sessions.tripHidden')}</Typography.Text>
              ) : null,
          },
          {
            key: 'acts',
            title: '',
            render: (_, row) =>
              !canBind ? null : row.state === 'open' ? (
                <Space wrap>
                  <Button size="small" onClick={() => setFinding(row)}>
                    {t('pipelineData.sessions.find')}
                  </Button>
                  <Button
                    size="small"
                    disabled={!mayRecordTrips}
                    title={mayRecordTrips ? undefined : t('pipelineData.newTrip.notAllowed')}
                    onClick={() => setCreating(row)}
                  >
                    {t('pipelineData.newTrip.button')}
                  </Button>
                  <Button size="small" onClick={() => void run(row, { action: 'ignore' })}>
                    {t('pipelineData.sessions.ignore')}
                  </Button>
                </Space>
              ) : row.state === 'bound' ? (
                <Button size="small" onClick={() => void run(row, { action: 'unbind' })}>
                  {t('pipelineData.sessions.unbind')}
                </Button>
              ) : (
                <Button size="small" onClick={() => void run(row, { action: 'reopen' })}>
                  {t('pipelineData.reopen')}
                </Button>
              ),
          },
        ]}
      />
      {creating && <NewTripFromSession projectId={projectId} session={creating} onClose={() => setCreating(null)} />}
      {finding && (
        <FindTripDialog
          projectId={projectId}
          session={finding}
          onClose={() => setFinding(null)}
          onBind={(tripLogId) => run(finding, { action: 'bind', tripLogId }).then((done) => done && setFinding(null))}
        />
      )}
    </div>
  );
}

function FindTripDialog({
  projectId,
  session,
  onClose,
  onBind,
}: {
  projectId: string;
  session: SurveySession;
  onClose: () => void;
  onBind: (tripLogId: string) => Promise<unknown>;
}) {
  const { t } = useTranslation();
  const { data, isLoading } = usePipelineDataSessionTrips(projectId, session.id);
  return (
    <Modal open title={t('pipelineData.sessions.findTitle')} footer={null} onCancel={onClose}>
      <Typography.Paragraph type="secondary">{t('pipelineData.sessions.findHelp')}</Typography.Paragraph>
      {isLoading ? (
        <Spin />
      ) : (data ?? []).length === 0 ? (
        <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('pipelineData.sessions.noTrips')} />
      ) : (
        <Flex vertical gap="middle" role="list" aria-label={t('pipelineData.sessions.findTitle')}>
          {(data ?? []).map((trip) => (
            <Flex key={trip.tripLogId} role="listitem" justify="space-between" align="center" gap="small">
              <Space orientation="vertical" size={0}>
                <Typography.Text strong>{trip.title}</Typography.Text>
                <Typography.Text type="secondary">
                  {t('pipelineData.sessions.tripLine', {
                    date: trip.dateEnd && trip.dateEnd !== trip.date ? `${trip.date} – ${trip.dateEnd}` : trip.date,
                    count: trip.peopleInCommon,
                  })}
                </Typography.Text>
              </Space>
              <Button size="small" onClick={() => void onBind(trip.tripLogId)}>
                {t('pipelineData.sessions.bind')}
              </Button>
            </Flex>
          ))}
        </Flex>
      )}
    </Modal>
  );
}
