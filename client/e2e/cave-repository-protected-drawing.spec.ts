// SPDX-License-Identifier: AGPL-3.0-or-later
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { expect, type Page } from '@playwright/test';
import { asPerson } from './arrange.ts';
import { test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';

/** The template that publishes a build's archive: the only one with something to publish where there is no compiler. */
async function chooseArchiveTemplate(page: Page) {
  const dialog = page.getByRole('dialog');
  await dialog.locator('#pipeline-template').click();
  await page.locator('.ant-select-item-option').filter({ hasText: 'silexgis/default@1' }).click();
  await expect(page.locator('.ant-select-dropdown:visible')).toHaveCount(0);
}

/** A git repository of an invented Therion project; kept here for the reason the other repository specs keep theirs. */
function inventedRepository(directory: string): string {
  mkdirSync(directory, { recursive: true });
  writeFileSync(path.join(directory, 'thconfig'), 'encoding utf-8\nsource cave.th\nexport map -fmt kml -o outline.kml\n');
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
 * Publishing a plan and a map sheet of an open cave from a repository that holds a protected one as well:
 * the dialog offers them, says before anybody presses Publish who will see each, and says the same of
 * what was made; and the choice of publishing by itself says it where a map sheet may be added.
 *
 * The cave, the link, its release, the publication and its job are the whole server's. Fulfilled in the
 * browser: the rows of the plan and the sheet, added to the server's preview and to its result, because the
 * installation the suite runs against has no Therion compiler and so no release here holds a drawing. Who
 * is shown such a plan is the server's tests.
 */
test('publishing a plan that may draw a protected cave says before and after who will see it', async ({ page }, testInfo) => {
  test.setTimeout(180_000);
  await login(page);
  const caveTypes = await asPerson<{ id: number }[]>(page, 'GET', '/api/v1/cave-types');
  const cave = await asPerson<{ id: string }>(page, 'POST', '/api/v1/caves', {
    name: `E2E Plan Cave ${Date.now()}`,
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
  const projectId = (await card.locator('[data-testid^="pipeline-build-"]').first().getAttribute('data-testid'))!.replace('pipeline-build-', '');
  const project = `/api/v1/pipeline-projects/${projectId}`;
  const me = await asPerson<{ id: string }>(page, 'GET', '/api/v1/me');
  await asPerson(page, 'PUT', `/api/v1/objects/pipelineProject/${projectId}/access`, {
    entries: [{ subjectKind: 'user', subjectId: me.id, effect: 'allow', actions: 'read, share', scopeKind: 'object' }],
  });
  await asPerson(page, 'POST', `${project}/builds`);
  await expect
    .poll(async () => (await asPerson<{ items: unknown[] }>(page, 'GET', `${project}/releases`)).items.length, { timeout: 90_000 })
    .toBe(1);

  const drawings = ['document', 'map-sheet'].map((role) => ({
    targetId: 'main',
    caveId: cave.id,
    caveName: null,
    outputId: `plan-${role}`,
    role,
    outcome: 'create',
    code: null,
    entityId: null,
    changedByHand: false,
    changedSinceRelease: null,
    notes: null,
    stationLinksLost: null,
    readingFailed: null,
    notOnCaveDocuments: false,
    onlyForPlacers: true,
  }));
  for (const address of [`**${project}/releases/1/publish-preview*`, new RegExp(`${project}/publications/\\d+$`)]) {
    await page.route(address, async (route) => {
      const response = await route.fetch();
      // A publication that is still queued or being carried out has no result yet, and no actions.
      const answer = (await response.json()) as { actions: unknown[] | null };
      await route.fulfill({ response, json: { ...answer, actions: answer.actions && [...answer.actions, ...drawings] } });
    });
  }

  const said = {
    document:
      "Only people allowed to see exactly where every protected cave of this repository is will see this document, on the cave's page too, whatever audience you give it later. For everybody else it does not exist.",
    'map-sheet':
      'Only people allowed to see exactly where every protected cave of this repository is will see this map sheet, whatever audience you give it later. For everybody else it does not exist.',
  };
  await page.reload();
  await card.getByTestId(`pipeline-publish-${projectId}`).click();
  const publishing = page.getByTestId('publish-dialog');
  for (const [role, sentence] of Object.entries(said)) {
    await expect(publishing.getByTestId(`publish-action-main-plan-${role}`)).toContainText(sentence, { timeout: 15_000 });
  }
  for (const power of await publishing.locator('input[type="checkbox"][data-testid^="publish-power-"]').all()) {
    await power.check();
  }
  await publishing.getByTestId('publish-confirm').click();
  await expect(publishing.getByTestId('publish-result')).toContainText('Release 1 is published.', { timeout: 60_000 });
  for (const sentence of Object.values(said)) {
    await expect(publishing.getByTestId('publish-result')).toContainText(sentence);
  }
  await publishing.locator('.ant-modal-footer').getByRole('button', { name: 'Close' }).click();
  await expect(page.getByRole('dialog', { name: 'Publish release 1' })).toHaveCount(0);

  await card.getByTestId(`pipeline-mode-change-${projectId}`).click();
  const mode = page.getByRole('dialog', { name: 'Publishing' });
  await mode.getByRole('radio', { name: /After an approved change/ }).check();
  await expect(mode.getByTestId('publish-mode-sheet-note')).toHaveCount(0);
  await mode.getByText('add a map sheet').click();
  await expect(mode.getByTestId('publish-mode-sheet-note')).toContainText('seen only by people allowed to see exactly where every protected cave of the repository is');
  await mode.getByRole('button', { name: 'Cancel' }).click();
});
