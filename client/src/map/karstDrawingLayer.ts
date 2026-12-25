// SPDX-License-Identifier: AGPL-3.0-or-later
import Feature, { type FeatureLike } from 'ol/Feature';
import { LineString } from 'ol/geom';
import VectorLayer from 'ol/layer/Vector';
import { fromLonLat } from 'ol/proj';
import VectorSource from 'ol/source/Vector';
import { Stroke, Style } from 'ol/style';
import { getKarstDrawing, onKarstDrawingChanged, type KarstDrawing, type KarstDrawingKind } from '../workspace/karstDrawing.ts';
import { karstDrawingPalette as palette } from './markerPalette.ts';

export const KARST_DRAWING_LAYER_ID = 'karst-drawing';

const source = new VectorSource();
let layer: VectorLayer | null = null;
let lastDrawn: KarstDrawing | null = null;

/** The features the layer is drawing, so what it draws can be asserted without a canvas. */
export function getKarstDrawingSource(): VectorSource {
  return source;
}

export function createKarstDrawingLayer(): VectorLayer {
  // Stacking comes from the overlay group's collection order, not a fixed zIndex.
  layer = new VectorLayer({ source, style: legStyle });
  layer.set('id', KARST_DRAWING_LAYER_ID);
  return layer;
}

/**
 * The colour of one leg. A sector's number is a name and not an amount: the hue turns by the golden
 * angle from one to the next, so that however many there are no two following ones look alike.
 */
export function karstLegColour(
  kind: KarstDrawingKind,
  value: number | null,
  top: number,
  ramp: readonly string[] = palette.ramp,
): string {
  if (value === null || (kind === 'flow' && value <= 0)) return palette.none;
  if (kind === 'sectors') return `hsl(${Math.round((210 + value * 137.508) % 360)}, 70%, ${value % 2 === 0 ? 38 : 50}%)`;
  const step = Math.min(ramp.length - 1, Math.floor((Math.max(0, value) / top) * ramp.length));
  return ramp[step]!;
}

/**
 * Keeps the layer showing the analysis last asked for, one asked for before the map was opened
 * included. Returns a detach function.
 */
export function attachKarstDrawing(): () => void {
  draw();
  return onKarstDrawingChanged(draw);
}

function draw(): void {
  source.clear(true);
  const drawing = getKarstDrawing();
  // One just asked for is shown, also where the layer was switched off under an earlier one. Coming back
  // to the map with the same one leaves the layer as it was.
  if (drawing && drawing !== lastDrawn) layer?.setVisible(true);
  lastDrawn = drawing;
  if (!drawing) return;
  source.addFeatures(
    drawing.legs.map((drawn) => {
      const { line } = drawn;
      const value = drawn[drawing.figure ?? 'value'] ?? null;
      const leg = new Feature({ geometry: new LineString(line.map(([lon, lat]) => fromLonLat([lon!, lat!]))) });
      leg.set('colour', karstLegColour(drawing.kind, value, drawing.top));
      // An estimate is never drawn like something measured.
      leg.set('dashed', drawing.kind === 'passage-size-estimate' && value !== null);
      // What carries nothing or was not measured lies under what was.
      leg.set('rank', value === null ? -1 : value);
      return leg;
    }),
  );
}

function legStyle(feature: FeatureLike): Style[] {
  const colour = feature.get('colour') as string;
  const rank = feature.get('rank') as number;
  const lineDash = feature.get('dashed') ? [8, 7] : undefined;
  const width = colour === palette.none ? 2 : 4;
  return [
    new Style({ stroke: new Stroke({ color: palette.casing, width: width + 3 }), zIndex: -2 }),
    new Style({ stroke: new Stroke({ color: colour, width, lineDash, lineCap: lineDash ? 'butt' : 'round' }), zIndex: rank }),
  ];
}
