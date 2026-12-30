// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { App, Flex, Modal, Select, Spin, Table, Tag, Typography } from 'antd';
import { DownloadOutlined } from '@ant-design/icons';
import { useTranslation } from 'react-i18next';
import { downloadFile } from '../../api/download.ts';
import {
  pipelineReleaseOutputUrl,
  usePipelineReleaseComparison,
  type PipelineRelease,
  type PipelineReleaseComparison,
} from '../../api/hooks.ts';
import { useReleaseScans } from '../../api/hooks/pipelineScans.ts';
import Button from '../Button.tsx';
import { formatSize } from '../attachments/fileFormat.ts';
import { recordValue } from './publishing.ts';
import { comparedScans } from './scans/scanWords.ts';

type OutputRow = PipelineReleaseComparison['outputs'][number];
type FiguresRow = PipelineReleaseComparison['targets'][number];

const STATE_COLOURS: Record<string, string> = { equal: 'default', different: 'blue', onlyHere: 'gold', onlyThere: 'gold' };

interface ReleaseCompareModalProps {
  projectId: string;
  /** The release the comparison starts from. */
  release: PipelineRelease;
  /** The releases it may be compared with. */
  releases: readonly PipelineRelease[];
  onClose: () => void;
}

/**
 * Two releases side by side: per target and output, whether each has it and whether the files are
 * the same (by hash), with a download on each side; and per target the figures with their
 * difference. A table, not a rendering — two drawings are compared by opening the two downloads.
 */
export default function ReleaseCompareModal({ projectId, release, releases, onClose }: ReleaseCompareModalProps) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const others = releases.filter((r) => r.number !== release.number);
  const [other, setOther] = useState<number | null>(others[0]?.number ?? null);
  const { data: comparison, isError, isPending } = usePipelineReleaseComparison(projectId, release.number, other);

  // Two answers and not one of the server's: each release's figures are given where it is opened.
  const { data: ours } = useReleaseScans(projectId, release.number);
  const { data: theirs } = useReleaseScans(projectId, other);
  const scans = comparedScans(ours ?? [], theirs ?? [], t, i18n.language);

  const save = async (number: number, row: OutputRow) => {
    try {
      await downloadFile(pipelineReleaseOutputUrl(projectId, number, row.outputId, row.targetId));
    } catch {
      message.error(t('pipelines.slots.downloadFailed'));
    }
  };

  const side = (number: number, size: number | null | undefined, row: OutputRow) =>
    size == null ? (
      <Typography.Text type="secondary">—</Typography.Text>
    ) : (
      <Button
        size="small"
        icon={<DownloadOutlined />}
        onClick={() => void save(number, row)}
        data-testid={`compare-download-${number}-${row.targetId}-${row.outputId}`}
      >
        {formatSize(size)}
      </Button>
    );

  return (
    <Modal
      open
      title={other != null ? t('pipelines.releases.compareTitle', { number: release.number, with: other }) : t('pipelines.releases.compare')}
      onCancel={onClose}
      footer={null}
      width={820}
      destroyOnHidden
      data-testid="release-compare"
    >
      <Flex vertical gap={12}>
        <Flex gap={8} align="center" wrap>
          <Typography.Text>{t('pipelines.releases.compareChoose', { number: release.number })}</Typography.Text>
          <Select
            value={other ?? undefined}
            style={{ minWidth: 160 }}
            aria-label={t('pipelines.releases.compareChoose', { number: release.number })}
            onChange={(next: number) => setOther(next)}
            options={others.map((r) => ({ value: r.number, label: t('pipelines.releases.ofRun', { number: r.number }) }))}
            data-testid="compare-with"
          />
        </Flex>
        {other == null ? null : isError ? (
          <Typography.Text type="danger">{t('pipelines.releases.compareFailed')}</Typography.Text>
        ) : isPending || !comparison ? (
          <Spin size="small" />
        ) : (
          <>
            <Table<OutputRow>
              size="small"
              pagination={false}
              rowKey={(row) => `${row.targetId}/${row.outputId}`}
              dataSource={comparison.outputs}
              data-testid="compare-outputs"
              columns={[
                { title: t('pipelines.releases.target'), dataIndex: 'targetId' },
                { title: t('pipelines.publish.output'), render: (_, row) => <Typography.Text code>{row.outputId}</Typography.Text> },
                {
                  title: '',
                  render: (_, row) => (
                    <Tag color={STATE_COLOURS[row.state] ?? 'default'} data-testid={`compare-state-${row.targetId}-${row.outputId}`}>
                      {t(`pipelines.releases.compareState.${row.state}`, {
                        number: row.state === 'onlyThere' ? comparison.with : comparison.number,
                        defaultValue: row.state,
                      })}
                    </Tag>
                  ),
                },
                { title: t('pipelines.releases.ofRun', { number: comparison.number }), render: (_, row) => side(comparison.number, row.sizeBytes, row) },
                { title: t('pipelines.releases.ofRun', { number: comparison.with }), render: (_, row) => side(comparison.with, row.withSizeBytes, row) },
              ]}
            />
            {comparison.targets.length > 0 && (
              <Table<FiguresRow>
                size="small"
                pagination={false}
                rowKey="targetId"
                dataSource={comparison.targets}
                data-testid="compare-figures"
                columns={[
                  { title: t('pipelines.releases.compareFigures'), dataIndex: 'targetId' },
                  {
                    title: t('pipelines.publish.record.length'),
                    render: (_, row) =>
                      `${recordValue(row.figures?.lengthM, t, i18n.language)} · ${recordValue(row.withFigures?.lengthM, t, i18n.language)}`,
                  },
                  {
                    title: t('pipelines.publish.record.depth'),
                    render: (_, row) =>
                      `${recordValue(row.figures?.depthM, t, i18n.language)} · ${recordValue(row.withFigures?.depthM, t, i18n.language)}`,
                  },
                  {
                    title: t('pipelines.releases.compareDifference'),
                    render: (_, row) => (
                      <span data-testid={`compare-difference-${row.targetId}`}>
                        {[row.lengthChangeM, row.depthChangeM]
                          .map((change) => (change == null ? '—' : recordValue(change, t, i18n.language)))
                          .join(' · ')}
                      </span>
                    ),
                  },
                ]}
              />
            )}
            {scans.map((scan) => (
              <Typography.Text key={scan.key} data-testid={`compare-scan-${scan.name}`}>
                {t('pipelines.scans.compared')} ({scan.name}
                {scans.length > 1 && `, ${scan.targetId}`}):{' '}
                {scan.distances
                  ? [scan.distances.here, scan.distances.there]
                      .map((side) => `${recordValue(side.nineOfTenM, t, i18n.language)} (${side.of})`)
                      .join(' · ')
                  : t('pipelines.scans.comparedOutdated', {
                      releases: [
                        ...(scan.hereOutdated ? [release.number] : []),
                        ...(scan.thereOutdated && other != null ? [other] : []),
                      ]
                        .map((number) => t('pipelines.releases.ofRun', { number }))
                        .join(', '),
                    })}
              </Typography.Text>
            ))}
          </>
        )}
      </Flex>
    </Modal>
  );
}
