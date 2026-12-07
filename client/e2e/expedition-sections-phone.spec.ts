// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { asPerson, localDay, tryAsPerson } from './arrange.ts';
import { chooseOption, gotoRoute, login } from './helpers.ts';

/**
 * A camp has eight sections. On a phone four of them fitted the tab strip and the rest were
 * reachable only by swiping it, with nothing on screen saying there was more — so Photos, Files
 * and History were found by nobody who did not think to swipe. A picker names every section.
 */
test('every section of a camp is reached on a phone from a picker, without a swipe', async ({ page }) => {
  await login(page);
  const camp = await asPerson<{ id: string }>(page, 'POST', '/api/v1/expeditions', {
    name: `E2E camp sections ${Date.now()}`,
    startDate: localDay(-5),
    endDate: localDay(-1),
    visibility: 'authenticated',
  });
  try {
    await page.setViewportSize({ width: 390, height: 844 });
    await gotoRoute(page, `/expeditions/${camp.id}`);
    const picker = page.getByRole('combobox', { name: 'Section of the camp' });
    await expect(picker).toBeVisible({ timeout: 30_000 });
    const box = (await picker.boundingBox())!;
    expect(box.x).toBeGreaterThanOrEqual(0);
    expect(box.x + box.width).toBeLessThanOrEqual(390);

    // Chosen through the select itself, which shows the chosen section's name.
    await chooseOption(page, page.locator('.ant-select').filter({ has: picker }), 'History');
    await expect(page).toHaveURL(/[?&]tab=history/);

    // On a wide screen the strip is back, and holds every section on one line.
    await page.setViewportSize({ width: 1440, height: 900 });
    await expect(page.getByRole('tab', { name: 'History' })).toBeVisible({ timeout: 15_000 });
  } finally {
    await tryAsPerson(page, 'DELETE', `/api/v1/expeditions/${camp.id}`);
  }
});
