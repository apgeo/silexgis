// SPDX-License-Identifier: AGPL-3.0-or-later
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, type Page } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { gotoRoute, login, pickCaveType, confirmOk } from './helpers.ts';
import { tryAsPerson } from './arrange.ts';
import { caveWithSurvey } from './caveviewLabelSizeFlow.ts';
import { bearerToken } from './rastermapApi.ts';

const fixtures = path.join(path.dirname(fileURLToPath(import.meta.url)), 'fixtures');

async function createCave(page: Page, name: string) {
  await page.goto('/caves/new');
  await page.getByLabel('Name', { exact: true }).fill(name);
  await pickCaveType(page);
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('heading', { name })).toBeVisible({
    timeout: 15_000,
  });
}

/**
 * Coming back to the cave by address is what a person does after an upload finishes, and it is
 * what puts the figures measured from the new line work on screen.
 */
async function reopenCave(page: Page) {
  await gotoRoute(page, new URL(page.url()).pathname);
}

/**
 * The shape of a cave's passage network, on the page, measured from a survey a person uploaded.
 *
 * What this shows that the unit tests cannot. Every unit test on this panel hands it a response
 * somebody wrote by hand, so it proves the drawing and not the measurement. Here the figures come
 * out of a real survey file that went through the whole server — upload, background reading,
 * station and shot extraction, contraction of the network, storage beside the file — and what is
 * checked is that they arrive on screen as figures a reader can interpret rather than as a grid of
 * bare terms out of a literature nobody on this page has read. The gloss beside each number is
 * load-bearing and not decoration: a panel that lost it would still show every number and would
 * still look entirely finished.
 */
