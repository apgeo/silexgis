// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useState } from 'react';
import { Alert, Card, Flex, Skeleton, Tag, Typography, theme } from 'antd';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../../api/client.ts';
import { useLookAgainAtJoin, usePipelineJoinDiff, type PipelineJoin } from '../../../api/hooks.ts';
import { formatSize } from '../../attachments/fileFormat.ts';
import { FONT_SIZE } from '../../../theme.ts';
import Button from '../../Button.tsx';
import { stops } from './findingLevels.ts';
import { isNotChecked, isRepositoryChanged, joinRequestErrorText } from './joinTexts.ts';

/** The files a join changes and adds, and, when asked for, their lines. */
export default function JoinChanges({ join, stale, onRepositoryChanged }: { join: PipelineJoin; stale: boolean; onRepositoryChanged: () => void }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const check = join.check;
  const files = check?.files ?? [];
  const place = check?.choices?.place ?? null;
  const current = join.checkCurrent && !stale;

  return (
    <Card size="small" title={t('pipelineJoin.changesTitle')} data-testid="join-changes">
      {files.length === 0 ? (
        <Typography.Text type="secondary">
          {t(check?.findings.some(stops) ? 'pipelineJoin.changesStopped' : 'pipelineJoin.changesNone')}
        </Typography.Text>
      ) : (
        <Flex vertical gap={8}>
          {stale && <Typography.Text type="warning">{t('pipelineJoin.outOfDate')}</Typography.Text>}
          {place && (
            <Typography.Text data-testid="join-read-from" style={{ overflowWrap: 'anywhere' }}>
              {place.survey === '' ? t('pipelineJoin.readFromTop', { file: place.file }) : t('pipelineJoin.readFrom', { survey: place.survey, file: place.file })}
            </Typography.Text>
          )}
          <ul style={{ margin: 0, paddingInlineStart: 18 }} data-testid="join-files">
            {files.map((file) => (
              <li key={file.path}>
                <Flex gap={8} wrap align="center">
                  <Typography.Text code style={{ overflowWrap: 'anywhere' }}>
                    {file.path}
                  </Typography.Text>
                  <Tag color={file.new ? 'green' : 'blue'}>{t(file.new ? 'pipelineJoin.fileNew' : 'pipelineJoin.fileChanged')}</Tag>
                  <Typography.Text type="secondary">
                    {file.new ? formatSize(file.sizeBytes) : t('pipelineJoin.fileLines', { added: file.addedLines, removed: file.removedLines })}
                  </Typography.Text>
                </Flex>
              </li>
            ))}
          </ul>
          <div>
            <Button size="small" disabled={!current} aria-expanded={open && current} onClick={() => setOpen((now) => !now)} data-testid="join-lines">
              {t(open && current ? 'pipelineJoin.linesHide' : 'pipelineJoin.lines')}
            </Button>
          </div>
          {open && current && <Lines join={join} onRepositoryChanged={onRepositoryChanged} />}
        </Flex>
      )}
    </Card>
  );
}

function Lines({ join, onRepositoryChanged }: { join: PipelineJoin; onRepositoryChanged: () => void }) {
  const { t } = useTranslation();
  const { token } = theme.useToken();
  const tones: Record<LineTone, string | undefined> = {
    plain: undefined,
    heading: token.colorTextSecondary,
    added: token.colorSuccessText,
    removed: token.colorErrorText,
  };
  const { data: diff, error, isError, isPending } = usePipelineJoinDiff(join.id, join.revision, true);
  const changed = isRepositoryChanged(error);
  useEffect(() => {
    if (changed) {
      onRepositoryChanged();
    }
  }, [changed, onRepositoryChanged]);
  const lookAgain = useLookAgainAtJoin(join.id);
  const notChecked = isNotChecked(error);
  useEffect(() => {
    if (notChecked) {
      lookAgain();
    }
  }, [notChecked, lookAgain]);
  if (isPending) {
    return <Skeleton active paragraph={{ rows: 3 }} title={false} />;
  }
  if (isError) {
    return <Alert type="error" showIcon title={error instanceof ApiError && error.code ? joinRequestErrorText(error, t) : t('pipelineJoin.linesFailed')} />;
  }
  return (
    <Flex vertical gap={4}>
      {diff.truncated && <Typography.Text type="warning">{t('pipelineJoin.linesCut')}</Typography.Text>}
      {/* It scrolls by itself both ways, so it takes the focus: the keyboard's arrows move it. */}
      <pre
        tabIndex={0}
        role="region"
        aria-label={t('pipelineJoin.linesLabel')}
        data-testid="join-diff"
        style={{ margin: 0, maxHeight: 360, overflow: 'auto', fontSize: FONT_SIZE.sm, whiteSpace: 'pre' }}
      >
        {diff.text.split('\n').map((line, index) => (
          <span key={index} style={{ display: 'block', minHeight: '1.5em', color: tones[lineTone(line)] }}>
            {line}
          </span>
        ))}
      </pre>
    </Flex>
  );
}

type LineTone = 'plain' | 'heading' | 'added' | 'removed';

/** Added lines and removed ones are told apart by their first sign; the colour only repeats it. */
const lineTone = (line: string): LineTone =>
  /^(\+\+\+ |--- |diff |index |new file )/.test(line) ? 'heading' : line.startsWith('+') ? 'added' : line.startsWith('-') ? 'removed' : 'plain';
