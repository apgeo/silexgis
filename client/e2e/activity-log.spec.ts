// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';

// The activity log from the screens that show it. A sign-in is the one act every installation
// records under its default profile, and this test makes one itself, so it is what the pages are
// asked for: the administrators' list reached through the rail, the same acts counted by kind and
// opened back into the list, the reader's own list under Settings, and the settings tab saying
// which profile is in force. What each switch records is settled by the server's own tests.
test('an administrator finds a sign-in in the activity log, counted and listed, and in their own activity', async ({ page }) => {
  await login(page);

  await page.getByRole('menuitem', { name: /Administration$/ }).click();
  const entry = page.getByRole('menuitem', { name: 'Activity log' });
  await expect(entry).toBeVisible();
  await entry.click();
  await expect(page).toHaveURL(/\/admin\/activity$/, { timeout: 15_000 });
  await expect(page.getByRole('heading', { name: 'Activity log' })).toBeVisible();
  // The rail's administration menu opens as a pop-up beside the page and stays open while the
  // pointer is over it; moved onto the page it closes, and it no longer covers the controls.
  await page.getByRole('heading', { name: 'Activity log' }).hover();
  await expect(entry).toBeHidden();
  await expect(page.locator('.ant-table-row').filter({ hasText: 'Signed in' }).first()).toBeVisible({ timeout: 30_000 });

  await page.getByTestId('activity-grouping').getByText('By kind').click();
  await expect(page).toHaveURL(/by=kind/);
  const group = page.getByTestId('activity-summary').getByText('Signed in', { exact: true });
  await expect(group).toBeVisible();
  await group.click();
  await expect(page).toHaveURL(/kind=signedIn/);
  await expect(page).not.toHaveURL(/by=kind/);
  await expect(page.locator('.ant-table-row').filter({ hasText: 'Signed in' }).first()).toBeVisible();

  await gotoRoute(page, '/settings/activity');
  await expect(page.getByText('My activity')).toBeVisible();
  await expect(page.locator('.ant-table-row').filter({ hasText: 'Signed in' }).first()).toBeVisible({ timeout: 30_000 });

  await gotoRoute(page, '/admin/messaging');
  // The settings page has more tabs than fit beside each other at this width; the ones past the
  // edge are offered in the tab bar's "more" list, which is where a person picks this one.
  await page.locator('.ant-tabs-nav-more').first().hover();
  await page.getByRole('option', { name: /Activity log/ }).click();
  await expect(page.getByRole('tab', { name: /Activity log/ })).toHaveAttribute('aria-selected', 'true');
  await expect(page.getByText(/Choose what the activity log records/)).toBeVisible();
  // Exactly one profile is in force, whichever this stack was started with.
  await expect(page.getByRole('radio', { checked: true })).toHaveCount(1);
});

// The reference is put on every error message by one wrapper in the application's root, which no
// component test mounts: only the running application shows that a screen's own message carries it.
test('an error message names the reference of the request that failed', async ({ page, consoleErrors }) => {
  consoleErrors.allow(/status of 500/, 'the save is answered with a failure on purpose, to read the message it leads to');
  await login(page);
  await page.route('**/api/v1/admin/settings/activity-log', (route) =>
    route.request().method() === 'PUT'
      ? route.fulfill({
          status: 500,
          contentType: 'application/problem+json',
          body: JSON.stringify({ status: 500, traceId: '00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01' }),
        })
      : route.continue(),
  );

  await gotoRoute(page, '/admin/messaging');
  await page.locator('.ant-tabs-nav-more').first().hover();
  await page.getByRole('option', { name: /Activity log/ }).click();
  await page.getByTestId('activity-settings-save').click();

  await expect(page.locator('.ant-message').getByTestId('error-reference')).toHaveText('Reference 0af76519');
});
