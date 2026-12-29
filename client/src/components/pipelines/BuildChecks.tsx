// SPDX-License-Identifier: AGPL-3.0-or-later
import { Flex, Tag, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import type { PipelineCheckResult } from '../../api/hooks.ts';
import { checkFindingText, checkNotMadeText, checksSummary } from './checkWords.ts';
import type { PublishNote } from './PublishNotes.tsx';

type Translate = ReturnType<typeof useTranslation>['t'];

const OUTCOME_COLOURS: Record<string, string> = {
  passed: 'success',
  warned: 'warning',
  failed: 'error',
  'not-made': 'default',
};

/**
 * What the checks of a build said, one row for each check of each target, with what was over its
 * limit in words. Nothing at all for a build whose definition asks for no check.
 */
export default function BuildChecks({ checks, several }: { checks: readonly PipelineCheckResult[]; several: boolean }) {
  const { t, i18n } = useTranslation();
  if (checks.length === 0) {
    return null;
  }
  return (
    <Flex vertical gap={4} data-testid="build-checks">
      <Typography.Text strong>{t('pipelines.checks.title')}</Typography.Text>
      <ul style={{ margin: 0, paddingInlineStart: 0, listStyle: 'none' }}>
        {checks.map((check, index) => (
          <li key={`${index}-${check.targetId}`} data-testid={`build-check-${check.outcome}`}>
            <Tag color={OUTCOME_COLOURS[check.outcome] ?? 'default'}>
              {t(`pipelines.checks.outcome.${check.outcome}`, { defaultValue: check.outcome })}
            </Tag>
            <Typography.Text>
              {t(`pipelines.checks.name.${check.check}`, { defaultValue: check.check })}
              {several && ` · ${check.targetId}`}
            </Typography.Text>
            {check.reason && (
              <Typography.Paragraph type="secondary" style={{ margin: '0 0 0 24px' }}>
                {checkNotMadeText(check.reason, t)}
              </Typography.Paragraph>
            )}
            {check.findings.map((finding) => (
              <Typography.Paragraph
                key={finding.kind}
                type={finding.level === 'fail' ? 'danger' : 'warning'}
                style={{ margin: '0 0 0 24px' }}
              >
                {checkFindingText(finding, t, i18n.language)}
              </Typography.Paragraph>
            ))}
          </li>
        ))}
      </ul>
    </Flex>
  );
}

/**
 * What the checks of a release tell somebody about to publish it: a warning that names what failed,
 * over the list, or one line when all passed. A person may publish it nonetheless, so it says so.
 */
export function checkNotes(checks: readonly PipelineCheckResult[], several: boolean, t: Translate): PublishNote[] {
  const summary = checksSummary(checks);
  if (summary === 'none') return [];
  if (summary === 'passed') return [{ key: 'checks', level: 'success', title: t('pipelines.checks.allPassed') }];
  return [
    {
      key: 'checks',
      level: 'warning',
      title: t(summary === 'held' ? 'pipelines.checks.publishHeld' : 'pipelines.checks.publishWarned'),
      detail: <BuildChecks checks={checks} several={several} />,
    },
  ];
}
