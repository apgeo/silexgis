// SPDX-License-Identifier: AGPL-3.0-or-later
import { readFileSync } from 'node:fs';
import { expect, type Locator } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';
import {
  begunJoin,
  caveWithProjectAndSurvey,
  NEW_STATIONS,
  openJoin,
  pressedStation,
  removeParts,
  typeStation,
  withModels,
} from './pipelineJoinFlow.ts';
import { caveViewShown, secondViewerShown, switchTo } from './surveyViewerFlow.ts';

/**
 * Joining a survey to the Therion project of a linked repository. The project, the survey, the
 * reading of both, the check and the files are the real server's; what a compiler would make is
 * answered by the spec, and says so where it is.
 */

test.afterEach(async ({ page }) => {
  await removeParts(page);
});

const newStation = { name: 'Station of the new survey' };
const projectStation = { name: 'Same point in the project' };

test('a survey is joined to a project by keyboard alone, from the repository to the files', async ({ page }, testInfo) => {
  test.setTimeout(240_000);
  await login(page);
  const parts = await caveWithProjectAndSurvey(page, testInfo);

  await gotoRoute(page, `/caves/${parts.caveId}`);
  const begin = page.getByTestId(`pipeline-join-${parts.projectId}`);
  await expect(begin).toBeVisible({ timeout: 30_000 });
  await begin.focus();
  await page.keyboard.press('Enter');
  const dialog = page.getByRole('dialog', { name: 'Which survey goes into the project?' });
  const survey = dialog.getByRole('radio', { name: new RegExp(parts.surveyTitle) });
  await expect(survey).toBeVisible({ timeout: 15_000 });
  await survey.focus();
  await page.keyboard.press('Space');
  await expect(survey).toBeChecked();
  await dialog.getByRole('button', { name: 'Begin' }).focus();
  await page.keyboard.press('Enter');

  await page.waitForURL(/\/pipelines\/joins\/[0-9a-f-]+$/, { timeout: 30_000 });
  const added = page.getByRole('combobox', newStation);
  await expect(added).toBeEnabled({ timeout: 90_000 });
  await expect(page.getByTestId('join-download')).toBeDisabled();

  await typeStation(page, added, '0@', '0@branch');
  await expect(page.getByTestId('join-choose-other')).toBeVisible();
  await typeStation(page, page.getByRole('combobox', projectStation), '12@n', '12@north.system');

  // Two files: the one that gets the lines, and the survey itself.
  const files = page.getByTestId('join-files');
  await expect(files).toContainText('system.th', { timeout: 60_000 });
  await expect(files).toContainText('branch.th');
  await expect(page.getByTestId('join-findings')).toBeVisible();
  await expect(page.getByTestId('join-findings-stops')).toHaveCount(0);
  const lines = page.getByRole('button', { name: 'Show the lines' });
  await lines.focus();
  await page.keyboard.press('Enter');
  await expect(page.getByLabel('The lines that change')).toContainText('equate', { timeout: 15_000 });

  const take = page.getByTestId('join-download');
  await expect(take).toBeEnabled();
  await expect(page.getByTestId('join-download-state')).toHaveText('Not tried with a build.');
  const arriving = page.waitForEvent('download');
  await take.focus();
  await page.keyboard.press('Enter');
  const file = await arriving;
  expect(file.suggestedFilename()).toMatch(/\.zip$/);
  // A zip, and not a page or an error saved under its name.
  expect(readFileSync(await file.path()).subarray(0, 2).toString('latin1')).toBe('PK');

  // It is there again after a reload, and is gone on with from the survey's own page.
  await page.reload();
  await expect(page.getByTestId('join-station-project')).toContainText('12@north.system', { timeout: 60_000 });
  await gotoRoute(page, parts.surveyPage);
  await expect(page.getByTestId('survey-upload-join')).toHaveText('Go on with the join', { timeout: 30_000 });
});

