// SPDX-License-Identifier: AGPL-3.0-or-later
import { lazy, Suspense, useState } from 'react';
import { Alert, Spin, Table, Typography } from 'antd';
import { useTranslation } from 'react-i18next';

import { useKarstAnalysisDetails, type KarstAnalysis } from '../../api/hooks.ts';
import { formatFigure } from '../../i18n/numberFormat.ts';
import Button from '../Button.tsx';
import type { KarstPlace } from './KarstPlaceModal.tsx';

// The viewer comes with it, and most readers of the list never open one.
const KarstPlaceModal = lazy(() => import('./KarstPlaceModal.tsx'));

const LISTS = [
  { name: 'wallShots', counted: 'likelyWallShots' },
  { name: 'joints', counted: 'missingJoints' },
  { name: 'loops', counted: 'possibleLoops' },
] as const;

/** The places of a survey worth a second look, by the names of their stations. Nothing here changes the survey. */
export default function KarstCleanUpList({
  caveId,
  analysis,
  surveyModelId,
}: {
  caveId: string;
  analysis: KarstAnalysis;
  /** The survey the places are in; null where this reader is not told of one, and then none is shown in 3D. */
  surveyModelId: string | null;
}) {
  const { t, i18n } = useTranslation();
  const [place, setPlace] = useState<{ place: KarstPlace; surveyModelId: string } | null>(null);
  const { data, isError } = useKarstAnalysisDetails(caveId, analysis.id, true);
  if (isError) return <Alert type="error" showIcon title={t('statistics.analyses.detailsFailed')} />;
  if (!data) return <Spin size="small" />;

  const lists = LISTS.map(({ name, counted }) => {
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
            ...(surveyModelId
              ? [
                  {
                    key: 'in3d',
                    align: 'end' as const,
                    render: (_: unknown, { from, to, distanceM }: (typeof rows)[number]) => (
                      <Button
                        type="link"
                        size="small"
                        onClick={() => setPlace({ place: { list: name, from, to, distanceM: distanceM ?? null }, surveyModelId })}
                        data-testid="karst-place-in-3d"
                      >
                        {t('statistics.analyses.showIn3d')}
                      </Button>
                    ),
                  },
                ]
              : []),
          ]}
        />
      </div>
    );
  });

  return (
    <>
      {lists}
      {place && (
        <Suspense fallback={null}>
          <KarstPlaceModal caveId={caveId} surveyModelId={place.surveyModelId} place={place.place} onClose={() => setPlace(null)} />
        </Suspense>
      )}
    </>
  );
}
