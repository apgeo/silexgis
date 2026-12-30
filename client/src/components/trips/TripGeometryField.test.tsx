// SPDX-License-Identifier: AGPL-3.0-or-later
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import Map from 'ol/Map';
import { Draw, Modify } from 'ol/interaction';
import { fromLonLat } from 'ol/proj';
import { afterEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import type { TripGeometry } from './tripGeometry.ts';

const point = { type: 'Point', coordinates: [25.6, 45.65] } as unknown as TripGeometry;

/**
 * The draw interaction the component attached to its own map.
 *
 * The map and its interactions are the component's private business — nothing renders under
 * jsdom and there is no handle on them from outside — so the attachment itself is watched and
 * the sketch is then driven through OpenLayers' own API, which is what a drawing user produces.
 */
function attachedDraw(): Draw {
  const spy = vi.mocked(Map.prototype.addInteraction);
  const draws = spy.mock.calls.map((call) => call[0]).filter((i) => i instanceof Draw);
  expect(draws.length).toBeGreaterThan(0);
  return draws[draws.length - 1];
}

const { built } = vi.hoisted(() => ({ built: [] as import('ol/Map').default[] }));

// The installation's catalogue names one background.
vi.mock('../../api/hooks.ts', () => ({
  useMapLayers: () => ({
    isPending: false,
    data: [
      {
        id: 4,
        name: 'Club tiles',
        layerKind: 'xyz',
        urlTemplate: 'https://tiles.example/{z}/{x}/{y}.png',
        isBase: true,
        isDefault: true,
      },
    ],
  }),
}));
vi.mock('ol/Map', async (original) => {
  const Actual = (await original<typeof import('ol/Map')>()).default;
  class Counted extends Actual {
    constructor(...args: ConstructorParameters<typeof Actual>) {
      super(...args);
      built.push(this);
    }
  }
  return { default: Counted };
});

/** Every tile address a map draws from. */
function tileUrls(map: Map): string[] {
  return map
    .getAllLayers()
    .flatMap((layer) => (layer.getSource() as { getUrls?: () => string[] | null } | null)?.getUrls?.() ?? []);
}

const { default: TripGeometryField } = await import('./TripGeometryField.tsx');

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  built.length = 0;
});

