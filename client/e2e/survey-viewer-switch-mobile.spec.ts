// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect, type Locator, type Page } from '@playwright/test';
import { tryAsPerson } from './arrange.ts';
import { openModel } from './caveviewLabelSizeFlow.ts';
import { test } from './consoleGuard.ts';
import { login } from './helpers.ts';
import { seedUpload } from './surveyUploads.ts';
import { caveWithModel, secondViewerShown, switchTo, withUploadModel } from './surveyViewerFlow.ts';

/**
 * The switch between the two survey viewers and the second viewer's strip of controls, on the
 * narrowest phone the application is laid out for: everything fits across, and every control of
 * the strip and the switch is the topmost thing where a finger would press it.
 */

const PHONE = { width: 360, height: 780 };

const madeCaves: string[] = [];

test.afterEach(async ({ page }) => {
  // The upload's model is answered by a route of the test's page; a read still under way when the
  // test ends would otherwise fail the next test in the same worker.
  await page.unrouteAll({ behavior: 'ignoreErrors' });
  for (const caveId of madeCaves.splice(0)) {
    await tryAsPerson(page, 'DELETE', `/api/v1/caves/${caveId}`);
  }
});

/**
 * What lies over the switch and over each control of the second viewer's strip, at each one's
 * middle; empty when each is the topmost thing there. The strip is inside a shadow root, so it is
 * asked of that root.
 */
async function coveredControls(page: Page): Promise<string[]> {
  return page.evaluate(() => {
    const covered: string[] = [];
    const segments = Array.from(document.querySelectorAll('[data-testid="survey-viewer-switch"] .ant-segmented-item'));
    for (const segment of segments) {
      const box = segment.getBoundingClientRect();
      const top = document.elementFromPoint(box.left + box.width / 2, box.top + box.height / 2);
      if (top === null || !(top === segment || segment.contains(top))) {
        covered.push(`switch "${segment.textContent}" under ${top?.className ?? 'nothing'}`);
      }
    }
    const root = document.querySelector('[data-testid="second-viewer-library"]')?.shadowRoot;
    const buttons = root ? Array.from(root.querySelectorAll('.lv-strip-button')) : [];
    if (buttons.length === 0) {
      covered.push('the strip has no controls');
    }
    for (const button of buttons) {
      const box = button.getBoundingClientRect();
      const top = root!.elementFromPoint(box.left + box.width / 2, box.top + box.height / 2);
      if (top === null || !(top === button || button.contains(top))) {
        covered.push(`strip "${button.getAttribute('aria-label')}" under ${top?.className ?? 'nothing'}`);
      }
    }
    // The size of the names lies over the drawing and over nothing else the viewer draws on it.
    const labels = document.querySelector('[data-testid="caveview-label-scale"]');
    if (labels !== null && root) {
      const box = labels.getBoundingClientRect();
      const corners = [
        [box.left + 2, box.top + 2], [box.right - 2, box.top + 2], [box.left + 2, box.bottom - 2],
        [box.right - 2, box.bottom - 2], [box.left + box.width / 2, box.top + box.height / 2],
      ];
      for (const [x, y] of corners) {
        const under = root.elementsFromPoint(x!, y!).find((element) => root.contains(element));
        if (under !== undefined && under.tagName !== 'CANVAS' && !under.contains(root.querySelector('canvas'))) {
          covered.push(`the size of the names lies over ${under.tagName.toLowerCase()}.${under.className}`);
          break;
        }
      }
    }
    return covered;
  });
}

/** Everything of the switch and the strip lies inside the screen, and the page does not scroll sideways. */
async function fitsAcross(page: Page, scope: Locator) {
  const switcher = (await scope.getByTestId('survey-viewer-switch').boundingBox())!;
  expect(switcher.x).toBeGreaterThanOrEqual(0);
  expect(switcher.x + switcher.width).toBeLessThanOrEqual(PHONE.width);
  const surface = (await scope.getByTestId('second-viewer-library').boundingBox())!;
  const strip = (await scope.getByTestId('second-viewer-library').locator('.lv-strip').boundingBox())!;
  expect(strip.x, 'the strip starts left of the model').toBeGreaterThanOrEqual(surface.x - 1);
  expect(strip.x + strip.width, 'the strip runs past the model').toBeLessThanOrEqual(surface.x + surface.width + 1);
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
  expect(overflow, 'the page scrolls sideways').toBeLessThanOrEqual(1);
}

test('on a phone the model window\'s switch and the second viewer\'s strip fit, and nothing covers them', async ({ page }) => {
  test.setTimeout(600_000);
  await page.setViewportSize(PHONE);
  await login(page);
  const { caveId } = await caveWithModel(page, madeCaves);
  await openModel(page, caveId);
  const dialog = page.getByRole('dialog');
  await switchTo(dialog, 'LochViewer');
  await secondViewerShown(page, dialog);
  await expect(dialog.getByTestId('second-viewer-library').locator('.lv-strip')).toBeVisible({ timeout: 30_000 });
  await fitsAcross(page, dialog);
  expect(await coveredControls(page)).toEqual([]);
  await test.info().attach('model window at 360 px, LochViewer', { body: await page.screenshot(), contentType: 'image/png' });
});

test('on a phone the page of an upload\'s results fits the switch and the second viewer\'s strip', async ({ page }) => {
  test.setTimeout(600_000);
  await page.setViewportSize(PHONE);
  await login(page);
  const upload = await seedUpload(page, `E2E viewer switch phone ${Date.now()}`, { publicLink: { wanted: false } });
  await withUploadModel(page, upload);
  await page.goto(`${upload.statusPageUrl}/view`);
  const viewer = page.getByTestId('survey-viewer');
  await expect(viewer).toBeVisible({ timeout: 30_000 });
  await switchTo(viewer, 'LochViewer');
  await secondViewerShown(page, viewer);
  await expect(viewer.getByTestId('second-viewer-library').locator('.lv-strip')).toBeVisible({ timeout: 30_000 });
  await fitsAcross(page, viewer);
  expect(await coveredControls(page)).toEqual([]);
  await test.info().attach('upload page at 360 px, LochViewer', { body: await page.screenshot(), contentType: 'image/png' });
});
