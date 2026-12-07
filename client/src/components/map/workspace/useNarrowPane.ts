// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useState } from 'react';

/**
 * Below this width a pane's floating controls take their narrow layout. Search beside the
 * selector, both beside the row of pane buttons, needs about this much before one of them is
 * squeezed to an icon.
 */
export const NARROW_PANE_PX = 640;

/**
 * Whether the element with this id is narrower than {@link NARROW_PANE_PX}, followed as it is
 * resized.
 *
 * The pane's own width, not the screen's: beside the 3D scene on a wide screen the map is a few
 * hundred pixels across, and a layout chosen by the window's width gave it the desktop controls —
 * search squeezed to a magnifier and a letter, with the pane's buttons drawn over it.
 */
export function useNarrowPane(elementId: string): boolean {
  const [narrow, setNarrow] = useState(false);
  useEffect(() => {
    const element = document.getElementById(elementId);
    if (!element || typeof ResizeObserver !== 'function') return;
    const observer = new ResizeObserver((entries) => {
      const width = entries[0]?.contentRect.width;
      // A pane not laid out yet measures nothing; that is not a narrow pane.
      if (width !== undefined && width > 0) setNarrow(width < NARROW_PANE_PX);
    });
    observer.observe(element);
    return () => observer.disconnect();
  }, [elementId]);
  return narrow;
}
