// SPDX-License-Identifier: AGPL-3.0-or-later
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { expect, type Page } from '@playwright/test';
import { asPerson } from './arrange.ts';
import { test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';

/**
 * Chooses the template that publishes a build's archive as a version of the cave's survey. A new
 * link is offered first the template that publishes the project's own exports, which only a
 * compiler makes; the installation the suite runs against has none, so on that template a release
 * has nothing to publish.
 */
async function chooseArchiveTemplate(page: Page) {
  const dialog = page.getByRole('dialog');
  await dialog.locator('#pipeline-template').click();
  await page.locator('.ant-select-item-option').filter({ hasText: 'silexgis/default@1' }).click();
  await expect(page.locator('.ant-select-dropdown:visible')).toHaveCount(0);
}

/**
 * A git repository of an invented Therion project, made on this machine for the spec. Kept here
 * rather than shared with the other repository specs: a support file under the specs' folder is
 * read as shared by every spec, so sharing it would put the whole browser suite behind any change
 * to it.
 */
function inventedRepository(directory: string): string {
  mkdirSync(directory, { recursive: true });
  writeFileSync(path.join(directory, 'thconfig'), 'encoding utf-8\nsource cave.th\nexport map -o cave.pdf\n');
  writeFileSync(
    path.join(directory, 'cave.th'),
    'encoding utf-8\nsurvey invented_cave\n  centreline\n    data normal from to length compass clino\n    1 2 10.0 0 0\n  endcentreline\nendsurvey\n',
  );
  const git = (...args: string[]) =>
    execFileSync(
      'git',
      ['-c', 'user.name=Test Author', '-c', 'user.email=author@t.local', '-c', 'commit.gpgsign=false', ...args],
      { cwd: directory, env: { ...process.env, GIT_CONFIG_NOSYSTEM: '1' } },
    );
  git('init', '--quiet', '--initial-branch', 'main');
  git('add', '--all');
  git('commit', '--quiet', '-m', 'invented survey');
  return pathToFileURL(directory).href;
}

/**
 * Saving one of a build's files as a document of the cave, from the files of the build.
 *
 * The link and its build are the whole server's. The installation the suite runs against has no
 * Therion compiler, so no build of it draws a map: the drawn map in the list of files, what saving
 * it would make and what it made are fulfilled in the browser, in the server's own shapes. The
 * server's tests prove what is written, for whom, and when it is refused.
 */
test("a build's map is saved as a document of the cave, and saved again as its revision", async ({ page }, testInfo) => {
  test.setTimeout(180_000);
  await login(page);
  const caveTypes = await asPerson<{ id: number }[]>(page, 'GET', '/api/v1/cave-types');
  const caveName = `E2E Save Output Cave ${Date.now()}`;
  const cave = await asPerson<{ id: string }>(page, 'POST', '/api/v1/caves', {
    name: caveName,
    caveTypeId: caveTypes[0].id,
    visibility: 'authenticated',
    locationProtected: false,
    explorationStatus: 'unknown',
    isShowCave: false,
  });
  await gotoRoute(page, `/caves/${cave.id}`);

  const card = page.getByTestId('cave-repositories');
  await expect(card).toBeVisible({ timeout: 30_000 });
  await card.getByTestId('pipeline-add').click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Name', { exact: true }).fill('Invented repository');
  await dialog.getByLabel('Repository address').fill(inventedRepository(testInfo.outputPath('repository')));
  await chooseArchiveTemplate(page);
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();

  const map = '00000000-0000-4000-8000-0000000000b1';
  const documentId = '00000000-0000-4000-8000-0000000000b2';
  // Fulfilled: no build here draws a map, so one is added to the files the server lists.
  await page.route('**/api/v1/pipeline-runs/*/artefacts', async (route) => {
    const answer = (await (await route.fetch()).json()) as unknown[];
    await route.fulfill({
      json: [
        ...answer,
        {
          id: map,
          stepId: 'compile',
          port: 'outputs',
          kind: 'therion.output',
          path: 'files/plan/plan.pdf',
          fileName: 'plan.pdf',
          sizeBytes: 2048,
          sha256: 'a'.repeat(64),
          outputId: 'plan',
          targetId: 'main',
          available: true,
          maySaveAsDocument: true,
        },
      ],
    });
  });
  // Fulfilled: the server has no such file to save, so it answers as it would, before and after.
  const asked: unknown[] = [];
  await page.route(`**/api/v1/pipeline-runs/*/artefacts/${map}/document`, async (route) => {
    if (route.request().method() === 'POST') {
      asked.push(route.request().postDataJSON());
      await route.fulfill({
        json: { outcome: asked.length === 1 ? 'created' : 'revised', documentId, fileId: '00000000-0000-4000-8000-0000000000b3' },
      });
      return;
    }
    await route.fulfill({
      json: {
        caveId: cave.id,
        caveName,
        title: 'Invented repository: plan',
        private: false,
        existing: asked.length === 0 ? null : { documentId, title: 'Plan of the cave', sameFile: false, savedAt: '2026-01-02T10:00:00Z' },
      },
    });
  });

  await card.getByRole('button', { name: 'Build now' }).click();
  await card.getByRole('button', { name: /expand row/i }).first().click();
  const runs = card.locator('[data-testid^="pipeline-runs-"]');
  await expect(runs.locator('[data-testid^="pipeline-run-status-"]').first()).toHaveText('Built', { timeout: 90_000 });
  const save = card.getByTestId(`pipeline-save-file-${map}`);
  if (!(await save.isVisible())) {
    await runs.getByRole('button', { name: /expand row/i }).first().click();
  }

  // The first time: a new document, under a title a person may change.
  await save.click();
  const saving = page.getByTestId('save-output-dialog');
  await expect(saving).toContainText(`It becomes a document of the cave ${caveName}, listed on its page for whoever may read every cave`);
  await saving.getByTestId('save-output-title').fill('Plan of the cave');
  await page.getByTestId('save-output-confirm').click();
  await expect(saving.getByTestId('save-output-done')).toContainText('Saved as a new document.');
  expect(asked).toEqual([{ title: 'Plan of the cave', revisionOf: null }]);
  await expect(saving.getByRole('link')).toHaveAttribute('href', `/documents/${documentId}`);
  await page.getByRole('dialog').locator('.ant-modal-footer').getByRole('button', { name: 'Close' }).click();
  await expect(page.getByRole('dialog')).toHaveCount(0);

  // Again: a revision of that document is what is offered.
  await save.click();
  await expect(saving.getByTestId('save-output-revision')).toBeChecked();
  await expect(saving).toContainText('Add a revision to “Plan of the cave”');
  await page.getByTestId('save-output-confirm').click();
  await expect(saving.getByTestId('save-output-done')).toContainText('Saved as a new revision of the document.');
  expect(asked[1]).toEqual({ title: null, revisionOf: documentId });
});
