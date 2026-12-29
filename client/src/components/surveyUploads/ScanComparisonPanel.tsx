// SPDX-License-Identifier: AGPL-3.0-or-later
import { Alert, Flex, Spin, Table, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import Button from '../Button.tsx';
import { formatFigure } from '../../i18n/numberFormat.ts';
import {
  COMPARISON_STEPS,
  NOT_SCANNED_COLOR,
  WORST_LISTED,
  type ComparedStation,
  type ScanComparison,
} from '../scene3d/scanComparison.ts';
import type { SurveyModelComparison } from '../../api/hooks.ts';
import { scanComparisonProblemText, scanComparisonRequestErrorText } from './scanComparisonProblems.ts';

type Figures = NonNullable<SurveyModelComparison['figures']>;

const AGE_KEYS = {
  scanReplaced: 'scene3d.pointCloud.comparison.age.scanReplaced',
  scanMoved: 'scene3d.pointCloud.comparison.age.scanMoved',
  lineChanged: 'scene3d.pointCloud.comparison.age.lineChanged',
} as const;

/** The first asking, in the viewer's bar: until there is something to show, there is no panel. */
export function ScanCompareButton({ comparison }: { comparison: ScanComparison }) {
  const { t } = useTranslation();
  if (!comparison.possible || !comparison.known || comparison.comparison || !comparison.canCompare) {
    return null;
  }
  return (
    <>
      <Button size="small" loading={comparison.asking} onClick={comparison.compare} data-testid="scan-compare">
        {t('scene3d.pointCloud.comparison.compare')}
      </Button>
      <Refusal comparison={comparison} />
    </>
  );
}

function Refusal({ comparison: { refusal } }: { comparison: ScanComparison }) {
  const { t } = useTranslation();
  return refusal ? (
    <Typography.Text type="danger" role="alert" data-testid="scan-comparison-refusal">
      {scanComparisonRequestErrorText(refusal, t)}
    </Typography.Text>
  ) : null;
}

/**
 * How far apart the scan and the survey drawn in it are, beside the cloud: the figures, what they
 * cannot show, what the legs' colours mean, and the stations and legs to go and look at. Every figure
 * is said with what it is of, and out of date ones say so rather than going away.
 */
export default function ScanComparisonPanel({
  comparison,
  onVisit,
}: {
  comparison: ScanComparison;
  /** A station the camera is to go to. */
  onVisit(station: string): void;
}) {
  const { t } = useTranslation();
  const row = comparison.comparison;
  if (!comparison.possible || !row) {
    return null;
  }
  const waiting = row.status === 'pending' || row.status === 'running';
  const ended = row.status === 'refused' || row.status === 'failed';
  const { figures } = row;
  return (
    <Flex vertical gap={12} style={{ maxHeight: '70vh', overflowY: 'auto' }} data-testid="scan-comparison" data-status={row.status}>
      <Typography.Text strong>{t('scene3d.pointCloud.comparison.title')}</Typography.Text>
      {waiting && (
        <Flex gap={8} align="center" data-testid="scan-comparison-waiting" role="status">
          <Spin size="small" />
          <Typography.Text type="secondary">{t('scene3d.pointCloud.comparison.preparing')}</Typography.Text>
        </Flex>
      )}
      {ended && (
        <Alert
          type="warning"
          showIcon
          title={scanComparisonProblemText(row.errorCode, t)}
          description={figures ? t('scene3d.pointCloud.comparison.failedKept') : undefined}
          data-testid="scan-comparison-problem"
        />
      )}
      {figures && row.age !== 'current' && (
        <Alert type="info" showIcon title={t(AGE_KEYS[row.age])} data-testid="scan-comparison-age" />
      )}
      {comparison.canCompare && !waiting && (ended || row.age !== 'current') && (
        <Flex>
          <Button size="small" loading={comparison.asking} onClick={comparison.compare} data-testid="scan-compare-again">
            {t('scene3d.pointCloud.comparison.again')}
          </Button>
        </Flex>
      )}
      <Refusal comparison={comparison} />
      {figures && (
        <>
          <FiguresInWords figures={figures} />
          {comparison.placedByFile && row.age !== 'scanMoved' && (
            <Typography.Text type="secondary" data-testid="scan-comparison-placed-by-file">
              {t('scene3d.pointCloud.comparison.placedByFile')}
            </Typography.Text>
          )}
          {comparison.colored && <Legend complete={comparison.complete} />}
          <WorstStations stations={comparison.worst} onVisit={onVisit} />
          <LegsThrough figures={figures} onVisit={onVisit} />
          <Fitted figures={figures} onVisit={onVisit} />
        </>
      )}
    </Flex>
  );
}

function FiguresInWords({ figures }: { figures: Figures }) {
  const { t, i18n } = useTranslation();
  const metres = (value: number | null) => formatFigure(value, i18n.language, 2, 2);
  const whole = (value: number) => formatFigure(value, i18n.language, 0);
  const cell = whole(figures.cellM * 100);
  // Of the stations with rock near only: how many those are is said before any distance is.
  const worst = { worst: metres(figures.worstM), station: figures.worstStation };
  return (
    <Flex vertical gap={8} data-testid="scan-comparison-figures">
      {figures.heightShiftM !== null && (
        <Alert
          type="warning"
          showIcon
          title={t(
            figures.heightShiftM > 0
              ? 'scene3d.pointCloud.comparison.height.lower'
              : 'scene3d.pointCloud.comparison.height.higher',
            { metres: whole(Math.abs(figures.heightShiftM)) },
          )}
          data-testid="scan-comparison-height"
        />
      )}
      {figures.stations > 0 && (
        <Typography.Text>
          {t('scene3d.pointCloud.comparison.covered', {
            covered: whole(figures.covered),
            stations: whole(figures.stations),
            reach: whole(figures.reachM),
          })}
          {figures.covered < figures.stations && ` ${t('scene3d.pointCloud.comparison.othersFurther')}`}
        </Typography.Text>
      )}
      {figures.covered > 0 && (
        <Typography.Text>
          {figures.halfM === null || figures.nineOfTenM === null
            ? t('scene3d.pointCloud.comparison.tooFew', worst)
            : t('scene3d.pointCloud.comparison.near', {
                half: metres(figures.halfM),
                nineOfTen: metres(figures.nineOfTenM),
                ...worst,
              })}
        </Typography.Text>
      )}
      {figures.covered === 0 && figures.fitted.some(({ distanceM }) => distanceM !== null) && (
        <Typography.Text>{t('scene3d.pointCloud.comparison.onlyFitted')}</Typography.Text>
      )}
      {figures.legsThrough === null ? (
        <Typography.Text>{t('scene3d.pointCloud.comparison.legsTooCoarse', { cell })}</Typography.Text>
      ) : (
        figures.legs > 0 && (
          <Typography.Text>
            {t('scene3d.pointCloud.comparison.legsThrough', {
              through: whole(figures.legsThrough),
              legs: whole(figures.legs),
            })}
          </Typography.Text>
        )
      )}
      <Typography.Text type="secondary">
        {t('scene3d.pointCloud.comparison.caveat', { cell })}
      </Typography.Text>
    </Flex>
  );
}

/** What the colours mean, in words. The swatches stand on the viewer's own ground, where they were chosen. */
function Legend({ complete }: { complete: boolean }) {
  const { t } = useTranslation();
  const steps = [
    ...COMPARISON_STEPS.map(({ color, labelKey }) => ({ color, label: t(labelKey) })),
    ...(complete ? [{ color: NOT_SCANNED_COLOR, label: t('scene3d.pointCloud.comparison.step.notScanned') }] : []),
  ];
  return (
    <Flex vertical gap={4} data-testid="scan-comparison-legend">
      <Typography.Text type="secondary">{t('scene3d.pointCloud.comparison.legend')}</Typography.Text>
      <Flex gap="4px 12px" wrap>
        {steps.map(({ color, label }) => (
          <Flex key={color} gap={6} align="center">
            <span
              aria-hidden
              style={{ background: '#101014', padding: '5px 3px', borderRadius: 2, display: 'inline-flex' }}
            >
              <span style={{ background: color, width: 18, height: 3 }} />
            </span>
            <Typography.Text>{label}</Typography.Text>
          </Flex>
        ))}
      </Flex>
    </Flex>
  );
}

function StationLink({ name, onVisit }: { name: string; onVisit(station: string): void }) {
  return (
    <Button type="link" size="small" style={{ padding: 0, height: 'auto' }} onClick={() => onVisit(name)}>
      {name}
    </Button>
  );
}

function WorstStations({ stations, onVisit }: { stations: ComparedStation[]; onVisit(station: string): void }) {
  const { t, i18n } = useTranslation();
  if (stations.length === 0) {
    return null;
  }
  return (
    <Table
      size="small"
      pagination={false}
      rowKey="name"
      dataSource={stations}
      title={() => <Typography.Text strong>{t('scene3d.pointCloud.comparison.worst')}</Typography.Text>}
      columns={[
        {
          key: 'name',
          title: t('scene3d.pointCloud.comparison.station'),
          render: (_, { name }) => <StationLink name={name} onVisit={onVisit} />,
        },
        {
          key: 'distance',
          title: t('scene3d.pointCloud.comparison.distance'),
          align: 'right',
          render: (_, { distanceM }) =>
            t('scene3d.pointCloud.comparison.metres', { metres: formatFigure(distanceM, i18n.language, 2, 2) }),
        },
      ]}
      data-testid="scan-comparison-worst"
    />
  );
}

/** The legs that go through rock; pressing one goes to the station it starts from. */
function LegsThrough({ figures, onVisit }: { figures: Figures; onVisit(station: string): void }) {
  const { t } = useTranslation();
  if (figures.through.length === 0) {
    return null;
  }
  const listed = figures.through.slice(0, WORST_LISTED);
  return (
    <Flex vertical gap={4} data-testid="scan-comparison-through">
      <Typography.Text strong>{t('scene3d.pointCloud.comparison.through')}</Typography.Text>
      <Flex gap="4px 12px" wrap>
        {listed.map(({ from, to }, i) => (
          <Button
            key={i}
            type="link"
            size="small"
            style={{ padding: 0, height: 'auto' }}
            onClick={() => onVisit(from)}
          >
            {t('scene3d.pointCloud.comparison.leg', { from, to })}
          </Button>
        ))}
      </Flex>
      {figures.legsThrough !== null && figures.legsThrough > listed.length && (
        <Typography.Text type="secondary">
          {t('scene3d.pointCloud.comparison.moreLegs', { count: listed.length })}
        </Typography.Text>
      )}
    </Flex>
  );
}

/** The stations the scan was placed on, apart from the others: near by construction, so no finding. */
function Fitted({ figures, onVisit }: { figures: Figures; onVisit(station: string): void }) {
  const { t, i18n } = useTranslation();
  if (figures.fitted.length === 0) {
    return null;
  }
  const metres = (value: number) =>
    t('scene3d.pointCloud.comparison.metres', { metres: formatFigure(value, i18n.language, 2, 2) });
  return (
    <Flex vertical gap={4} data-testid="scan-comparison-fitted">
      <Typography.Text strong>{t('scene3d.pointCloud.comparison.fitted')}</Typography.Text>
      <Typography.Text type="secondary">
        {t('scene3d.pointCloud.comparison.fittedNote', { count: figures.fitted.length })}
      </Typography.Text>
      <Table
        size="small"
        pagination={false}
        rowKey="name"
        dataSource={figures.fitted}
        columns={[
          {
            key: 'name',
            title: t('scene3d.pointCloud.comparison.station'),
            render: (_, { name }) => <StationLink name={name} onVisit={onVisit} />,
          },
          {
            key: 'distance',
            title: t('scene3d.pointCloud.comparison.distance'),
            align: 'right',
            render: (_, { distanceM }) =>
              distanceM === null ? t('scene3d.pointCloud.comparison.notCovered') : metres(distanceM),
          },
          {
            key: 'residual',
            title: t('scene3d.pointCloud.comparison.residual'),
            align: 'right',
            render: (_, { residualM }) => metres(residualM),
          },
        ]}
      />
    </Flex>
  );
}
