// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { asPerson } from './arrange.ts';
import { gotoRoute, login } from './helpers.ts';

interface NewAccounts {
  defaultPermissionGroups: string[];
}

/**
 * An administrator picks a permission group new accounts join, and it is the installation's after
 * a reload: shown by its name, stored by its short name.
 *
 * The installation's settings are shared by every test of the run, so the list is put back as it
 * was found, whatever the outcome.
 */
test('a permission group new accounts join is picked, saved and kept', async ({ page }) => {
  test.slow();

  await login(page);
  const read = async () => (await asPerson<{ newAccounts: NewAccounts }>(page, 'GET', '/api/v1/admin/settings')).newAccounts;
  const before = await read();
  try {
    await asPerson(page, 'PUT', '/api/v1/admin/settings/new-accounts', { defaultPermissionGroups: [] });

    await gotoRoute(page, '/admin/messaging');
    await page.getByRole('tab', { name: 'Sign-in policy' }).click();
    const form = page.getByTestId('new-accounts-form');
    await form.getByRole('combobox').click();
    await expect(page.getByTitle('Full Administrators')).toHaveCount(0);
    await page.getByTitle('Editors', { exact: true }).click();
    await form.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByText('Saved.').first()).toBeVisible();
    await expect.poll(read).toEqual({ defaultPermissionGroups: ['editors'] });

    await page.reload();
    await page.getByRole('tab', { name: 'Sign-in policy' }).click();
    await expect(page.getByTestId('new-accounts-form').getByText('Editors', { exact: true })).toBeVisible({ timeout: 30_000 });
  } finally {
    await asPerson(page, 'PUT', '/api/v1/admin/settings/new-accounts', before);
  }
});
