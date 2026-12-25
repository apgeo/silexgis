// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Alert, Empty, Typography } from 'antd';
import Button from '../../components/Button.tsx';
import type { FeatureLike } from 'ol/Feature';
import type Feature from 'ol/Feature';
import type Map from 'ol/Map';
import { createEmpty, extend, type Extent } from 'ol/extent';
import GeoJSON from 'ol/format/GeoJSON';
import VectorLayer from 'ol/layer/Vector';
import { transformExtent } from 'ol/proj';
import VectorSource from 'ol/source/Vector';
import { Circle as CircleStyle, Fill, Stroke, Style, Text } from 'ol/style';
import { useTranslation } from 'react-i18next';
import {
  useCalendarTripMap,
  useCampAreasMap,
  type CalendarEntry,
  type CalendarTripMapParams,
  type TripLogFeatureCollection,
} from '../../api/hooks.ts';
import { surfaceFeaturePalette, tripPalette as palette } from '../../map/markerPalette.ts';
import { useSmallMap } from '../../components/map/useSmallMap.ts';

/** Braşov: the middle of the karst this application was written for. */
const DEFAULT_CENTER: [number, number] = [25.6, 45.65];
const OpeningZoom = 9;

/** Where the trip worked: the shape it drew of itself. */
const whereStyle = new Style({
  image: new CircleStyle({
    radius: 6,
    fill: new Fill({ color: palette.sketch }),
    stroke: new Stroke({ color: palette.stroke, width: 2 }),
  }),
  stroke: new Stroke({ color: palette.sketch, width: 3 }),
  fill: new Fill({ color: palette.sketchFill }),
});

/** Where its party met: a different place, and hollow so it cannot be mistaken for the first. */
const meetingStyle = new Style({
  image: new CircleStyle({
    radius: 6,
    fill: new Fill({ color: palette.meetingCentre }),
    stroke: new Stroke({ color: palette.meeting, width: 3 }),
  }),
});

/**
 * A camp's working area: the shape somebody drew on the camp's plan, a region rather than a
 * place, drawn as a surface so it reads as ground the camp worked over and not as a position.
 */
const areaStyle = new Style({
  stroke: new Stroke({ color: surfaceFeaturePalette.line, width: 2, lineDash: [6, 4] }),
  fill: new Fill({ color: surfaceFeaturePalette.fill }),
});

/** One style to a number, since a style is asked for per group on every frame. */
const groupStyles = new globalThis.Map<number, Style>();

/** Several trips standing closer together than dots can be told apart, as one numbered circle. */
function groupStyle(count: number): Style {
  let style = groupStyles.get(count);
  if (!style) {
    style = new Style({
      image: new CircleStyle({
        radius: Math.min(24, 12 + Math.sqrt(count)),
        fill: new Fill({ color: palette.sketch }),
        stroke: new Stroke({ color: palette.stroke, width: 2 }),
      }),
      text: new Text({
        text: String(count),
        fill: new Fill({ color: palette.stroke }),
        font: 'bold 12px sans-serif',
      }),
    });
    groupStyles.set(count, style);
  }
  return style;
}

/**
 * Which of the shapes this is, read from the shape's own word for itself.
 *
 * A trip states up to two and they mean different things — where the party worked against where
 * it gathered — and drawing them alike would put a car park where the reader read a cave; a camp
 * states one, its working area. The answer says which each one is for exactly that reason, so
 * nothing here guesses from the geometry.
 */
const styleFor = (feature: FeatureLike): Style => {
  if (feature.get('cluster') === true) {
    return groupStyle(Number(feature.get('count') ?? 0));
  }
  switch (feature.get('kind')) {
    case 'meeting':
      return meetingStyle;
    case 'area':
      return areaStyle;
    default:
      return whereStyle;
  }
};

/** The ground a group stands for, in the map's own units. */
const cellExtent = (feature: FeatureLike): Extent =>
  transformExtent(feature.get('cell') as Extent, 'EPSG:4326', 'EPSG:3857');

interface MapView {
  /** west,south,east,north in degrees, as the answers want it. */
  bbox: string;
  zoom: number;
}

/** What the map is looking at, or nothing before it knows its own size. */
function viewOf(map: Map): MapView | undefined {
  const size = map.getSize();
  if (!size || size[0] === 0 || size[1] === 0) {
    return undefined;
  }
  const extent = transformExtent(
    map.getView().calculateExtent(size),
    'EPSG:3857',
    'EPSG:4326',
  );
  // Whole degrees of precision would move the rectangle by tens of kilometres; six is more than
  // any view needs and keeps the request key from changing on sub-pixel drift.
  return {
    bbox: extent.map((value) => value.toFixed(6)).join(','),
    zoom: Math.round(map.getView().getZoom() ?? OpeningZoom),
  };
}

