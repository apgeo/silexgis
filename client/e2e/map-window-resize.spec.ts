// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
// Straight from Playwright this spec would run unwatched: the guard is what records uncaught
// errors, unhandled rejections and console errors across the whole browser context.
import { test } from './consoleGuard.ts';
import { registerAccount } from './arrange.ts';
import { gotoRoute, login } from './helpers.ts';

/**
 * A window narrowed to a phone's width and widened again under an open map.
 *
 * The docks are resizable panes on a wide screen and drawers on a narrow one, so crossing the
 * width swaps one for the other while the page stays open — a browser window dragged narrower, a
 * tablet turned, a desktop browser's device toolbar. The map page used to ask the layout library
 * about a dock pane the library had not finished taking in, and the whole page fell to the error
 * screen. Crossing both ways, twice, must leave a working map with no error recorded.
 *
 * Signed in as an account of its own: a folded dock is kept with the account once it has stood for
 * a moment, and on a busy machine the second press can come later than that.
 */
const PHONE = { width: 390, height: 844 };
const DESKTOP = { width: 1440, height: 900 };

test('the map survives a window narrowed to a phone and widened again', async ({ page }) => {
  test.setTimeout(180_000);
  const member = await registerAccount(page.request, 'window-resize');
  await login(page, member.email, member.password);
  await page.setViewportSize(DESKTOP);
  await gotoRoute(page, '/map');
  const map = page.getByRole('application', { name: /^Map\./ });
  await expect(map).toBeVisible({ timeout: 45_000 });
  await expect(page.locator('.map-workspace-panel').first()).toBeAttached();

  for (let round = 0; round < 2; round++) {
    await page.setViewportSize(PHONE);
    await expect(page.getByTestId('map-dock-toggle-left')).toBeVisible();
    await expect(page.locator('.map-workspace-panel')).toHaveCount(0);
    await expect(map).toBeVisible();

    await page.setViewportSize(DESKTOP);
    await expect(page.locator('.map-workspace-panel').first()).toBeAttached();
    await expect(map).toBeVisible();
  }

  // The layer dock still folds and unfolds from its toggle once the panes are back.
  const toggle = page.getByTestId('map-dock-toggle-left');
  await toggle.click();
  await toggle.click();
  await expect(map).toBeVisible();
});
