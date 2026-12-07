// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect, type Locator } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { entranceToPick, login, openScene3d, openScene3dAt, scene3dSurface } from './helpers.ts';

function intersects(a: { x: number; y: number; width: number; height: number }, b: typeof a): boolean {
  return a.x < b.x + b.width && b.x < a.x + a.width && a.y < b.y + b.height && b.y < a.y + a.height;
}

async function lineCount(text: Locator): Promise<number> {
  return text.evaluate((element) => {
    // An inline element broken over lines has one box per line; the tops tell them apart.
    const tops = new Set(Array.from(element.getClientRects(), (rect) => Math.round(rect.top)));
    return tops.size;
  });
}

/**
 * A position in an entrance's details is never broken inside itself: "45.53120°N" split from its
 * letter, or a latitude on one line and its longitude's degrees on the next, reads as two
 * different numbers.
 */
test("an entrance's position in the scene's details panel stays whole on its line", async ({ page }) => {
  test.slow();
  await login(page);
  await page.setViewportSize({ width: 1440, height: 900 });
  const entrance = await entranceToPick(page, { nothingDrawnOver: true });
  await openScene3dAt(page, entrance.lat, entrance.lon);
  const box = (await scene3dSurface(page).boundingBox())!;
  await expect(async () => {
    await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);
    await expect(page.getByTestId('scene3d-callout')).toBeVisible({ timeout: 2_000 });
  }).toPass({ timeout: 30_000 });

  const halves = page.locator('.coordinate-text');
  await expect(halves.first()).toBeVisible({ timeout: 15_000 });
  for (const half of await halves.all()) {
    if (!(await half.isVisible())) continue;
    expect(await lineCount(half), `"${await half.textContent()}" on one line`).toBe(1);
  }
});

/**
 * On a phone the engine's attribution strip wraps across the bottom of the scene. The notices
 * about the data in view printed over it, two texts on top of each other, one of them a licence.
 */
test('the notices about the data in view stay clear of the attribution on a phone', async ({ page }) => {
  test.slow();
  await login(page);
  await page.setViewportSize({ width: 390, height: 844 });
  await openScene3d(page);
  const credits = page.locator('.cesium-widget-credits').first();
  await expect(credits).toBeVisible({ timeout: 30_000 });
  const notices = page.locator('.scene3d-data-state .scene3d-notice');
  // The demo data draws a survey with no depths on the surface, which the scene says; without a
  // notice there is nothing to measure and the check would pass for the wrong reason.
  await expect(notices.first()).toBeVisible({ timeout: 30_000 });
  const attribution = (await credits.boundingBox())!;
  for (const notice of await notices.all()) {
    const at = (await notice.boundingBox())!;
    expect(intersects(at, attribution), `"${await notice.textContent()}" clear of the attribution`).toBe(false);
  }
});
