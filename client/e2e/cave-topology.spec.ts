// SPDX-License-Identifier: AGPL-3.0-or-later
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, type Page } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { gotoRoute, login, pickCaveType } from './helpers.ts';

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
  await dialog.getByRole('button', { name: 'Upload model' }).click();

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
  await dialog.getByRole('button', { name: 'Upload model' }).click();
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
  await key.getByRole('button', { name: 'Take off the map' }).click();
  await expect(key).toHaveCount(0);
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