test('a cave measured from its survey shows the shape of its passage network, in words', async ({ page }) => {
  const caveName = `E2E Topology Cave ${Date.now()}`;
  await login(page);
  await createCave(page, caveName);

  await page.getByRole('button', { name: 'Upload model' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.locator('input[type="file"]').setInputFiles(path.join(fixtures, 'P8_Master.3d'));
  await confirmOk(page, { scope: dialog, name: 'Upload model' });

  // The figures are measured when the file is read and stored beside it, so there is nothing to
  // show until that reading has finished.
  await expect(page.getByRole('table').filter({ hasText: 'Survex .3d' }).getByText('Ready')).toBeVisible({
    timeout: 60_000,
  });

  await reopenCave(page);

  const topology = page.getByTestId('cave-topology');
  await expect(topology).toBeVisible({ timeout: 30_000 });

  // Counts of the network as surveyed, populated rather than dashes.
  const stations = topology.getByTestId('topology-nodes');
  await expect(stations).toBeVisible();
  await expect(stations).not.toHaveText('—');

  // The contraction is the substantial piece of work behind almost every figure here, and it is
  // the one whose absence would leave the rest looking perfectly plausible: without it the
  // contracted network is simply the surveyed one, and every ratio counted over it is wrong.
  // Fewer junctions and dead ends than stations is what says the contraction ran.
  const surveyed = Number((await stations.textContent())?.replace(/[^\d]/g, ''));
  const contracted = Number(
    (await topology.getByTestId('topology-reducedNodes').textContent())?.replace(/[^\d]/g, ''),
  );
  expect(surveyed).toBeGreaterThan(0);
  expect(contracted).toBeGreaterThan(0);
  expect(contracted).toBeLessThan(surveyed);

  // Every figure carries a sentence saying what it means. This is the difference between a number
  // a caver can act on and one that only looks like information.
  await expect(topology.getByText(/genuinely different ways round the network/)).toBeVisible();
  await expect(topology.getByText(/Below two is a branching cave/)).toBeVisible();

  // And every answer says what the reading of the file dropped and merged, whether or not anything
  // was lost. A network that silently lost legs still produces reasonable-looking numbers, and
  // this is the only thing on the page that would say so.
  await expect(page.getByTestId('cave-topology-completeness')).toBeVisible();

  // Which upload was measured — a cave may hold several, and figures from two of them are not the
  // same measurement.
  await expect(topology.getByText(/Measured from the survey/)).toBeVisible();

  // The spread over every direction in space is read with the rest, from the same reading.
  await expect(topology.getByText('Evenness of passage directions in space')).toBeVisible();
});

test('an analysis of the network is asked for on the page, waits for the worker, and can be called off', async ({ page }) => {
  // No worker runs beside this browser lane. What is proved here is the way in and out: that the
  // form's defaults are values the server accepts, that the request survives leaving the page, and
  // that calling it off takes it away for good.
  const caveName = `E2E Analysed Cave ${Date.now()}`;
  await login(page);
  await createCave(page, caveName);

  await page.getByRole('button', { name: 'Upload model' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.locator('input[type="file"]').setInputFiles(path.join(fixtures, 'P8_Master.3d'));
  await confirmOk(page, { scope: dialog, name: 'Upload model' });
  await expect(page.getByRole('table').filter({ hasText: 'Survex .3d' }).getByText('Ready')).toBeVisible({
    timeout: 60_000,
  });
  await reopenCave(page);

  const analyses = page.getByTestId('karst-analyses');
  await expect(analyses.getByText('Nothing has been analysed yet.')).toBeVisible({ timeout: 30_000 });
  await analyses.getByTestId('karst-analysis-new').click();
  // Nothing on this lane plays the worker, and the card says so rather than leaving a run to look stuck.
  await expect(analyses.getByTestId('karst-analyses-away')).toBeVisible();
  const form = page.getByRole('dialog').filter({ hasText: 'Analyse the passage network' });
  await expect(form.getByText(/^Takes roughly/)).toBeVisible();
  await form.getByTestId('karst-analysis-start').click();
  await expect(form).toHaveCount(0, { timeout: 15_000 });

  const row = analyses.getByTestId('karst-analysis-fractal-dimension');
  await expect(row.getByText('Waiting')).toBeVisible();
  await reopenCave(page);
  await expect(row.getByText('Waiting')).toBeVisible({ timeout: 30_000 });

  await row.getByRole('button', { name: 'Call off' }).click();
  await page.locator('.ant-popconfirm').getByRole('button', { name: 'Call off' }).click();
  await expect(row).toHaveCount(0);
  await reopenCave(page);
  await expect(analyses.getByText('Nothing has been analysed yet.')).toBeVisible({ timeout: 30_000 });
});

test('an analysis is taken to the map with its key, and taken off again there', async ({ page }) => {
  // The worker's answer is played here, and everything after it is real: the press on the cave's page,
  // the map opening on the place, and the key lying where it can be pressed.
  const caveName = `E2E Drawn Cave ${Date.now()}`;
  await login(page);
  await page.route(/\/caves\/[^/]+\/karst-analyses\/[^/]+\/details$/, (route) =>
    route.fulfill({
      json: {
        kind: 'flow',
        legs: [
          { line: [[25.5, 45.5], [25.503, 45.502]], value: 0.7 },
          { line: [[25.503, 45.502], [25.506, 45.501]], value: 0 },
        ],
        wallShots: [],
        joints: [],
        loops: [],
      },
    }),
  );
  await page.route(/\/caves\/[^/]+\/karst-analyses$/, (route) =>
    route.fulfill({
      json: {
        enabled: true,
        workerRunning: true,
        measured: true,
        mayRun: false,
        mayPickStations: true,
        surveyModelId: null,
        stations: 3,
        confirmAboveSeconds: 60,
        kinds: [],
        analyses: [
          {
            id: '01900000-0000-7000-8000-000000000001',
            kind: 'flow',
            parameters: { conductance: 'length', fromStation: 'a', toStation: 'b' },
            status: 'ready',
            result: { value: 0.01, stations: 3, stationsUsed: 3, legsUsed: 2, pieces: 1, legsCarrying: 1, carryingM: 320 },
            karstnetVersion: '2.0.2',
            mine: true,
            mayDelete: false,
            hasDetails: true,
            createdAt: '2026-12-25T10:00:00Z',
            computedAt: '2026-12-25T10:00:01Z',
          },
        ],
      },
    }),
  );
  await createCave(page, caveName);

  await page.getByTestId('karst-analysis-on-map').click();
  await expect(page).toHaveURL(/\/map/);
  const key = page.getByTestId('map-karst-legend');
  await expect(key).toContainText(caveName, { timeout: 30_000 });
  await expect(key).toContainText('100%');
  // Nothing of the map's own lies over the key: neither the profile button nor the edit toolbar.
  const keyBox = (await key.boundingBox())!;
  for (const over of [page.getByTestId('terrain-profile-tool'), page.locator('.map-edit-overlay')]) {
    const box = (await over.boundingBox())!;
    const apart =
      box.y >= keyBox.y + keyBox.height || keyBox.y >= box.y + box.height || box.x >= keyBox.x + keyBox.width || keyBox.x >= box.x + box.width;
    expect(apart, `${JSON.stringify(box)} over ${JSON.stringify(keyBox)}`).toBe(true);
  }
  await key.getByRole('button', { name: 'Take off the map' }).click();
  await expect(key).toHaveCount(0);
});

test('an analysis is drawn over the survey in 3D, on the legs the survey has under those names', async ({ page }) => {
  // The worker's answer is played, but the legs in it are this survey's own, by the names the server read:
  // what only a real viewer shows is that it finds them, and that the picture takes their colours.
  test.setTimeout(180_000);
  const made: string[] = [];
  await login(page);
  const caveId = await caveWithSurvey(page, made);
  try {
    const read = async (route: string) => {
      const answer = await page.request.get(`/api/v1${route}`, {
        headers: { Authorization: `Bearer ${await bearerToken(page)}` },
      });
      expect(answer.status(), route).toBe(200);
      return answer.json();
    };
    await expect
      .poll(async () => (await read(`/caves/${caveId}/survey-models`))[0].status, { timeout: 60_000 })
      .toBe('ready');
    const modelId = (await read(`/caves/${caveId}/survey-models`))[0].id as string;
    const shots = (await read(`/survey-models/${modelId}/shots?pageSize=200`)).items as {
      fromStationName: string | null;
      toStationName: string | null;
    }[];
    const named = shots.filter((shot) => shot.fromStationName && shot.toStationName);
    expect(named.length).toBeGreaterThan(50);

    await page.route(/\/caves\/[^/]+\/karst-analyses\/[^/]+\/details$/, (route) =>
      route.fulfill({
        json: {
          kind: 'flow',
          legs: named.map((shot) => ({
            line: [[25.5, 45.5], [25.503, 45.502]],
            value: 1,
            from: shot.fromStationName,
            to: shot.toStationName,
          })),
          wallShots: [],
          joints: [],
          loops: [],
        },
      }),
    );
    await page.route(/\/caves\/[^/]+\/karst-analyses$/, (route) =>
      route.fulfill({
        json: {
          enabled: true,
          workerRunning: true,
          measured: true,
          mayRun: false,
          mayPickStations: true,
          surveyModelId: modelId,
          stations: 200,
          confirmAboveSeconds: 60,
          kinds: [],
          analyses: [
            {
              id: '01900000-0000-7000-8000-000000000002',
              kind: 'flow',
              parameters: { conductance: 'length', fromStation: 'a', toStation: 'b' },
              status: 'ready',
              result: { value: 0.01, stations: 200, stationsUsed: 200, legsUsed: 199, pieces: 1, legsCarrying: 199, carryingM: 320 },
              karstnetVersion: '2.0.2',
              mine: true,
              mayDelete: false,
              hasDetails: true,
              createdAt: '2026-12-25T10:00:00Z',
              computedAt: '2026-12-25T10:00:01Z',
            },
          ],
        },
      }),
    );
    await gotoRoute(page, `/caves/${caveId}`);
    await page.getByTestId('karst-analysis-in-3d').click();
    const window3d = page.getByRole('dialog').filter({ has: page.getByTestId('caveview-container') });
    await expect(window3d.getByTestId('caveview-container').locator('canvas').first()).toBeAttached({ timeout: 30_000 });
    await expect(window3d.getByTestId('caveview-loading')).toHaveCount(0, { timeout: 30_000 });
    await expect(window3d.getByText('100%')).toBeVisible();
    // The page was opened by its address, so whatever draws the scale came with this window and not with the map.
    expect((await window3d.locator('.map-karst-legend-ramp').boundingBox())!.height).toBeGreaterThan(5);

    // Pale yellow, the top of the scale. The plain survey is counted the same way below, so a viewer
    // that drew that colour anyway would fail the test instead of passing it.
    const yellow = async () => {
      const bytes = [...(await window3d.getByTestId('caveview-container').screenshot())];
      return page.evaluate(async (data) => {
        const bitmap = await createImageBitmap(new Blob([new Uint8Array(data)], { type: 'image/png' }));
        const canvas = document.createElement('canvas');
        canvas.width = bitmap.width;
        canvas.height = bitmap.height;
        const context = canvas.getContext('2d')!;
        context.drawImage(bitmap, 0, 0);
        const { data: pixels } = context.getImageData(0, 0, canvas.width, canvas.height);
        let count = 0;
        for (let i = 0; i < pixels.length; i += 4) {
          if (Math.abs(pixels[i]! - 253) < 14 && Math.abs(pixels[i + 1]! - 242) < 14 && Math.abs(pixels[i + 2]! - 140) < 24) count++;
        }
        return count;
      }, bytes);
    };
    await expect.poll(yellow, { timeout: 60_000 }).toBeGreaterThan(100);
    const drawn = await yellow();

    await window3d.getByRole('button', { name: 'Close' }).first().click();
    await expect(page.getByTestId('caveview-container')).toHaveCount(0, { timeout: 30_000 });
    await page
      .locator('.ant-card', { hasText: '3D survey models' })
      .getByRole('button', { name: 'View in 3D' })
      .click();
    await expect(window3d.getByTestId('caveview-container').locator('canvas').first()).toBeAttached({ timeout: 30_000 });
    await expect(window3d.getByTestId('caveview-loading')).toHaveCount(0, { timeout: 30_000 });
    expect(await yellow(), 'the plain survey has that colour too, so the count above says nothing').toBeLessThan(drawn / 4);
  } finally {
    await tryAsPerson(page, 'DELETE', `/api/v1/caves/${caveId}`);
  }
});

test('a place to check is opened on the survey in 3D, with both its stations marked', async ({ page }) => {
  // The worker's answer is played with two stations of this survey, by the names the server read: what
  // only a real viewer shows is that it finds them, goes there and writes both names.
  test.setTimeout(180_000);
  await login(page);
  const caveId = await caveWithSurvey(page, []);
  try {
    const read = async (route: string) => {
      const answer = await page.request.get(`/api/v1${route}`, {
        headers: { Authorization: `Bearer ${await bearerToken(page)}` },
      });
      expect(answer.status(), route).toBe(200);
      return answer.json();
    };
    await expect
      .poll(async () => (await read(`/caves/${caveId}/survey-models`))[0].status, { timeout: 60_000 })
      .toBe('ready');
    const modelId = (await read(`/caves/${caveId}/survey-models`))[0].id as string;
    const shot = (
      (await read(`/survey-models/${modelId}/shots?pageSize=200`)).items as {
        fromStationName: string | null;
        toStationName: string | null;
      }[]
    ).find((entry) => entry.fromStationName && entry.toStationName)!;

    let to = shot.toStationName!;
    await page.route(/\/caves\/[^/]+\/karst-analyses\/[^/]+\/details$/, (route) =>
      route.fulfill({
        json: { kind: 'clean-up', legs: [], wallShots: [], joints: [], loops: [{ from: shot.fromStationName, to, distanceM: 2.5 }] },
      }),
    );
    await page.route(/\/caves\/[^/]+\/karst-analyses$/, (route) =>
      route.fulfill({
        json: {
          enabled: true,
          workerRunning: true,
          measured: true,
          mayRun: false,
          mayPickStations: true,
          surveyModelId: modelId,
          stations: 200,
          confirmAboveSeconds: 60,
          kinds: [],
          analyses: [
            {
              id: '01900000-0000-7000-8000-000000000003',
              kind: 'clean-up',
              parameters: { joinWithinM: 15 },
              status: 'ready',
              result: { value: 1, stations: 200, stationsUsed: 200, legsUsed: 199, pieces: 1, likelyWallShots: 0, missingJoints: 0, possibleLoops: 1 },
              karstnetVersion: '2.0.2',
              mine: true,
              mayDelete: false,
              hasDetails: true,
              createdAt: '2026-12-25T10:00:00Z',
              computedAt: '2026-12-25T10:00:01Z',
            },
          ],
        },
      }),
    );
    const open = async () => {
      await gotoRoute(page, `/caves/${caveId}`);
      await page.getByRole('button', { name: 'Show the places' }).click();
      await page.getByTestId('karst-place-in-3d').click();
      const place = page.getByRole('dialog').filter({ has: page.getByTestId('caveview-container') });
      await expect(place.getByTestId('caveview-container').locator('canvas').first()).toBeAttached({ timeout: 30_000 });
      await expect(place.getByTestId('caveview-loading')).toHaveCount(0, { timeout: 30_000 });
      return place;
    };

    const place = await open();
    await expect(place).toContainText('They are 2.5 m apart.');
    // The marks' own pale yellow.
    const marked = async () => {
      const bytes = [...(await place.getByTestId('caveview-container').screenshot())];
      return page.evaluate(async (data) => {
        const bitmap = await createImageBitmap(new Blob([new Uint8Array(data)], { type: 'image/png' }));
        const canvas = document.createElement('canvas');
        canvas.width = bitmap.width;
        canvas.height = bitmap.height;
        const context = canvas.getContext('2d')!;
        context.drawImage(bitmap, 0, 0);
        const { data: pixels } = context.getImageData(0, 0, canvas.width, canvas.height);
        let count = 0;
        for (let i = 0; i < pixels.length; i += 4) {
          if (Math.abs(pixels[i]! - 253) < 14 && Math.abs(pixels[i + 1]! - 242) < 14 && Math.abs(pixels[i + 2]! - 140) < 24) count++;
        }
        return count;
      }, bytes);
    };
    await expect.poll(marked, { timeout: 60_000 }).toBeGreaterThan(30);
    await expect(place.getByTestId('caveview-missing-part')).toHaveCount(0);
    // The camera is still on its way when the names appear; the picture is of where it stops.
    await page.waitForTimeout(3_000);
    await page.screenshot({ path: test.info().outputPath('place.png') });

    // The same press where the model has no such station, so the silence above means that both were found.
    to = 'no.such.station';
    await expect((await open()).getByTestId('caveview-missing-part')).toBeVisible({ timeout: 30_000 });
  } finally {
    await tryAsPerson(page, 'DELETE', `/api/v1/caves/${caveId}`);
  }
});

test('a cave with no survey file shows no network figures at all', async ({ page }) => {
  // Not an empty panel of dashes: "0 independent loops" is a statement about a cave, and the
  // application must not make it about one nobody has surveyed. The rest of the page still works,
  // which is what separates this from the panel having crashed.
  const caveName = `E2E Topology Unsurveyed Cave ${Date.now()}`;
  await login(page);
  await createCave(page, caveName);

  // The question is asked — every cave page asks, because a reader kept from a cave's position is
  // shown no uploads and may still read its figures — and it is answered, not refused: no figures,
  // with a 200. A refusal here would be an error on the console of nearly every cave page in the
  // application, which is how the errors that mean something get buried; the console guard this
  // spec runs under fails it if one appears. Watched rather than assumed, because the panel
  // drawing nothing looks identical either way.
  const answers: number[] = [];
  page.on('response', (response) => {
    if (response.url().includes('/topology')) answers.push(response.status());
  });

  await reopenCave(page);

  await expect(page.getByRole('heading', { name: caveName })).toBeVisible({
    timeout: 15_000,
  });
  await expect.poll(() => answers.length, { timeout: 15_000 }).toBeGreaterThan(0);
  expect(answers.every((status) => status === 200)).toBe(true);
  await expect(page.getByTestId('cave-topology')).toHaveCount(0);
});
