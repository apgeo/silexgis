// SPDX-License-Identifier: AGPL-3.0-or-later
import { afterEach, describe, expect, it } from 'vitest';
import { useWorkspaceStore } from './workspaceStore.ts';

afterEach(() => {
  useWorkspaceStore.setState({
    overlayOpacity: {},
    visibleTerrainDerivativeIds: [],
    rasterOpacity: {},
    baseOpacity: {},
    overlayVisible: {},
    scene3dSurfaceMode: 'overlay',
    scene3dWallsMode: 'selected',
  });
});

describe('workspaceStore overlay opacity', () => {
  it('sets and merges per-overlay opacity, last write wins per key', () => {
    const { setOverlayOpacity } = useWorkspaceStore.getState();
    setOverlayOpacity('entrances', 0.5);
    setOverlayOpacity('surface-features', 0.2);
    setOverlayOpacity('entrances', 0.8);

    expect(useWorkspaceStore.getState().overlayOpacity).toEqual({
      entrances: 0.8,
      'surface-features': 0.2,
    });
  });

  it('keeps raster opacity independent of overlay opacity', () => {
    const store = useWorkspaceStore.getState();
    store.setRasterOpacity('r1', 0.3);
    store.setOverlayOpacity('centerlines', 0.6);

    expect(useWorkspaceStore.getState().rasterOpacity).toEqual({ r1: 0.3 });
    expect(useWorkspaceStore.getState().overlayOpacity).toEqual({ centerlines: 0.6 });
  });

  it('sets and merges per-base-layer opacity keyed by id, independent of overlays', () => {
    const store = useWorkspaceStore.getState();
    store.setBaseOpacity(1, 0.4);
    store.setBaseOpacity(2, 0.7);
    store.setBaseOpacity(1, 0.9);
    store.setOverlayOpacity('entrances', 0.5);

    expect(useWorkspaceStore.getState().baseOpacity).toEqual({ 1: 0.9, 2: 0.7 });
    expect(useWorkspaceStore.getState().overlayOpacity).toEqual({ entrances: 0.5 });
  });

  it('resetBaseOpacity replaces the whole map so stale dims do not survive a view apply', () => {
    const store = useWorkspaceStore.getState();
    store.setBaseOpacity(1, 0.4);
    store.setBaseOpacity(2, 0.7);

    // Applying a view that only mentions base 2: base 1 must drop out entirely (→ opaque),
    // not linger at 0.4.
    store.resetBaseOpacity({ 2: 0.5 });

    expect(useWorkspaceStore.getState().baseOpacity).toEqual({ 2: 0.5 });
  });
});

describe('workspaceStore overlay visibility', () => {
  it('starts with nothing hidden, so a view opens showing everything it has', () => {
    // Absence means shown: nothing has to enumerate the overlays before a view can be drawn.
    expect(useWorkspaceStore.getState().overlayVisible).toEqual({});
  });

  it('records what was hidden, keyed the same way the opacities are', () => {
    const { setOverlayVisible, setOverlayOpacity } = useWorkspaceStore.getState();
    setOverlayVisible('centerlines', false);
    setOverlayVisible('entrances', true);
    setOverlayOpacity('centerlines', 0.5);

    // One key names one layer across both maps and both settings — a viewer who dims the survey
    // lines in one view does not meet a second, independent setting in the other.
    expect(useWorkspaceStore.getState().overlayVisible).toEqual({
      centerlines: false,
      entrances: true,
    });
    expect(useWorkspaceStore.getState().overlayOpacity).toEqual({ centerlines: 0.5 });
  });
});

describe('workspaceStore surface mode', () => {
  it('starts by drawing the cave over the ground', () => {
    expect(useWorkspaceStore.getState().scene3dSurfaceMode).toBe('overlay');
  });

  it('remembers the cutaway a viewer asked for', () => {
    useWorkspaceStore.getState().setScene3dSurfaceMode('cutaway');

    expect(useWorkspaceStore.getState().scene3dSurfaceMode).toBe('cutaway');
  });
});

describe('workspaceStore walls mode', () => {
  it('starts on the selected cave, which reads one mesh rather than a view of them', () => {
    expect(useWorkspaceStore.getState().scene3dWallsMode).toBe('selected');
  });

  it('remembers that every cave in view was asked for, apart from whether the walls are on', () => {
    const store = useWorkspaceStore.getState();
    store.setScene3dWallsMode('inView');
    store.setOverlayVisible('survey-mesh', false);

    // Two settings of one layer: turning the walls off does not forget which walls were wanted.
    expect(useWorkspaceStore.getState().scene3dWallsMode).toBe('inView');
    expect(useWorkspaceStore.getState().overlayVisible).toEqual({ 'survey-mesh': false });
  });
});

describe('workspaceStore swapping one ground picture for another', () => {
  it('draws the new one with the transparency of the one it replaces, and touches no other', () => {
    useWorkspaceStore.setState({ visibleTerrainDerivativeIds: ['slope', 'north'], overlayOpacity: { north: 0.4 } });

    useWorkspaceStore.getState().swapTerrainDerivative('east', ['north', 'west']);

    const state = useWorkspaceStore.getState();
    expect(state.visibleTerrainDerivativeIds).toEqual(['slope', 'east']);
    expect(state.overlayOpacity).toEqual({ north: 0.4, east: 0.4 });
  });

  it('keeps the transparency a picture has when it takes nobody’s place', () => {
    useWorkspaceStore.setState({ visibleTerrainDerivativeIds: ['slope'], overlayOpacity: { east: 0.7 } });

    useWorkspaceStore.getState().swapTerrainDerivative('east', ['north']);

    expect(useWorkspaceStore.getState().visibleTerrainDerivativeIds).toEqual(['slope', 'east']);
    expect(useWorkspaceStore.getState().overlayOpacity).toEqual({ east: 0.7 });
  });

  it('only takes the others off when nothing is to be drawn in their place', () => {
    useWorkspaceStore.setState({ visibleTerrainDerivativeIds: ['slope', 'north'] });

    useWorkspaceStore.getState().swapTerrainDerivative(null, ['north', 'east']);

    expect(useWorkspaceStore.getState().visibleTerrainDerivativeIds).toEqual(['slope']);
  });
});
