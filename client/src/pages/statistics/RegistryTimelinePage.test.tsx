// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { RegistryTimeline } from '../../api/hooks.ts';

const { read } = vi.hoisted(() => ({ read: vi.fn() }));
vi.mock('../../api/hooks.ts', () => ({ useRegistryTimeline: (params: unknown, enabled?: boolean) => read(params, enabled) }));

// Which things may be picked is the pickers' own business; what this page does with a choice is not.
vi.mock('../../components/selector/ObjectSelector.tsx', () => ({
  default: (props: { onChange: (value: string) => void }) => (
    <button type="button" data-testid="pick-area" onClick={() => props.onChange('a1')} />
  ),
}));
vi.mock('../../components/filters/IdPicker.tsx', () => ({
  default: (props: { options: string; onChange: (value: string[]) => void }) => (
    <button type="button" data-testid={`pick-${props.options}`} onClick={() => props.onChange(['x1'])} />
  ),
}));

const { default: RegistryTimelinePage } = await import('./RegistryTimelinePage.tsx');

const timeline: RegistryTimeline = {
  discovered: {
    caveCount: 20,
    withoutDateCount: 7,
    unclearDateCount: 2,
    periods: [
      { fromYear: 1952, toYear: 1952, count: 5, soFar: 5, joined: false },
      { fromYear: 1953, toYear: 1960, count: 6, soFar: 11, joined: true },
    ],
  },
  registered: [{ fromYear: 2026, toYear: 2026, count: 20, soFar: 20, joined: false }],
  trips: {
    tripCount: 3,
    tripsWithDepth: 1,
    years: [{ year: 2001, trips: 3, deepestM: 80, deepestSoFarM: 80 }],
  },
  surveyedLength: {
    surveyedCaveCount: 2,
    datedLengthM: 30,
    undatedLengthM: 12.4,
    years: [{ year: 2001, lengthM: 30, soFarM: 30 }],
  },
  minimumPeriodCaveCount: 3,
  basisKind: 'readable',
};

const refetch = vi.fn();
const answered = (data: RegistryTimeline) => ({ data, isError: false, error: null, isPlaceholderData: false, refetch });

function LocationProbe() {
  return <div data-testid="location">{useLocation().search}</div>;
}

const renderPage = (search = '') =>
  render(
    <MemoryRouter initialEntries={[`/statistics/timeline${search}`]}>
      <RegistryTimelinePage />
      <LocationProbe />
    </MemoryRouter>,
  );

beforeEach(() => {
  read.mockReturnValue(answered(timeline));
});
afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

describe('exploration over time', () => {
  it('draws discovery and registration apart, and says how many caves have no year', () => {
    renderPage();
    for (const chart of ['discovered', 'registered', 'trips', 'depth', 'surveyed']) {
      expect(screen.getByTestId(`chart-timeline-${chart}`)).toBeInTheDocument();
    }
    expect(screen.getByTestId('registry-timeline-discovered')).toHaveTextContent('9 of the 20 caves are in no year');
    expect(screen.getByTestId('registry-timeline-discovered')).toHaveTextContent('Years with fewer than 3 caves are joined');
    // Nothing was joined in this one, so it does not say anything was.
    expect(screen.getByTestId('registry-timeline-registered')).not.toHaveTextContent('are joined');
    expect(screen.getByTestId('registry-timeline-surveyed')).toHaveTextContent('Another 12 m have no usable date');
    expect(screen.getByTestId('registry-timeline-depth')).toHaveTextContent('1 of the 3 trips');
  });

  it('shows no series of caves for one cave', () => {
    read.mockReturnValue(answered({ ...timeline, discovered: null, registered: null }));
    renderPage('?caveId=c1');
    expect(read).toHaveBeenLastCalledWith({ caveId: 'c1' }, true);
    expect(screen.queryByTestId('registry-timeline-discovered')).not.toBeInTheDocument();
    expect(screen.queryByTestId('registry-timeline-registered')).not.toBeInTheDocument();
    expect(screen.getByTestId('chart-timeline-trips')).toBeInTheDocument();
  });

  it.each([
    ['One area', 'pick-area', '?areaId=a1', { areaId: 'a1' }],
    ['One cave', 'pick-caves', '?caveId=x1', { caveId: 'x1' }],
    ['One caving group', 'pick-cavingGroups', '?cavingGroupId=x1', { cavingGroupId: 'x1' }],
  ])('asks what to show before it shows %s, and keeps the choice in the address', (label, picker, search, query) => {
    renderPage();
    fireEvent.click(screen.getByText(label));
    // The registry's own figures under the heading of an area not chosen yet would be a wrong answer.
    expect(screen.getByText('Choose what to show above.')).toBeInTheDocument();
    expect(screen.queryByTestId('chart-timeline-trips')).not.toBeInTheDocument();
    // Nor are they asked for.
    expect(read).toHaveBeenLastCalledWith({}, false);

    fireEvent.click(screen.getByTestId(picker));
    expect(screen.getByTestId('location')).toHaveTextContent(search);
    expect(read).toHaveBeenLastCalledWith(query, true);
    expect(screen.getByTestId('chart-timeline-trips')).toBeInTheDocument();
  });

  it('tells too few caves to draw from none at all', () => {
    const undrawn = { caveCount: 9, withoutDateCount: 7, unclearDateCount: 0, periods: [] };
    read.mockReturnValue(answered({ ...timeline, discovered: undrawn }));
    renderPage();
    expect(screen.getByTestId('registry-timeline-discovered')).toHaveTextContent('Fewer than 3 caves here have a year');
    cleanup();
    read.mockReturnValue(answered({ ...timeline, discovered: { ...undrawn, withoutDateCount: 9 } }));
    renderPage();
    expect(screen.getByTestId('registry-timeline-discovered')).toHaveTextContent('No cave here has a discovery date');
  });

  it('says so where a series has nothing in it, instead of drawing an empty chart', () => {
    read.mockReturnValue(
      answered({
        ...timeline,
        trips: { tripCount: 0, tripsWithDepth: 0, years: [] },
        surveyedLength: { surveyedCaveCount: 0, datedLengthM: 0, undatedLengthM: 0, years: [] },
      }),
    );
    renderPage();
    expect(screen.getByText('There are no trips here that you may read.')).toBeInTheDocument();
    expect(screen.getByText('No trip here has a depth written on it.')).toBeInTheDocument();
    expect(screen.getByText('No survey here says when its legs were measured.')).toBeInTheDocument();
  });

  it('offers another try after a failure and none after a refusal', () => {
    const failed = (error: unknown) => ({ data: undefined, isError: true, error, isPlaceholderData: false, refetch });
    read.mockReturnValue(failed(new Error('network')));
    renderPage();
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(refetch).toHaveBeenCalled();
    cleanup();

    read.mockReturnValue(failed(new ApiError(404, 'feature.not_found', 'Not found')));
    renderPage('?areaId=gone');
    expect(screen.getByTestId('registry-timeline-failed')).toHaveAttribute('data-refused', 'true');
    expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();
  });
});
