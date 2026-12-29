// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect, it, vi } from 'vitest';

const chartLibrary = vi.hoisted(() => ({ asked: 0 }));
vi.mock('echarts/core', () => {
  chartLibrary.asked += 1;
  return { use: () => {}, init: () => ({}) };
});

/**
 * The dashboard is the page many people open the application on, and the chart library weighs more
 * than the rest of it. One ordinary import of a chart anywhere under the page would bring it back
 * into the first download, and nothing on screen would show that it had.
 */
it('does not bring the chart library with the dashboard, only with the tiles', async () => {
  await import('./DashboardPage.tsx');
  expect(chartLibrary.asked).toBe(0);

  await import('./RegistryTiles.tsx');
  expect(chartLibrary.asked).toBe(1);
});
