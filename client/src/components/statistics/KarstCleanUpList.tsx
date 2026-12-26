// SPDX-License-Identifier: AGPL-3.0-or-later
import { Alert, Spin, Table, Typography } from 'antd';
import { useTranslation } from 'react-i18next';

import { useKarstAnalysisDetails, type KarstAnalysis } from '../../api/hooks.ts';
import { formatFigure } from '../../i18n/numberFormat.ts';

const LISTS = [
  { name: 'wallShots', counted: 'likelyWallShots' },
  { name: 'joints', counted: 'missingJoints' },
  { name: 'loops', counted: 'possibleLoops' },
] as const;

/** The places of a survey worth a second look, by the names of their stations. Nothing here changes the survey. */
export default function KarstCleanUpList({ caveId, analysis }: { caveId: string; analysis: KarstAnalysis }) {
  const { t, i18n } = useTranslation();
  const { data, isError } = useKarstAnalysisDetails(caveId, analysis.id, true);
  if (isError) return <Alert type="error" showIcon title={t('statistics.analyses.detailsFailed')} />;
  if (!data) return <Spin size="small" />;

  return LISTS.map(({ name, counted }) => {
    const rows = data[name];
    if (rows.length === 0) return null;
    const all = analysis.result?.[counted] ?? rows.length;
    return (
      <div key={name} data-testid={`karst-clean-up-${name}`} style={{ marginTop: 8 }}>
        <Typography.Text strong>{t(`statistics.analyses.cleanUp.${name}`)}</Typography.Text>
        <Typography.Paragraph type="secondary" className="hint-text" style={{ marginBottom: 4 }}>
          {t(`statistics.analyses.cleanUp.${name}Hint`)}
          {all > rows.length && ` ${t('statistics.analyses.cleanUp.first', { shown: rows.length, all })}`}
        </Typography.Paragraph>
        <Table
          size="small"
          rowKey={(row) => `${row.from}\n${row.to}`}
          dataSource={rows}
          pagination={rows.length > 10 ? { pageSize: 10, size: 'small', showSizeChanger: false } : false}
          columns={[
            { title: t('statistics.analyses.fromStation'), dataIndex: 'from' },
            { title: t('statistics.analyses.toStation'), dataIndex: 'to' },
            ...(name === 'wallShots'
              ? []
              : [
                  {
                    title: t('statistics.analyses.cleanUp.distance'),
                    dataIndex: 'distanceM',
                    render: (value: number | null) => formatFigure(value, i18n.language, 2),
                  },
                ]),
          ]}
        />
      </div>
    );
  });
}
