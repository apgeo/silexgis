// SPDX-License-Identifier: AGPL-3.0-or-later
import { readFileSync } from 'node:fs';
import { expect, type Page } from '@playwright/test';
import { asPerson, tryAsPerson } from './arrange.ts';
import { test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';
import { bearerToken } from './rastermapApi.ts';

// The cave's survey inside one of its scans. The browser lane runs without a point-cloud worker, so
// nothing is tiled and the server, rightly, has no frame to answer a survey in: the tiles and the
// survey's stations in the tiles' metres are invented here, and what is proved is the way to them —
// that the viewer says the scan must be placed first and lets it be placed from there, that the
// survey is asked for only then, that it is drawn, and that a click on a station in the scene names
// it; and that the survey can be compared with the scan from there, its figures are read beside the
// cloud, and pressing the worst station names it in the scene. Where the stations really fall and what
// a comparison finds are proved by the server's own tests.

/** A tunnel ten metres long and three wide along +x: rings of points on its wall. */
function tunnelPnts(): Buffer {
  const rings = 81;
  const around = 48;
  const positions = Buffer.alloc(rings * around * 12);
  for (let ring = 0; ring < rings; ring += 1) {
    for (let i = 0; i < around; i += 1) {
      const angle = (i / around) * 2 * Math.PI;
      const at = (ring * around + i) * 12;
      positions.writeFloatLE(-5 + ring / 8, at);
      positions.writeFloatLE(1.5 * Math.cos(angle), at + 4);
      positions.writeFloatLE(1.5 * Math.sin(angle), at + 8);
    }
  }
  let json = JSON.stringify({ POINTS_LENGTH: rings * around, POSITION: { byteOffset: 0 } });
  while ((28 + json.length) % 8 !== 0) {
    json += ' ';
  }
  const header = Buffer.alloc(28);
  header.write('pnts', 0, 'ascii');
  header.writeUInt32LE(1, 4);
  header.writeUInt32LE(28 + json.length + positions.length, 8);
  header.writeUInt32LE(json.length, 12);
  header.writeUInt32LE(positions.length, 16);
  return Buffer.concat([header, Buffer.from(json, 'utf8'), positions]);
}

const tilesetJson = JSON.stringify({
  asset: { version: '1.0' },
  geometricError: 10,
  root: {
    boundingVolume: { box: [0, 0, 0, 5, 0, 0, 0, 2, 0, 0, 0, 2] },
    geometricError: 0,
    refine: 'ADD',
    content: { uri: 'points.pnts' },
  },
});

/** An invented LAS 1.2 file: a public header, then ten records of zeros. */
function tinyLas(): Buffer {
  const buffer = Buffer.alloc(227 + 10 * 28);
  buffer.write('LASF', 0, 'ascii');
  buffer[24] = 1;
  buffer[25] = 2;
  buffer.write('e2e scan survey', 58, 'ascii');
  buffer.writeUInt16LE(227, 94);
  buffer.writeUInt32LE(227, 96);
  buffer[104] = 1;
  buffer.writeUInt16LE(28, 105);
  buffer.writeUInt32LE(10, 107);
  [0.01, 0.01, 0.01, 0, 0, 0, 10, 0, 3, 0, 3, 0].forEach((value, i) => buffer.writeDoubleLE(value, 131 + i * 8));
  return buffer;
}

/** The middle station stands at the middle of the tiles, which is the middle of the opening view. */
const surveyInTheScan = {
  fittedOnThisSurvey: false,
  fittedPairs: null,
  stations: [
    { name: 'e2e.1', x: -4.5, y: 1.4, z: 0, entrance: true },
    { name: 'e2e.2', x: 0, y: 0, z: 0, entrance: false },
    { name: 'e2e.3', x: 4.5, y: -1.4, z: 0.3, entrance: false },
  ],
  legs: [
    { from: 0, to: 1, surface: false, duplicate: false },
    { from: 1, to: 2, surface: false, duplicate: false },
  ],
  truncated: false,
};

/** What the server answers about the comparison: waited for, then with its figures. */
function comparisonOf(scanId: string, lineId: string, done: boolean) {
  return {
    id: '00000000-0000-4000-8000-0000000000e2',
    scanModelId: scanId,
    lineModelId: lineId,
    lineName: 'P8',
    status: done ? 'done' : 'pending',
    errorCode: null,
    figures: done
      ? {
          cellM: 0.1,
          reachM: 5,
          stations: 3,
          covered: 3,
          // Of three stations no share is given.
          halfM: null,
          nineOfTenM: null,
          worstM: 1.4,
          worstStation: 'e2e.3',
          legs: 2,
          legsThrough: 1,
          through: [{ from: 'e2e.2', to: 'e2e.3' }],
          fitted: [],
          heightShiftM: null,
        }
      : null,
    age: 'current',
    requestedAt: '2026-01-01T10:00:00Z',
    finishedAt: done ? '2026-01-01T10:01:00Z' : null,
  };
}

const madeCaves: string[] = [];

test.afterEach(async ({ page }) => {
  for (const caveId of madeCaves.splice(0)) {
    await tryAsPerson(page, 'DELETE', `/api/v1/caves/${caveId}`);
  }
});

/** A cave with a surveyed entrance, a survey that was read, and a scan whose tiles are served here. */
async function caveWithSurveyAndScan(page: Page) {
  const [caveType] = await asPerson<{ id: number }[]>(page, 'GET', '/api/v1/cave-types');
  const cave = await asPerson<{ id: string }>(page, 'POST', '/api/v1/caves', {
    name: `E2E Scan Survey ${Date.now()}`,
    caveTypeId: caveType.id,
    visibility: 'authenticated',
    locationProtected: false,
    explorationStatus: 'Unknown',
    isShowCave: false,
  });
  madeCaves.push(cave.id);
  const [entranceType] = await asPerson<{ id: number }[]>(page, 'GET', '/api/v1/entrance-types');
  await asPerson(page, 'POST', `/api/v1/caves/${cave.id}/entrances`, {
    name: 'Main',
    entranceTypeId: entranceType.id,
    isMain: true,
    geom: { type: 'Point', coordinates: [25.2093, 45.5187] },
    altitude: 1200,
    description: null,
    positionQuality: 'gps',
    surveyedAt: null,
  });

  const sent = await page.request.post(`/api/v1/caves/${cave.id}/survey-models`, {
    headers: { Authorization: `Bearer ${await bearerToken(page)}` },
    multipart: {
      file: { name: 'P8_Master.3d', mimeType: 'application/octet-stream', buffer: readFileSync('e2e/fixtures/P8_Master.3d') },
    },
  });
  expect(sent.ok(), `the survey upload answered ${sent.status()}`).toBeTruthy();
  const lineId = ((await sent.json()) as { id: string }).id;
  await expect
    .poll(async () => (await asPerson<{ status: string }>(page, 'GET', `/api/v1/survey-models/${lineId}`)).status, {
      timeout: 90_000,
      message: 'the survey was never read',
    })
    .toBe('ready');

  const las = tinyLas();
  const opened = await asPerson<{ id: string }>(page, 'POST', '/api/v1/survey-uploads', {
    source: 'pointcloud',
    cave: { id: cave.id },
    surveyTitle: 'E2E scan with a survey',
    files: [{ name: 'scan.las', size: las.length, role: 'archive' }],
  });
  await asPerson(page, 'PUT', `/api/v1/survey-uploads/${opened.id}/files/scan.las`, las, {
    'Content-Type': 'application/octet-stream',
  });
  await asPerson(page, 'POST', `/api/v1/survey-uploads/${opened.id}/complete`);
  type Upload = { status: string; statusPageUrl: string; pointCloud: { modelId: string } | null };
  let upload: Upload | undefined;
  await expect
    .poll(
      async () => {
        upload = await asPerson<Upload>(page, 'GET', `/api/v1/survey-uploads/${opened.id}`);
        return upload.status;
      },
      { timeout: 90_000, message: 'the scan never ended its run' },
    )
    .toBe('succeeded');
  const scanId = upload!.pointCloud!.modelId;

  await page.route(`**/api/v1/survey-uploads/${opened.id}`, async (route) => {
    const answer = (await (await route.fetch()).json()) as { pointCloud: Record<string, unknown> };
    answer.pointCloud = {
      ...answer.pointCloud,
      tilesetUrl: `/api/v1/survey-models/${scanId}/tiles/tileset.json?token=e2e`,
      tileBytes: 4096,
      tileCount: 1,
    };
    await route.fulfill({ json: answer });
  });
  await page.route(`**/api/v1/survey-models/${scanId}/tiles/**`, (route) =>
    route.request().url().includes('tileset.json')
      ? route.fulfill({ contentType: 'application/json', body: tilesetJson })
      : route.fulfill({ contentType: 'application/octet-stream', body: tunnelPnts() }),
  );
  return { scanId, lineId, statusPageUrl: upload!.statusPageUrl };
}

/** Presses the middle of the drawn scene, where the opening view has the middle of the tiles. */
async function pressTheMiddle(page: Page): Promise<void> {
  const canvas = page.getByTestId('point-cloud-surface').locator('canvas');
  const box = (await canvas.boundingBox())!;
  await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);
}