describe('TripGeometryField', () => {
  it('offers the three shapes and a way to clear, and warns either way', () => {
    render(<TripGeometryField value={null} onChange={vi.fn()} />);

    expect(screen.getByRole('button', { name: 'Point' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Line' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Area' })).toBeInTheDocument();
    // Nothing drawn yet, so there is nothing to clear.
    expect(screen.getByRole('button', { name: /Clear shape/ })).toBeDisabled();
    expect(screen.getByTestId('trip-geometry-warning')).toBeInTheDocument();
  });

  it('reads a trip that has no shape and one that has one', () => {
    const { unmount } = render(<TripGeometryField value={null} onChange={vi.fn()} />);
    expect(screen.getByRole('button', { name: /Clear shape/ })).toBeDisabled();
    unmount();

    render(<TripGeometryField value={point} onChange={vi.fn()} />);
    expect(screen.getByRole('button', { name: /Clear shape/ })).toBeEnabled();
  });

  it('clears the shape by reporting no geometry at all', () => {
    const onChange = vi.fn();
    render(<TripGeometryField value={point} onChange={onChange} />);

    fireEvent.click(screen.getByRole('button', { name: /Clear shape/ }));

    expect(onChange).toHaveBeenCalledWith(null);
  });

  it('draws only, when read only — and still carries the warning', () => {
    render(<TripGeometryField value={point} readOnly />);

    expect(screen.queryByRole('button', { name: /Point$/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Clear shape/ })).not.toBeInTheDocument();
    expect(screen.getByTestId('trip-geometry-map')).toBeInTheDocument();
    // The reader meets the shape here, so the note about it not being obfuscated belongs here too.
    expect(screen.getByTestId('trip-geometry-warning')).toBeInTheDocument();
  });

  it('reports a drawn line as WGS84 the API can take', () => {
    vi.spyOn(Map.prototype, 'addInteraction');
    const onChange = vi.fn();
    render(<TripGeometryField value={null} onChange={onChange} />);

    fireEvent.click(screen.getByRole('button', { name: 'Line' }));
    const draw = attachedDraw();
    // Wrapped: finishing publishes the shape and puts the tool down, both of which are state.
    act(() => {
      draw.appendCoordinates([fromLonLat([25.6, 45.65]), fromLonLat([25.7, 45.7])]);
      draw.finishDrawing();
    });

    expect(onChange).toHaveBeenCalledTimes(1);
    const written = onChange.mock.calls[0][0] as { type: string; coordinates: number[][] };
    expect(written.type).toBe('LineString');
    expect(written.coordinates[0][0]).toBeCloseTo(25.6, 5);
    expect(written.coordinates[0][1]).toBeCloseTo(45.65, 5);
    expect(written.coordinates[1][0]).toBeCloseTo(25.7, 5);
    expect(written.coordinates[1][1]).toBeCloseTo(45.7, 5);
    // Finishing puts the tool down, so the next click on the map does not start a second shape.
    expect(screen.getByRole('button', { name: 'Line' })).toHaveClass(/ant-btn-default/);
  });

  it('draws one shape at a time — a new sketch replaces the one before it', () => {
    vi.spyOn(Map.prototype, 'addInteraction');
    const onChange = vi.fn();
    render(<TripGeometryField value={point} onChange={onChange} />);

    fireEvent.click(screen.getByRole('button', { name: 'Line' }));
    const draw = attachedDraw();
    // Wrapped: finishing publishes the shape and puts the tool down, both of which are state.
    act(() => {
      draw.appendCoordinates([fromLonLat([25.6, 45.65]), fromLonLat([25.7, 45.7])]);
      draw.finishDrawing();
    });

    const written = onChange.mock.calls[0][0] as { type: string };
    expect(written.type).toBe('LineString');
  });

  it('builds its map once, however often the toolbar changes', () => {
    vi.spyOn(Map.prototype, 'addInteraction');
    vi.spyOn(Map.prototype, 'setTarget');
    render(<TripGeometryField value={null} onChange={vi.fn()} />);

    const modifies = () =>
      vi.mocked(Map.prototype.addInteraction).mock.calls.filter((call) => call[0] instanceof Modify).length;
    const detachments = () =>
      vi.mocked(Map.prototype.setTarget).mock.calls.filter((call) => call[0] == null).length;
    expect(modifies()).toBe(1);

    // Arming and disarming a tool is state, so React re-renders — and a map rebuilt on re-render
    // would throw away wherever the user had panned and zoomed to before reaching for the tool.
    fireEvent.click(screen.getByRole('button', { name: 'Point' }));
    fireEvent.click(screen.getByRole('button', { name: 'Point' }));

    expect(modifies()).toBe(1);
    expect(detachments()).toBe(0);
  });

  it('says what the warning says, when it is asked', () => {
    render(<TripGeometryField value={point} readOnly />);

    fireEvent.click(screen.getByTestId('trip-geometry-warning'));

    expect(screen.getByText('A line or an area is shown exactly as drawn.')).toBeInTheDocument();
    expect(screen.getByText(/A point is shown exactly only to readers/)).toBeInTheDocument();
  });

  /**
   * A point on the protection grid looks like any other point on a map, so it is said in words —
   * and to somebody editing, that saving does not put the coarse one in the exact one's place.
   */
  it('says when the point it was given is not the exact one, until another is drawn', () => {
    vi.spyOn(Map.prototype, 'addInteraction');
    const { unmount } = render(<TripGeometryField value={point} readOnly approximate />);
    expect(screen.getByText('Approximate position')).toBeInTheDocument();
    expect(screen.queryByText(/Saving leaves the exact position/)).toBeNull();
    unmount();

    render(<TripGeometryField value={point} onChange={vi.fn()} approximate />);
    expect(screen.getByText(/Saving leaves the exact position/)).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Line' }));
    const draw = attachedDraw();
    act(() => {
      draw.appendCoordinates([fromLonLat([25.6, 45.65]), fromLonLat([25.7, 45.7])]);
      draw.finishDrawing();
    });
    expect(screen.queryByText('Approximate position')).toBeNull();
  });

  /**
   * A host drawing something other than the trip's sketch says so in the warning. The warning is
   * the only place a reader who cannot edit the trip is told what the shape discloses, so one
   * that described a different shape would be telling that reader the wrong thing about the one
   * in front of them.
   */
  it('says what the host asked it to say, when the shape is not the sketch', () => {
    render(
      <TripGeometryField
        value={point}
        readOnly
        testId="trip-meeting-geometry"
        warningTitle="Where the party gathers, and who is told."
        warningDetail="Not everybody sees this position exactly as placed."
      />,
    );

    fireEvent.click(screen.getByTestId('trip-meeting-geometry-warning'));

    expect(screen.getByText(/Where the party gathers/)).toBeInTheDocument();
    expect(screen.getByText(/exactly as placed/)).toBeInTheDocument();
    expect(screen.queryByText(/A line or an area is shown exactly/)).toBeNull();
  });

  it("draws over the installation's background, not a tile server of its own choosing", () => {
    render(<TripGeometryField value={point} onChange={vi.fn()} />);

    expect(built).toHaveLength(1);
    expect(tileUrls(built[0])).toEqual(['https://tiles.example/{z}/{x}/{y}.png']);
  });
});