/** What the pane draws of the trips while the calendar shows none. */
const NoTrips: TripLogFeatureCollection = {
  type: 'FeatureCollection',
  features: [],
  truncated: false,
  unlocatedCount: 0,
};

interface Props {
  /**
   * The rows the calendar is showing, whatever view is showing them. Only the camps' identifiers
   * are used: this pane never reads a position out of a calendar row, because a calendar row does
   * not carry one and is not going to start.
   */
  entries: CalendarEntry[];
  /** What the trips among those rows were asked for with, or null while trips are not shown. */
  trips: Omit<CalendarTripMapParams, 'zoom'> | null;
  /** The window the rows were read over, inclusive, `YYYY-MM-DD`. */
  from: string;
  to: string;
  /**
   * Whether the pane is really on screen. A map built against a container with no size measures
   * nothing and draws a blank tile grid that never repairs itself, so it is not built until the
   * page says the container is laid out — and it is built then, even though the container was
   * mounted earlier.
   */
  active: boolean;
  height?: number;
}

/**
 * Where the trips and camps in the days on screen actually are.
 *
 * **The trips are asked for as the calendar asked for them, and the camps are matched to its rows.**
 * The rows carry no position of any kind. From far out, trips standing close together arrive as one
 * numbered group, and a group cannot be matched to rows afterwards — it says how many trips it
 * holds and not which — so the trips are narrowed on the server, by the same narrowings through
 * the same composition the rows came from. A camp's area always arrives as itself, so it is drawn
 * when the camp is one of the rows on screen.
 *
 * **A camp is its working area and nothing more.** Its own page draws three things — the area,
 * its trips' sketches, and the entrances of the caves those trips name, the last withheld from a
 * reader who may not place them. Here only the first is asked for: the sketches belong to the
 * trips and arrive through the trip answer like any other trip's, and the entrances are not asked
 * for at all, so there is no second door for a withheld coordinate to leave by.
 *
 * **What it cannot draw, said here rather than discovered.** Club dates have no shape, so a
 * month whose records are all meetings draws nothing. And the rectangle asked for is the one on
 * screen and never the whole world — an answer over the world is capped and would be a scatter
 * of whichever rows sorted first, drawn as though it were everything — so a record outside the
 * opening view is drawn once the reader pans to it and not before.
 */
