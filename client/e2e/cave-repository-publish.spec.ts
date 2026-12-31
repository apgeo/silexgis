// SPDX-License-Identifier: AGPL-3.0-or-later
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { expect, type Page } from '@playwright/test';
import { asPerson } from './arrange.ts';
import { test } from './consoleGuard.ts';
import { login, pickCaveType, confirmOk } from './helpers.ts';

async function createCave(page: Page, name: string) {
  await page.goto('/caves/new');
  await page.getByLabel('Name', { exact: true }).fill(name);
  await pickCaveType(page);
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('heading', { name })).toBeVisible({ timeout: 15_000 });
}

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
 * Publishing a release from the repository's card, through the whole server and with nothing
 * answered in the browser: the built release waits on the card, the account without Publish is
 * told to ask for it and is offered the dialog that gives it, and once given Publish it publishes
 * the release through the card's own dialog — the powers the preview asks agreed to, the job
 * applying it, the result shown, the card saying what is published and the cave's surveys holding
 * the version the publication made. The way the repository publishes is then changed from its
 * card. The installation the suite runs against has no Therion compiler, so the release is the
 * commit's archive only.
 */
test('a built release is published from the repository card, and the card says what is published and how', async ({ page }, testInfo) => {
  test.setTimeout(180_000);
  await login(page);
  await createCave(page, `E2E Publish Cave ${Date.now()}`);

  const card = page.getByTestId('cave-repositories');
  await expect(card).toBeVisible({ timeout: 15_000 });
  await card.getByTestId('pipeline-add').click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Name', { exact: true }).fill('Invented repository');
  await dialog.getByLabel('Repository address').fill(inventedRepository(testInfo.outputPath('repository')));
  await chooseArchiveTemplate(page);
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();
  const projectId = (await card.locator('[data-testid^="pipeline-build-"]').first().getAttribute('data-testid'))!.replace('pipeline-build-', '');

  await card.getByRole('button', { name: 'Build now' }).click();
  await card.getByRole('button', { name: /expand row/i }).first().click();
  const runs = card.locator('[data-testid^="pipeline-runs-"]');
  await expect(runs.locator('[data-testid^="pipeline-run-status-"]').first()).toHaveText('Built', { timeout: 90_000 });
  // The build's row names the release it recorded.
  await expect(runs.getByText('Release 1')).toBeVisible();

  // Built and waiting. Owning the link is not Publish: the card says whom to ask, and offers the
  // dialog that gives it, which says Publish where other rights dialogs say Share.
  await expect(card.getByTestId(`pipeline-waiting-${projectId}`)).toContainText('Release 1 is built and waits to be published', { timeout: 15_000 });
  await expect(card.getByTestId(`pipeline-ask-publish-${projectId}`)).toBeVisible();
  await expect(card.getByTestId(`pipeline-publish-${projectId}`)).toHaveCount(0);
  await expect(card.getByTestId(`pipeline-mode-${projectId}`)).toHaveText('Publishing: by hand');
  await card.getByTestId(`pipeline-give-publish-${projectId}`).click();
  const permissions = page.getByRole('dialog').filter({ hasText: 'Permissions' });
  await expect(permissions.getByTestId('permissions-publish-help')).toBeVisible({ timeout: 15_000 });
  await confirmOk(page, { scope: permissions, name: 'Cancel' });
  await expect(permissions).toBeHidden();

  // Given to themselves by a rule carrying Share, as an administrator may.
  const me = await asPerson<{ id: string }>(page, 'GET', '/api/v1/me');
  await asPerson(page, 'PUT', `/api/v1/objects/pipelineProject/${projectId}/access`, {
    entries: [{ subjectKind: 'user', subjectId: me.id, effect: 'allow', actions: 'read, share', scopeKind: 'object' }],
  });
  await page.reload();
  const publish = card.getByTestId(`pipeline-publish-${projectId}`);
  await expect(publish).toBeVisible({ timeout: 15_000 });
  await expect(card.getByTestId(`pipeline-ask-publish-${projectId}`)).toHaveCount(0);

  // The dialog: what publishing would do, each power agreed to once, then the job applies it.
  await publish.click();
  const publishing = page.getByTestId('publish-dialog');
  await expect(publishing.getByTestId('publish-dialog-title')).toHaveText('Publish release 1');
  await expect(publishing.getByText('What is listed here is checked again when the files have been copied.')).toBeVisible({ timeout: 15_000 });
  // antd puts a checkbox's test id on its input.
  for (const power of await publishing.locator('input[type="checkbox"][data-testid^="publish-power-"]').all()) {
    await power.check();
  }
  await publishing.getByTestId('publish-confirm').click();
  await expect(publishing.getByTestId('publish-result')).toContainText('Release 1 is published.', { timeout: 60_000 });
  await expect(publishing.getByTestId('publish-result')).toContainText('What the publication did');
  await publishing.locator('.ant-modal-footer').getByRole('button', { name: 'Close' }).click();
  await expect(page.getByRole('dialog', { name: 'Publish release 1' })).toHaveCount(0);

  // The card says what is published, and the cave's surveys hold the version it made.
  await expect(card.getByTestId(`pipeline-live-${projectId}`)).toContainText('Published: release 1', { timeout: 15_000 });
  await expect(card.getByTestId(`pipeline-waiting-${projectId}`)).toHaveCount(0);
  const surveys = page.getByTestId('cave-surveys');
  await expect(surveys).toBeVisible({ timeout: 30_000 });
  await expect(surveys.getByText('Therion')).toBeVisible();

  // How the repository publishes, changed from its card and kept by the server.
  await card.getByTestId(`pipeline-mode-change-${projectId}`).click();
  const mode = page.getByRole('dialog', { name: 'Publishing' });
  await expect(mode).toBeVisible();
  await mode.getByRole('radio', { name: /After an approved change/ }).check();
  await expect(mode.getByText('No change can be approved in SilexGIS yet')).toBeVisible();
  await confirmOk(page, { scope: mode, name: 'Save' });
  await expect(mode).toBeHidden();
  await page.reload();
  await expect(card.getByTestId(`pipeline-mode-${projectId}`)).toContainText('Publishing: after an approved change, as', { timeout: 15_000 });
});
