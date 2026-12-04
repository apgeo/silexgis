// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect, type Page } from '@playwright/test';
// Straight from Playwright this spec would run unwatched: the guard is what records uncaught
// errors, unhandled rejections and console errors across the whole browser context.
import { test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';

/**
 * What a phone is given instead of a desktop's layout, measured in a real browser at a phone's
 * width and at a desktop's: a list's secondary filters and less-used buttons folded away, the
 * lists whose meaning is in their columns drawn as one card per row, the map's extra tools behind
 * one button and its editing bar behind Edit, and the touch-sized table and map buttons. Each is
 * asserted on both sides, because the point of every one of them is that the desktop is unchanged.
 */
const PHONE = { width: 390, height: 844 };
const DESKTOP = { width: 1440, height: 900 };

/** Reached at a desktop width (the address round trip waits for the desktop frame), then sized. */
async function open(page: Page, path: string, size: { width: number; height: number }) {
  await page.setViewportSize({ width: 1280, height: 800 });
  await gotoRoute(page, path);
  await page.setViewportSize(size);
}

const sideways = (page: Page) =>
  page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);

test('a list folds its filters and less-used buttons on a phone and leaves them on a desktop', async ({ page }) => {
  test.setTimeout(300_000);
  await login(page);

  await open(page, '/caves', PHONE);
  await expect(page.getByTestId('cave-registry-search')).toBeVisible({ timeout: 30_000 });
  await expect(page.getByTestId('cave-registry-filters-toggle')).toBeVisible();
  await expect(page.getByTestId('cave-registry-type')).toHaveCount(0);
  await expect(page.getByTestId('cave-registry-more')).toBeVisible();
  await expect(page.getByTestId('cave-registry-show-on-map')).toHaveCount(0);
  await page.getByTestId('cave-registry-filters-toggle').click();
  await expect(page.getByTestId('cave-registry-type')).toBeVisible();
  expect(await sideways(page)).toBeLessThanOrEqual(0);

  await open(page, '/trip-logs', PHONE);
  await expect(page.getByTestId('trip-list-filters-toggle')).toBeVisible({ timeout: 30_000 });
  await expect(page.getByTestId('trip-facets')).toHaveCount(0);
  await expect(page.getByTestId('trip-list-more')).toBeVisible();
  await expect(page.getByTestId('trip-list-export')).toHaveCount(0);

  await open(page, '/gallery', PHONE);
  await expect(page.getByTestId('gallery-filters-toggle')).toBeVisible({ timeout: 30_000 });
  await expect(page.getByTestId('gallery-advanced')).toHaveCount(0);

  await open(page, '/caves', DESKTOP);
  await expect(page.getByTestId('cave-registry-type')).toBeVisible({ timeout: 30_000 });
  await expect(page.getByTestId('cave-registry-show-on-map')).toBeVisible();
  await expect(page.getByTestId('cave-registry-filters-toggle')).toHaveCount(0);
  await expect(page.getByTestId('cave-registry-more')).toHaveCount(0);

  await open(page, '/trip-logs', DESKTOP);
  await expect(page.getByTestId('trip-facets')).toBeVisible({ timeout: 30_000 });
  await expect(page.getByTestId('trip-list-export')).toBeVisible();
  await expect(page.getByTestId('trip-list-more')).toHaveCount(0);

  await open(page, '/gallery', DESKTOP);
  await expect(page.getByTestId('gallery-advanced')).toBeVisible({ timeout: 30_000 });
  await expect(page.getByTestId('gallery-filters-toggle')).toHaveCount(0);
});

test('the audit trail and the accounts are a card per row on a phone and a table on a desktop', async ({ page }) => {
  test.setTimeout(300_000);
  await login(page);

  for (const path of ['/admin/audit', '/admin/users']) {
    await open(page, path, PHONE);
    const stacked = page.locator('.table-stacked-on-phone');
    await expect(stacked.locator('tr.ant-table-row').first(), path).toBeVisible({ timeout: 30_000 });
    await expect(stacked.locator('.ant-table-thead'), path).toBeHidden();
    // Every row inside the screen: nothing to scroll sideways to read the end of an entry.
    const widest = await stacked
      .locator('tr.ant-table-row')
      .evaluateAll((rows) => Math.max(...rows.map((row) => row.getBoundingClientRect().right)));
    expect(widest, path).toBeLessThanOrEqual(PHONE.width);
    expect(await sideways(page), path).toBeLessThanOrEqual(0);
    // Each value is named by its column.
    expect(await stacked.locator('td[data-label]').count(), path).toBeGreaterThan(0);

    await open(page, path, DESKTOP);
    await expect(page.locator('.ant-table-thead').first(), path).toBeVisible({ timeout: 30_000 });
    await expect(page.locator('.table-stacked-on-phone'), path).toHaveCount(0);
  }
});

