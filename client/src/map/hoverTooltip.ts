// SPDX-License-Identifier: AGPL-3.0-or-later
import type Map from 'ol/Map';
import type MapBrowserEvent from 'ol/MapBrowserEvent';
import type { ObjectEvent } from 'ol/Object';
import Overlay from 'ol/Overlay';
import { ENTRANCE_LAYER_ID } from './entranceLayer.ts';
import { entranceLabel, surfaceFeatureLabel } from './featureLabels.ts';
import { SURFACE_FEATURE_LAYER_ID } from './featureLayer.ts';
import { GEOFILE_LAYER_PREFIX } from './geofileLayers.ts';
import { geofileLabel } from './geofileProperties.ts';
import { isHitTestable } from './hitTesting.ts';
import { KARST_INDEX_LAYER_ID, setKarstIndexHovered } from './karstIndexLayer.ts';
import { passageDepthHoverLabel } from './passageDepthLayer.ts';

const SUPPRESSED_KEY = 'hoverLabelsSuppressed';

/** How far from the cursor a thing still counts as under it, in pixels. */
const HOVER_TOLERANCE_PX = 6;

/**
 * Holds the hover label back (and takes down one already showing) while something else owns the
 * spot under the cursor — the map's context menu, whose entries the label would otherwise cover.
 */
export function setHoverLabelsSuppressed(map: Map, suppressed: boolean): void {
  map.set(SUPPRESSED_KEY, suppressed);
}

/**
 * Name/type tooltip near the cursor for entrances and features, the rock over a coloured passage,
 * plus a pointer cursor over any clickable feature. Returns a detach fn.
 */
export function attachHoverTooltip(map: Map): () => void {
  const element = document.createElement('div');
  element.className = 'map-hover-tooltip';
  const overlay = new Overlay({ element, offset: [12, 0], positioning: 'center-left' });
  map.addOverlay(overlay);

  const onSuppressedChange = (event: ObjectEvent) => {
    if (event.key === SUPPRESSED_KEY && map.get(SUPPRESSED_KEY) === true) {
      overlay.setPosition(undefined);
    }
  };
  map.on('propertychange', onSuppressedChange);

  const handler = (event: MapBrowserEvent) => {
    if (event.dragging || map.get(SUPPRESSED_KEY) === true) {
      overlay.setPosition(undefined);
      setKarstIndexHovered(null);
      return;
    }

    let label: string | undefined;
    let clickable = false;
    let indexAreaId: string | null = null;
    map.forEachFeatureAtPixel(
      event.pixel,
      (feature, layer) => {
        const layerId = layer?.get('id') as string | undefined;
        const props = feature.getProperties();
        if (props.cluster === true) {
          clickable = true;
          return true; // clusters zoom on click but carry no name
        }
        // Both labels are composed by the shared rule the 3D scene reads them by too, so the
        // same place is named the same way whichever view a viewer is in.
        if (layerId === ENTRANCE_LAYER_ID) {
          clickable = true;
          label = entranceLabel(props);
          return true;
        }
        if (layerId === SURFACE_FEATURE_LAYER_ID) {
          clickable = true;
          label = surfaceFeatureLabel(props);
          return true;
        }
        // A point of an imported file. Named by the server, from the same rule that decides what
        // an import proposes to call it — so a waypoint reads the same here, in the review screen
        // and in the object it eventually becomes.
        //
        // Clickable even when the file gave it no name: the click opens the property list, and a
        // row with no name is exactly the row somebody needs to look inside.
        if (layerId?.startsWith(GEOFILE_LAYER_PREFIX)) {
          clickable = true;
          label = geofileLabel(props);
          return true;
        }
        // An area of the karstification index: outlined and named while the cursor is over it,
        // and opened as the feature it is on a click.
        if (layerId === KARST_INDEX_LAYER_ID && typeof props.id === 'string') {
          clickable = true;
          label = typeof props.label === 'string' ? props.label : undefined;
          indexAreaId = props.id;
          return true;
        }
        return false;
      },
      { hitTolerance: HOVER_TOLERANCE_PX, layerFilter: isHitTestable },
    );
    setKarstIndexHovered(indexAreaId);

    map.getTargetElement().style.cursor = clickable ? 'pointer' : '';
    // The rock over a coloured passage, on a line of its own under whatever is named there: an
    // outline the passage runs beneath would otherwise hide the reading everywhere inside it.
    // Not a reason for the pointer cursor, since a click on the line opens nothing.
    const cover = passageDepthHoverLabel(
      event.coordinate,
      HOVER_TOLERANCE_PX * (map.getView().getResolution() ?? 0),
    );
    if (cover) {
      label = label ? `${label}\n${cover}` : cover;
    }
    if (label) {
      element.textContent = label;
      overlay.setPosition(event.coordinate);
    } else {
      overlay.setPosition(undefined);
    }
  };

  map.on('pointermove', handler);
  return () => {
    map.un('pointermove', handler);
    map.un('propertychange', onSuppressedChange);
    map.removeOverlay(overlay);
    setKarstIndexHovered(null);
    map.getTargetElement()?.style.removeProperty('cursor');
  };
}
