// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import Map from 'ol/Map';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import type { CalendarEntry, CalendarTripMapParams } from '../../api/hooks.ts';

const { mapSpy, campSpy } = vi.hoisted(() => ({ mapSpy: vi.fn(), campSpy: vi.fn() }));

vi.mock('../../api/hooks.ts', () => ({
  useCalendarTripMap: (...args: unknown[]) => mapSpy(...args),
  useCampAreasMap: (...args: unknown[]) => campSpy(...args),
  // The installation names no background, so the pane draws the fallback every small map uses.
  useMapLayers: () => ({ isPending: false, data: [] }),
}));

const { default: CalendarMapPane } = await import('./CalendarMapPane.tsx');

const DRAWN = '11111111-1111-1111-1111-111111111111';
const OTHER = '22222222-2222-2222-2222-222222222222';
const CAMP = '33333333-3333-3333-3333-333333333333';

const collection = (features: unknown[]) => ({ type: 'FeatureCollection', features });

const point = (id: string, kind: string, lon = 25.6, lat = 45.65) => ({
  type: 'Feature',
  geometry: { type: 'Point', coordinates: [lon, lat] },
  properties: { id, title: 'Coiba Mare recce', tripDate: '2026-09-05', kind },
});

/** A camp's working area as the camp map read answers it: a surface, named, and nothing else. */
const area = (id: string) => ({
  type: 'Feature',
  geometry: {
    type: 'Polygon',
    coordinates: [[[25.5, 45.6], [25.7, 45.6], [25.7, 45.7], [25.5, 45.7], [25.5, 45.6]]],
  },
  properties: { id, name: 'Padiș camp', startDate: '2026-09-10', kind: 'area' },
});

function row(overrides: Partial<CalendarEntry> = {}): CalendarEntry {
  const base: CalendarEntry = {
    source: 'tripLog',
    id: DRAWN,
    title: 'Coiba Mare recce',
    start: '2026-09-05',
    end: null,
    startTime: null,
    endTime: null,
    kind: null,
    state: 'planned',
    placement: 'ahead',
    cavingGroupId: null,
    hasPosition: true,
  };
  return { ...base, ...overrides };
}

const WINDOW = { from: '2026-09-01', to: '2026-09-30' };
const ASKED = { ...WINDOW, trips: { ...WINDOW, mine: true } };

/** Several trips standing together, as the answer gives them from far out. */
const group = (count: number) => ({
  type: 'Feature',
  geometry: { type: 'Point', coordinates: [25.6, 45.65] },
  properties: { cluster: true, count, cell: [25.5, 45.5, 25.75, 45.75] },
});

/** What the pane last asked the map answer for. */
function lastAsk(): {
  bbox: string | undefined;
  params: CalendarTripMapParams;
  enabled: boolean;
} {
  const [bbox, params, enabled] = mapSpy.mock.calls.at(-1)!;
  return { bbox, params, enabled };
}

afterEach(cleanup);
beforeEach(() => {
  vi.clearAllMocks();
  mapSpy.mockReturnValue({ data: collection([point(DRAWN, 'sketch')]) });
  campSpy.mockReturnValue({ data: collection([]) });
});

/**
 * Nothing of an OpenLayers map renders under jsdom, so the assertions here are about what the
 * pane asks for, when, and what it says about the shapes that come back.
 */
