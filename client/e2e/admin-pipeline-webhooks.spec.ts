// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';

// The administrators' outside addresses, against the real server: an address is added and its
// secret is shown once, changed, switched off and deleted. No delivery is driven — the suite's
// server may not call out — and no name is looked up: saving an address resolves its host, so the
// address is a literal of a documentation range, which needs no lookup and belongs to nobody. What
// a reader of the settings is answered (the host, not the address) is the server's tests and the
// component's; this suite signs in as one administrator.
const ADDRESS = 'https://203.0.113.10/hook';

test('an administrator adds an outside address, sees its secret once, changes, switches off and deletes it', async ({ page }) => {
  const key = `e2e-site-${Date.now().toString(36)}`;
  await login(page);
  await gotoRoute(page, '/admin/pipelines?tab=webhooks');
  const admin = page.getByTestId('webhook-endpoints-admin');
  await expect(admin).toBeVisible();

  await admin.getByTestId('webhook-add').click();
  const form = page.getByRole('dialog', { name: 'Add an outside address' });
  await form.getByTestId('webhook-form-key').fill(key);
  await form.getByTestId('webhook-form-name').fill('Invented club site');
  await form.getByTestId('webhook-form-url').fill(ADDRESS);
  await form.getByRole('button', { name: 'Save' }).click();

  const shown = page.getByRole('dialog', { name: 'The signing secret' });
  await expect(shown.getByText('Copy the secret now. It will not be shown again.')).toBeVisible();
  await expect(shown.getByTestId('webhook-secret')).toContainText(/^sgwh_/);
  const secret = (await shown.getByTestId('webhook-secret').textContent())!.trim();
  await shown.getByTestId('webhook-secret-close').click();
  await expect(shown).toBeHidden();

  // The whole address, to somebody who may change it; the secret is on the page no more.
  await expect(admin.getByTestId(`webhook-url-${key}`)).toHaveText(ADDRESS);
  await expect(page.getByText(secret)).toHaveCount(0);

  // A change that keeps the host makes no new secret.
  await admin.getByTestId(`webhook-edit-${key}`).click();
  const edit = page.getByRole('dialog', { name: 'Change the outside address' });
  await edit.getByTestId('webhook-form-name').fill('Renamed invented club site');
  await edit.getByRole('switch').click();
  await edit.getByRole('button', { name: 'Save' }).click();
  await expect(edit).toBeHidden();
  await expect(page.getByRole('dialog', { name: 'The signing secret' })).toHaveCount(0);
  const row = admin.getByRole('row', { name: new RegExp(key) });
  await expect(row).toContainText('Renamed invented club site');
  await expect(admin.getByTestId(`webhook-health-${key}`)).toContainText('Switched off');
  await expect(admin.getByTestId(`webhook-test-${key}`)).toHaveCount(0);

  await admin.getByTestId(`webhook-delete-${key}`).click();
  await page.getByRole('tooltip').getByRole('button', { name: 'Delete' }).click();
  await expect(admin.getByRole('row', { name: new RegExp(key) })).toHaveCount(0);
});
