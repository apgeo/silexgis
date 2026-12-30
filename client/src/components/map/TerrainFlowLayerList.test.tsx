// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import type { TerrainFlowProduct, TerrainFlowResultInfo } from '../../api/hooks/terrainFlow.ts';
import TerrainFlowLayerList from './TerrainFlowLayerList.tsx';
import { groundText, hollowsText, terrainFlowFailureText } from './terrainFlowText.ts';

beforeAll(() => i18n.changeLanguage('en'));
afterEach(cleanup);

const products: TerrainFlowProduct[] = ['accumulation', 'wetness', 'planCurvature', 'profileCurvature'];

function run(over: Partial<TerrainFlowResultInfo> = {}): TerrainFlowResultInfo {
  return {
    id: 'a',
    areaName: 'Invented area',
    cellMeters: 25,
    depressions: 'keep',
    shallowMeters: 0,
    status: 'ready',
    errorCode: null,
    filesMissing: false,
    computedAt: '2026-12-01T10:00:00Z',
    pictures: products.map((product) => ({
      product,
      cells: 10,
      minimum: 2,
      maximum: 6,
      low: product.endsWith('Curvature') ? -0.02 : 2,
      high: product.endsWith('Curvature') ? 0.02 : 6,
      url: '/x',
    })),
    ...over,
  } as TerrainFlowResultInfo;
}

const show = (result: TerrainFlowResultInfo, shown: Record<string, TerrainFlowProduct> = {}) =>
  render(<TerrainFlowLayerList results={[result]} shown={shown} onShow={vi.fn()} />);

describe('the water-flow runs in the layer panel', () => {
  it('takes no room when there are none', () => {
    const { container } = render(<TerrainFlowLayerList results={[]} shown={{}} onShow={vi.fn()} />);
    expect(container.textContent).toBe('');
  });

  it('names a run by its area, cells, hollows and date, and shows no key until a picture is on', () => {
    show(run());
    expect(screen.getByTestId('terrain-flow-a').textContent).toContain('Invented area');
    expect(screen.getByTestId('terrain-flow-a').textContent).toContain('25 m cells');
    expect(screen.getByTestId('terrain-flow-a').textContent).toContain('hollows kept');
    expect(screen.queryByTestId('terrain-flow-legend')).toBeNull();
  });

  it('reads the logarithm of drained ground back as an area', () => {
    show(run(), { a: 'accumulation' });
    const legend = screen.getByTestId('terrain-flow-legend').textContent ?? '';
    expect(legend).toContain('100 m²');
    expect(legend).toContain('1 km²');
    expect(legend).toContain('logarithmic');
  });

  it('says which way the sign of a curvature runs', () => {
    show(run(), { a: 'planCurvature' });
    const legend = screen.getByTestId('terrain-flow-legend').textContent ?? '';
    expect(legend).toContain('Gathers (-0.02 per m)');
    expect(legend).toContain('Spreads (0.02 per m)');
    expect(legend).toContain('Below nought they bow inwards');
  });

  it('offers no picture of a run that failed or whose files are gone', () => {
    show(run({ status: 'failed', errorCode: 'terrain_flow.no_elevation', pictures: [] }));
    expect(screen.getByTestId('terrain-flow-status').textContent).toBe('Failed');
    expect(screen.queryByRole('combobox')).toBeNull();
    cleanup();
    show(run({ filesMissing: true }));
    expect(screen.getByTestId('terrain-flow-status').textContent).toBe('Files missing');
    expect(screen.queryByRole('combobox')).toBeNull();
  });
});

describe('the words of a water-flow run', () => {
  const t = i18n.t.bind(i18n) as never;

  it('gives an area in the unit of its size', () => {
    expect(groundText(t, 'en', 640)).toBe('640 m²');
    expect(groundText(t, 'en', 52_300)).toBe('5.23 ha');
    expect(groundText(t, 'en', 3_456_000)).toBe('3.46 km²');
  });

  it('says what was done with the hollows', () => {
    expect(hollowsText(t, 'en', { depressions: 'fill', shallowMeters: 0 })).toBe('hollows filled');
    expect(hollowsText(t, 'en', { depressions: 'keep', shallowMeters: 1.5 })).toBe('hollows up to 1.5 m filled');
  });

  it('has words of its own for a failure, known or not', () => {
    expect(terrainFlowFailureText(t, 'terrain_flow.no_elevation')).toContain('no elevation');
    expect(terrainFlowFailureText(t, 'terrain_flow.something_new')).toBe('The run could not be computed.');
    expect(terrainFlowFailureText(t, null)).toBe('The run could not be computed.');
  });
});
