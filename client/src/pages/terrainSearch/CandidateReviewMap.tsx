// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useRef } from 'react';
import { Flex, Typography } from 'antd';
import Feature from 'ol/Feature';
import GeoJSON from 'ol/format/GeoJSON';
import { containsExtent, getHeight, getWidth } from 'ol/extent';
import type { Geometry, Polygon } from 'ol/geom';
import Point from 'ol/geom/Point';
import VectorLayer from 'ol/layer/Vector';
import type WebGLTileLayer from 'ol/layer/WebGLTile';
import { fromLonLat } from 'ol/proj';
import VectorSource from 'ol/source/Vector';
import { Circle as CircleStyle, Fill, Stroke, Style } from 'ol/style';
import { useTranslation } from 'react-i18next';
import type { TerrainDerivativeLayerInfo } from '../../api/hooks.ts';
import type { TerrainCandidate, TerrainCandidateState } from '../../api/hooks/terrainSearch.ts';
import { useSmallMap } from '../../components/map/useSmallMap.ts';
import { terrainDerivativeMapLayers } from '../../map/terrainDerivativeLayers.ts';

/** Until a candidate is framed; never seen for longer than the list takes to arrive. */
const START: [number, number] = [25.6, 45.65];

/** One colour per state, told apart in grey as well: the undecided stand out and the rejected recede. */
const STATE_COLOURS: Record<TerrainCandidateState, string> = {
  new: '#fa8c16',
  accepted: '#237804',
  rejected: '#8c8c8c',
  unsure: '#722ed1',
};

const STATES = ['new', 'accepted', 'unsure', 'rejected'] as const;

/** Under this many pixels across, an outline cannot be judged and the map moves in on it. */
const LEAST_PIXELS = 40;

interface Props {
  candidates: readonly TerrainCandidate[];
  focusedId: string | null;
  onPick: (id: string) => void;
  /** The picture of the ground drawn under the outlines, or null for the background map alone. */
  picture: TerrainDerivativeLayerInfo | null;
}

/**
 * The outlines of a search over the ground they were found in, the one the list is on drawn
 * heavier with its lowest point.
 */
export default function CandidateReviewMap({ candidates, focusedId, onPick, picture }: Props) {
  const { t } = useTranslation();
  const source = useRef(new VectorSource<Feature<Geometry>>());
  const pick = useRef(onPick);
  pick.current = onPick;

  const { targetRef, map, ready, frame } = useSmallMap({
    center: START,
    zoom: 8,
    layers: () => [new VectorLayer({ source: source.current, style: styleOf, zIndex: 10 })],
    onCreate: (instance) => {
      instance.on('singleclick', (event) => {
        // The smallest under the pointer: a hollow inside a wider one is drawn over by it.
        const hit = instance
          .getFeaturesAtPixel(event.pixel, { hitTolerance: 4 })
          .filter((feature) => feature.get('candidateId') !== undefined)
          .sort((a, b) => (a.get('area') as number) - (b.get('area') as number))[0];
        if (hit) {
          pick.current(hit.get('candidateId') as string);
        }
      });
    },
  });

  useEffect(() => {
    const format = new GeoJSON();
    source.current.clear();
    source.current.addFeatures(
      candidates.map((candidate) => {
        const outline = new Feature<Geometry>(
          format.readGeometry(candidate.outline, {
            dataProjection: 'EPSG:4326',
            featureProjection: 'EPSG:3857',
          }) as Polygon,
        );
        outline.setId(candidate.id);
        outline.set('candidateId', candidate.id);
        outline.set('state', candidate.state);
        outline.set('area', candidate.areaM2);
        outline.set('lowest', fromLonLat([candidate.longitude, candidate.latitude]));
        return outline;
      }),
    );
  }, [candidates]);

  // The camera is framed on the whole list once, then follows the candidate being looked at — but
  // only as far as it has to, so that a scale the reader has chosen is kept from one to the next.
  const listKey = candidates.length === 0 ? '' : 'list';
  useEffect(() => {
    if (ready && listKey !== '') {
      frame(listKey, source.current.getExtent());
    }
  }, [ready, listKey, frame]);

  useEffect(() => {
    source.current.forEachFeature((feature) => {
      const focused = feature.getId() === focusedId;
      if (Boolean(feature.get('focused')) !== focused) {
        feature.set('focused', focused);
      }
    });
    const instance = map.current;
    const geometry = focusedId === null ? undefined : source.current.getFeatureById(focusedId)?.getGeometry();
    const size = instance?.getSize();
    if (!instance || !geometry || !size) {
      return;
    }
    const view = instance.getView();
    const extent = geometry.getExtent();
    const pixels = Math.max(getWidth(extent), getHeight(extent)) / (view.getResolution() ?? 1);
    if (pixels < LEAST_PIXELS || !containsExtent(view.calculateExtent(size), extent)) {
      view.fit(extent, { padding: [90, 90, 90, 90], maxZoom: 19, duration: 200 });
    }
  }, [focusedId, candidates, ready, map]);

  // Rebuilt when an address changes, not only when another picture is chosen: each carries a
  // signature that lapses, after which the picture would stop filling in as the reader moves.
  const pictureKey = picture ? picture.rasters.map((raster) => raster.url).join('|') : '';
  useEffect(() => {
    const instance = map.current;
    if (!ready || !instance || !picture) {
      return;
    }
    const layers: WebGLTileLayer[] = terrainDerivativeMapLayers(picture);
    layers.forEach((layer) => {
      layer.setZIndex(5);
      instance.addLayer(layer);
    });
    return () => {
      layers.forEach((layer) => {
        // The map may have gone first and taken its layers with it.
        map.current?.removeLayer(layer);
        layer.dispose();
      });
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps -- the picture is named by its addresses
  }, [ready, pictureKey, map]);

  return (
    <>
      <div ref={targetRef} style={{ height: 560, width: '100%' }} data-testid="terrain-candidate-map" />
      <Flex wrap gap={12} style={{ marginTop: 6 }} data-testid="terrain-candidate-legend">
        {STATES.map((state) => (
          <Flex key={state} align="center" gap={4}>
            <span aria-hidden className="import-legend-swatch" style={{ background: STATE_COLOURS[state] }} />
            <Typography.Text type="secondary" className="hint-text">{t(`terrainSearch.states.${state}`)}</Typography.Text>
          </Flex>
        ))}
      </Flex>
    </>
  );
}

function styleOf(feature: { get: (key: string) => unknown }): Style | Style[] {
  const colour = STATE_COLOURS[feature.get('state') as TerrainCandidateState];
  if (!feature.get('focused')) {
    return new Style({
      stroke: new Stroke({ color: colour, width: 1.5 }),
      fill: new Fill({ color: 'rgba(255, 255, 255, 0.01)' }),
    });
  }
  return [
    // White under the colour, so the line is seen on dark and on pale ground alike.
    new Style({ stroke: new Stroke({ color: '#fff', width: 6 }), zIndex: 1 }),
    new Style({
      stroke: new Stroke({ color: colour, width: 3 }),
      fill: new Fill({ color: 'rgba(255, 255, 255, 0.01)' }),
      zIndex: 2,
    }),
    new Style({
      geometry: new Point(feature.get('lowest') as number[]),
      image: new CircleStyle({
        radius: 4,
        fill: new Fill({ color: colour }),
        stroke: new Stroke({ color: '#fff', width: 1.5 }),
      }),
      zIndex: 3,
    }),
  ];
}
