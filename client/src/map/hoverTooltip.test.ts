// SPDX-License-Identifier: AGPL-3.0-or-later
import Feature from 'ol/Feature';
import VectorLayer from 'ol/layer/Vector';
import Map from 'ol/Map';
import MapBrowserEvent from 'ol/MapBrowserEvent';
import VectorSource from 'ol/source/Vector';
import View from 'ol/View';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ENTRANCE_LAYER_ID } from './entranceLayer.ts';
import { attachHoverTooltip, setHoverLabelsSuppressed } from './hoverTooltip.ts';
import { attachPassageDepthLoader, setPassageDepthEnabled } from './passageDepthLayer.ts';
import i18n from '../i18n';

/**
 * The name label that follows the cursor over the map. While the map's context menu is open the
 * label would sit on top of the menu's entries and hide the one under the cursor, so the menu
 * asks for the labels to be held back until it closes.
 */
const targets: HTMLDivElement[] = [];

function mountedMap(): Map {
  const target = document.createElement('div');
  document.body.appendChild(target);
  targets.push(target);
  return new Map({ target, view: new View({ center: [0, 0], zoom: 3 }) });
}

afterEach(() => {
  for (const t of targets.splice(0)) t.remove();
});

function labelOverlay(map: Map) {
  const overlay = map
    .getOverlays()
    .getArray()
    .find((o) => o.getElement()?.classList.contains('map-hover-tooltip'));
  expect(overlay).toBeDefined();
  return overlay!;
}

describe('the hover label while the context menu is open', () => {
  it('takes a label already on screen down as the menu opens', () => {
    const map = mountedMap();
    const detach = attachHoverTooltip(map);
    const overlay = labelOverlay(map);
    overlay.setPosition([10, 10]); // a label showing when the right-click came
    setHoverLabelsSuppressed(map, true);
    expect(overlay.getPosition()).toBeUndefined();
    detach();
  });

  it('puts up no label while the menu is open, and goes back to labelling once it is shut', () => {
    const map = mountedMap();
    const detach = attachHoverTooltip(map);
    const overlay = labelOverlay(map);
    // The cursor is over a named entrance: without the menu, this pointer move labels it.
    const entrance = new Feature({ name: 'Entrance A' });
    const entranceLayer = new VectorLayer({ source: new VectorSource() });
    entranceLayer.set('id', ENTRANCE_LAYER_ID);
    map.forEachFeatureAtPixel = ((_pixel: unknown, callback: (f: Feature, l: VectorLayer) => unknown) => {
      callback(entrance, entranceLayer);
    }) as unknown as Map['forEachFeatureAtPixel'];
    const move = () => {
      const event = new MapBrowserEvent('pointermove', map, new MouseEvent('pointermove') as PointerEvent);
      event.coordinate = [10, 10];
      event.pixel = [5, 5];
      map.dispatchEvent(event);
    };

    setHoverLabelsSuppressed(map, true);
    move();
    expect(overlay.getPosition()).toBeUndefined();

    setHoverLabelsSuppressed(map, false);
    move();
    expect(overlay.getPosition()).toEqual([10, 10]);
    expect(overlay.getElement()?.textContent).toBe('Entrance A');
    detach();
  });
});

describe('the rock over a coloured passage', () => {
  it('is said on its own, and under the name of whatever lies over the passage', async () => {
    await i18n.changeLanguage('en');
    const map = mountedMap();
    const detach = attachHoverTooltip(map);
    const overlay = labelOverlay(map);
    // Invented passage running north through the place the cursor is put.
    const detachLoader = attachPassageDepthLoader(map, async () => ({
      hasTerrain: true,
      classEdgesM: [0, 10, 25],
      caveCount: 1,
      truncated: false,
      maxCaves: 25,
      lines: [{ caveId: '00000000-0000-0000-0000-000000000001', depthClass: 1, paths: [[[0, -0.01], [0, 0.01]]] }],
    }));
    map.setSize([400, 300]);
    setPassageDepthEnabled(true);

    let named: Feature | null = null;
    const layer = new VectorLayer({ source: new VectorSource() });
    layer.set('id', ENTRANCE_LAYER_ID);
    map.forEachFeatureAtPixel = ((_pixel: unknown, callback: (f: Feature, l: VectorLayer) => unknown) => {
      if (named) callback(named, layer);
    }) as unknown as Map['forEachFeatureAtPixel'];
    const move = () => {
      const event = new MapBrowserEvent('pointermove', map, new MouseEvent('pointermove') as PointerEvent);
      event.coordinate = [0, 0];
      event.pixel = [5, 5];
      map.dispatchEvent(event);
    };

    await vi.waitFor(() => {
      move();
      expect(overlay.getElement()?.textContent).toBe('0 – 10 m of rock over this passage');
    });
    // A click on the line opens nothing, so the cursor does not promise it does.
    expect(map.getTargetElement().style.cursor).toBe('');

    named = new Feature({ name: 'Entrance A' });
    move();
    expect(overlay.getElement()?.textContent).toBe('Entrance A\n0 – 10 m of rock over this passage');

    setPassageDepthEnabled(false);
    detachLoader();
    detach();
  });
});
