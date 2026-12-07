// SPDX-License-Identifier: AGPL-3.0-or-later
import type { FeatureLike } from 'ol/Feature';
import { Circle as CircleStyle, Fill, Stroke, Style, Text } from 'ol/style';
import { tripPalette as palette } from '../../map/markerPalette.ts';

/** How a camp's map draws each kind of mark, and how its legend names and shows them. */

const AREA_COLOUR = '#7a5195';

const areaStyle = new Style({
  stroke: new Stroke({ color: AREA_COLOUR, width: 2, lineDash: [6, 6] }),
  fill: new Fill({ color: 'rgba(122, 81, 149, 0.12)' }),
});

const tripStyle = new Style({
  image: new CircleStyle({
    radius: 6,
    fill: new Fill({ color: palette.sketch }),
    stroke: new Stroke({ color: palette.stroke, width: 2 }),
  }),
  stroke: new Stroke({ color: palette.sketch, width: 3 }),
  fill: new Fill({ color: palette.sketchFill }),
});

const entranceStyle = new Style({
  image: new CircleStyle({
    radius: 5,
    fill: new Fill({ color: palette.meeting }),
    stroke: new Stroke({ color: '#fff', width: 2 }),
  }),
});

/** One labelled style per cave name, so a redraw does not build a style per entrance per frame. */
const entranceStyles = new Map<string, Style>();

/**
 * An entrance carries the name of its cave beside it: two coloured dots on a background said
 * nothing of which caves the camp reached, and tapping each was the only way to find out.
 */
function entranceStyleFor(feature: FeatureLike): Style {
  const label = (feature.get('caveName') as string | null | undefined) ?? (feature.get('name') as string | null | undefined);
  if (!label) return entranceStyle;
  let style = entranceStyles.get(label);
  if (style === undefined) {
    style = new Style({
      image: entranceStyle.getImage() ?? undefined,
      text: new Text({
        text: label,
        font: '12px sans-serif',
        offsetY: -14,
        fill: new Fill({ color: '#1f1f1f' }),
        stroke: new Stroke({ color: '#fff', width: 3 }),
      }),
    });
    entranceStyles.set(label, style);
  }
  return style;
}

export const styleFor = (feature: FeatureLike): Style => {
  switch (feature.get('kind')) {
    case 'area':
      return areaStyle;
    case 'entrance':
      return entranceStyleFor(feature);
    default:
      return tripStyle;
  }
};

export type MarkKind = 'area' | 'trip' | 'entrance';
export const MARK_KINDS: readonly MarkKind[] = ['area', 'trip', 'entrance'];

export const LEGEND_KEYS: Record<MarkKind, string> = {
  area: 'expeditions.mapLegend.area',
  trip: 'expeditions.mapLegend.trip',
  entrance: 'expeditions.mapLegend.entrance',
};

/** The swatch a legend row shows for each kind, matching how the map draws it. */
export const SWATCH: Record<MarkKind, { background: string; border: string; borderRadius: string }> = {
  area: { background: 'rgba(122, 81, 149, 0.12)', border: `2px dashed ${AREA_COLOUR}`, borderRadius: '2px' },
  trip: { background: palette.sketch, border: `2px solid ${palette.stroke}`, borderRadius: '50%' },
  entrance: { background: palette.meeting, border: '2px solid #fff', borderRadius: '50%' },
};
