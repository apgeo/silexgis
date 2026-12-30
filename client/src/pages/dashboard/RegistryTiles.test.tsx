// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import { ApiError } from '../../api/client.ts';
import type {
  RegistryCategoryComparison,
  RegistryCorrelation,
  RegistryCorrelationPairs,
  RegistryDistribution,
  RegistryTimeline,
} from '../../api/hooks.ts';

const { reads } = vi.hoisted(() => ({
  reads: { distribution: vi.fn(), correlation: vi.fn(), pairs: vi.fn(), categories: vi.fn(), timeline: vi.fn() },
}));

vi.mock('../../api/hooks.ts', () => ({
  useRegistryDistribution: (params: unknown) => reads.distribution(params),
  useRegistryCorrelation: (params: unknown) => reads.correlation(params),
  useRegistryCorrelationPairs: (params: unknown) => reads.pairs(params),
  useRegistryCategories: (params: unknown) => reads.categories(params),
  useRegistryTimeline: (params: unknown) => reads.timeline(params),
  useCaveTypes: () => ({ data: [] }),
  useRockTypes: () => ({ data: [{ id: 2, name: 'Limestone' }] }),
}));

const { default: RegistryTiles } = await import('./RegistryTiles.tsx');

const refetch = vi.fn();
const answered = (data: unknown) => ({ data, isError: false, error: null, refetch });
const failed = (error: unknown) => ({ data: undefined, isError: true, error, refetch });

const distribution = {
  measure: 'surveyedLength',
  minimum: 10,
  maximum: 900,
  bins: [{ lowerBound: 0, upperBound: 500, count: 9, merged: false }],
} as unknown as RegistryDistribution;
const correlation = {
  x: 'surveyedLength',
  y: 'depth',
  logarithmic: true,
  slope: 0.5,
  intercept: 1,
  count: 9,
} as unknown as RegistryCorrelation;
// The least length among the paired caves, while the distribution beside it starts lower.
const pairs = {
  x: 'surveyedLength',
  y: 'depth',
  logarithmic: true,
  count: 2,
  xMinimum: 10,
  xMaximum: 900,
  pairs: [
    { caveId: 'c1', name: 'pestera 1', x: 10, y: 4 },
    { caveId: 'c2', name: 'pestera 2', x: 900, y: 60 },
  ],
} as unknown as RegistryCorrelationPairs;
const categories = {
  measure: 'surveyedLength',
  category: 'rockType',
  minimumGroupCaveCount: 6,
  groups: [
    { categoryId: 2, caveCount: 9, measuredCount: 9, lowerDecile: 1, lowerQuartile: 2, median: 3, upperQuartile: 4, upperDecile: 5 },
  ],
} as unknown as RegistryCategoryComparison;
const timeline: RegistryTimeline = {
  discovered: {
    caveCount: 9,
    withoutDateCount: 4,
    unclearDateCount: 1,
    periods: [{ fromYear: 1952, toYear: 1952, count: 4, soFar: 4, joined: false }],
  },
  registered: [],
  trips: {
    tripCount: 2,
    tripsWithDepth: 0,
    years: [{ year: 2001, trips: 2, deepestM: null, deepestSoFarM: null }],
  },
  surveyedLength: { surveyedCaveCount: 0, datedLengthM: 0, undatedLengthM: 0, years: [] },
  minimumPeriodCaveCount: 3,
  basisKind: 'readable',
};

function LocationProbe() {
  const location = useLocation();
  return <div data-testid="location">{location.pathname + location.search}</div>;
}

const renderTiles = () =>
  render(
    <MemoryRouter>
      <RegistryTiles />
      <LocationProbe />
    </MemoryRouter>,
  );

const names = ['lengths', 'lengthDepth', 'boxes', 'discoveries', 'trips'] as const;

beforeEach(() => {
  reads.distribution.mockReturnValue(answered(distribution));
  reads.correlation.mockReturnValue(answered(correlation));
  reads.pairs.mockReturnValue(answered(pairs));
  reads.categories.mockReturnValue(answered(categories));
  reads.timeline.mockReturnValue(answered(timeline));
});

afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

describe('the registry figures on the dashboard', () => {
  it('draws one tile a figure', () => {
    renderTiles();
    for (const chart of ['lengths', 'length-depth', 'boxes', 'discoveries', 'trips']) {
      expect(screen.getByTestId(`chart-dashboard-${chart}`)).toBeInTheDocument();
    }
    expect(screen.getByText('5 of the 9 caves have no known year of discovery.')).toBeInTheDocument();
  });

  it('draws the line over the caves it was fitted through, whatever other caves are recorded as', () => {
    // A cave recorded with no length at all is in the distribution and in no pair.
    reads.distribution.mockReturnValue(answered({ ...distribution, minimum: 0 }));
    renderTiles();
    expect(screen.getByTestId('chart-dashboard-length-depth')).toBeInTheDocument();
  });

  it.each([
    ['lengths', '/statistics/distribution'],
    ['lengthDepth', '/statistics/correlation'],
    ['boxes', '/statistics/categories'],
    ['discoveries', '/statistics/timeline'],
    ['trips', '/statistics/timeline'],
  ])('opens %s on the page that explores it', (name, address) => {
    renderTiles();
    fireEvent.click(within(screen.getByTestId(`dashboard-registry-${name}`)).getByRole('button', { name: /^Open/ }));
    // Bare, because the tile asks the page's own opening question.
    expect(screen.getByTestId('location')).toHaveTextContent(new RegExp(`^${address}$`));
  });

  it('leaves out a tile whose figures the server refuses, and only that one', () => {
    reads.categories.mockReturnValue(failed(new ApiError(403, 'access.forbidden', 'Forbidden')));
    renderTiles();
    expect(screen.queryByTestId('dashboard-registry-boxes')).not.toBeInTheDocument();
    for (const name of names.filter((other) => other !== 'boxes')) {
      expect(screen.getByTestId(`dashboard-registry-${name}`)).toBeInTheDocument();
    }
  });

  it('says a read failed and asks again, rather than drawing nothing', () => {
    reads.timeline.mockReturnValue(failed(new Error('network')));
    renderTiles();
    const alert = screen.getByTestId('dashboard-registry-trips-failed');
    fireEvent.click(within(alert).getByRole('button', { name: 'Retry' }));
    expect(refetch).toHaveBeenCalled();
    expect(screen.queryByTestId('chart-dashboard-trips')).not.toBeInTheDocument();
  });

  it('says there is nothing to draw on an empty registry', () => {
    reads.distribution.mockReturnValue(answered({ ...distribution, bins: [], minimum: null, maximum: null }));
    reads.pairs.mockReturnValue(answered({ ...pairs, count: 0, xMinimum: null, xMaximum: null, pairs: [] }));
    renderTiles();
    expect(within(screen.getByTestId('dashboard-registry-lengths')).getByText('Nothing to draw yet.')).toBeInTheDocument();
    expect(within(screen.getByTestId('dashboard-registry-lengthDepth')).getByText('Nothing to draw yet.')).toBeInTheDocument();
  });
});