describe("the calendar's map", () => {
  it('does not build a map while the pane is not on screen, and does once it is', () => {
    // Asserted on the map's own markup in the container rather than on a call the map might or
    // might not make while being built: a map built against a container with no size measures
    // nothing and draws a blank tile grid that never repairs itself, so what matters is whether
    // there is a map in there at all. The two halves sit in one test so that neither can pass by
    // measuring nothing.
    const hidden = render(<CalendarMapPane entries={[row()]} {...ASKED} active={false} />);
    expect(hidden.container.querySelector('.ol-viewport')).toBeNull();
    expect(lastAsk().enabled).toBe(false);
    cleanup();

    const shown = render(<CalendarMapPane entries={[row()]} {...ASKED} active />);
    expect(shown.container.querySelector('.ol-viewport')).not.toBeNull();
    expect(lastAsk().enabled).toBe(true);
  });

  it('asks nothing at all until its container has been measured', () => {
    // Nothing lays anything out under jsdom, so the map never learns a size — which is the same
    // state a real map is in for the moment between being built and its container being
    // measured. A rectangle guessed in that moment is a rectangle nobody is looking at.
    render(<CalendarMapPane entries={[row()]} {...ASKED} active />);

    expect(lastAsk().bbox).toBeUndefined();
  });

  it('asks over its own rectangle and the days on screen, never over the whole world', () => {
    vi.spyOn(Map.prototype, 'getSize').mockReturnValue([800, 320]);
    render(<CalendarMapPane entries={[row()]} {...ASKED} active />);

    const ask = lastAsk();
    expect(ask.params).toMatchObject(ASKED.trips);
    // How closely the reader is looking is what decides whether trips arrive in groups.
    expect(ask.params.zoom).toBeGreaterThan(0);
    const bounds = ask.bbox!.split(',').map(Number);
    expect(bounds).toHaveLength(4);
    // The rectangle is a view of a map, not the planet: a world request would be answered under
    // a cap and drawn as though it were everything in view.
    expect(bounds[0]).toBeGreaterThan(-180);
    expect(bounds[2]).toBeLessThan(180);
  });

  it('counts every trip a group stands for, beside the trips drawn one by one', () => {
    mapSpy.mockReturnValue({ data: collection([group(12), point(DRAWN, 'sketch')]) });
    render(<CalendarMapPane entries={[]} {...ASKED} active />);

    expect(screen.getByTestId('calendar-map-drawn').textContent).toContain('13');
  });

  it('asks for no trips, and draws none it was given before, while the calendar hides them', () => {
    // The hook keeps handing back the last answer it had, which is what makes this worth saying.
    render(<CalendarMapPane entries={[]} {...ASKED} trips={null} active />);

    expect(lastAsk().enabled).toBe(false);
    expect(screen.getByTestId('calendar-map-empty')).toBeTruthy();
    expect(screen.queryByTestId('calendar-map-drawn')).toBeNull();
  });

  it('counts a trip once when it states both where it worked and where its party met', () => {
    mapSpy.mockReturnValue({
      data: collection([point(DRAWN, 'sketch'), point(DRAWN, 'meeting', 25.7, 45.7)]),
    });
    render(<CalendarMapPane entries={[row()]} {...ASKED} active />);

    expect(screen.getByTestId('calendar-map-drawn').textContent).toContain('1');
  });

  it('draws a camp from the camp answer when its row is on screen, and counts it as a record', () => {
    // One trip and one camp, both answered, is two records.
    campSpy.mockReturnValue({ data: collection([area(OTHER)]) });
    render(
      <CalendarMapPane
        entries={[row(), row({ source: 'expedition', id: OTHER, title: 'Padiș camp' })]}
        {...ASKED}
        active
      />,
    );

    expect(screen.getByTestId('calendar-map-drawn').textContent).toContain('2');
    // Both reads are asked over the same rectangle and the same days.
    expect(campSpy.mock.calls.at(-1)?.slice(1, 3)).toEqual([WINDOW.from, WINDOW.to]);
  });

  it('does not draw a camp whose row is not on screen, whatever the camp answer holds', () => {
    campSpy.mockReturnValue({ data: collection([area(OTHER)]) });
    render(<CalendarMapPane entries={[row()]} {...ASKED} active />);

    expect(screen.getByTestId('calendar-map-drawn').textContent).toContain('1');
  });

  it('matches a camp to the camps on screen and to no other family of row', () => {
    mapSpy.mockReturnValue({ data: collection([]) });
    campSpy.mockReturnValue({ data: collection([area(CAMP)]) });
    render(
      <CalendarMapPane
        entries={[row({ id: CAMP }), row({ source: 'event', id: CAMP })]}
        {...ASKED}
        active
      />,
    );

    expect(screen.getByTestId('calendar-map-empty')).toBeTruthy();
  });

  /**
   * An answer that never came is not an answer that came back empty. "No trip in view has a
   * position recorded" is a claim about the days and the rectangle, and a pane whose request
   * failed has not earned it — a reader would pan away from a region satisfied there was nothing
   * in it.
   */
  it('says a failed map failed, rather than reporting it as an empty stretch of ground', () => {
    mapSpy.mockReturnValue({ data: undefined, isError: true });
    render(<CalendarMapPane entries={[row()]} {...ASKED} active />);

    expect(screen.getByTestId('calendar-map-failed')).toBeTruthy();
    expect(screen.queryByTestId('calendar-map-empty')).toBeNull();
  });

  it('offers to ask again for the half of the map that failed', () => {
    const refetchTrips = vi.fn();
    const refetchCamps = vi.fn();
    mapSpy.mockReturnValue({ data: undefined, isError: true, refetch: refetchTrips });
    campSpy.mockReturnValue({ data: collection([]), isError: false, refetch: refetchCamps });
    render(<CalendarMapPane entries={[row()]} {...ASKED} active />);

    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(refetchTrips).toHaveBeenCalledTimes(1);
    expect(refetchCamps).not.toHaveBeenCalled();
  });

  /** Nor is an answer still on its way. It has told the pane nothing, so the pane says nothing. */
  it('claims nothing about the ground while the first answer is still on its way', () => {
    mapSpy.mockReturnValue({ data: undefined });
    render(<CalendarMapPane entries={[row()]} {...ASKED} active />);

    expect(screen.queryByTestId('calendar-map-empty')).toBeNull();
    expect(screen.queryByTestId('calendar-map-failed')).toBeNull();
    expect(screen.queryByTestId('calendar-map-drawn')).toBeNull();
  });

  it('says what it is drawing and what it is leaving out', () => {
    render(<CalendarMapPane entries={[row()]} {...ASKED} active />);

    expect(screen.getByText(/Only trips and camps are drawn/)).toBeTruthy();
  });

  it('draws the installation’s background rather than a tile server of its own choosing', () => {
    const sized = vi.spyOn(Map.prototype, 'getSize');
    render(<CalendarMapPane entries={[row()]} {...ASKED} active />);
    const map = sized.mock.contexts.find((context) => (context as Map).getTargetElement?.()) as Map;
    const urls = map
      .getAllLayers()
      .flatMap((layer) => (layer.getSource() as { getUrls?: () => string[] | null })?.getUrls?.() ?? []);
    expect(urls.length).toBeGreaterThan(0);
    expect(urls.some((url) => url.includes('tile.openstreetmap.org'))).toBe(false);
  });
});
