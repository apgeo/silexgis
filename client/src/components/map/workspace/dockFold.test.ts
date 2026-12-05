// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it, vi } from 'vitest';
import { foldedOrUnknown, matchFold, type FoldablePane } from './dockFold.ts';

function pane(collapsed: boolean | Error) {
  const handle = {
    isCollapsed: () => {
      if (collapsed instanceof Error) {
        throw collapsed;
      }
      return collapsed;
    },
    collapse: vi.fn<() => void>(),
    expand: vi.fn<() => void>(),
  };
  return handle satisfies FoldablePane;
}

describe('dock folding while the layout library takes a pane in', () => {
  it('reads a held pane as it is', () => {
    expect(foldedOrUnknown(pane(true))).toBe(true);
    expect(foldedOrUnknown(pane(false))).toBe(false);
    expect(foldedOrUnknown(null)).toBeNull();
  });

  it('reads a pane the library does not hold yet as unknown instead of failing the page', () => {
    expect(foldedOrUnknown(pane(new Error('Panel constraints not found for Panel ws-dock-layers')))).toBeNull();
    expect(foldedOrUnknown(pane(new Error('Layout not found for Panel ws-dock-details')))).toBeNull();
  });

  it('lets any other failure through', () => {
    expect(() => foldedOrUnknown(pane(new Error('something else')))).toThrow('something else');
  });

  it('folds or unfolds only a held pane that differs from the stored state', () => {
    const open = pane(false);
    matchFold(open, true);
    expect(open.collapse).toHaveBeenCalledOnce();
    const folded = pane(true);
    matchFold(folded, false);
    expect(folded.expand).toHaveBeenCalledOnce();
    const same = pane(true);
    matchFold(same, true);
    expect(same.collapse).not.toHaveBeenCalled();
    const unknown = pane(new Error('Panel constraints not found for Panel ws-dock-layers'));
    matchFold(unknown, true);
    expect(unknown.collapse).not.toHaveBeenCalled();
    expect(unknown.expand).not.toHaveBeenCalled();
  });
});
