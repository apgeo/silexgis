// SPDX-License-Identifier: AGPL-3.0-or-later
import { afterEach, describe, expect, it, vi } from 'vitest';
import { newCompilationContext } from 'ol/expr/gpu.js';
import { ColorType } from 'ol/expr/expression.js';
import { expressionToGlsl } from 'ol/render/webgl/compileUtil.js';
import type { TerrainFlowProduct, TerrainFlowResultInfo } from '../api/hooks/terrainFlow.ts';
import { getOverlayGroup } from './mapContext.ts';
import { syncTerrainFlowLayers, terrainFlowLayerId, terrainFlowStyle } from './terrainFlowLayers.ts';

// The real source opens the file the moment it is built, which a test has no server to answer.
vi.mock('ol/source/GeoTIFF', async () => {
  const actual = await vi.importActual<typeof import('ol/source/DataTile')>('ol/source/DataTile');
  return {
    default: class GeoTIFFStub extends actual.default {
      readonly options: Record<string, unknown>;
      constructor(options: Record<string, unknown>) {
        super({ loader: () => new Float32Array(1), bandCount: 1 });
        this.options = options;
      }
    },
  };
});

const products: TerrainFlowProduct[] = ['accumulation', 'wetness', 'planCurvature', 'profileCurvature'];

function run(id: string, over: Partial<TerrainFlowResultInfo> = {}): TerrainFlowResultInfo {
  return {
    id,
    areaName: 'Invented area',
    status: 'ready',
    pictures: products.map((product) => ({
      product,
      cells: 10,
      minimum: -1,
      maximum: 1,
      low: -1,
      high: 1,
      url: `/content/${product}?token=a`,
    })),
    ...over,
  } as TerrainFlowResultInfo;
}

const layers = () => getOverlayGroup().getLayers().getArray();

afterEach(() => getOverlayGroup().getLayers().clear());

describe('the pictures of water-flow runs on the map', () => {
  it('draws the one picture chosen of a run, beneath everything, and takes it away again', () => {
    syncTerrainFlowLayers([run('a'), run('b')], { a: 'wetness' }, new Map());

    expect(layers().map((layer) => layer.get('id'))).toEqual([terrainFlowLayerId('a')]);
    expect(layers()[0].get('product')).toBe('wetness');
    expect(layers()[0].getOpacity()).toBe(0.7);

    syncTerrainFlowLayers([run('a'), run('b')], {}, new Map());
    expect(layers()).toHaveLength(0);
  });

  it('makes another layer for another picture, whose range and colours differ', () => {
    syncTerrainFlowLayers([run('a')], { a: 'wetness' }, new Map());
    const first = layers()[0];

    syncTerrainFlowLayers([run('a')], { a: 'planCurvature' }, new Map());

    expect(layers()).toHaveLength(1);
    expect(layers()[0]).not.toBe(first);
  });

  it('keeps the layer and reads from the new address when only the signature changed', () => {
    syncTerrainFlowLayers([run('a')], { a: 'wetness' }, new Map([[terrainFlowLayerId('a'), 0.4]]));
    const first = layers()[0];
    const renewed = run('a');
    renewed.pictures = renewed.pictures.map((picture) => ({ ...picture, url: `${picture.url}2` }));

    syncTerrainFlowLayers([renewed], { a: 'wetness' }, new Map());

    expect(layers()[0]).toBe(first);
    expect(first.get('url')).toBe('/content/wetness?token=a2');
  });

  it('draws nothing of a run that is not finished, whose files are gone, or that is no longer listed', () => {
    const gone = run('c');
    gone.pictures = gone.pictures.map((picture) => ({ ...picture, url: null }));
    const shown = { a: 'wetness', c: 'wetness', d: 'wetness' } as const;

    syncTerrainFlowLayers([run('a', { status: 'computing' }), gone], shown, new Map());

    expect(layers()).toHaveLength(0);
  });

  it('leaves the layers of every other family alone', () => {
    syncTerrainFlowLayers([run('a')], { a: 'wetness' }, new Map());
    layers()[0].set('id', 'cave-potential:x');

    syncTerrainFlowLayers([], {}, new Map());

    expect(layers()).toHaveLength(1);
  });

  it.each(products)('has a style for %s that the map can compile', (product) => {
    const style = terrainFlowStyle({ product, low: -2, high: 2 });
    expect(() => expressionToGlsl(newCompilationContext(), style.color as never, ColorType)).not.toThrow();
  });
});