test('a trial is started, waited for, and compared with the project as it was', async ({ page }, testInfo) => {
  test.setTimeout(240_000);
  await login(page);
  const parts = await caveWithProjectAndSurvey(page, testInfo);
  const joinId = await begunJoin(page, parts);

  // Answered here: the suite's server has no Therion, so it can build neither the project nor a
  // trial. The join, its check and its files stay the server's own.
  const trialId = '00000000-0000-4000-8000-00000000e2f1';
  const beforeId = '00000000-0000-4000-8000-00000000e2f2';
  let status: 'none' | 'running' | 'succeeded' = 'none';
  await page.route(`**/api/v1/pipeline-joins/${joinId}`, async (route) => {
    if (route.request().method() !== 'GET') {
      await route.fallback();
      return;
    }
    const response = await route.fetch();
    const body = await response.json();
    body.before = { runId: beforeId, commit: body.commit, sameCommit: true, modelArtefactId: null, modelFileName: null };
    body.canTry = body.canDownload && status !== 'running';
    body.cannotTryCode = body.canTry ? null : 'pipeline_join.not_checked';
    if (status !== 'none') {
      body.trial = {
        runId: trialId, status, errorCode: null, current: true, createdAt: body.createdAt,
        finishedAt: status === 'succeeded' ? body.createdAt : null, modelArtefactId: null, modelFileName: null,
      };
    }
    await route.fulfill({ response, json: body });
  });
  await page.route(`**/api/v1/pipeline-joins/${joinId}/trial`, async (route) => {
    status = 'running';
    await route.fulfill({ status: 202, json: {} });
  });
  await page.route(`**/api/v1/pipeline-joins/${joinId}/comparison`, (route) =>
    route.fulfill({
      json: {
        trialRunId: trialId, trialStatus: 'succeeded', trialCurrent: true, beforeRunId: beforeId, commit: null,
        figures: {
          project: { lengthM: 160, depthM: 5.2, loops: 0, averageLoopErrorPercent: null, pieces: 1 },
          newSurvey: { lengthM: 100, depthM: 3.5, loops: 0, averageLoopErrorPercent: null, pieces: 1 },
          joined: { lengthM: 260, depthM: 6.1, loops: 0, averageLoopErrorPercent: null, pieces: 1 },
          loopsBefore: [], loopsAfter: [], newLoops: 0, remarks: [{ code: 'join.one_tie' }],
        },
      },
    }),
  );

  await openJoin(page, joinId);
  await expect(page.getByTestId('join-try')).toBeDisabled();
  await typeStation(page, page.getByRole('combobox', newStation), '0@', '0@branch');
  await typeStation(page, page.getByRole('combobox', projectStation), '12@n', '12@north.system');
  await expect(page.getByTestId('join-try')).toBeEnabled({ timeout: 60_000 });
  await page.getByTestId('join-try').click();
  await expect(page.getByTestId('join-trial-state')).toHaveText('The trial is being built…', { timeout: 15_000 });
  status = 'succeeded';
  await expect(page.getByTestId('join-trial-state')).toHaveText('The trial was built.', { timeout: 30_000 });

  // With one tie no figure can show a wrong station, so that is said in the open, above the figures.
  await expect(page.getByTestId('join-remark-join.one_tie')).toBeVisible();
  await expect(page.getByTestId('join-remark-join.one_tie')).toContainText('One tie makes no loop');
  const figures = page.getByTestId('join-figures');
  await expect(figures.getByRole('row', { name: /Length of the passages/ })).toContainText('260 m');
  await expect(page.getByTestId('join-download-state')).toHaveText('Tried with a build, which ended well.');

  // Another station after the trial: what it showed is of something else.
  await typeStation(page, page.getByRole('combobox', newStation), '5@', '5@branch');
  await expect(page.getByTestId('join-trial-outdated')).toBeVisible({ timeout: 15_000 });
});

// Each viewer reads each of the two formats once, so the names of the stations are compared with
// what the server read from the survey's own lines in both viewers and both formats.
for (const { viewer, files } of [
  { viewer: 'CaveView' as const, files: { new: 'e2e-join-new.lox', project: 'e2e-join-project.3d' } },
  { viewer: 'LochViewer' as const, files: { new: 'e2e-join-new.3d', project: 'e2e-join-project.lox' } },
]) {
  test(`the two stations are pointed at in the models, in ${viewer}`, async ({ page }, testInfo) => {
    test.setTimeout(600_000);
    await page.setViewportSize({ width: 1280, height: 1000 });
    await login(page);
    const parts = await caveWithProjectAndSurvey(page, testInfo);
    const joinId = await begunJoin(page, parts);
    await withModels(page, parts, joinId, files);
    await openJoin(page, joinId);

    const models = page.getByTestId('join-models');
    const drawing = models.getByTestId(viewer === 'CaveView' ? 'caveview-container' : 'second-viewer-library');
    const shown = () => (viewer === 'CaveView' ? caveViewShown(models) : secondViewerShown(page, models));

    await switchTo(models, viewer);
    await shown();
    const first = await pressedStation(page, drawing, models);
    expect(NEW_STATIONS).toContain(first);
    // Pressing alone changes nothing: the button does.
    await expect(page.getByTestId('join-choose-other')).toHaveCount(0);
    await models.getByTestId('join-use').click();
    await expect(page.getByTestId('join-station-new')).toContainText(first);

    await models.getByTestId('join-model-tabs').getByText('Project', { exact: true }).click();
    await shown();
    const second = await pressedStation(page, drawing, models);
    expect(second).toMatch(/^\d+@(north|south)\.system$/);
    await models.getByTestId('join-use').click();
    await expect(page.getByTestId('join-station-project')).toContainText(second);
    await expect(page.getByTestId('join-files')).toContainText('branch.th', { timeout: 60_000 });

    // And the other way: a station chosen in the list is found in the model.
    await typeStation(page, page.getByRole('combobox', projectStation), '13@', '13@north.system');
    await page.getByTestId('join-show-project').click();
    await expect(models.getByText('13@north.system is not in this model.')).toHaveCount(0);
  });
}

