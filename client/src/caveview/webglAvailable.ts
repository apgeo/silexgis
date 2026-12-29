// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * Whether this browser gives out a drawing context for 3D at all. For a place that has another way
 * of doing its job and says so, rather than starting a viewer that can only fail. The context asked
 * for is given back at once: a page may hold only a few.
 */
export function webglAvailable(): boolean {
  try {
    const context = document.createElement('canvas').getContext('webgl2');
    context?.getExtension('WEBGL_lose_context')?.loseContext();
    return context !== null;
  } catch {
    return false;
  }
}
