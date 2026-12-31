// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { registerAccount } from './arrange.ts';
import { test } from './consoleGuard.ts';
import { gitUrl, noGitServerBecause } from './gitServer.ts';
import { gotoRoute, login, confirmOk } from './helpers.ts';

test.skip(noGitServerBecause !== null, noGitServerBecause ?? '');

/** What the git server answers a call made with `secret` as its token. */
async function serverAnswers(request: import('@playwright/test').APIRequestContext, secret: string): Promise<number> {
  const response = await request.get(`${gitUrl}/api/v1/repos/search`, { headers: { Authorization: `token ${secret}` } });
  return response.status();
}

/**
 * A person makes their git account and a token on their own settings page, and the token is what
 * the git server takes: shown once, in full, and from then on only by its last eight characters.
 * Revoked, the git server refuses it. Nowhere along the way is a password asked for or shown —
 * the token is the only credential a git program is given.
 */
test('a git account and a token are made, used and revoked from the settings page', async ({ page }) => {
  test.setTimeout(180_000);
  const person = await registerAccount(page.request, 'gitaccess');
  await login(page, person.email, person.password);

  await gotoRoute(page, '/settings/git-access');
  await expect(page.getByTestId('git-access-page')).toBeVisible({ timeout: 30_000 });
  await expect(page.locator('input[type="password"]')).toHaveCount(0);

  const username = `e2e-${Date.now()}`;
  await page.getByTestId('git-account-username').fill(username);
  await page.getByTestId('git-account-create').click();
  await expect(page.getByTestId('git-account-name')).toHaveText(username, { timeout: 30_000 });

  await page.getByTestId('git-token-new').click();
  const dialog = page.getByRole('dialog').filter({ hasText: 'New token' });
  await dialog.getByTestId('git-token-name').fill('laptop');
  await dialog.getByTestId('git-token-make').click();
  const secretBox = dialog.getByTestId('git-token-secret');
  await expect(secretBox).toBeVisible({ timeout: 30_000 });
  const secret = await secretBox.inputValue();
  expect(secret.length).toBeGreaterThan(16);
  await expect(page.locator('input[type="password"]')).toHaveCount(0);
  expect(await serverAnswers(page.request, secret)).toBe(200);

  // Closing asks again, because the token is not shown a second time.
  await dialog.getByTestId('git-token-done').click();
  const leave = page.getByRole('dialog').filter({ hasText: 'Close without copying?' });
  await expect(leave).toBeVisible();
  await confirmOk(page, { scope: leave, name: 'Close' });
  await expect(dialog).toBeHidden();

  const row = page.getByTestId('git-token-row').filter({ hasText: 'laptop' });
  await expect(row).toContainText(`…${secret.slice(-8)}`);
  await expect(page.getByText(secret)).toHaveCount(0);

  await row.getByTestId('git-token-revoke').click();
  await page.locator('.ant-popconfirm').getByRole('button', { name: 'Revoke' }).click();
  await expect(row).toHaveCount(0, { timeout: 30_000 });
  await expect.poll(() => serverAnswers(page.request, secret), { timeout: 30_000 }).toBe(401);

  // Closing the account leaves nothing on the page to close again.
  await page.getByTestId('git-account-close').click();
  await page.locator('.ant-popconfirm').getByRole('button', { name: 'Close git account' }).click();
  await expect(page.getByTestId('git-account-close')).toHaveCount(0, { timeout: 30_000 });
});

/** The administrators' page reads the git server it was started with, and checks it again on request. */
test('the git server page says the server answers, and checks it on request', async ({ page }) => {
  test.setTimeout(120_000);
  await login(page);
  await gotoRoute(page, '/admin/git-server');
  await expect(page.getByTestId('git-server-page')).toBeVisible({ timeout: 30_000 });
  await expect(page.getByTestId('git-server-reachable')).toHaveAttribute('data-reachable', 'true', { timeout: 30_000 });

  const checked = page.waitForResponse(
    (response) => response.request().method() === 'POST' && response.url().endsWith('/api/v1/admin/git-server/sync'),
  );
  await page.getByTestId('git-server-check-now').click();
  expect((await checked).status()).toBe(202);
  await expect(page.getByTestId('git-server-age')).toBeVisible({ timeout: 30_000 });
});
