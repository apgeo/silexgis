// SPDX-License-Identifier: AGPL-3.0-or-later
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { expect } from '@playwright/test';
import { asPerson, registerAccount, signedInElsewhere } from './arrange.ts';
import { test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';

/**
 * A git repository of an invented Therion project, made on this machine for the spec. Kept here
 * rather than shared with the other repository spec: a support file under the specs' folder is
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
 * A repository link has rights of its own, apart from its cave's. The owner links a repository to
 * a cave somebody else may change; that person sees the link and cannot build it, because changing
 * the cave is not the right to build. The owner grants them the right to run it on the link
 * itself, through the permissions dialog the link's row opens, and they build it. Building is not
 * publishing: what they built waits for somebody who has Publish, and the card says so.
 *
 * The administrator is the owner here: linking needs the right to change the cave and to create a
 * link, and a self-registered account holds neither. The second account is the one whose screen
 * the claim is about, and it is an ordinary one.
 */
test('a repository link is built by somebody else only once its owner grants it on the link', async ({ page, browser, consoleErrors }, testInfo) => {
  test.setTimeout(240_000);
  // The cave's page asks for its overburden and its entrances' altitude checks whoever reads it,
  // and both need the right to read terrain, which a self-registered account does not hold: the
  // server refuses them and the page's two panels say so in their place. The refusals are the
  // page's, not the repository's, and are declared by their routes alone.
  consoleErrors.allow(/\/api\/v1\/caves\/[^/]+\/overburden\b/, 'a cave reader without the terrain right is refused the overburden panel');
  consoleErrors.allow(
    /\/api\/v1\/caves\/[^/]+\/altitude-disagreement\b/,
    'a cave reader without the terrain right is refused the altitude panel',
  );
  const builder = await registerAccount(page.request, 'repobuilder');
  await login(page);

  // A cave every signed-in account can read, which the second account may also change.
  const caveTypes = await asPerson<{ id: number }[]>(page, 'GET', '/api/v1/cave-types');
  const cave = await asPerson<{ id: string }>(page, 'POST', '/api/v1/caves', {
    name: `E2E Repository Rights Cave ${Date.now()}`,
    caveTypeId: caveTypes[0].id,
    visibility: 'authenticated',
    locationProtected: false,
    explorationStatus: 'unknown',
    isShowCave: false,
  });
  await asPerson(page, 'PUT', `/api/v1/objects/feature/${cave.id}/access`, {
    entries: [{ subjectKind: 'user', subjectId: builder.id, effect: 'allow', actions: 'read, write', scopeKind: 'object' }],
  });

  // The owner links an invented repository through the dialog. Its audience is left as the dialog
  // opens it, which follows the cave's: every signed-in account sees the link.
  await gotoRoute(page, `/caves/${cave.id}`);
  const card = page.getByTestId('cave-repositories');
  await expect(card).toBeVisible({ timeout: 30_000 });
  await card.getByTestId('pipeline-add').click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Name', { exact: true }).fill('Invented repository');
  await dialog.getByLabel('Repository address').fill(inventedRepository(testInfo.outputPath('repository')));
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();
  const projectId = (await card.locator('[data-testid^="pipeline-owner-"]').first().getAttribute('data-testid'))!.replace(
    'pipeline-owner-',
    '',
  );

  const theirs = await signedInElsewhere(browser, builder);
  try {
    // They see the link, and whose it is, and have no way to build it.
    await gotoRoute(theirs.page, `/caves/${cave.id}`);
    const theirCard = theirs.page.getByTestId('cave-repositories');
    await expect(theirCard.getByText('Invented repository')).toBeVisible({ timeout: 30_000 });
    await expect(theirCard.getByTestId(`pipeline-owner-${projectId}`)).toBeVisible();
    await expect(theirCard.getByTestId(`pipeline-build-${projectId}`)).toHaveCount(0);
    await expect(theirCard.getByTestId(`pipeline-access-${projectId}`)).toHaveCount(0);

    // The owner grants them Run on the link, by name, in the link's own permissions dialog.
    const rulesRead = page.waitForResponse(
      (response) => response.request().method() === 'GET' && response.url().endsWith(`/api/v1/objects/pipelineProject/${projectId}/access`),
    );
    await card.getByTestId(`pipeline-access-${projectId}`).click();
    const permissions = page.getByRole('dialog').filter({ hasText: 'Permissions' });
    await expect(permissions).toBeVisible({ timeout: 15_000 });
    expect((await rulesRead).ok()).toBeTruthy();
    // The account picker beside the subject kind, by position: antd puts the box a person types
    // into behind the shown placeholder, where no click can reach it by that placeholder.
    await permissions.locator('.ant-select').nth(1).click();
    await page.keyboard.type(builder.displayName);
    const option = page.locator('.ant-select-item-option').filter({ hasText: builder.displayName });
    await expect(option).toBeVisible({ timeout: 15_000 });
    await option.click();
    await permissions.getByRole('button', { name: 'Add rule' }).click();
    // A repository has no position of its own to withhold, so the dialog offers no such right.
    await expect(permissions.getByRole('checkbox', { name: `Exact location for ${builder.displayName}` })).toHaveCount(0);
    // Share on a repository is what publishes it, so the dialog says Publish, and says what it gives.
    await expect(permissions.getByTestId('permissions-publish-help')).toBeVisible();
    await expect(permissions.getByRole('checkbox', { name: `Publish for ${builder.displayName}` })).toBeVisible();
    await expect(permissions.getByRole('checkbox', { name: `Share for ${builder.displayName}` })).toHaveCount(0);
    await permissions.getByRole('checkbox', { name: `Run for ${builder.displayName}` }).check();
    const written = page.waitForResponse(
      (response) => response.request().method() === 'PUT' && response.url().endsWith(`/api/v1/objects/pipelineProject/${projectId}/access`),
    );
    await permissions.getByRole('button', { name: 'OK' }).click();
    expect((await written).ok()).toBeTruthy();
    await expect(permissions).toBeHidden({ timeout: 15_000 });

    // Read again, the link now offers them the build, and the build is theirs to start.
    await gotoRoute(theirs.page, `/caves/${cave.id}`);
    const build = theirCard.getByTestId(`pipeline-build-${projectId}`);
    await expect(build).toBeVisible({ timeout: 30_000 });
    // Running it is not managing it: the grant gave no way to grant others.
    await expect(theirCard.getByTestId(`pipeline-access-${projectId}`)).toHaveCount(0);
    const queued = theirs.page.waitForResponse(
      (response) => response.request().method() === 'POST' && response.url().endsWith(`/api/v1/pipeline-projects/${projectId}/builds`),
    );
    await build.click();
    // The build is on the list before the list is opened, so a list without one is a build refused
    // or lost and not one looked for too early.
    expect((await queued).ok(), 'the build they were granted must be taken').toBeTruthy();
    await theirCard.getByRole('button', { name: /expand row/i }).first().click();
    const runs = theirCard.locator('[data-testid^="pipeline-runs-"]');
    await expect(runs.locator('[data-testid^="pipeline-run-status-"]').first()).toHaveText('Built', { timeout: 90_000 });
    await expect(runs.getByText('By hand')).toBeVisible();

    // Their build waits to be published, and building it gave them no way to publish it or to
    // give that right: the card tells them to ask somebody who has it.
    await expect(theirCard.getByTestId(`pipeline-waiting-${projectId}`)).toBeVisible({ timeout: 15_000 });
    await expect(theirCard.getByTestId(`pipeline-ask-publish-${projectId}`)).toHaveText('Ask somebody who has Publish on this repository');
    await expect(theirCard.getByTestId(`pipeline-publish-${projectId}`)).toHaveCount(0);
    await expect(theirCard.getByTestId(`pipeline-give-publish-${projectId}`)).toHaveCount(0);
  } finally {
    await theirs.context.close();
  }
});
