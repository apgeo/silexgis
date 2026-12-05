// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';
import { CHOICE_KEY } from '../src/i18n/languageStorage.ts';

/**
 * The language is under Account, in a "Language and region" card, at a phone's width and a
 * desktop's; and the settings side nav lets a long section name wrap rather than cutting it off
 * with an ellipsis — Romanian, whose names are the longer, is the case measured.
 */
test('language sits under Account, and the settings nav never cuts a section name short', async ({
  page,
  consoleErrors,
}) => {
  // The account page asks for the caller's newest data export on every visit, and an account that
  // never requested one is answered 404 — the page's normal empty state, read as "none", which the
  // browser still reports to its console as a failed resource.
  consoleErrors.allow(
    /\/api\/v1\/me\/data-export(\?|:|$)/,
    "a missing data export is the account page's normal empty state, answered 404 and read as none",
  );
  await login(page);
  // Chosen after signing in, which the helper does by English labels.
  await page.context().addInitScript(
    ({ key, value }) => window.localStorage.setItem(key, value),
    { key: CHOICE_KEY, value: 'ro' },
  );

  for (const width of [1440, 390]) {
    await page.setViewportSize({ width, height: 900 });
    await gotoRoute(page, '/settings/account');
    const card = page.getByTestId('settings-language-region');
    await expect(card).toBeVisible({ timeout: 30_000 });
    await expect(card).toContainText('Limbă și regiune');
    const box = (await card.boundingBox())!;
    expect(box.x + box.width, `language card on screen at ${width}`).toBeLessThanOrEqual(width);
    const scrollWidth = await page.evaluate(() => document.documentElement.scrollWidth);
    expect(scrollWidth, `no sideways scroll at ${width}`).toBeLessThanOrEqual(width);

    if (width === 1440) {
      // Every section name in the side nav is shown whole: nothing is clipped inside its item.
      const names = page.locator('.settings-nav .ant-menu-title-content');
      await expect(names.first()).toBeVisible();
      const clipped = await names.evaluateAll((nodes) =>
        nodes.filter((node) => node.scrollWidth > node.clientWidth + 1).map((node) => node.textContent),
      );
      expect(clipped).toEqual([]);
    }
  }
});
