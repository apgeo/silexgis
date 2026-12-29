// SPDX-License-Identifier: AGPL-3.0-or-later
import WebGLTileLayer, { type Style as WebGLTileStyle } from 'ol/layer/WebGLTile';
import GeoTIFF from 'ol/source/GeoTIFF';
import type { TerrainFlowPicture, TerrainFlowProduct, TerrainFlowResultInfo } from '../api/hooks/terrainFlow.ts';
import { getOverlayGroup } from './mapContext.ts';

/** The pictures of water-flow runs, under a prefix of their own so no other pass removes them. */
export const TERRAIN_FLOW_LAYER_PREFIX = 'terrain-flow:';

/** The id of the one map layer a run is drawn as, whichever of its pictures is shown. */
export function terrainFlowLayerId(resultId: string): string {
  return `${TERRAIN_FLOW_LAYER_PREFIX}${resultId}`;
}

/**
 * The colours of each picture, as evenly spaced stops from its low end to its high end. The legend
 * is painted from the same lists.
 *
 * Drained ground and wetness run one way, pale to dark. A curvature has a middle that means
 * something, level ground, so it runs from one hue through white to another; the server sends it a
 * range with nought exactly halfway.
 */
export const TERRAIN_FLOW_COLOURS: Readonly<Record<TerrainFlowProduct, readonly string[]>> = {
  accumulation: ['#f7fbff', '#c6dbef', '#6baed6', '#2171b5', '#08306b'],
  wetness: ['#f6eff7', '#bdc9e1', '#67a9cf', '#1c9099', '#016c59'],
  planCurvature: ['#2166ac', '#92c5de', '#f7f7f7', '#f4a582', '#b2182b'],
  profileCurvature: ['#2166ac', '#92c5de', '#f7f7f7', '#f4a582', '#b2182b'],
};

/** Above this a cell holds a value; the number that stands for "no answer" is far below it. */
const NO_ANSWER_BELOW = -9000;

/** How a picture is coloured: its stops spread over its own range, and clear where it has no answer. */
export function terrainFlowStyle(picture: Pick<TerrainFlowPicture, 'product' | 'low' | 'high'>): WebGLTileStyle {
  const colours = TERRAIN_FLOW_COLOURS[picture.product];
  const step = (picture.high - picture.low) / (colours.length - 1);
  return {
    color: [
      'case',
      ['<', ['band', 1], NO_ANSWER_BELOW],
      [0, 0, 0, 0],
      [
        'interpolate',
        ['linear'],
        ['band', 1],
        ...colours.flatMap((colour, i) => [picture.low + i * step, colour]),
      ],
    ],
  };
}

// The stored values at the nearest cell: a blend with the no-answer value beside an area's edge
// would be a number that is neither.
function sourceFor(url: string): GeoTIFF {
  return new GeoTIFF({ sources: [{ url }], normalize: false, interpolate: false });
}

/** Reconciles the runs on the map with the picture chosen of each, and applies their opacity. */
export function syncTerrainFlowLayers(
  results: readonly TerrainFlowResultInfo[],
  shown: Readonly<Record<string, TerrainFlowProduct>>,
  opacityByLayerId: ReadonlyMap<string, number>,
): void {
  const wanted = new globalThis.Map<string, { name: string; picture: TerrainFlowPicture; url: string }>();
  for (const result of results) {
    const picture = result.pictures.find((candidate) => candidate.product === shown[result.id]);
    if (result.status !== 'ready' || !picture?.url) continue;
    wanted.set(terrainFlowLayerId(result.id), { name: result.areaName ?? '', picture, url: picture.url });
  }

  const overlays = getOverlayGroup().getLayers();
  for (const layer of [...overlays.getArray()]) {
    const id = layer.get('id') as string | undefined;
    if (!id?.startsWith(TERRAIN_FLOW_LAYER_PREFIX)) continue;
    // Another picture of the same run has another range and other colours, so it is another layer.
    if (wanted.get(id)?.picture.product !== layer.get('product')) {
      overlays.remove(layer);
    }
  }

  for (const [layerId, { name, picture, url }] of wanted) {
    const opacity = opacityByLayerId.get(layerId) ?? 0.7;
    const existing = overlays.getArray().find((layer) => layer.get('id') === layerId);
    if (existing) {
      existing.setOpacity(opacity);
      // The signature in the address expires; a layer keeping the old one would stop filling in.
      if (existing.get('url') !== url) {
        existing.set('url', url);
        (existing as WebGLTileLayer).setSource(sourceFor(url));
      }
      continue;
    }

    const layer = new WebGLTileLayer({ source: sourceFor(url), style: terrainFlowStyle(picture), opacity });
    layer.set('id', layerId);
    layer.set('name', name);
    layer.set('product', picture.product);
    layer.set('url', url);
    // Beneath every vector overlay: caves and outlines are read against it.
    overlays.insertAt(0, layer);
  }
}