export default function CalendarMapPane({
  entries,
  trips: tripsAsked,
  from,
  to,
  active,
  height = 320,
}: Props) {
  const { t } = useTranslation();
  const source = useRef(new VectorSource());
  const [view, setView] = useState<MapView | undefined>(undefined);
  // Counted as records and not as shapes, because one trip can state two of them and a reader
  // comparing this against the record is counting records. Held rather than read off the layer
  // at render time: the layer is filled from an effect, which is after the render that would
  // have read it.
  const [drawn, setDrawn] = useState(0);

  const trips = useCalendarTripMap(
    view?.bbox,
    { ...(tripsAsked ?? { from, to }), zoom: view?.zoom },
    active && tripsAsked !== null,
  );
  const camps = useCampAreasMap(view?.bbox, from, to, active);
  // Switched off, the trips have an answer too: there are none. The last one fetched is not it.
  const data = tripsAsked === null ? NoTrips : trips.data;
  const campData = camps.data;
  const isError = (tripsAsked !== null && trips.isError) || camps.isError;

  // The camps among the rows and no others: an identifier is only meaningful beside the table it
  // came from.
  const wantedCamps = new Set(entries.filter((e) => e.source === 'expedition').map((e) => e.id));

  // Built only while the page says this pane is really on screen, which is after its container
  // was mounted, and kept through every re-render so the reader's panning survives them.
  const { targetRef, map, ready, frame } = useSmallMap({
    center: DEFAULT_CENTER,
    zoom: OpeningZoom,
    active,
    layers: () => [new VectorLayer({ source: source.current, style: styleFor })],
    onCreate: (instance) => {
      // Every rest after a move is a new question. Asking while the view is still moving would
      // ask several times for rectangles nobody looked at.
      instance.on('moveend', () => setView(viewOf(instance)));
      // A map does not know how big it is at the moment it is built — it learns that from the
      // container once, asynchronously, and then again whenever the window is resized. Until it
      // knows, there is no rectangle to ask about and the pane asks nothing rather than guessing
      // one; this is what turns the first measurement into the first question.
      instance.on('change:size', () => setView(viewOf(instance)));
      // A group is taken apart by looking closer at the ground it stands for.
      instance.on('singleclick', (event) => {
        const cell = instance.forEachFeatureAtPixel(event.pixel, (feature) =>
          feature.get('cluster') === true ? cellExtent(feature) : undefined,
        );
        if (cell) {
          instance.getView().fit(cell, { duration: 250 });
        }
      });
    },
  });

  const draw = () => {
    source.current.clear();
    // The container is laid out only while the pane is shown, and a cached answer can arrive
    // before the first paint — so the map can have been built against a container measured 0x0.
    // Re-measuring here, after the render that laid it out, is what stops a later answer
    // un-hiding a blank tile grid. Cheap and idempotent otherwise.
    map.current?.updateSize();
    if (!data && !campData) {
      setDrawn(0);
      return;
    }
    const reader = new GeoJSON();
    const tripFeatures = data
      ? (reader.readFeatures(data, { featureProjection: 'EPSG:3857' }) as Feature[])
      : [];
    const groups = tripFeatures.filter((feature) => feature.get('cluster') === true);
    const single = tripFeatures.filter((feature) => feature.get('cluster') !== true);
    const campFeatures = campData
      ? (reader.readFeatures(campData, { featureProjection: 'EPSG:3857' }) as Feature[]).filter(
          (feature) => wantedCamps.has(String(feature.get('id'))),
        )
      : [];
    const features = [...campFeatures, ...tripFeatures];
    source.current.addFeatures(features);
    setDrawn(
      groups.reduce((sum, feature) => sum + Number(feature.get('count') ?? 0), 0) +
        new Set(single.map((feature) => String(feature.get('id')))).size +
        new Set(campFeatures.map((feature) => String(feature.get('id')))).size,
    );
    // Framed once, on the first answer that holds anything, and never again: the rectangle asked
    // for is the one on screen, so moving the view is what asks the next question — and a pane
    // that re-framed itself on every answer would chase its own request round the map and would
    // undo every pan the reader made. One key for every answer is what makes it once.
    // A group is framed by the ground it stands for: its trips are anywhere in there, and a view
    // closed in on the middle of them could hold none.
    const extent = source.current.getExtent() ?? createEmpty();
    for (const feature of groups) {
      extend(extent, cellExtent(feature));
    }
    frame('first-answer', extent, { padding: [24, 24, 24, 24], maxZoom: 14 });
  };

  useEffect(() => {
    if (ready && map.current) {
      setView(viewOf(map.current));
    }
    draw();
    // eslint-disable-next-line react-hooks/exhaustive-deps -- redraws when the map or any answer changes
  }, [ready, data, campData, entries]);

  /**
   * What the pane says under the map, which is three different sentences because only one of the
   * three states is a claim about anything.
   *
   * "No trip in these days has a position in view" is something the pane has to have been told. A
   * request that failed and a request not yet answered have told it nothing, and an empty map
   * captioned with that sentence would report an outage as a fact about the club's month — the
   * reader would pan away from a region satisfied there was nothing in it. So a failure says it
   * failed, and a first answer still on its way says nothing at all.
   */
  // "Answered" means both families have answered: a caption that counted the trips while the
  // camps were still on their way would report a number that is about to change.
  const answered = data !== undefined && campData !== undefined;
  let caption: ReactNode = null;
  if (isError && !answered) {
    caption = (
      <Empty
        image={Empty.PRESENTED_IMAGE_SIMPLE}
        description={t('calendar.mapFailed')}
        data-testid="calendar-map-failed"
      >
        {/* Only the half that failed is asked again; the other one's answer still stands. */}
        <Button
          onClick={() => {
            if (trips.isError) {
              void trips.refetch();
            }
            if (camps.isError) {
              void camps.refetch();
            }
          }}
        >
          {t('common.retry')}
        </Button>
      </Empty>
    );
  } else if (answered && drawn === 0) {
    caption = (
      <Empty
        image={Empty.PRESENTED_IMAGE_SIMPLE}
        description={t('calendar.mapEmpty')}
        data-testid="calendar-map-empty"
      />
    );
  } else if (answered) {
    caption = (
      <Typography.Paragraph
        type="secondary"
        style={{ marginTop: 8, marginBottom: 0 }}
        data-testid="calendar-map-drawn"
      >
        {t('calendar.mapDrawn', { count: drawn })}
      </Typography.Paragraph>
    );
  }

  return (
    <div data-testid="calendar-map-pane" style={{ marginTop: 12 }}>
      <div
        ref={targetRef}
        data-testid="calendar-map"
        style={{ width: '100%', height, borderRadius: 4, overflow: 'hidden' }}
      />
      {caption}
      {/* The layer answers a viewport, and a viewport holding more trips than one answer carries
          is drawn short. Said, because a map quietly missing its last trips looks complete. */}
      {data?.truncated && (
        <Alert
          type="warning"
          showIcon
          style={{ marginTop: 8 }}
          data-testid="calendar-map-truncated"
          title={t('calendar.mapTruncated')}
        />
      )}
      <Typography.Paragraph type="secondary" style={{ marginTop: 8, marginBottom: 0 }}>
        {t('calendar.mapCaveat')}
      </Typography.Paragraph>
    </div>
  );
}
