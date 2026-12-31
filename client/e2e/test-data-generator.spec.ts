// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
// Straight from Playwright this spec would run unwatched: the guard is what records uncaught
// errors, unhandled rejections and console errors across the whole browser context.
import { test } from './consoleGuard.ts';
import { asPerson } from './arrange.ts';
import { gotoRoute, login, confirmOk } from './helpers.ts';

interface Overview {
  /** How much there is of each kind of content, by the kind's name. */
  existing: Record<string, number>;
  runs: { id: string }[];
}

/**
 * The administrators' test-data page, driven as an administrator drives it — without generating
 * anything. This stack's database is shared by every spec of the run, and a run would put dozens of
 * caves, clubs and accounts into the lists they count; so the flow stops where the server asks
 * whether to generate beside the data already here, and answers no.
 */
test.describe('the test-data generator page', () => {
  test('edits a profile as fields and as text, lists every table with its part, and asks before generating beside existing data', async ({ page, consoleErrors }) => {
    await login(page);
    const before = await asPerson<Overview>(page, 'GET', '/api/v1/admin/test-data');
    test.skip(
      Object.values(before.existing).every((count) => count === 0),
      'an empty installation would start a run here rather than ask, and the run would fill the shared database',
    );

    await gotoRoute(page, '/admin/test-data');
    await expect(page.getByTestId('test-data-page').getByRole('heading', { name: 'Test data' })).toBeVisible();

    // The fields and the text are one profile: a field changed is the text changed.
    const json = page.getByTestId('test-data-json');
    await expect(json).toHaveValue(/"geodata"/);
    const caves = page.getByTestId('test-data-caves');
    await caves.fill('7');
    await caves.blur();
    await expect(json).toHaveValue(/"count": 7/);

    // Choosing a shipped profile puts its text back.
    await page.getByTestId('test-data-profile').click();
    // The listbox antd keeps for screen readers is hidden; the visible entry is the dropdown's own.
    await page.locator('.ant-select-dropdown:visible .ant-select-item-option').filter({ hasText: 'Default (500 caves)' }).click();
    await expect(json).toHaveValue(/"count": 500/);

    // The language is a field of the profile too.
    await page.getByTestId('test-data-language').click();
    await page.locator('.ant-select-dropdown:visible .ant-select-item-option').filter({ hasText: 'English' }).click();
    await expect(json).toHaveValue(/"locale": "en"/);

    // Every table, and how test data reaches it.
    await page.getByRole('button', { name: 'Every table, and how test data reaches it' }).click();
    // Alphabetical, fifty to a page: the accounts part's export table is on the first one.
    const exports = page.getByRole('row').filter({ has: page.getByRole('cell', { name: 'account_data_exports', exact: true }) });
    await expect(exports).toContainText('with account exports');

    // The installation holds data no run made, so the server asks first; answered no, nothing starts.
    consoleErrors.allow(/\/api\/v1\/admin\/test-data\/runs/, 'the server answers 409 to ask before generating beside existing data');
    await page.getByTestId('test-data-start').click();
    const dialog = page.getByRole('dialog', { name: 'Generate beside existing data?' });
    await expect(dialog).toBeVisible();
    // The counts are the installation's at the moment of asking; other specs share the database, so
    // only the sentence is checked, not the numbers read before.
    await expect(dialog).toContainText(/already holds content that no test-data run created: caves: [\d,]+.*trips: [\d,]+.*documents[^:]*: [\d,]+/);
    await confirmOk(page, { scope: dialog, name: 'Cancel' });
    await expect(dialog).toBeHidden();

    const after = await asPerson<Overview>(page, 'GET', '/api/v1/admin/test-data');
    expect(after.runs.map((r) => r.id)).toEqual(before.runs.map((r) => r.id));
  });
});
