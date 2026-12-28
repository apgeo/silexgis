// SPDX-License-Identifier: AGPL-3.0-or-later
import { App, Space, Tabs, Typography } from 'antd';
import Button from '../../Button.tsx';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useAllowPipelineData, usePipelineData, useReadPipelineDataAgain, type TargetData } from '../../../api/hooks/pipelineData.ts';
import { pipelineDataCodeText, pipelineDataRequestErrorText } from '../pipelineDataProblems.ts';
import PeopleTab from './PeopleTab.tsx';
import SessionsTab from './SessionsTab.tsx';
import StationsTab from './StationsTab.tsx';

/** Further tabs a caller adds beside the people, the sessions, the entrances and the leads. */
export interface DataPanelTab {
  key: string;
  label: string;
  children: ReactNode;
}

/**
 * A repository's survey data on its card: while the repository's file asks for the reading and
 * nobody allowed it, one sentence and Allow; once allowed, what the reading stands at, Read again,
 * and a tab per kind of evidence the survey gives for a person to bind.
 */
export default function PipelineDataPanel({
  projectId,
  canBind,
  extraTabs = [],
}: {
  projectId: string;
  /** The caller may change the link: allow the reading, read again, and bind. */
  canBind: boolean;
  extraTabs?: DataPanelTab[];
}) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const { data } = usePipelineData(projectId);
  const allow = useAllowPipelineData(projectId);
  const readAgain = useReadPipelineDataAgain(projectId);
  if (!data || data.targets.length === 0) {
    return null;
  }

  const asked = data.targets.filter((target) => target.asked && !target.allowed);
  const allowed = data.targets.filter((target) => target.allowed);
  return (
    <section data-testid="pipeline-data-panel" aria-label={t('pipelineData.panel.title')}>
      <Typography.Title level={5}>{t('pipelineData.panel.title')}</Typography.Title>
      {asked.map((target) => (
        <Space key={target.targetId} wrap data-testid={`pipeline-data-asked-${target.targetId}`}>
          <Typography.Text>{t('pipelineData.panel.asked', { target: target.targetId })}</Typography.Text>
          {canBind && (
            <Button
              size="small"
              loading={allow.isPending}
              onClick={() =>
                allow.mutate(target.targetId, { onError: (error) => void message.error(pipelineDataRequestErrorText(error, t)) })
              }
            >
              {t('pipelineData.panel.allow')}
            </Button>
          )}
        </Space>
      ))}
      {allowed.length > 0 && (
        <>
          {allowed.map((target) => (
            <div key={target.targetId}>
              <Typography.Text type={target.exportStatus === 'failed' ? 'danger' : 'secondary'} data-testid={`pipeline-data-state-${target.targetId}`}>
                {StateLine(target, t)}
              </Typography.Text>
              {target.exportStatus === 'ready' && target.mayIncludeOtherSurveys && (
                <div>
                  <Typography.Text type="secondary" data-testid={`pipeline-data-may-include-others-${target.targetId}`}>
                    {t('pipelineData.panel.mayIncludeOthers', { target: target.targetId })}
                  </Typography.Text>
                </div>
              )}
              {target.leftOut > 0 && (
                <div>
                  <Typography.Text type="secondary" data-testid={`pipeline-data-left-out-${target.targetId}`}>
                    {t('pipelineData.panel.leftOut', { target: target.targetId, count: target.leftOut })}
                  </Typography.Text>
                </div>
              )}
            </div>
          ))}
          {canBind && (
            <Button
              size="small"
              loading={readAgain.isPending}
              onClick={() =>
                readAgain.mutate(undefined, { onError: (error) => void message.error(pipelineDataRequestErrorText(error, t)) })
              }
            >
              {t('pipelineData.panel.readAgain')}
            </Button>
          )}
          <Tabs
            items={[
              { key: 'people', label: t('pipelineData.people.tab'), children: <PeopleTab projectId={projectId} canBind={canBind} /> },
              { key: 'sessions', label: t('pipelineData.sessions.tab'), children: <SessionsTab projectId={projectId} canBind={canBind} /> },
              ...(allowed.some((target) => target.kinds.includes('entrances'))
                ? [{ key: 'entrances', label: t('pipelineData.stations.entrancesTab'), children: <StationsTab projectId={projectId} kind="entrance" canBind={canBind} /> }]
                : []),
              ...(allowed.some((target) => target.kinds.includes('leads'))
                ? [{ key: 'leads', label: t('pipelineData.stations.leadsTab'), children: <StationsTab projectId={projectId} kind="lead" canBind={canBind} /> }]
                : []),
              ...extraTabs,
            ]}
          />
        </>
      )}
    </section>
  );
}

/** One target's line of state: read from which release, what it gave, or why it failed. */
function StateLine(target: TargetData, t: ReturnType<typeof useTranslation>['t']): string {
  switch (target.exportStatus) {
    case 'ready':
      return target.publicationNumber != null
        ? t('pipelineData.panel.ready', { target: target.targetId, number: target.publicationNumber, people: target.people, sessions: target.sessions })
        : t('pipelineData.panel.readyNoNumber', { target: target.targetId, people: target.people, sessions: target.sessions });
    case 'failed':
      return t('pipelineData.panel.failed', {
        target: target.targetId,
        reason: pipelineDataCodeText(target.errorCode ?? 'pipeline_data.read_failed', null, t),
      });
    case 'queued':
    case 'reading':
      return t('pipelineData.panel.reading', { target: target.targetId });
    default:
      return t('pipelineData.panel.waiting', { target: target.targetId });
  }
}