test('an upload page’s title keeps its own line above its button on a phone', async ({ page }) => {
  test.setTimeout(180_000);
  await login(page);
  await open(page, '/uploads', PHONE);
  const header = page.getByTestId('page-header');
  await expect(header.getByRole('heading', { level: 1 })).toBeVisible({ timeout: 30_000 });
  const boxes = await header.evaluate((element) => {
    const heading = element.querySelector('[data-testid="page-header-title-line"]') as HTMLElement;
    const actions = element.querySelector('[data-testid="page-header-actions"]') as HTMLElement | null;
    return {
      title: heading.getBoundingClientRect().toJSON() as DOMRect,
      actions: actions ? (actions.getBoundingClientRect().toJSON() as DOMRect) : null,
    };
  });
  // The title's line has the width of the screen rather than what a button left it.
  expect(boxes.title.width).toBeGreaterThan(PHONE.width / 2);
  if (boxes.actions) expect(boxes.actions.top).toBeGreaterThanOrEqual(boxes.title.bottom);
});

test('a card’s title wraps on a phone and stays on one line on a desktop', async ({ page }) => {
  test.setTimeout(180_000);
  await login(page);
  await open(page, '/admin/render-nodes', PHONE);
  const title = page.locator('.ant-card-head-title').first();
  await expect(title).toBeVisible({ timeout: 30_000 });
  expect(await title.evaluate((element) => getComputedStyle(element).whiteSpace)).toBe('normal');
  await page.setViewportSize(DESKTOP);
  await expect.poll(() => title.evaluate((element) => getComputedStyle(element).whiteSpace)).toBe('nowrap');
});

test('the phone map keeps its extra tools behind one button and its editing bar behind Edit', async ({ page }) => {
  test.setTimeout(300_000);
  await login(page);

  await open(page, '/map', DESKTOP);
  await expect(page.getByTestId('map-scene3d-toggle')).toBeVisible({ timeout: 30_000 });
  await expect(page.getByTestId('map-more-tools')).toHaveCount(0);

  await page.setViewportSize(PHONE);
  const more = page.getByTestId('map-more-tools');
  await expect(more).toBeVisible({ timeout: 30_000 });
  await expect(page.getByTestId('map-scene3d-toggle')).toHaveCount(0);
  // Nothing of the editing bar but its Edit button until somebody means to edit.
  await expect(page.getByTestId('edit-start')).toBeVisible();
  await expect(page.getByTestId('edit-tool-strip')).toHaveCount(0);
  await page.getByTestId('edit-start').click();
  await expect(page.getByTestId('edit-save-cluster')).toBeVisible();
  await expect(page.getByTestId('edit-tools')).toBeVisible();
  await page.getByTestId('edit-done').click();
  await expect(page.getByTestId('edit-start')).toBeVisible();

  // The 3D switch opens the 3D view's own page: there is no room for a pane beside the map.
  await more.click();
  await page.getByRole('menuitem', { name: /Open the 3D view|Deschide vederea 3D/ }).click();
  await expect(page).toHaveURL(/\/map3d/);
});

test.describe('on a touch screen', () => {
  test.use({ viewport: PHONE, hasTouch: true, isMobile: true });

  test('a table’s expand button is a target a finger can hit', async ({ page }) => {
    test.setTimeout(180_000);
    await login(page);
    await gotoRoute(page, '/admin/users');
    const icon = page.locator('.ant-table-row-expand-icon').first();
    await expect(icon).toBeVisible({ timeout: 30_000 });
    const box = await icon.boundingBox();
    expect(box!.width).toBeGreaterThanOrEqual(24);
    expect(box!.height).toBeGreaterThanOrEqual(24);
  });
});

test('a desktop table’s expand button keeps its size', async ({ page }) => {
  test.setTimeout(180_000);
  await login(page);
  await page.setViewportSize(DESKTOP);
  await gotoRoute(page, '/admin/users');
  const icon = page.locator('.ant-table-row-expand-icon').first();
  await expect(icon).toBeVisible({ timeout: 30_000 });
  expect((await icon.boundingBox())!.width).toBeLessThan(24);
});
