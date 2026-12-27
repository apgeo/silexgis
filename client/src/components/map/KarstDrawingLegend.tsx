// SPDX-License-Identifier: AGPL-3.0-or-later
import { useSyncExternalStore } from 'react';
import { CloseOutlined } from '@ant-design/icons';
import { Segmented, Typography } from 'antd';
import { useTranslation } from 'react-i18next';

import { formatFigure } from '../../i18n/numberFormat.ts';
import { karstDrawingPalette as palette } from '../../map/markerPalette.ts';
import {
  getKarstDrawing,
  onKarstDrawingChanged,
  setKarstDrawing,
  type KarstDrawing,
  type KarstDrawingFigure,
} from '../../workspace/karstDrawing.ts';
import Button from '../Button.tsx';
import './KarstDrawingLegend.css';

/**
 * What the colours of an analysed passage network mean, and the way to take it off the map again.
 *
 * On the map itself and not in the layer panel: the drawing was asked for on another page, and a map
 * that opens with coloured lines on it has to say what they are to somebody whose panel is closed.
 */
export default function KarstDrawingLegend() {
  const { t } = useTranslation();
  const drawing = useSyncExternalStore(onKarstDrawingChanged, getKarstDrawing);
  if (!drawing) return null;

  return (
    <div className="map-karst-legend" data-testid="map-karst-legend">
      <div className="map-karst-legend-head">
        <Typography.Text strong>
          {t(`map.karstDrawing.title.${drawing.kind}`)} — {drawing.caveName}
        </Typography.Text>
        <Button
          type="text"
          size="small"
          icon={<CloseOutlined />}
          aria-label={t('map.karstDrawing.close')}
          onClick={() => setKarstDrawing(null)}
          data-testid="map-karst-legend-close"
        />
      </div>
      <KarstDrawingKey drawing={drawing} ramp={palette.ramp} onFigure={(figure) => setKarstDrawing({ ...drawing, figure })} />
    </div>
  );
}

/** The scale of a drawing with what it means, and for an estimate the choice of the figure drawn. */
export function KarstDrawingKey({
  drawing,
  ramp,
  onFigure,
}: {
  drawing: KarstDrawing;
  ramp: readonly string[];
  onFigure: (figure: KarstDrawingFigure) => void;
}) {
  const { t, i18n } = useTranslation();
  const { kind, top } = drawing;
  const share = 100 / ramp.length;
  const bands = ramp.map((colour, i) => `${colour} ${i * share}% ${(i + 1) * share}%`).join(', ');

  return (
    <>
      {kind === 'passage-size-estimate' && (
        <Segmented<KarstDrawingFigure>
          size="small"
          aria-label={t('map.karstDrawing.figureLabel')}
          value={drawing.figure ?? 'value'}
          onChange={onFigure}
          options={(['low', 'value', 'high'] as const).map((value) => ({ value, label: t(`map.karstDrawing.figure.${value}`) }))}
          data-testid="map-karst-legend-figure"
        />
      )}
      {kind !== 'sectors' && (
        <>
          <div aria-hidden className="map-karst-legend-ramp" style={{ background: `linear-gradient(to right, ${bands})` }} />
          <div className="map-karst-legend-ends">
            <Typography.Text className="hint-text">{kind === 'flow' ? '0%' : '0 m'}</Typography.Text>
            <Typography.Text className="hint-text">
              {kind === 'flow' ? '100%' : t('map.karstDrawing.orMore', { value: formatFigure(top, i18n.language, 1) })}
            </Typography.Text>
          </div>
        </>
      )}
      <Typography.Text type="secondary" className="hint-text">
        {t(`map.karstDrawing.note.${kind}`)}
      </Typography.Text>
    </>
  );
}
