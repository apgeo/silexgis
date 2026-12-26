// SPDX-License-Identifier: AGPL-3.0-or-later
import { afterEach, describe, expect, it } from 'vitest';
import { karstDrawingBounds, karstDrawingTop, setKarstDrawing, type KarstDrawing } from '../workspace/karstDrawing.ts';
import { attachKarstDrawing, createKarstDrawingLayer, getKarstDrawingSource, karstLegColour } from './karstDrawingLayer.ts';
import { karstDrawingPalette as palette } from './markerPalette.ts';

const drawing: KarstDrawing = {
  analysisId: 'a',
  caveId: 'c',
  caveName: 'Deep Cave',
  kind: 'flow',
  legs: [
    { line: [[25, 45], [25.001, 45.002]], value: 1 },
    { line: [[25.001, 45.002], [24.999, 45]], value: 0 },
  ],
  top: 1,
};

afterEach(() => setKarstDrawing(null));

describe('an analysed passage network on the map', () => {
  it('draws what was asked for before the map was opened, and takes it off again', () => {
    setKarstDrawing(drawing);
    const detach = attachKarstDrawing();
    expect(getKarstDrawingSource().getFeatures().map((leg) => leg.get('colour'))).toEqual([palette.ramp.at(-1), palette.none]);
    setKarstDrawing({ ...drawing, legs: drawing.legs.slice(0, 1) });
    expect(getKarstDrawingSource().getFeatures()).toHaveLength(1);
    setKarstDrawing(null);
    expect(getKarstDrawingSource().getFeatures()).toHaveLength(0);
    detach();
  });

  it('shows one just asked for although the layer was switched off, and leaves it off otherwise', () => {
    const layer = createKarstDrawingLayer();
    let detach = attachKarstDrawing();
    setKarstDrawing(drawing);
    layer.setVisible(false);
    // The map is left and opened again.
    detach();
    detach = attachKarstDrawing();
    expect(layer.getVisible()).toBe(false);
    setKarstDrawing({ ...drawing, analysisId: 'b' });
    expect(layer.getVisible()).toBe(true);
    detach();
  });

  it('gives every sector a colour of its own and grey to a leg between two', () => {
    const colours = Array.from({ length: 30 }, (_, i) => karstLegColour('sectors', i, 29));
    expect(new Set(colours).size).toBe(30);
    expect(karstLegColour('sectors', null, 29)).toBe(palette.none);
  });

  it('does not let one great hall take all the colours', () => {
    const sizes = [...Array.from({ length: 40 }, (_, i) => 1 + i / 10), 80, null];
    const top = karstDrawingTop('passage-size', sizes);
    expect(top).toBeLessThan(6);
    expect(karstLegColour('passage-size', 80, top)).toBe(palette.ramp.at(-1));
    expect(karstLegColour('passage-size', 1, top)).not.toBe(karstLegColour('passage-size', 3, top));
    expect(karstDrawingTop('passage-size', [null])).toBe(1);
  });

  it('dashes an estimate and draws the end of its range that is asked for', () => {
    const estimate: KarstDrawing = {
      ...drawing,
      kind: 'passage-size-estimate',
      legs: [
        { ...drawing.legs[0]!, value: 4, low: 0.1, high: 9 },
        { ...drawing.legs[1]!, value: null, low: null, high: null },
      ],
      top: 10,
    };
    const detach = attachKarstDrawing();
    const drawn = () => getKarstDrawingSource().getFeatures().map((leg) => [leg.get('colour'), leg.get('dashed')]);
    setKarstDrawing(estimate);
    expect(drawn()).toEqual([[karstLegColour('passage-size', 4, 10), true], [palette.none, false]]);
    setKarstDrawing({ ...estimate, figure: 'low' });
    expect(drawn()[0]).toEqual([palette.ramp[0], true]);
    setKarstDrawing({ ...estimate, figure: 'high' });
    expect(drawn()[0]).toEqual([palette.ramp.at(-1), true]);
    setKarstDrawing({ ...estimate, kind: 'passage-size' });
    expect(drawn()[0]![1]).toBe(false);
    detach();
  });

  it('knows where it lies', () => {
    expect(karstDrawingBounds(drawing)).toEqual([24.999, 45, 25.001, 45.002]);
    expect(karstDrawingBounds({ legs: [] })).toBeNull();
  });
});
