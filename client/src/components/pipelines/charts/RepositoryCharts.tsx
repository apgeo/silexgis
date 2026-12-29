// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Flex, Skeleton } from 'antd';
import { useTranslation } from 'react-i18next';
import { usePipelineProjectCharts } from '../../../api/hooks.ts';
import ReadFailedAlert from '../../ReadFailedAlert.tsx';
import BuildCharts, { PeriodChoice } from '../../statistics/BuildCharts.tsx';
import type { ChartPeriod } from '../../statistics/buildChartOption.ts';

/** One repository's builds over a period, as many of them as the reader may see. */
export default function RepositoryCharts({ projectId }: { projectId: string }) {
  const { t } = useTranslation();
  const [days, setDays] = useState<ChartPeriod>(30);
  const charts = usePipelineProjectCharts(projectId, days);
  return (
    <Flex vertical gap={12} align="stretch">
      <div>
        <PeriodChoice value={days} onChange={setDays} />
      </div>
      {charts.isPending ? (
        <Skeleton active paragraph={{ rows: 4 }} />
      ) : charts.isError ? (
        <ReadFailedAlert
          isError
          error={charts.error}
          held={false}
          onRetry={() => void charts.refetch()}
          title={t('pipelines.charts.loadFailed')}
        />
      ) : (
        <BuildCharts charts={charts.data} />
      )}
    </Flex>
  );
}
