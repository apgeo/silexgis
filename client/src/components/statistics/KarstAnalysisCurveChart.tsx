// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMemo } from 'react';
import { theme } from 'antd';
import type { EChartsOption } from 'echarts';
import { useTranslation } from 'react-i18next';

import type { KarstAnalysisCurve } from '../../api/hooks.ts';
import { formatSignificant } from '../../i18n/numberFormat.ts';
import { axisStyle, paletteFor, themedTooltip } from './chartTheme.ts';
import { useECharts } from './useECharts.ts';

/**
 * The curve a fitted exponent was read off, on two logarithmic axes: the measured points, those the
 * line was put through filled and the others hollow, and the line over the stretch it was fitted to
 * and no further. The figure is that line's slope, so a reader can see here whether the points lie
 * on a line at all.
 */
export default function KarstAnalysisCurveChart({ kind, curve }: { kind: string; curve: KarstAnalysisCurve }) {
  const { t, i18n } = useTranslation();
  const { token } = theme.useToken();

  const option = useMemo<EChartsOption>(() => {
    const palette = paletteFor(token);
    // Nought and less have no place on a logarithmic axis; the fit left them out as well.
    const points = curve.points.flatMap((point, index) =>
      typeof point.x === 'number' && typeof point.y === 'number' && point.x > 0 && point.y > 0
        ? [{ x: point.x, y: point.y, fitted: index >= curve.fitFrom && index < curve.fitTo }]
        : [],
    );
    const { slope, intercept } = curve;
    const fitted = points.filter((point) => point.fitted).map((point) => point.x);
    const line =
      typeof slope === 'number' && typeof intercept === 'number' && fitted.length > 1
        ? [Math.min(...fitted), Math.max(...fitted)].map((x) => [x, 10 ** (intercept + slope * Math.log10(x))])
        : [];
    const axis = (which: 'x' | 'y') => ({
      type: 'log' as const,
      name: t(`statistics.analyses.axis.${kind}.${which}`),
      nameLocation: 'middle' as const,
      ...axisStyle(token),
    });
    return {
      grid: { left: 72, right: 16, top: 32, bottom: 48 },
      legend: { top: 0, textStyle: { color: palette.axisLabel } },
      xAxis: { ...axis('x'), nameGap: 28 },
      yAxis: { ...axis('y'), nameGap: 52 },
      series: [
        {
          type: 'scatter',
          name: t('statistics.analyses.points'),
          symbolSize: 8,
          itemStyle: { color: palette.series[0] },
          data: points.map((point) => ({
            value: [point.x, point.y],
            ...(point.fitted ? {} : { itemStyle: { color: 'transparent', borderColor: palette.series[0] } }),
          })),
        },
        {
          type: 'line',
          name: t('statistics.analyses.fit'),
          showSymbol: false,
          lineStyle: { color: palette.series[1] },
          itemStyle: { color: palette.series[1] },
          data: line,
        },
      ],
      tooltip: {
        ...themedTooltip(palette),
        trigger: 'item',
        formatter: (params: unknown) => {
          const [x, y] = (params as { value: number[] }).value;
          return `${formatSignificant(x, i18n.language)} · ${formatSignificant(y, i18n.language)}`;
        },
      },
    };
  }, [curve, kind, token, t, i18n.language]);

  const container = useECharts(option);
  return <div ref={container} data-testid="karst-analysis-curve" style={{ width: '100%', height: 280 }} />;
}
