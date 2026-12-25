// SPDX-License-Identifier: AGPL-3.0-or-later
import { Flex, Table, Tag, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import type { SurveyUploadStep } from '../../api/hooks.ts';
import { SCAN_STEP_LABEL_KEYS, SCAN_STEP_STATUS, scanStepDuration, scanStepProgram } from './scanSteps.ts';
import { surveyUploadRunErrorText } from './surveyUploadProblems.ts';

/**
 * What a scan's last run did, step by step. A step its worker was stopped in is there once for each
 * try, so a run that took twice as long as the last one says why.
 */
export default function ScanStepsTable({ steps }: { steps: readonly SurveyUploadStep[] }) {
  const { t } = useTranslation();
  return (
    <div data-testid="scan-steps">
      <Typography.Text strong>{t('surveyUploads.steps.title')}</Typography.Text>
      <Table<SurveyUploadStep>
        style={{ marginTop: 8 }}
        size="small"
        scroll={{ x: 'max-content' }}
        pagination={false}
        // A step can be tried more than once and two tries can start in the same second.
        rowKey={(step) => `${step.stepId} ${step.attempt} ${step.status} ${step.startedAt}`}
        dataSource={[...steps]}
        columns={[
          {
            title: t('surveyUploads.steps.step'),
            render: (_, step) => {
              const key = SCAN_STEP_LABEL_KEYS[step.stepId];
              return (
                <Flex gap={8} align="center">
                  <span>{key ? t(key) : step.stepId}</span>
                  {step.attempt > 1 && <Tag>{t('surveyUploads.steps.secondTry')}</Tag>}
                </Flex>
              );
            },
          },
          {
            title: t('surveyUploads.steps.state'),
            render: (_, step) => {
              const { labelKey, color } = SCAN_STEP_STATUS[step.status];
              const why = step.errorCode ? surveyUploadRunErrorText(step.errorCode, t) : null;
              return (
                <Tag color={color} title={why ?? undefined}>
                  {t(labelKey)}
                </Tag>
              );
            },
          },
          {
            title: t('surveyUploads.steps.duration'),
            align: 'right',
            render: (_, step) => scanStepDuration(step) ?? '—',
          },
          {
            title: t('surveyUploads.steps.program'),
            render: (_, step) =>
              step.tool ? (
                <span title={step.toolVersion ?? undefined}>{scanStepProgram(step.tool, step.toolVersion)}</span>
              ) : (
                '—'
              ),
          },
        ]}
      />
    </div>
  );
}
