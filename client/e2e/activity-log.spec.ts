// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { login } from './helpers.ts';

// The activity log from the screens that show it. A sign-in is the one act every installation
// records under its default profile, and this test makes one itself, so it is what the pages are
// asked for: the administrators' list reached through the rail, the same acts counted by kind and
// opened back into the list, the reader's own list under Settings, and the settings tab saying
// which profile is in force. What each switch records is settled by the server's own tests.
test('an administrator finds a sign-in in the activity log, counted and listed, and in their own activity', async ({ page }) => {
  await login(page);

  await page.getByRole('menuitem', { name: /Administration$/ }).click();
  await page.getByRole('menuitem', { name: 'Activity log' }).click();
  await expect(page).toHaveURL(/\/admin\/activity$/);
  await expect(page.getByRole('heading', { name: 'Activity log' })).toBeVisible();
  await expect(page.locator('.ant-table-row').filter({ hasText: 'Signed in' }).first()).toBeVisible({ timeout: 30_000 });

  await page.getByTestId('activity-grouping').getByText('By kind').click();
  await expect(page).toHaveURL(/by=kind/);
  const group = page.getByTestId('activity-summary').getByText('Signed in', { exact: true });
  await expect(group).toBeVisible();
  await group.click();
  await expect(page).toHaveURL(/kind=signedIn/);
  await expect(page).not.toHaveURL(/by=kind/);
  await expect(page.locator('.ant-table-row').filter({ hasText: 'Signed in' }).first()).toBeVisible();

  await page.goto('/settings/activity');
  await expect(page.getByText('My activity')).toBeVisible();
  await expect(page.locator('.ant-table-row').filter({ hasText: 'Signed in' }).first()).toBeVisible({ timeout: 30_000 });

  await page.goto('/admin/messaging');
  await page.getByRole('tab', { name: /Activity log/ }).click();
  await expect(page.getByTestId('activity-profile').locator('input[type="radio"]:checked')).toHaveCount(1);
});
