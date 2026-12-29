// SPDX-License-Identifier: AGPL-3.0-or-later
import { LeftOutlined, RightOutlined } from '@ant-design/icons';
import { Select, Space, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import type { TerrainDerivativeLayerInfo } from '../../api/hooks.ts';
import Button from '../Button.tsx';
import { compassPointOf, hillshadeSets, stepDirection, type HillshadeSet } from './hillshadeDirections.ts';

interface Props {
  derivatives: readonly TerrainDerivativeLayerInfo[];
  visibleIds: readonly string[];
  /** Draws one picture in the place of the others named, or only takes those off when it is null. */
  onSwap: (shownId: string | null, hiddenIds: string[]) => void;
}

/**
 * Steps the map through shaded reliefs of the same ground lit from different directions.
 *
 * A line in the ground that runs along the light disappears under it, so one picture never shows
 * every fracture or every row of dolines; turning the light is how they are found. The switch
 * changes which of the pictures that exist is drawn and computes nothing, and it always leaves one
 * of them drawn, because two reliefs over each other are neither.
 */
export default function HillshadeDirectionSwitch({ derivatives, visibleIds, onSwap }: Props) {
  const sets = hillshadeSets(derivatives);
  return sets.map((set) => (
    <DirectionRow key={set.key} set={set} told={sets.length > 1} visibleIds={visibleIds} onSwap={onSwap} />
  ));
}

function DirectionRow({
  set,
  told,
  visibleIds,
  onSwap,
}: {
  set: HillshadeSet;
  /** Whether the row says how its light stands, which matters once there is a second row. */
  told: boolean;
  visibleIds: readonly string[];
  onSwap: Props['onSwap'];
}) {
  const { t } = useTranslation();
  const shown = set.directions.find((each) => visibleIds.includes(each.id));

  const labelOf = (azimuthDegrees: number): string => {
    const point = compassPointOf(azimuthDegrees);
    return point === null
      ? `${azimuthDegrees}°`
      : `${t(`terrain.directions.compass.${point}`)} · ${azimuthDegrees}°`;
  };

  const show = (id: string | null) => {
    onSwap(id, set.directions.filter((each) => each.id !== id).map((each) => each.id));
  };

  return (
    <div data-testid="hillshade-directions" style={{ marginTop: 8 }}>
      <Typography.Text>{t('terrain.directions.title')}</Typography.Text>
      {told && (
        <Typography.Text type="secondary" className="hint-text">
          {' '}
          {t('terrain.derivativeList.params.altitude', { degrees: set.altitudeDegrees })}
          {' · '}
          {t('terrain.derivativeList.params.zFactor', { factor: set.zFactor })}
        </Typography.Text>
      )}
      <div>
        <Space.Compact>
          <Button
            size="small"
            icon={<LeftOutlined />}
            aria-label={t('terrain.directions.previous')}
            data-testid="hillshade-direction-previous"
            onClick={() => show(stepDirection(set, shown?.id, -1).id)}
          />
          <Select
            size="small"
            allowClear
            style={{ width: 130 }}
            data-testid="hillshade-direction-select"
            aria-label={t('terrain.directions.title')}
            placeholder={t('terrain.directions.none')}
            value={shown?.id}
            onChange={(id: string | undefined) => show(id ?? null)}
            options={set.directions.map((each) => ({
              value: each.id,
              label: labelOf(each.azimuthDegrees),
            }))}
          />
          <Button
            size="small"
            icon={<RightOutlined />}
            aria-label={t('terrain.directions.next')}
            data-testid="hillshade-direction-next"
            onClick={() => show(stepDirection(set, shown?.id, 1).id)}
          />
        </Space.Compact>
      </div>
      <Typography.Text type="secondary" className="hint-text">
        {t('terrain.directions.hint')}
      </Typography.Text>
    </div>
  );
}
