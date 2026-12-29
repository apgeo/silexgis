// SPDX-License-Identifier: AGPL-3.0-or-later
import { Alert, Card, Flex, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import type { JoinFinding, PipelineJoin } from '../../../api/hooks.ts';
import { stops } from './findingLevels.ts';
import { findingText } from './joinTexts.ts';

/** Everything the last check found: what stands in the way first, then what is worth knowing. */
export default function JoinFindings({ join, stale }: { join: PipelineJoin; stale: boolean }) {
  const { t } = useTranslation();
  const check = join.check;
  if (check === null) {
    return null;
  }
  const stopping = check.findings.filter(stops);
  const notes = check.findings.filter((finding) => !stops(finding));
  return (
    <Card size="small" title={t('pipelineJoin.findingsTitle')} data-testid="join-findings">
      <Flex vertical gap={8} style={stale ? { opacity: 0.65 } : undefined}>
        {stale && (
          <Typography.Text type="warning" data-testid="join-findings-stale">
            {t('pipelineJoin.outOfDate')}
          </Typography.Text>
        )}
        {check.findings.length === 0 && <Typography.Text>{t('pipelineJoin.findingsNone')}</Typography.Text>}
        {stopping.length > 0 && (
          <Alert type="error" showIcon title={t('pipelineJoin.findingsStop')} description={<Sentences findings={stopping} />} data-testid="join-findings-stops" />
        )}
        {notes.length > 0 && (
          <Alert type="info" showIcon title={t('pipelineJoin.findingsNotes')} description={<Sentences findings={notes} />} data-testid="join-findings-notes" />
        )}
      </Flex>
    </Card>
  );
}

function Sentences({ findings }: { findings: JoinFinding[] }) {
  const { t } = useTranslation();
  return (
    <ul style={{ margin: 0, paddingInlineStart: 18 }}>
      {findings.map((finding, index) => (
        <li key={`${finding.code}-${index}`} data-testid={`join-finding-${finding.code}`} style={{ overflowWrap: 'anywhere' }}>
          {findingText(finding, t)}
        </li>
      ))}
    </ul>
  );
}
