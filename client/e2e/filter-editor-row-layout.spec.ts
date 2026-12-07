// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { gotoRoute, login, mapAddress } from './helpers.ts';

const COUNTRY = { lat: 45.9, lon: 24.9, zoom: 6.5 };

/**
 * A condition's delete button belongs to the condition. When the condition's fields wrapped, the
 * button used to wrap with them onto a line of its own, where it read as deleting whatever was
 * under it; it stays at the end of the condition's first line, inside the editor.
 */
test("a condition's delete stays on the condition's first line, inside the editor", async ({ page }) => {
  await login(page);
  await page.setViewportSize({ width: 1440, height: 900 });
  await gotoRoute(page, mapAddress(COUNTRY));
  await expect(page.locator('.ol-viewport')).toBeVisible({ timeout: 45_000 });
  await page.getByTestId('map-filter-edit').click();
  const editor = page.getByTestId('filter-editor');
  await expect(editor).toBeVisible();
  await page.getByTestId('filter-editor-add-row-root').click();

  const row = (await page.getByTestId('filter-editor-row-0').boundingBox())!;
  const remove = (await page.getByTestId('filter-editor-remove-0').boundingBox())!;
  const field = (await page.getByTestId('filter-editor-field-0').boundingBox())!;
  const frame = (await editor.boundingBox())!;
  expect(remove.y - row.y, 'on the first line of its condition').toBeLessThan(field.height);
  expect(remove.x + remove.width, 'inside the editor').toBeLessThanOrEqual(frame.x + frame.width + 1);
  // And at its end, after the fields it deletes.
  expect(remove.x).toBeGreaterThan(field.x);
});
