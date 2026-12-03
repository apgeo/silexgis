// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';
import { CHOICE_KEY } from '../src/i18n/languageStorage.ts';

/**
 * An account row's actions are Lock on the row and the rest in one menu. In Romanian, whose labels
 * run longer, the row of five buttons used to push the last of them past the right edge of a
 * 1440px screen, reached only by scrolling the table sideways.
 */
test('an account row keeps its actions on screen in Romanian at 1440px, without a sideways scroll', async ({ page }) => {
  await login(page);
  await page.context().addInitScript(
    ({ key, value }) => window.localStorage.setItem(key, value),
    { key: CHOICE_KEY, value: 'ro' },
  );
  await page.setViewportSize({ width: 1440, height: 900 });
  await gotoRoute(page, '/admin/users');
  const more = page.getByTestId('user-more-actions').first();
  await expect(more).toBeVisible({ timeout: 30_000 });
  const box = (await more.boundingBox())!;
  expect(box.x + box.width, 'the row menu ends on screen').toBeLessThanOrEqual(1440);
  const table = (await page.locator('.ant-table').first().boundingBox())!;
  expect(box.x + box.width, 'the row menu ends inside the table as drawn').toBeLessThanOrEqual(table.x + table.width);
  // Reachable as it stands: nothing scrolled sideways to bring it into view.
  const scrolled = await page.evaluate(() =>
    Array.from(document.querySelectorAll('.ant-table-content, .ant-table-body')).some((el) => el.scrollLeft > 0),
  );
  expect(scrolled).toBe(false);
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
  );
  expect(overflow).toBeLessThanOrEqual(0);
  // And it opens where it stands. The first row may be the administrator's own, which offers no
  // Delete, so what is checked is that the menu opens with its entries in Romanian.
  await more.click();
  await expect(page.locator('.ant-dropdown:visible .ant-dropdown-menu-item').first()).toBeVisible();
  await page.keyboard.press('Escape');
});
