// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect, type Page } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { gotoRoute, login, pickCaveType } from './helpers.ts';

/**
 * Watching a cave: the switch on the cave's page, kept by the server across a reload, and the row
 * of the notice it asks for on the notification settings page. The cave is invented by the spec.
 *
 * The same switch is drawn again in the header of the cave's repository card, for whoever reads the
 * card to follow what publishing changes; both read and write the one watch the server keeps.
 */

async function createCave(page: Page, name: string) {
  await page.goto('/caves/new');
  await page.getByLabel('Name', { exact: true }).fill(name);
  await pickCaveType(page);
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('heading', { name })).toBeVisible({ timeout: 15_000 });
}

test('a cave is watched from its page, the server keeps it, and the settings name the notice', async ({ page }) => {
  const caveName = `E2E Watched Cave ${Date.now()}`;
  await login(page);
  await createCave(page, caveName);
  const caveUrl = new URL(page.url()).pathname;

  const watch = page.getByTestId('cave-watch');
  await expect(watch).toHaveText('Watch');
  await expect(watch).toHaveAttribute('aria-pressed', 'false');

  await watch.hover();
  await expect(page.getByRole('tooltip')).toHaveText("Be told when this cave's map is updated");

  const watched = page.waitForResponse(
    (r) => r.request().method() === 'PUT' && new URL(r.url()).pathname.endsWith('/watch'),
  );
  await watch.click();
  expect((await watched).status()).toBe(204);
  await expect(watch).toHaveText('Watching');
  await expect(watch).toHaveAttribute('aria-pressed', 'true');

  // What the server holds, not what the switch remembers.
  await gotoRoute(page, caveUrl);
  await expect(page.getByTestId('cave-watch')).toHaveText('Watching');

  const stopped = page.waitForResponse(
    (r) => r.request().method() === 'DELETE' && new URL(r.url()).pathname.endsWith('/watch'),
  );
  await page.getByTestId('cave-watch').click();
  expect((await stopped).status()).toBe(204);
  await expect(page.getByTestId('cave-watch')).toHaveText('Watch');

  await gotoRoute(page, caveUrl);
  await expect(page.getByTestId('cave-watch')).toHaveText('Watch');

  // The notice a watch asks for has its row among the account's notification settings.
  await gotoRoute(page, '/settings/notifications');
  await expect(page.getByText('The map of a cave I watch was updated', { exact: true })).toBeVisible({ timeout: 15_000 });
});

test("the repository card's switch watches the same cave as the page's, and the server keeps it", async ({ page }) => {
  await login(page);
  await createCave(page, `E2E Card Watched Cave ${Date.now()}`);
  const caveUrl = new URL(page.url()).pathname;

  const card = page.getByTestId('cave-repositories');
  await expect(card).toBeVisible({ timeout: 15_000 });
  const cardWatch = card.getByTestId('cave-repositories-watch');
  await expect(cardWatch).toHaveText('Watch');

  const watched = page.waitForResponse(
    (r) => r.request().method() === 'PUT' && new URL(r.url()).pathname.endsWith('/watch'),
  );
  await cardWatch.click();
  expect((await watched).status()).toBe(204);
  await expect(cardWatch).toHaveText('Watching');
  // One watch, two switches: the page's own says so without being pressed.
  await expect(page.getByTestId('cave-watch')).toHaveText('Watching');

  await gotoRoute(page, caveUrl);
  await expect(page.getByTestId('cave-repositories').getByTestId('cave-repositories-watch')).toHaveText('Watching', { timeout: 15_000 });

  // Stopped from the page, and the card's switch follows.
  const stopped = page.waitForResponse(
    (r) => r.request().method() === 'DELETE' && new URL(r.url()).pathname.endsWith('/watch'),
  );
  await page.getByTestId('cave-watch').click();
  expect((await stopped).status()).toBe(204);
  await expect(page.getByTestId('cave-repositories').getByTestId('cave-repositories-watch')).toHaveText('Watch');
});
