// SPDX-License-Identifier: AGPL-3.0-or-later
import Feature from 'ol/Feature';
import GeoJSON from 'ol/format/GeoJSON';
import { Point } from 'ol/geom';
import VectorLayer from 'ol/layer/Vector';
import { fromLonLat } from 'ol/proj';
import VectorSource from 'ol/source/Vector';
import { Circle, Fill, Stroke, Style } from 'ol/style';
import { catchmentPalette } from './markerPalette.ts';
import { findOverlayLayer, getOverlayGroup } from './mapContext.ts';

export const CATCHMENT_LAYER_ID = 'terrain-catchment';

const source = new VectorSource();

const styles = [
  new Style({
    fill: new Fill({ color: catchmentPalette.fill }),
    stroke: new Stroke({ color: catchmentPalette.line, width: 2 }),
  }),
  new Style({
    image: new Circle({
      radius: 5,
      fill: new Fill({ color: catchmentPalette.line }),
      stroke: new Stroke({ color: catchmentPalette.casing, width: 2 }),
    }),
    // Only the place itself is marked, not every corner of the outline.
    geometry: (feature) => (feature.getGeometry() instanceof Point ? (feature.getGeometry() as Point) : undefined),
  }),
];

/** The features the layer is drawing, so what it draws can be asserted without a canvas. */
export function getCatchmentSource(): VectorSource {
  return source;
}

/** Shows a catchment and the cell it was taken from, replacing what was shown; null takes it away. */
export function showCatchment(
  catchment: { outline: { type: string; coordinates: unknown }; longitude: number; latitude: number } | null,
): void {
  source.clear(true);
  if (catchment === null) return;
  if (!findOverlayLayer(CATCHMENT_LAYER_ID)) {
    const layer = new VectorLayer({ source, style: styles });
    layer.set('id', CATCHMENT_LAYER_ID);
    getOverlayGroup().getLayers().push(layer);
  }
  source.addFeatures([
    new Feature(
      new GeoJSON().readGeometry(catchment.outline, {
        dataProjection: 'EPSG:4326',
        featureProjection: 'EPSG:3857',
      }),
    ),
    new Feature(new Point(fromLonLat([catchment.longitude, catchment.latitude]))),
  ]);
}
