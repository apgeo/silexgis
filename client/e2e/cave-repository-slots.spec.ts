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
 * What publishing has written for a repository, on the card of a cave whose location is protected:
 * the slot rows with their two warnings, the plan offered as a download rather than as a link to
 * the cave's documents, and the publish dialog saying the plan stays off the cave's documents.
 *
 * The link, its build and its publication are the whole server's. The installation the suite runs
 * against has no Therion compiler, so its releases are archives that fill no slot, no build of it
 * draws a plan, and a plan's states cannot be reached through it. Three answers are therefore
 * fulfilled in the browser, each beside the real one it extends:
 * - the repository's slots, with a compiled plan added that was changed by hand and still needs
 *   protecting — the two warnings a slot row carries;
 * - the latest copy of that plan, which the download fetches and the server could not have;
 * - the publish preview, with a plan's row added as the server words it for a protected cave.
 */
test("a protected cave's repository card lists what publishing wrote, with its warnings, and keeps the plan off the cave's documents", async ({ page }, testInfo) => {
  test.setTimeout(180_000);
  await login(page);
  const caveTypes = await asPerson<{ id: number }[]>(page, 'GET', '/api/v1/cave-types');
  const cave = await asPerson<{ id: string }>(page, 'POST', '/api/v1/caves', {
    name: `E2E Slots Cave ${Date.now()}`,
    caveTypeId: caveTypes[0].id,
    visibility: 'authenticated',
    locationProtected: true,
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

  // Built and given Publish through the server.
  const me = await asPerson<{ id: string }>(page, 'GET', '/api/v1/me');
  await asPerson(page, 'PUT', `/api/v1/objects/pipelineProject/${projectId}/access`, {
    entries: [{ subjectKind: 'user', subjectId: me.id, effect: 'allow', actions: 'read, share', scopeKind: 'object' }],
  });
  await asPerson(page, 'POST', `${project}/builds`);
  await expect
    .poll(async () => (await asPerson<{ items: unknown[] }>(page, 'GET', `${project}/releases`)).items.length, { timeout: 90_000 })
    .toBe(1);

  // The publish dialog says where the plan goes, as the server words it for a protected cave.
  // Fulfilled: the server lists a plan row only for a release whose build drew one.
  await page.route(`**${project}/releases/1/publish-preview*`, async (route) => {
    const answer = (await (await route.fetch()).json()) as { actions: unknown[] };
    await route.fulfill({
      json: {
        ...answer,
        actions: [
          ...answer.actions,
          {
            targetId: 'main',
            caveId: cave.id,
            caveName: null,
            outputId: 'plan',
            role: 'document',
            outcome: 'create',
            code: null,
            entityId: null,
            changedByHand: false,
            changedSinceRelease: null,
            notes: null,
            stationLinksLost: null,
            readingFailed: null,
            notOnCaveDocuments: true,
          },
        ],
      },
    });
  });
  await page.reload();
  await card.getByTestId(`pipeline-publish-${projectId}`).click();
  const publishing = page.getByTestId('publish-dialog');
  await expect(publishing.getByTestId('publish-action-main-plan')).toContainText(
    "Not added to the cave's documents, because the cave's location is protected.",
    { timeout: 15_000 },
  );
  await publishing.getByRole('button', { name: 'Cancel' }).click();
  await expect(page.getByRole('dialog', { name: 'Publish release 1' })).toHaveCount(0);
  await page.unroute(`**${project}/releases/1/publish-preview*`);

  const preview = await asPerson<{ powersAsked: { name: string }[] }>(page, 'GET', `${project}/releases/1/publish-preview`);
  const publication = await asPerson<{ number: number }>(page, 'POST', `${project}/publications`, {
    release: 1,
    acknowledge: [...new Set(preview.powersAsked.map((power) => power.name))],
  });
  await expect
    .poll(async () => (await asPerson<{ status: string }>(page, 'GET', `${project}/publications/${publication.number}`)).status, { timeout: 60_000 })
    .toBe('applied');

  const plan = {
    targetId: 'main',
    outputId: 'plan',
    role: 'document',
    caveId: cave.id,
    entityKind: 'document',
    entityId: '00000000-0000-4000-8000-0000000000aa',
    entityThere: true,
    lastReleaseNumber: 1,
    lastPublicationNumber: 1,
    changedByHand: true,
    needsProtecting: true,
    retired: false,
  };
  // Fulfilled: no build here draws a plan, so the server has no slot of one to list (an archive
  // fills none: the server's own list is empty, and the plan is added to it).
  await page.route(`**${project}/slots`, async (route) => {
    const answer = (await (await route.fetch()).json()) as unknown[];
    await route.fulfill({ json: [...answer, plan] });
  });
  // Fulfilled: the plan the slot names was never written, so the server has no copy to give.
  await page.route(`**${project}/latest/plan?*`, (route) =>
    route.fulfill({ body: '%PDF-1.4\n% invented plan\n', contentType: 'application/pdf', headers: { 'Content-Disposition': 'attachment; filename="plan.pdf"' } }),
  );

  await page.reload();
  await card.getByRole('button', { name: /expand row/i }).first().click();
  const slots = card.getByTestId(`pipeline-slots-${projectId}`);
  await expect(slots).toBeVisible({ timeout: 15_000 });
  await expect(slots.locator('tbody tr.ant-table-row')).toHaveCount(1);
  // The plan's two warnings.
  await expect(slots.getByTestId('pipeline-slot-hand-plan')).toHaveText('Changed by hand — the next publication replaces it');
  await expect(slots.getByTestId('pipeline-slot-protect-plan')).toContainText("This cave's location is now protected");
  // A protected cave's plan is not among its documents: it is saved from the card instead.
  const [download] = await Promise.all([page.waitForEvent('download'), slots.getByTestId('pipeline-slot-download-plan').click()]);
  expect(download.suggestedFilename()).toBe('plan.pdf');
  await expect(slots.getByTestId(`pipeline-slot-main-plan`).locator('xpath=ancestor::tr').getByRole('link', { name: 'Open' })).toHaveCount(0);

});
