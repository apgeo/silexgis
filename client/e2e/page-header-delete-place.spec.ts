// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect, type Page } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { asPerson, localDay, tripBody, tryAsPerson } from './arrange.ts';
import { gotoRoute, login } from './helpers.ts';
import { CHOICE_KEY } from '../src/i18n/languageStorage.ts';

/**
 * Delete has one place in a page's header — the far end of its action bar, set apart from the
 * button before it — whatever the language does to how the other buttons wrap and whatever the
 * width of the screen. It used to sit alone on a row of its own in one language and directly
 * after "Edit trip log" in the other, which is how a destructive button gets pressed by habit.
 */
async function measure(page: Page, edit: string) {
  const bar = (await page.getByTestId('page-header-actions').boundingBox())!;
  const remove = (await page.getByTestId('trip-delete').boundingBox())!;
  const editBox = (await page.getByRole('button', { name: edit }).boundingBox())!;
  return { bar, remove, edit: editBox, width: page.viewportSize()!.width };
}

for (const language of ['en', 'ro'] as const) {
  test(`a trip's Delete keeps the far end of its header, apart from Edit (${language})`, async ({ page }) => {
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
      tripBody(`E2E Delete place ${language} ${Date.now()}`, localDay(-1)),
    );
    try {
      const edit = language === 'en' ? 'Edit trip log' : 'Editare jurnal';
      for (const width of [1440, 390]) {
        await page.setViewportSize({ width, height: 900 });
        await gotoRoute(page, `/trip-logs/${trip.id}`);
        await expect(page.getByTestId('trip-delete')).toBeVisible({ timeout: 30_000 });
        const { bar, remove, edit: editBox } = await measure(page, edit);
        // On screen whole, and at the far end of the bar.
        expect(remove.x + remove.width, `Delete on screen at ${width}`).toBeLessThanOrEqual(width);
        expect(Math.abs(bar.x + bar.width - (remove.x + remove.width)), `Delete at the bar's end at ${width}`).toBeLessThanOrEqual(2);
        // Apart from Edit: on another line, or with clearly more room between them than the 8px
        // the other buttons keep.
        const sameLine = Math.abs(remove.y - editBox.y) < editBox.height / 2;
        if (sameLine) {
          expect(remove.x - (editBox.x + editBox.width), `room between Edit and Delete at ${width}`).toBeGreaterThanOrEqual(20);
        }
      }
    } finally {
      await tryAsPerson(page, 'DELETE', `/api/v1/trip-logs/${trip.id}`);
    }
  });
}
