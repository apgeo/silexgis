// SPDX-License-Identifier: AGPL-3.0-or-later
import { mkdirSync } from 'node:fs';
import { expect } from '@playwright/test';
import { asPerson, registerAccount, signedInElsewhere } from './arrange.ts';
import { test } from './consoleGuard.ts';
import { eventually, git, gitCredential, inventedProject, noGitServerBecause, syncGitServer } from './gitServer.ts';
import { gotoRoute, login } from './helpers.ts';

test.skip(noGitServerBecause !== null, noGitServerBecause ?? '');

interface HostedProject {
  id: string;
  hosted?: { name: string; cloneUrl: string } | null;
}

/**
 * A cave is linked to a new repository on the installation's own git server, from the link dialog.
 * The card says where to clone it, who may, and — while it is empty — the two lines that put a
 * project into it. Its owner pushes an invented project there with a token and builds it. Somebody
 * else is given the rights the card names, and clones it; the rule is taken back, and the git
 * server refuses them the next clone.
 */
test('a hosted repository is linked, pushed to, built, and cloned only while its rules allow', async ({ page, browser, consoleErrors }, testInfo) => {
  test.setTimeout(360_000);
  // The cave's page asks for its overburden and its entrances' altitude checks whoever reads it,
  // and both need the right to read terrain, which a self-registered account does not hold.
  consoleErrors.allow(/\/api\/v1\/caves\/[^/]+\/overburden\b/, 'a cave reader without the terrain right is refused the overburden panel');
  consoleErrors.allow(
    /\/api\/v1\/caves\/[^/]+\/altitude-disagreement\b/,
    'a cave reader without the terrain right is refused the altitude panel',
  );
  const stamp = Date.now();
  const reader = await registerAccount(page.request, 'gitreader');
  await login(page);

  const caveTypes = await asPerson<{ id: number }[]>(page, 'GET', '/api/v1/cave-types');
  const cave = await asPerson<{ id: string }>(page, 'POST', '/api/v1/caves', {
    name: `E2E Hosted Repository Cave ${stamp}`,
    caveTypeId: caveTypes[0].id,
    visibility: 'authenticated',
    locationProtected: false,
    explorationStatus: 'unknown',
    isShowCave: false,
  });

  // The dialog offers the git server first, and proposes the repository's name from the link's.
  await gotoRoute(page, `/caves/${cave.id}`);
  const card = page.getByTestId('cave-repositories');
  await expect(card).toBeVisible({ timeout: 30_000 });
  await card.getByTestId('pipeline-add').click();
  const dialog = page.getByRole('dialog');
  await expect(dialog.getByTestId('pipeline-source-hosted-new')).toBeChecked({ timeout: 15_000 });
  await dialog.getByLabel('Name', { exact: true }).fill(`Hosted ${stamp}`);
  const repositoryName = `hosted-${stamp}`;
  await expect(dialog.getByTestId('pipeline-hosted-name')).toHaveValue(repositoryName);
  await expect(dialog.getByLabel('Repository address')).toHaveCount(0);
  // The exact address it will be cloned from, before it exists.
  const shownAddress = (await dialog.getByTestId('pipeline-hosted-clone-address').locator('code').textContent())?.trim();
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden({ timeout: 30_000 });

  const projects = await asPerson<HostedProject[]>(page, 'GET', `/api/v1/caves/${cave.id}/pipeline-projects`);
  const project = projects.find((candidate) => candidate.hosted?.name === repositoryName);
  expect(project, 'the link names its hosted repository').toBeTruthy();
  const cloneUrl = project!.hosted!.cloneUrl;
  expect(shownAddress, 'the dialog showed the address the link was given').toBe(cloneUrl);

  await expect(card.getByTestId(`pipeline-clone-url-${project!.id}`)).toContainText(cloneUrl);
  await expect(card.getByTestId(`pipeline-hosted-empty-${project!.id}`)).toContainText(`git remote add silexgis ${cloneUrl}`);
  await expect(card.getByTestId(`pipeline-hosted-empty-${project!.id}`)).toContainText('git push silexgis main');
  await card.getByTestId(`pipeline-who-can-clone-open-${project!.id}`).click();
  await expect(page.getByTestId(`pipeline-who-can-clone-${project!.id}`)).toContainText('A person can clone it when they');
  await page.keyboard.press('Escape');

  // The owner pushes an invented project with a token that writes. What the link's rights grant on
  // the server is brought in line by a job, so the push is tried until it has been.
  const owner = await gitCredential(page, `e2e-owner-${stamp}`, 'write');
  await syncGitServer(page);
  const local = testInfo.outputPath('project');
  inventedProject(local);
  await eventually('the owner may push to the repository', () => git(local, ['push', cloneUrl, 'main'], owner).status === 0);

  // Built, the repository is no longer empty on the card.
  await gotoRoute(page, `/caves/${cave.id}`);
  await card.getByTestId(`pipeline-build-${project!.id}`).click();
  await card.getByRole('button', { name: /expand row/i }).first().click();
  const runs = card.locator('[data-testid^="pipeline-runs-"]');
  await expect(runs.locator('[data-testid^="pipeline-run-status-"]').first()).toHaveText('Built', { timeout: 120_000 });
  await gotoRoute(page, `/caves/${cave.id}`);
  await expect(card.getByTestId(`pipeline-clone-url-${project!.id}`)).toBeVisible({ timeout: 30_000 });
  await expect(card.getByTestId(`pipeline-hosted-empty-${project!.id}`)).toHaveCount(0);

  const theirs = await signedInElsewhere(browser, reader);
  try {
    const readerCredential = await gitCredential(theirs.page, `e2e-reader-${stamp}`, 'read');
    const cloneInto = (label: string) => {
      const directory = testInfo.outputPath(`clone-${label}`);
      mkdirSync(directory, { recursive: true });
      return git(directory, ['clone', '--quiet', cloneUrl, 'copy'], readerCredential);
    };

    // Seeing the link is not reading its builds' files: without that, no clone.
    await syncGitServer(page);
    expect(cloneInto('before').status, 'a person without the right to read the builds is refused').not.toBe(0);

    // Given it on the link, they clone it, and their settings page lists it as theirs to read.
    await asPerson(page, 'PUT', `/api/v1/objects/pipelineProject/${project!.id}/access`, {
      entries: [{ subjectKind: 'user', subjectId: reader.id, effect: 'allow', actions: 'read, execute', scopeKind: 'object' }],
    });
    await syncGitServer(page);
    let attempt = 0;
    await eventually('the reader may clone once given the right', () => cloneInto(`granted-${attempt++}`).status === 0);
    await gotoRoute(theirs.page, '/settings/git-access');
    const row = theirs.page.getByTestId('git-repository-row').filter({ hasText: repositoryName });
    await expect(row.getByTestId('git-repository-access')).toHaveText('read', { timeout: 30_000 });

    // A token that reads cannot write, whatever the person may.
    const theirCopy = testInfo.outputPath(`clone-granted-${attempt - 1}`, 'copy');
    expect(git(theirCopy, ['commit', '--quiet', '--allow-empty', '-m', 'not theirs to push']).status).toBe(0);
    expect(git(theirCopy, ['push', cloneUrl, 'main'], readerCredential).status).not.toBe(0);

    // Taken back, the next clone is refused.
    await asPerson(page, 'PUT', `/api/v1/objects/pipelineProject/${project!.id}/access`, { entries: [] });
    await syncGitServer(page);
    await eventually('the reader is refused once the right is taken back', () => cloneInto(`revoked-${attempt++}`).status !== 0);
  } finally {
    await theirs.context.close();
  }
});
