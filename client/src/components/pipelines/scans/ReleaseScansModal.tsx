// SPDX-License-Identifier: AGPL-3.0-or-later
import { Alert, App, Empty, Flex, Modal, Spin, Tag, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { useCompareReleaseScan, useReleaseScans, type PipelineReleaseScan } from '../../../api/hooks/pipelineScans.ts';
import { formatFigure } from '../../../i18n/numberFormat.ts';
import Button from '../../Button.tsx';
import { scanComparisonProblemText, scanComparisonRequestErrorText } from '../../surveyUploads/scanComparisonProblems.ts';
import { isPreparedSince, isUnprepared, SCAN_AGE_KEYS, scanFigureTexts } from './scanWords.ts';

/**
 * How far the surveys of one release are from the scans its repository names, whether or not the
 * release was published. The figures are only shown: nothing waits for them.
 */
export default function ReleaseScansModal({ projectId, number, onClose }: { projectId: string; number: number; onClose: () => void }) {
  const { t } = useTranslation();
  const { data: lines, isError } = useReleaseScans(projectId, number);
  const several = new Set(lines?.map((line) => line.targetId)).size > 1;
  return (
    <Modal open title={t('pipelines.scans.releaseTitle', { number })} footer={null} onCancel={onClose} width={680} destroyOnHidden data-testid="release-scans">
      {isError ? (
        <Typography.Text type="danger">{t('pipelines.scans.loadFailed')}</Typography.Text>
      ) : !lines ? (
        <Spin size="small" />
      ) : lines.length === 0 ? (
        <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('pipelines.scans.none')} />
      ) : (
        <Flex vertical gap={16}>
          <Typography.Text type="secondary">{t('pipelines.scans.intro')}</Typography.Text>
          {lines.map((line, index) => (
            <ReleaseScan key={`${line.targetId}/${line.name ?? index}/${line.fromFile}`} line={line} several={several} projectId={projectId} number={number} />
          ))}
        </Flex>
      )}
    </Modal>
  );
}

function ReleaseScan({ line, several, projectId, number }: { line: PipelineReleaseScan; several: boolean; projectId: string; number: number }) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const compare = useCompareReleaseScan(projectId, number);
  const { scan, figures } = line;
  const waiting = line.status === 'pending' || line.status === 'running';
  const unmeasured = line.status == null || isPreparedSince(line);
  const ended = !unmeasured && (line.status === 'refused' || line.status === 'failed');
  const unprepared = isUnprepared(line);
  const name = line.name ?? 'unnamed';
  return (
    <Flex vertical gap={6} data-testid={`release-scan-${name}`} data-status={line.status ?? 'none'}>
      <Flex gap={8} align="center" wrap>
        <Typography.Text strong type={line.name == null ? 'secondary' : undefined}>
          {line.name ?? t('pipelines.scans.unnamed')}
        </Typography.Text>
        {several && <Tag>{line.targetId}</Tag>}
        {line.warned && (
          <Tag color="warning" data-testid={`release-scan-warned-${name}`}>
            {t('pipelines.scans.over', { limit: formatFigure(line.warnOver, i18n.language, 2) })}
          </Tag>
        )}
      </Flex>
      {!scan ? (
        <Typography.Text type="secondary">{t('pipelines.scans.notFound')}</Typography.Text>
      ) : (
        <>
          <Typography.Text type="secondary">
            {t('pipelines.scans.source', {
              title: scan.title,
              cave: scan.caveName,
              date: new Date(scan.scannedAt ?? scan.addedAt).toLocaleDateString(i18n.language),
            })}
          </Typography.Text>
          {waiting && (
            <Flex gap={8} align="center" role="status">
              <Spin size="small" />
              <Typography.Text type="secondary">{t('scene3d.pointCloud.comparison.preparing')}</Typography.Text>
            </Flex>
          )}
          {unmeasured && <Typography.Text type="secondary">{t('pipelines.scans.notMeasured')}</Typography.Text>}
          {unprepared ? (
            <Alert
              type="info"
              showIcon
              title={t('pipelines.scans.notPrepared')}
              description={t(line.mayCompare ? 'pipelines.scans.prepareOnce' : 'pipelines.scans.askToPrepare')}
              data-testid={`release-scan-unprepared-${name}`}
            />
          ) : (
            ended && (
              <Alert
                type="warning"
                showIcon
                title={scanComparisonProblemText(line.errorCode ?? null, t)}
                description={figures ? t('scene3d.pointCloud.comparison.failedKept') : undefined}
                data-testid={`release-scan-problem-${name}`}
              />
            )
          )}
          {line.age !== 'current' && !unmeasured && (
            <Alert
              type="info"
              showIcon
              title={t(figures ? SCAN_AGE_KEYS[line.age] : 'pipelines.scans.refusedBefore')}
              data-testid={`release-scan-outdated-${name}`}
            />
          )}
          {figures && (
            <Flex vertical gap={2} data-testid={`release-scan-figures-${name}`}>
              {scanFigureTexts(figures, t, i18n.language).map((text) => (
                <Typography.Text key={text}>{text}</Typography.Text>
              ))}
            </Flex>
          )}
          {line.mayCompare && !waiting && (line.status !== 'done' || line.age !== 'current') && (
            <Button
              size="small"
              style={{ alignSelf: 'flex-start' }}
              loading={compare.isPending}
              onClick={() =>
                compare.mutate(
                  { scanModelId: scan.scanModelId, target: line.targetId },
                  { onError: (error) => void message.error(scanComparisonRequestErrorText(error, t)) },
                )
              }
              data-testid={`release-scan-compare-${name}`}
            >
              {t(unprepared ? 'pipelines.scans.prepare' : unmeasured ? 'pipelines.scans.measure' : 'scene3d.pointCloud.comparison.again')}
            </Button>
          )}
        </>
      )}
    </Flex>
  );
}
