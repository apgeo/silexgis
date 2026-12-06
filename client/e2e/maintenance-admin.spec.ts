// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { login } from './helpers.ts';

// The maintenance sweeps, walked in through the rail: the page is registered in the router and in
// the rail's selected-key list, and a page missing from either is one nobody finds without anything
// failing. Every sweep is listed with what it does and its Run button, the survey-dates sweep with
// how many surveys it has left, and a sweep started here shows its run on the page. The photo
// positions sweep is the one pressed: on the test stack's invented photographs it has the least
// to do. Which surveys a sweep takes, and that a second start is refused, are the server's tests.
test('an administrator sees the maintenance sweeps and starts one', async ({ page }) => {
  await login(page);
  await page.getByRole('menuitem', { name: /Administration$/ }).click();
  await page.getByRole('menuitem', { name: 'Maintenance' }).click();
  await expect(page).toHaveURL(/\/admin\/maintenance$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Maintenance' })).toBeVisible();

  for (const kind of [
    'text-extraction-backfill',
    'document-conversion-backfill',
    'photo-geo-backfill',
    'survey-reading-backfill',
    'survey-leg-dates-backfill',
  ]) {
    await expect(page.getByTestId(`maintenance-sweep-${kind}`)).toBeVisible();
    await expect(page.getByTestId(`maintenance-run-${kind}`)).toBeVisible();
  }
  await expect(page.getByTestId('maintenance-due-survey-leg-dates-backfill')).toBeVisible();

  const photos = page.getByTestId('maintenance-sweep-photo-geo-backfill');
  const run = page.getByTestId('maintenance-run-photo-geo-backfill');
  // A run an earlier pass of the suite left under way is waited out rather than raced.
  await expect(run).toBeEnabled({ timeout: 60_000 });
  await run.click();
  await expect(page.getByText(/The sweep is queued|already queued or running/)).toBeVisible();
  await expect(page.getByTestId('maintenance-last-photo-geo-backfill')).toContainText(/Queued|Running|Finished/);
  // And it ends, on the page, without the page being opened again.
  await expect(page.getByTestId('maintenance-last-photo-geo-backfill')).toContainText('Finished', { timeout: 120_000 });
  await expect(photos).not.toContainText('Never run here.');
});
