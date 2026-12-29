// SPDX-License-Identifier: AGPL-3.0-or-later
import { Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import type { TerrainFlowPicture } from '../../api/hooks/terrainFlow.ts';
import { formatSignificant } from '../../i18n/numberFormat.ts';
import { TERRAIN_FLOW_COLOURS } from '../../map/terrainFlowLayers.ts';
import { groundText } from './terrainFlowText.ts';

/**
 * The key to one picture of a water-flow run: its colours, what each end of them stands for with
 * the value there, and one sentence saying how to read it. The sentence of a curvature says which
 * way its sign runs, since both conventions are in use.
 */
export default function TerrainFlowLegend({ picture }: { picture: TerrainFlowPicture }) {
  const { t, i18n } = useTranslation();
  const ramp = `linear-gradient(to right, ${TERRAIN_FLOW_COLOURS[picture.product].join(', ')})`;
  // Drained ground is stored as a logarithm of square metres and read as an area.
  const value = (stored: number) =>
    picture.product === 'accumulation'
      ? groundText(t, i18n.language, 10 ** stored)
      : picture.product === 'wetness'
        ? formatSignificant(stored, i18n.language, 3)
        : t('terrainFlow.legend.perMetre', { value: formatSignificant(stored, i18n.language, 2) });

  return (
    <div data-testid="terrain-flow-legend" style={{ flexBasis: '100%', paddingLeft: 24 }}>
      <div
        aria-hidden
        style={{ height: 10, borderRadius: 2, background: ramp, border: '1px solid rgba(0, 0, 0, 0.25)' }}
      />
      <div style={{ display: 'flex', justifyContent: 'space-between', gap: 8 }}>
        <Typography.Text className="hint-text">
          {t(`terrainFlow.legend.${picture.product}.low`, { value: value(picture.low) })}
        </Typography.Text>
        <Typography.Text className="hint-text" style={{ textAlign: 'right' }}>
          {t(`terrainFlow.legend.${picture.product}.high`, { value: value(picture.high) })}
        </Typography.Text>
      </div>
      <Typography.Text type="secondary" className="hint-text">
        {t(`terrainFlow.legend.${picture.product}.hint`)}
      </Typography.Text>
    </div>
  );
}
