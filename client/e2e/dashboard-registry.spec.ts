// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';

/**
 * The registry figures on the dashboard, on the two things no other test can see: that the charts
 * come in a download of their own after the page, and that a tile opens the page it came from with
 * the same question.
 */
test('brings the registry figures after the board and opens the page each came from', async ({ page }) => {
  await login(page);
  await gotoRoute(page, '/dashboard');
  await expect(page.getByText('Recent activity')).toBeVisible();

  const figures = page.getByTestId('dashboard-registry');
  await expect(figures).toBeVisible({ timeout: 60_000 });
  for (const name of ['lengths', 'lengthDepth', 'boxes', 'discoveries', 'trips']) {
    const tile = page.getByTestId(`dashboard-registry-${name}`);
    await expect(tile).toBeVisible();
    await expect(tile.getByTestId(`dashboard-registry-${name}-failed`)).toHaveCount(0);
  }

  const tileAsked = page.getByTestId('dashboard-registry-boxes');
  const answered = page.waitForRequest(
    (request) => new URL(request.url()).pathname === '/api/v1/stats/registry/categories',
    { timeout: 60_000 },
  );
  await page.reload();
  const fromTile = new URL((await answered).url()).searchParams;

  await tileAsked.getByRole('button', { name: /^Open/ }).click();
  await expect(page).toHaveURL(/\/statistics\/categories$/);
  // The explorer shows what the tile asked: the same measurement by the same grouping.
  await expect(page.getByTestId('registry-categories-measure')).toContainText('Surveyed length');
  expect(fromTile.get('measure')).toBe('surveyedLength');
  expect(fromTile.get('category')).toBe('rockType');
  await expect(page.getByTestId('registry-categories-category')).toContainText('Rock');
});
