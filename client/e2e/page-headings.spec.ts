// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect, type Page } from '@playwright/test';
// Straight from Playwright this spec would run unwatched: the guard is what records uncaught
// errors, unhandled rejections and console errors across the whole browser context.
import { test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';

/**
 * Every page's one top-level heading, and the phone-only touch sizes, measured in a real browser.
 *
 * A screen-reader user moves between pages by the first-level heading and a browser outline starts
 * from it; the pages used to draw their names as third- or fourth-level headings and the map and
 * the 3D view drew none. The title keeps the size it always had, which only a browser can measure.
 * On a touch screen the stepping arrows of a number field were a pixel or two wide — hit only by
 * accident while scrolling — and are taken away there; a desktop keeps them.
 */
const PHONE = { width: 390, height: 844 };
const DESKTOP = { width: 1440, height: 900 };

/**
 * Pages with a visible title, and those whose title only a screen reader hears. The sweep reaches
 * every kind of frame: the application's own pages, the settings shell, a pop-out panel, a public
 * page drawn without the frame, and an address the application does not answer.
 */
const VISIBLE = [
  '/dashboard',
  '/caves',
  '/caves/new',
  '/admin/audit',
  '/admin/users',
  '/admin/messaging',
  '/admin/storage',
  '/admin/maintenance',
  '/admin/pipeline-workers',
  '/tools/coordinates',
  '/settings/profile',
  '/settings/advanced',
  '/graph',
  '/panel/selection',
  '/gallery/public',
  '/no-such-page-here',
];
const HIDDEN = ['/map', '/map3d', '/cabinets', '/admin/render-nodes'];
const OUTSIDE_FRAME = ['/panel/selection', '/gallery/public'];

async function headingCount(page: Page): Promise<number> {
  return page.locator('h1').count();
}

for (const [label, size] of [
  ['desktop', DESKTOP],
  ['phone', PHONE],
] as const) {
  test(`each page has exactly one first-level heading on a ${label}`, async ({ page }) => {
    test.setTimeout(300_000);
    await login(page);
    // The size is set before each page loads: shrinking the window under an open map is a
    // separate matter from the heading, with a spec of its own.
    await page.setViewportSize(size);
    for (const path of [...VISIBLE, ...HIDDEN]) {
      // A pop-out panel and a public page are drawn without the application's frame, which is
      // what the route helper waits for; the session is already open, so the address is enough.
      if (OUTSIDE_FRAME.includes(path)) {
        await page.goto(path);
      } else {
        await gotoRoute(page, path);
      }
      const heading = page.getByRole('heading', { level: 1 });
      await expect(heading, path).toHaveCount(1, { timeout: 30_000 });
      expect(await headingCount(page), path).toBe(1);
      if (VISIBLE.includes(path)) {
        await expect(heading, path).toBeVisible();
        // The size page titles were always drawn at (the third or fourth level), not the 38 px
        // a first-level heading would otherwise take.
        const px = await heading.evaluate((element) => parseFloat(getComputedStyle(element).fontSize));
        expect(px, path).toBeLessThanOrEqual(24);
      }
    }
  });
}

test.describe('on a touch screen', () => {
  test.use({ viewport: PHONE, hasTouch: true, isMobile: true });

  test('a number field draws no stepping arrows', async ({ page }) => {
    test.setTimeout(180_000);
    await login(page);
    await gotoRoute(page, '/admin/test-data');
    const field = page.locator('.ant-input-number').first();
    await expect(field).toBeVisible({ timeout: 30_000 });
    await field.locator('input').focus();
    await expect(field.locator('.ant-input-number-actions')).toBeHidden();
  });
});

test('a desktop number field keeps its stepping arrows', async ({ page }) => {
  test.setTimeout(180_000);
  await login(page);
  await page.setViewportSize(DESKTOP);
  await gotoRoute(page, '/admin/test-data');
  const field = page.locator('.ant-input-number').first();
  await expect(field).toBeVisible({ timeout: 30_000 });
  await field.hover();
  await expect(field.locator('.ant-input-number-actions')).toBeVisible();
});
