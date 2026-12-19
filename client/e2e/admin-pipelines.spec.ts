// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { login } from './helpers.ts';

// The builds and queue page, walked in through the rail: the page is registered in the router and
// in the rail, and a page missing from either is one nobody finds without anything failing. The
// installation the suite runs against builds repositories and has no Therion compiler, which the
// page says; a clean-up asked for here is queued, or is said to be under way when an earlier one
// still is. What each answer may name, and who may read it, are the server's tests.
test('an administrator sees the queue, the compiler and the build store, and queues a clean-up', async ({ page }) => {
  await login(page);
  await page.getByRole('menuitem', { name: /Administration$/ }).click();
  await page.getByRole('menuitem', { name: 'Builds and queue' }).click();
  await expect(page).toHaveURL(/\/admin\/pipelines$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Builds and queue' })).toBeVisible();

  const lanes = page.getByTestId('pipeline-queue-lanes');
  for (const lane of ['General', 'Heavy', 'Render nodes', 'Repository builds']) {
    await expect(lanes.getByRole('cell', { name: lane, exact: true })).toBeVisible();
  }
  await expect(page.getByTestId('pipeline-queue-no-compiler')).toContainText('No compiler');
  // With no compiler nothing confines a compile, no launcher starts one, and the compiler honours none
  // at once; the notice that compiles run one at a time belongs to a compiler that runs.
  const compiler = page.getByTestId('pipeline-queue-compiler');
  await expect(compiler).toContainText(/Confinement\s*None/);
  await expect(compiler).toContainText(/Compiles the compiler honours at once\s*0/);
  await expect(page.getByTestId('pipeline-queue-launcher-needed')).toHaveCount(0);
  await expect(page.getByTestId('pipeline-queue-store')).toBeVisible();
  await expect(page.getByTestId('pipeline-queue-builds')).toBeVisible();

  const collect = page.getByTestId('pipeline-collect-now');
  // A clean-up an earlier pass of the suite left under way is waited out rather than raced.
  await expect(collect).toBeEnabled({ timeout: 60_000 });
  await collect.click();
  await expect(page.getByText(/A clean-up of the builds is (queued|already queued or running)\./)).toBeVisible();
  await expect(page.getByTestId('pipeline-last-retention')).toContainText(/Queued|Running|Finished/);
});
