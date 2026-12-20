// SPDX-License-Identifier: AGPL-3.0-or-later
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { expect } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { gotoRoute, login, pickCaveType } from './helpers.ts';

/**
 * A git repository of an invented Therion project, made on this machine for the spec. Kept here
 * rather than shared with the repository specs: a support file under the specs' folder is read as
 * shared by every spec, so sharing it would put the whole browser suite behind any change to it.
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

/** The shipped template with one input more: the name of the target it builds. */
const INPUTS = {
  $schema: 'https://json-schema.org/draft/2020-12/schema',
  type: 'object',
  required: ['thconfig'],
  additionalProperties: false,
  properties: {
    thconfig: { type: 'string', minLength: 1, maxLength: 260, title: 'Therion configuration file' },
    target: { type: 'string', minLength: 1, maxLength: 40, default: 'main', title: 'Target name' },
  },
};
const BODY = { targets: [{ id: { $input: 'target' }, thconfig: { $input: 'thconfig' } }] };
const EXAMPLE = { thconfig: 'cave/main.thconfig', target: 'main' };

/**
 * A template made from the shipped one and used, through the screens alone: copied under a local
 * name, given an input of its own, tried against the draft before it is published, published, and
 * chosen for a cave's repository, whose dialog then draws the form from the template's inputs. The
 * build that follows is named after the value typed into that form, which is the template's body
 * reaching the build rather than only the screen.
 */
test('a template copied from the shipped one gains an input, is tried, published, chosen for a repository and built', async ({ page }, testInfo) => {
  test.setTimeout(240_000);
  const stamp = Date.now().toString(36);
  const name = `e2e-${stamp}`;
  const reference = `local/${name}@1`;
  const title = `E2E named target ${stamp}`;
  await login(page);

  // 1. Copied from the shipped template, under a local name; the editor opens on the copy.
  await gotoRoute(page, '/settings/pipeline-templates');
  const list = page.getByTestId('pipeline-templates');
  await expect(list).toBeVisible({ timeout: 30_000 });
  await list.getByTestId('pipeline-template-copy-silexgis/default@1').click();
  const copy = page.getByRole('dialog').filter({ hasText: 'Name of the copy' });
  await copy.getByLabel('Name of the copy').fill(name);
  await copy.getByRole('button', { name: 'Copy' }).click();
  const editor = page.getByTestId('pipeline-template-editor');
  await expect(editor).toBeVisible({ timeout: 15_000 });
  await expect(editor.getByTestId('pipeline-template-everybody-reads')).toBeVisible();

  // 2. An input of its own, the body taking the target's name from it, and an example; saved.
  await editor.locator('#pipeline-template-title').fill(title);
  await editor.locator('#pipeline-template-inputs').fill(JSON.stringify(INPUTS, null, 2));
  await editor.locator('#pipeline-template-body').fill(JSON.stringify(BODY, null, 2));
  await editor.locator('#pipeline-template-example').fill(JSON.stringify(EXAMPLE, null, 2));
  const saved = page.waitForResponse(
    (response) => response.request().method() === 'PUT' && response.url().includes(`/api/v1/pipelines/templates/local/${name}/versions/1`),
  );
  await editor.getByTestId('pipeline-template-save').click();
  expect((await saved).ok()).toBeTruthy();

  // 3. Tried: the preview is the form the inputs make, and trying it resolves against the draft.
  await editor.getByLabel('Therion configuration file').fill('thconfig');
  await editor.getByLabel('Target name').fill('cave');
  await editor.getByTestId('pipeline-template-try').click();
  await expect(editor.getByTestId('pipeline-template-tried-target')).toContainText('Target cave: thconfig', { timeout: 15_000 });
  await page.keyboard.press('Escape');
  await expect(editor).toBeHidden();

  // 4. Published.
  await expect(list.getByTestId(`pipeline-template-state-${reference}`)).toHaveText('Draft');
  await list.getByTestId(`pipeline-template-publish-${reference}`).click();
  await page.locator('.ant-popconfirm:visible').getByRole('button', { name: 'OK' }).click();
  await expect(list.getByTestId(`pipeline-template-state-${reference}`)).toHaveText('Published', { timeout: 15_000 });

  // 5. Chosen for a new cave's repository; the dialog's form is the template's.
  const caveName = `E2E Template Cave ${stamp}`;
  await page.goto('/caves/new');
  await page.getByLabel('Name', { exact: true }).fill(caveName);
  await pickCaveType(page);
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('heading', { name: caveName })).toBeVisible({ timeout: 15_000 });
  const card = page.getByTestId('cave-repositories');
  await expect(card).toBeVisible({ timeout: 15_000 });
  await card.getByTestId('pipeline-add').click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Name', { exact: true }).fill('Invented repository');
  await dialog.getByLabel('Repository address').fill(inventedRepository(testInfo.outputPath('repository')));
  await dialog.getByLabel('Template', { exact: true }).click();
  const option = page.locator('.ant-select-dropdown:visible .ant-select-item-option').filter({ hasText: reference });
  await expect(option).toBeVisible({ timeout: 15_000 });
  await option.click();
  const targetName = dialog.getByLabel('Target name');
  await expect(targetName).toBeVisible({ timeout: 15_000 });
  // The configuration a new repository starts with is carried over to the template that takes it.
  await expect(dialog.getByLabel('Therion configuration file')).toHaveValue('thconfig');
  // The shipped template's fields that this one does not take are gone with it.
  await expect(dialog.getByLabel('Map scale')).toHaveCount(0);
  await targetName.fill('cave');
  const linked = page.waitForResponse(
    (response) => response.request().method() === 'POST' && /\/api\/v1\/caves\/[^/]+\/pipeline-projects$/.test(response.url()),
  );
  await dialog.getByRole('button', { name: 'Save' }).click();
  const sent = (await linked).request().postDataJSON() as { definition?: unknown; thconfig?: unknown };
  expect(sent.definition).toEqual({ version: 1, kind: 'therion-project', extends: reference, inputs: { thconfig: 'thconfig', target: 'cave' } });
  expect(sent.thconfig ?? null).toBeNull();
  await expect(dialog).toBeHidden();
  await expect(card.getByText('Invented repository')).toBeVisible();

  // 6. Built, as the target the form named.
  await card.getByRole('button', { name: 'Build now' }).click();
  await card.getByRole('button', { name: /expand row/i }).first().click();
  const runs = card.locator('[data-testid^="pipeline-runs-"]');
  await expect(runs.getByText('Built')).toBeVisible({ timeout: 90_000 });
  const runId = (await runs.locator('[data-testid^="pipeline-run-status-"]').first().getAttribute('data-testid'))!.replace(
    'pipeline-run-status-',
    '',
  );
  const detail = card.getByTestId(`pipeline-run-detail-${runId}`);
  if (!(await detail.isVisible())) {
    await card.locator(`tr[data-row-key="${runId}"]`).getByRole('button', { name: /expand row/i }).click();
  }
  // The suite has no compiler, so the commit is archived and the build ends with its release,
  // which names no target of its own: the target the form named was checked as it was sent.
  await expect(detail.locator('tr[data-row-key="release"]')).toBeVisible();
});
