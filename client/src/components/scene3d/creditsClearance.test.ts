// SPDX-License-Identifier: AGPL-3.0-or-later
import { afterEach, describe, expect, it } from 'vitest';
import { watchCreditsHeight } from './creditsClearance.ts';

function creditsOf(height: number): HTMLElement {
  const credits = document.createElement('div');
  credits.className = 'cesium-widget-credits';
  Object.defineProperty(credits, 'offsetHeight', { configurable: true, get: () => height });
  return credits;
}

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));

afterEach(() => {
  document.body.innerHTML = '';
});

describe('the room the scene keeps for its attribution', () => {
  it('measures the attribution strip once the engine draws it, and again when it changes', async () => {
    // The strip wraps onto two or three lines in a narrow scene, and the notices stand above it
    // by its real height rather than a guess at it.
    const wrap = document.createElement('div');
    const slot = document.createElement('div');
    wrap.append(slot);
    document.body.append(wrap);
    const stop = watchCreditsHeight(slot, wrap);
    expect(wrap.style.getPropertyValue('--scene3d-credits-height')).toBe('');

    slot.append(creditsOf(38));
    await flush();
    expect(wrap.style.getPropertyValue('--scene3d-credits-height')).toBe('38px');

    slot.replaceChildren(creditsOf(19));
    await flush();
    expect(wrap.style.getPropertyValue('--scene3d-credits-height')).toBe('19px');
    stop();
  });
});
