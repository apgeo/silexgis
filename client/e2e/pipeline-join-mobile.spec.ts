// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { login } from './helpers.ts';
import { begunJoin, caveWithProjectAndSurvey, NEW_STATIONS, openJoin, pressedStation, removeParts, withModels } from './pipelineJoinFlow.ts';
import { caveViewShown, switchTo } from './surveyViewerFlow.ts';

/**
 * Pointing at a station of a join on a phone: nothing of the model is read before it is asked for,
 * it covers the window with the bar that names the station under it, a finger that landed beside
 * the station meant is put right from the bar, and the page never grows wider than the screen.
 */

test.afterEach(async ({ page }) => {
  await removeParts(page);
});

const FINGER_PX = 44;

test('a station is chosen in the model with a finger, and put right from the ones beside it', async ({ page }, testInfo) => {
  test.setTimeout(420_000);
  await login(page);
  const parts = await caveWithProjectAndSurvey(page, testInfo);
  const joinId = await begunJoin(page, parts);
  await withModels(page, parts, joinId, { new: 'e2e-join-new.lox', project: 'e2e-join-project.lox' });
  let modelReads = 0;
  page.on('request', (request) => {
    if (request.url().includes('e2e-join-new-model')) {
      modelReads += 1;
    }
  });
  await openJoin(page, joinId);

  const open = page.getByTestId('join-open-3d');
  await expect(open).toHaveText(/^Open the model \(.+\)$/, { timeout: 15_000 });
  expect(modelReads, 'the model was read before it was asked for').toBe(0);
  expect((await open.boundingBox())!.height).toBeGreaterThanOrEqual(FINGER_PX);
  await switchTo(page.getByTestId('join-models'), 'CaveView');
  await open.tap();

  const cover = page.getByRole('dialog');
  await expect(cover.getByTestId('join-model-new')).toBeVisible();
  await caveViewShown(cover);
  const first = await pressedStation(page, cover.getByTestId('caveview-container'), cover);
  expect(NEW_STATIONS).toContain(first);

  // The stations beside it, big enough for a finger, inside the screen.
  const beside = cover.getByTestId('join-nearby').getByRole('button');
  await expect(beside.first()).toBeVisible();
  const box = (await beside.first().boundingBox())!;
  const size = page.viewportSize()!;
  expect(box.height).toBeGreaterThanOrEqual(FINGER_PX);
  expect(box.width).toBeGreaterThanOrEqual(FINGER_PX);
  expect(box.x + box.width).toBeLessThanOrEqual(size.width);
  expect(box.y + box.height).toBeLessThanOrEqual(size.height);
  const other = (await beside.first().textContent())!.trim();
  await beside.first().tap();
  await expect(cover.getByTestId('join-picked')).toHaveText(`${other}@branch`, { timeout: 15_000 });

  await cover.getByTestId('join-use').tap();
  await expect(cover.getByText('This station is chosen.')).toBeVisible();
  await cover.getByRole('button', { name: 'Close' }).tap();
  await expect(page.getByTestId('join-station-new')).toContainText(`${other}@branch`);
  await expect(page.getByTestId('join-choose-other')).toBeVisible();

  const wide = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(wide, 'the page is wider than the screen').toBeLessThanOrEqual(0);
});