test('where nothing can be drawn in 3D the lists do the whole job', async ({ page }, testInfo) => {
  test.setTimeout(240_000);
  await page.addInitScript(() => {
    const real = HTMLCanvasElement.prototype.getContext;
    HTMLCanvasElement.prototype.getContext = function (this: HTMLCanvasElement, kind: string, ...rest: unknown[]) {
      return /webgl/.test(kind) ? null : (real as (...args: unknown[]) => unknown).call(this, kind, ...rest);
    } as typeof real;
  });
  await login(page);
  const parts = await caveWithProjectAndSurvey(page, testInfo);
  const joinId = await begunJoin(page, parts);
  await openJoin(page, joinId);
  await expect(page.getByTestId('join-no-3d')).toHaveText('3D cannot be shown here. Choose the stations in the list.');
  await expect(page.getByTestId('join-models').locator('canvas')).toHaveCount(0);
  await typeStation(page, page.getByRole('combobox', newStation), '0@', '0@branch');
  await typeStation(page, page.getByRole('combobox', projectStation), '12@n', '12@north.system');
  await expect(page.getByTestId('join-download')).toBeEnabled({ timeout: 60_000 });
});

test('the full form joins a survey at two points, and its lines hold both', async ({ page }, testInfo) => {
  test.setTimeout(240_000);
  await login(page);
  const parts = await caveWithProjectAndSurvey(page, testInfo);
  const joinId = await begunJoin(page, parts);
  await openJoin(page, joinId);
  await page.getByTestId('join-more-options').click();
  await expect(page.getByTestId('join-full-form')).toBeVisible();

  const tie = (n: number) => page.getByRole('group', { name: `Tie ${n}`, exact: true });
  await page.getByTestId('join-add-tie').click();
  await typeStation(page, tie(1).getByRole('combobox', newStation), '0@', '0@branch');
  await typeStation(page, tie(1).getByRole('combobox', projectStation), '12@n', '12@north.system');
  await page.getByTestId('join-add-tie').click();
  await typeStation(page, tie(2).getByRole('combobox', newStation), '5@', '5@branch');
  await typeStation(page, tie(2).getByRole('combobox', projectStation), '12@s', '12@south.system');
  await page.getByTestId('join-comment').fill('Joined in the browser test');
  // A field takes the height it needs: the line that explains it is under it, and nothing empty after.
  const heightOf = async (field: Locator) => (await field.boundingBox())!.height;
  expect(await heightOf(page.getByTestId('join-comment').locator('xpath=..'))).toBeLessThan(120);
  expect(await heightOf(page.getByTestId('join-tie-0'))).toBeLessThan(320);

  await expect(page.getByTestId('join-download')).toBeEnabled({ timeout: 60_000 });
  // The places of the project the survey may be read from, each with its reason, are the server's.
  await expect(page.getByTestId('join-places').getByRole('radio')).not.toHaveCount(1);
  await page.getByRole('button', { name: 'Show the lines' }).click();
  const lines = page.getByLabel('The lines that change');
  await expect(lines).toContainText('Joined in the browser test', { timeout: 15_000 });
  await expect(lines.locator('span').filter({ hasText: /^\+.*\bequate\b/ })).toHaveCount(2);

  // Two ties do not fit the short form, so it cannot be gone back to while they stand.
  await expect(page.getByTestId('join-more-options')).toBeDisabled();
  await page.getByRole('button', { name: 'Remove tie 2' }).click();
  await expect(page.getByTestId('join-more-options')).toBeDisabled();
  await page.getByTestId('join-comment').fill('');
  await expect(page.getByTestId('join-more-options')).toBeEnabled();
  await page.getByTestId('join-more-options').click();
  await expect(page.getByTestId('join-station-project')).toContainText('12@north.system');
});
