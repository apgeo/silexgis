// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
// Straight from Playwright this spec would run unwatched: the guard is what records uncaught
// errors, unhandled rejections and console errors across the whole browser context.
import { test } from './consoleGuard.ts';
import { asPerson } from './arrange.ts';
import { gotoRoute, login } from './helpers.ts';

interface Stored {
  sms: Record<string, unknown> & { headerNames: string[] };
  savedHere: { sms: boolean };
}

/**
 * The text-message section takes a gateway's key and never gives it back: after a save and a
 * reload the page names the header it holds, and nothing the server sends carries its value.
 *
 * The section stays switched off throughout, so no other test of the run finds a gateway, and the
 * header is taken away again whatever the outcome.
 */
test('a gateway key typed in the settings is kept and never shown again', async ({ page }) => {
  test.slow();

  await login(page);
  const answers: string[] = [];
  page.on('response', (response) => {
    if (response.url().includes('/api/v1/admin/settings')) {
      void response.text().then((body) => answers.push(body), () => undefined);
    }
  });
  try {
    await gotoRoute(page, '/admin/messaging');
    await page.getByRole('tab', { name: 'Text messages' }).click();
    const panel = page.getByRole('tabpanel', { name: 'Text messages' });
    const headers = panel.getByLabel('Extra headers');
    await headers.fill('X-Invented-Key: not-to-be-seen-again');
    await panel.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByText('Saved.').first()).toBeVisible();
    await expect(headers).toHaveValue('');
    await expect(panel.getByTestId('settings-section-source')).toContainText('Saved here');

    await page.reload();
    await page.getByRole('tab', { name: 'Text messages' }).click();
    await expect(panel.getByText(/Stored: X-Invented-Key\./)).toBeVisible({ timeout: 30_000 });

    const stored = await asPerson<Stored>(page, 'GET', '/api/v1/admin/settings');
    expect(stored.sms.headerNames).toEqual(['X-Invented-Key']);
    expect(stored.savedHere.sms).toBe(true);
    expect(JSON.stringify(stored)).not.toContain('not-to-be-seen-again');
    expect(answers.length).toBeGreaterThan(0);
    expect(answers.filter((body) => body.includes('not-to-be-seen-again'))).toEqual([]);
  } finally {
    const { sms } = await asPerson<Stored>(page, 'GET', '/api/v1/admin/settings');
    await asPerson(page, 'PUT', '/api/v1/admin/settings/sms', { ...sms, headers: {}, authHeader: null });
  }
});
