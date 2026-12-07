// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect, type Page } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { asPerson, localDay, tripBody, tryAsPerson } from './arrange.ts';
import { gotoRoute, login } from './helpers.ts';
import { CHOICE_KEY } from '../src/i18n/languageStorage.ts';

/**
 * A trip page's header holds the few actions an author reaches for — the stage as one control,
 * Publish beside it, Edit — and folds the rest into "More", whose last item is always Delete. It
 * used to hold every action as a button of equal weight: a draft showed ten in three rows on a
 * phone, and Delete moved about as the language and the stage changed how the others wrapped,
 * which is how a destructive button gets pressed by habit.
 */
async function onScreen(page: Page, testId: string, width: number) {
  const box = (await page.getByTestId(testId).boundingBox())!;
  expect(box.x, `${testId} starts on screen at ${width}`).toBeGreaterThanOrEqual(0);
  expect(box.x + box.width, `${testId} ends on screen at ${width}`).toBeLessThanOrEqual(width);
  return box;
}

for (const language of ['en', 'ro'] as const) {
  test(`a trip's header keeps the stage, Publish and Edit in view, and Delete last under More (${language})`, async ({
    page,
  }) => {
    await login(page);
    // Chosen after signing in, which the helper does by English labels; every page opened from
    // here on reads the language this run is about.
    await page.context().addInitScript(
      ({ key, value }) => window.localStorage.setItem(key, value),
      { key: CHOICE_KEY, value: language },
    );
    const trip = await asPerson<{ id: string }>(
      page,
      'POST',
      '/api/v1/trip-logs',
      tripBody(`E2E Header ${language} ${Date.now()}`, localDay(-1)),
    );
    try {
      const edit = language === 'en' ? 'Edit trip log' : 'Editare jurnal';
      for (const width of [1440, 390]) {
        await page.setViewportSize({ width, height: 900 });
        await gotoRoute(page, `/trip-logs/${trip.id}`);
        await expect(page.getByTestId('trip-more')).toBeVisible({ timeout: 30_000 });

        // In view, whole: the stage, Edit and More — and no Delete among them.
        const stage = await onScreen(page, 'activity-stage', width);
        const more = await onScreen(page, 'trip-more', width);
        const editBox = (await page.getByRole('button', { name: edit }).boundingBox())!;
        expect(editBox.x + editBox.width, `Edit on screen at ${width}`).toBeLessThanOrEqual(width);
        await expect(page.getByTestId('trip-delete')).toHaveCount(0);
        // The header's controls take two lines at most, even on a phone.
        expect(more.y - stage.y, `header in two lines at most at ${width}`).toBeLessThan(stage.height * 2 + 16);
        // Nothing in the header pushes the page sideways.
        const scrollWidth = await page.evaluate(() => document.documentElement.scrollWidth);
        expect(scrollWidth, `no sideways scroll at ${width}`).toBeLessThanOrEqual(width);

        // Delete is More's last item, on screen.
        await page.getByTestId('trip-more').click();
        const items = page.locator('.ant-dropdown:visible [role="menuitem"]');
        await expect(items.last()).toHaveAttribute('data-testid', 'trip-delete');
        await onScreen(page, 'trip-delete', width);
        await page.keyboard.press('Escape');
        await expect(page.getByTestId('trip-delete')).toBeHidden();
      }
    } finally {
      await tryAsPerson(page, 'DELETE', `/api/v1/trip-logs/${trip.id}`);
    }
  });
}