test('the cave survey is drawn in its scan once the scan is placed, and a station names itself', async ({ page }) => {
  test.setTimeout(240_000);
  await login(page);
  const { scanId, lineId, statusPageUrl } = await caveWithSurveyAndScan(page);
  const asked: string[] = [];
  await page.route(`**/api/v1/survey-models/${scanId}/survey-line*`, async (route) => {
    asked.push(route.request().url());
    await route.fulfill({ json: { scanModelId: scanId, lineModelId: lineId, lineName: 'P8', ...surveyInTheScan } });
  });

  // Without a worker a scan cannot be prepared for comparing, so what the server would answer is invented too.
  const compareAsked: unknown[] = [];
  const comparison = { done: false };
  await page.route(`**/api/v1/survey-models/${scanId}/comparisons`, async (route) => {
    if (route.request().method() === 'POST') {
      compareAsked.push(route.request().postDataJSON());
      await route.fulfill({ status: 202, json: comparisonOf(scanId, lineId, false) });
    } else if (compareAsked.length === 0) {
      await route.continue();
    } else {
      await route.fulfill({ json: [comparisonOf(scanId, lineId, comparison.done)] });
    }
  });
  await page.route(`**/api/v1/survey-models/${scanId}/comparisons/*`, (route) =>
    route.fulfill({
      json: {
        comparison: comparisonOf(scanId, lineId, true),
        stations: [
          { name: 'e2e.3', distanceM: 1.4 },
          { name: 'e2e.2', distanceM: 0.3 },
          { name: 'e2e.1', distanceM: 0.05 },
        ],
      },
    }),
  );

  await gotoRoute(page, statusPageUrl);
  await page.getByTestId('point-cloud-card').getByTestId('point-cloud-view').click();
  await expect(page.getByTestId('point-cloud-surface')).toHaveAttribute('data-status', 'loaded', { timeout: 60_000 });

  // Nobody has said where the scan is: the viewer says what is missing, and it can be done from here.
  const obstacle = page.getByTestId('scan-survey-obstacle');
  await expect(obstacle).toHaveText('Place the scan first, then its survey can be drawn in it.');
  expect(asked, 'a survey that cannot be answered is not asked for').toEqual([]);
  await page.getByTestId('scan-survey').getByTestId(`scan-place-${scanId}`).click();
  const dialog = page.getByTestId('scan-placement-dialog');
  await expect(dialog.getByRole('spinbutton', { name: 'Longitude of the origin' })).toHaveValue(/^25\.2093/);
  await dialog.getByRole('spinbutton', { name: /^Altitude of the file/ }).fill('1200');
  await dialog.getByRole('spinbutton', { name: /^Bearing of the scan/ }).fill('0');
  await page.getByRole('dialog', { name: 'Place on the map' }).getByRole('button', { name: 'Place', exact: true }).click();

  // The survey comes by itself, ticked, and nothing was reopened.
  const show = page.getByTestId('scan-survey-show');
  await expect(show).toBeChecked({ timeout: 15_000 });
  await expect(show).toBeEnabled();
  await expect(obstacle).toHaveCount(0);
  expect(new URL(asked[0]).searchParams.get('line')).toBe(lineId);
  await expect(dialog).toBeHidden();

  await expect(async () => {
    await pressTheMiddle(page);
    await expect(page.getByTestId('scan-survey-station')).toHaveText('Station e2e.2', { timeout: 1_000 });
  }).toPass({ timeout: 60_000 });

  // Hidden, there is nothing left to press; and it comes back.
  await show.click();
  await expect(show).not.toBeChecked();
  await expect(page.getByTestId('scan-survey-station')).toHaveCount(0);
  await show.click();
  await expect(page.getByTestId('scan-survey-station')).toHaveText('Station e2e.2');

  // Nothing was compared yet, which the real server says. Asked for here, it is waited for and then there.
  await page.getByTestId('scan-compare').click();
  const panel = page.getByTestId('scan-comparison');
  await expect(panel.getByTestId('scan-comparison-waiting')).toBeVisible();
  expect(compareAsked).toEqual([{ lineModelId: lineId }]);
  comparison.done = true;
  await expect(panel.getByTestId('scan-comparison-figures')).toContainText('the worst is 1.40 m, at e2e.3', { timeout: 15_000 });
  await expect(panel.getByTestId('scan-comparison-legend')).toContainText('over 1 m');
  await expect(page.getByTestId('scan-compare')).toHaveCount(0);

  // The worst station is gone to: it is named in the bar, and it stands in the middle of the view.
  await panel.getByTestId('scan-comparison-worst').getByRole('button', { name: 'e2e.3' }).click();
  await expect(page.getByTestId('scan-survey-station')).toHaveText('Station e2e.3');
  await panel.getByTestId('scan-comparison-worst').getByRole('button', { name: 'e2e.1' }).click();
  await expect(page.getByTestId('scan-survey-station')).toHaveText('Station e2e.1');
  await panel.getByTestId('scan-comparison-worst').getByRole('button', { name: 'e2e.3' }).click();
  await panel.getByTestId('scan-comparison-through').getByRole('button', { name: 'e2e.2 – e2e.3' }).click();
  await expect(page.getByTestId('scan-survey-station')).toHaveText('Station e2e.2');
  await expect(async () => {
    await pressTheMiddle(page);
    await expect(page.getByTestId('scan-survey-station')).toHaveText('Station e2e.2', { timeout: 1_000 });
  }).toPass({ timeout: 30_000 });
});
