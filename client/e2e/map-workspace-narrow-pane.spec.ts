// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { registerAccount } from './arrange.ts';
import { gotoRoute, login, waitForScene3dReady } from './helpers.ts';

type Box = { x: number; y: number; width: number; height: number };
const intersects = (a: Box, b: Box) =>
  a.x < b.x + b.width && b.x < a.x + a.width && a.y < b.y + b.height && b.y < a.y + a.height;

/**
 * Beside the 3D scene on a 1440px screen the map's pane is a few hundred pixels wide. Its floating
 * controls kept their desktop layout there: search squeezed to a magnifier and a letter with the
 * map's buttons drawn over it. They take the narrow layout from the pane's own width, not the
 * screen's.
 */
test('beside the 3D scene the map keeps a usable search, clear of its buttons', async ({ page }) => {
  test.setTimeout(240_000);
  const member = await registerAccount(page.request, 'narrow-pane');
  await login(page, member.email, member.password);
  await page.setViewportSize({ width: 1440, height: 900 });
  await gotoRoute(page, '/map');
  await page.getByTestId('map-scene3d-toggle').click();
  await waitForScene3dReady(page, 120_000);

  const pane = (await page.getByTestId('map-canvas').boundingBox())!;
  expect(pane.width, 'the map pane is narrow beside the scene').toBeLessThan(720);

  await expect(page.getByLabel('Search features, trips or places…')).toBeVisible();
  const searchBox = (await page.locator('.map-search-overlay .ant-select').first().boundingBox())!;
  expect(searchBox.width, 'search keeps room to type in').toBeGreaterThanOrEqual(200);
  const buttons = (await page.locator('.map-popout-overlay').boundingBox())!;
  expect(intersects(searchBox, buttons), 'the map buttons are not drawn over search').toBe(false);
  expect(searchBox.x + searchBox.width).toBeLessThanOrEqual(pane.x + pane.width);
});
