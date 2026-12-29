// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Card, Flex, Select, Skeleton, Table, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { usePipelineAdminCharts } from '../../../api/hooks.ts';
import { formatSize } from '../../attachments/fileFormat.ts';
import ReadFailedAlert from '../../ReadFailedAlert.tsx';
import { machineText } from '../pipelineResources.ts';
import BuildCharts, { PeriodChoice } from '../../statistics/BuildCharts.tsx';
import { formatSpan, type ChartPeriod } from '../../statistics/buildChartOption.ts';

/** The builds of the whole installation over a period, or the steps one of its machines ran. */
export default function InstallationCharts() {
  const { t, i18n } = useTranslation();
  const [days, setDays] = useState<ChartPeriod>(30);
  const [machine, setMachine] = useState<string | null>(null);
  const charts = usePipelineAdminCharts(days, machine);

  const machines = charts.data?.machines ?? [];
  const names = machines.map((m) => m.name);
  // One chosen in a longer period stays chosen in a shorter one it ran nothing in.
  if (machine !== null && !names.includes(machine)) names.push(machine);

  return (
    <Flex vertical gap={16}>
      <Flex gap={12} wrap align="center">
        <PeriodChoice value={days} onChange={setDays} />
        <Select
          aria-label={t('admin.pipelines.charts.machine')}
          data-testid="build-charts-machine"
          style={{ minWidth: 240 }}
          value={machine ?? ''}
          onChange={(value: string) => setMachine(value === '' ? null : value)}
          options={[
            { value: '', label: t('admin.pipelines.charts.everything') },
            ...names.map((name) => ({ value: name, label: machineText(name, t) })),
          ]}
        />
      </Flex>
      {charts.isPending ? (
        <Skeleton active paragraph={{ rows: 8 }} />
      ) : charts.isError ? (
        <ReadFailedAlert
          isError
          error={charts.error}
          held={false}
          onRetry={() => void charts.refetch()}
          title={t('pipelines.charts.loadFailed')}
        />
      ) : (
        <>
          <BuildCharts charts={charts.data.charts} />
          <Card size="small" title={t('admin.pipelines.charts.machines')}>
            <Table
              size="small"
              rowKey="name"
              pagination={false}
              scroll={{ x: 'max-content' }}
              dataSource={machines}
              locale={{ emptyText: t('pipelines.charts.noSteps') }}
              data-testid="build-charts-machines"
              columns={[
                { title: t('admin.pipelines.charts.machine'), render: (_, m) => machineText(m.name, t) },
                { title: t('admin.pipelines.charts.steps'), dataIndex: 'steps' },
                { title: t('pipelines.charts.failed'), dataIndex: 'failed' },
                {
                  title: t('admin.pipelines.charts.busy'),
                  render: (_, m) => (m.busySeconds == null ? '—' : formatSpan(m.busySeconds, i18n.language)),
                },
                {
                  title: t('pipelines.charts.cpu'),
                  render: (_, m) => (m.cpuSeconds == null ? '—' : formatSpan(m.cpuSeconds, i18n.language)),
                },
                {
                  title: t('pipelines.charts.memory'),
                  render: (_, m) => (m.peakMemoryBytes == null ? '—' : formatSize(m.peakMemoryBytes, i18n.language)),
                },
              ]}
            />
          </Card>
          <Typography.Text type="secondary">{t('admin.pipelines.charts.machineNote')}</Typography.Text>
        </>
      )}
    </Flex>
  );
}
