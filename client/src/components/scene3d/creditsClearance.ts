// SPDX-License-Identifier: AGPL-3.0-or-later

const CREDITS = '.cesium-widget-credits';
const PROPERTY = '--scene3d-credits-height';

/**
 * Keeps the height of the engine's attribution strip on `wrap` as a custom property, so what is
 * laid over the scene's bottom edge can stand above the strip by its real height.
 *
 * The strip is the engine's, drawn into `slot` once the engine starts and redrawn when the
 * drawing surface moves between views, and it wraps onto two or three lines in a narrow scene —
 * on a phone, or in the pane beside the map. A fixed allowance was right at one width and printed
 * the notices over the licence text at another. Returns what stops the watching.
 */
export function watchCreditsHeight(slot: HTMLElement, wrap: HTMLElement): () => void {
  let watched: HTMLElement | null = null;
  const resizes = typeof ResizeObserver === 'function' ? new ResizeObserver(() => measure()) : null;

  function measure() {
    if (watched !== null && watched.isConnected) {
      wrap.style.setProperty(PROPERTY, `${watched.offsetHeight}px`);
    }
  }

  function find() {
    const credits = slot.querySelector<HTMLElement>(CREDITS);
    if (credits !== watched) {
      if (watched !== null) resizes?.unobserve(watched);
      watched = credits;
      if (watched !== null) resizes?.observe(watched);
    }
    measure();
  }

  // Text added to the strip as other sources draw changes its height without replacing it, and
  // that is a change of the subtree rather than of the strip's own box until it re-lays out.
  const changes = new MutationObserver(find);
  changes.observe(slot, { childList: true, subtree: true, characterData: true });
  find();
  return () => {
    changes.disconnect();
    resizes?.disconnect();
  };
}
