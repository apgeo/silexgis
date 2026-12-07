// SPDX-License-Identifier: AGPL-3.0-or-later
import { act, cleanup, render } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { NARROW_PANE_PX, useNarrowPane } from './useNarrowPane.ts';

type Callback = (entries: { contentRect: { width: number } }[]) => void;
let observed: Callback | null = null;

beforeEach(() => {
  observed = null;
  vi.stubGlobal(
    'ResizeObserver',
    class {
      constructor(callback: Callback) {
        observed = callback;
      }
      observe() {}
      disconnect() {}
    },
  );
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

function Probe() {
  const narrow = useNarrowPane('pane-under-test');
  return (
    <div id="pane-under-test" data-narrow={String(narrow)}>
      pane
    </div>
  );
}

describe('a pane told it is narrow by its own width', () => {
  it('answers from the pane, not the screen: narrow beside the 3D scene on a wide screen', () => {
    // The map beside the scene on a 1440px screen is a few hundred pixels wide, and its floating
    // controls have to be laid out for that, whatever the window is.
    const { container } = render(<Probe />);
    const pane = container.querySelector('#pane-under-test')!;
    expect(pane.getAttribute('data-narrow')).toBe('false');

    act(() => observed!([{ contentRect: { width: 420 } }]));
    expect(pane.getAttribute('data-narrow')).toBe('true');

    act(() => observed!([{ contentRect: { width: NARROW_PANE_PX + 200 } }]));
    expect(pane.getAttribute('data-narrow')).toBe('false');
  });
});
