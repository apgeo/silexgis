// SPDX-License-Identifier: AGPL-3.0-or-later
import { Alert, Flex, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import List from '../../components/List.tsx';
import { useKarstnetStatus, type KarstnetSurvey } from '../../api/hooks/maintenance.ts';
import { KARSTNET_FAILURE_TEXT_KEYS, KARSTNET_FIGURE_TEXT_KEYS } from './karstnetFigures.ts';

/**
 * What karstnet made of the network figures this application computes: whether its worker runs, how
 * many surveys it confirms, and which it does not. A disagreement is a defect to be reported, and it
 * is said here and nowhere else: a reader of the cave cannot weigh it.
 */
export default function KarstnetStatus({ enabled }: { enabled: boolean }) {
  const { t, i18n } = useTranslation();
  const status = useKarstnetStatus(enabled);
  const when = (value: string) => new Date(value).toLocaleString(i18n.language);

  if (status.isError) {
    return <Typography.Text type="warning">{t('maintenance.karstnet.loadFailed')}</Typography.Text>;
  }
  const data = status.data;
  if (!data?.enabled) {
    return null;
  }

  return (
    <Flex vertical gap={8} data-testid="karstnet-status">
      {data.workerRunning ? (
        <Typography.Text type="secondary" data-testid="karstnet-worker">
          {t('maintenance.karstnet.running', { version: data.karstnetVersion })}
        </Typography.Text>
      ) : (
        <Alert
          type="warning"
          showIcon
          data-testid="karstnet-worker"
          title={
            data.workerSeenAt
              ? t('maintenance.karstnet.stopped', { when: when(data.workerSeenAt) })
              : t('maintenance.karstnet.neverSeen')
          }
        />
      )}
      <Typography.Text data-testid="karstnet-counts">
        {t('maintenance.karstnet.counts', {
          measured: data.measured,
          agree: data.agree,
          differ: data.differ,
          failed: data.failed,
          unchecked: data.unchecked,
        })}
        {data.waiting > 0 && ` ${t('maintenance.karstnet.waiting', { waiting: data.waiting })}`}
      </Typography.Text>
      {data.differ > 0 && <Alert type="warning" showIcon title={t('maintenance.karstnet.differHint')} />}
      {data.surveys.length > 0 && (
        <List
          size="small"
          dataSource={data.surveys}
          renderItem={(survey) => (
            <List.Item>
              <Unconfirmed survey={survey} when={when(survey.checkedAt)} />
            </List.Item>
          )}
        />
      )}
      {data.hiddenSurveys > 0 && (
        <Typography.Text type="secondary" data-testid="karstnet-hidden">
          {t('maintenance.karstnet.hidden', { hidden: data.hiddenSurveys })}
        </Typography.Text>
      )}
    </Flex>
  );
}

function Unconfirmed({ survey, when }: { survey: KarstnetSurvey; when: string }) {
  const { t } = useTranslation();
  const value = (figure: number | null | undefined) =>
    typeof figure === 'number' ? String(figure) : t('maintenance.karstnet.undefined');
  const failure = survey.failureCode ? KARSTNET_FAILURE_TEXT_KEYS[survey.failureCode] : undefined;

  return (
    <Flex vertical gap={4} data-testid={`karstnet-survey-${survey.surveyModelId}`}>
      <span>
        <Link to={`/caves/${survey.caveId}`}>{survey.caveName ?? survey.caveId}</Link>
        {` · ${survey.surveyModelName} `}
        <Typography.Text type="secondary">
          {t('maintenance.karstnet.checked', { version: survey.karstnetVersion, when })}
        </Typography.Text>
      </span>
      {survey.failureCode && (
        <Typography.Text>
          {failure ? t(`maintenance.karstnet.failures.${failure}`) : survey.failureCode}
        </Typography.Text>
      )}
      {survey.differences.map((difference) => {
        const key = KARSTNET_FIGURE_TEXT_KEYS[difference.figure];
        return (
          <Typography.Text key={difference.figure}>
            {t('maintenance.karstnet.difference', {
              figure: key ? t(`statistics.topology.${key}`) : difference.figure,
              ours: value(difference.ours),
              karstnet: value(difference.karstnet),
            })}
          </Typography.Text>
        );
      })}
    </Flex>
  );
}
