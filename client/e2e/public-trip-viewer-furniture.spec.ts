// SPDX-License-Identifier: AGPL-3.0-or-later
import { join } from 'node:path';
import { expect, type Page } from '@playwright/test';
import { test } from './consoleGuard.ts';

/**
 * The viewer on a followed trip's page, at the widths a club site's readers bring: its toolbar
 * pressable whole on a desktop, and on a phone the station-name size control kept off the colour
 * key the viewer draws down the model's right edge.
 *
 * The trip is served from the page's own read and the survey from the repository's demo file, so
 * nothing here depends on a trip being tracked on the server.
 */
const minutesAgo = (minutes: number) => new Date(Date.now() - minutes * 60_000).toISOString();

const envelope = {
  title: 'Peștera Demo Mare — explorare',
  tripDate: '2026-09-14',
  tripDateEnd: null,
  state: 'armed',
  armedAt: minutesAgo(180),
  closedAt: null,
  positionsWithheld: false,
  model: {
    format: 'survex3d',
    modelUrl: '/api/v1/files/00000000-0000-0000-0000-000000000001/content?token=e2e',
    meshUrl: null,
    anchorLongitude: null,
    anchorLatitude: null,
    anchorHeightM: null,
    sourceEpsg: null,
    proj4: null,
  },
  teams: [],
  participants: [
    { ordinal: 1, label: 'Ana', teamId: null, stationName: null, depthM: 84, lastRecordedAt: minutesAgo(12), in: true, out: false },
    { ordinal: 2, label: null, teamId: null, stationName: null, depthM: null, lastRecordedAt: null, in: false, out: false },
  ],
  offersSiblingWatch: true,
  offersLanguageChoice: true,
  offersMomentLinks: true,
  compactsReplayBarInFrame: true,
};

async function openFollowedTrip(page: Page, path: string) {
  await page.route('**/api/v1/public/trips/**', (route) => route.fulfill({ json: envelope }));
  await page.route('**/api/v1/files/**', (route) =>
    route.fulfill({ path: join(import.meta.dirname, 'fixtures', 'P8_Master.3d'), contentType: 'application/octet-stream' }),
  );
  await page.goto(path);
  // The overlay is drawn only once the model has loaded, so its presence is the load.
  await expect(page.getByTestId('caveview-tracking')).toBeVisible({ timeout: 90_000 });
}

/** Whether a press at the middle of the element lands on the element itself. */
async function pressable(page: Page, selector: string): Promise<boolean> {
  return page.evaluate((query) => {
    const element = document.querySelector(query);
    if (!element) return false;
    const box = element.getBoundingClientRect();
    const hit = document.elementFromPoint(box.x + box.width / 2, box.y + box.height / 2);
    return hit !== null && (hit === element || element.contains(hit));
  }, selector);
}

for (const width of [1440, 1280]) {
  test(`the viewer's toolbar is pressable from its first button on the trip page at ${width}px`, async ({ page }) => {
    test.slow();
    await page.setViewportSize({ width, height: 900 });
    await openFollowedTrip(page, '/shared/trips/e2e-furniture-token');
    await expect(page.locator('.cv-toolbar .cv-toolbar-button').first()).toBeVisible({ timeout: 30_000 });
    expect(await pressable(page, '.cv-toolbar .cv-toolbar-button')).toBe(true);
  });
}

for (const path of ['/shared/trips/e2e-furniture-token', '/shared/trips/e2e-furniture-token/embed']) {
  test(`on a phone the size control stays off the colour key (${path.endsWith('/embed') ? 'embed' : 'page'})`, async ({ page }) => {
    test.slow();
    await page.setViewportSize({ width: 390, height: 844 });
    await openFollowedTrip(page, path);
    const surface = (await page.getByTestId('caveview-container').first().boundingBox())!;
    const control = page.getByTestId('caveview-label-scale').first();
    await expect(control).toBeVisible({ timeout: 30_000 });
    const box = (await control.boundingBox())!;
    // The key is drawn down the right edge of the model, so the control keeps to the left half.
    expect(box.x + box.width, 'the control ends in the left half of the model').toBeLessThanOrEqual(surface.x + surface.width / 2);
    expect(box.x).toBeGreaterThanOrEqual(surface.x);
    expect(await pressable(page, '[data-testid="caveview-label-scale"]')).toBe(true);
  });
}
