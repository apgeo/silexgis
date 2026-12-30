// SPDX-License-Identifier: AGPL-3.0-or-later
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { expect, type Page } from '@playwright/test';
import { asPerson } from './arrange.ts';
import { test } from './consoleGuard.ts';
import { login, pickCaveType } from './helpers.ts';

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

/** Writes one file into an invented repository and commits it. */
function commitFile(directory: string, name: string, text: string) {
  writeFileSync(path.join(directory, name), text);
  execFileSync(
    'git',
    ['-c', 'user.name=Test Author', '-c', 'user.email=author@t.local', '-c', 'commit.gpgsign=false', 'commit', '--quiet', '--all', '-m', `invented change to ${name}`],
    { cwd: directory, env: { ...process.env, GIT_CONFIG_NOSYSTEM: '1' } },
  );
}

/**
 * A repository's releases, through the whole server: two builds of two commits recorded as two
 * releases, listed in the card's releases drawer with which is newest, compared with each other,
 * and the older one published again from the drawer as a roll back — the card then saying release
 * 1 is published and the publications tab listing both publications. The installation the suite runs
 * against has no Therion compiler, so each release is its commit's archive only.
 */
test('releases are listed, compared, and an older one is rolled back to from the releases drawer', async ({ page }, testInfo) => {
  test.setTimeout(240_000);
  const directory = testInfo.outputPath('repository');
  const url = inventedRepository(directory);
  await login(page);
  await createCave(page, `E2E Releases Cave ${Date.now()}`);

  const card = page.getByTestId('cave-repositories');
  await expect(card).toBeVisible({ timeout: 15_000 });
  await card.getByTestId('pipeline-add').click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Name', { exact: true }).fill('Invented repository');
  await dialog.getByLabel('Repository address').fill(url);
  await chooseArchiveTemplate(page);
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();
  const projectId = (await card.locator('[data-testid^="pipeline-build-"]').first().getAttribute('data-testid'))!.replace('pipeline-build-', '');
  const project = `/api/v1/pipeline-projects/${projectId}`;

  // Publish is given by a rule carrying Share; the administrator gives it to themselves.
  const me = await asPerson<{ id: string }>(page, 'GET', '/api/v1/me');
  await asPerson(page, 'PUT', `/api/v1/objects/pipelineProject/${projectId}/access`, {
    entries: [{ subjectKind: 'user', subjectId: me.id, effect: 'allow', actions: 'read, share', scopeKind: 'object' }],
  });

  // Two commits, two builds, two releases.
  const builtRelease = async (number: number) => {
    await asPerson(page, 'POST', `${project}/builds`);
    await expect
      .poll(async () => (await asPerson<{ items: { number: number }[] }>(page, 'GET', `${project}/releases`)).items.map((r) => r.number), {
        timeout: 90_000,
      })
      .toContain(number);
  };
  await builtRelease(1);
  commitFile(directory, 'cave.th', 'encoding utf-8\nsurvey invented_cave\n  centreline\n    data normal from to length compass clino\n    1 2 12.0 0 0\n  endcentreline\nendsurvey\n');
  await builtRelease(2);

  // The newest published through the API, as the card's dialog does in the publishing spec.
  const preview = await asPerson<{ powersAsked: { name: string }[] }>(page, 'GET', `${project}/releases/2/publish-preview`);
  const first = await asPerson<{ number: number }>(page, 'POST', `${project}/publications`, {
    release: 2,
    acknowledge: [...new Set(preview.powersAsked.map((power) => power.name))],
  });
  await expect
    .poll(async () => (await asPerson<{ status: string }>(page, 'GET', `${project}/publications/${first.number}`)).status, { timeout: 60_000 })
    .toBe('applied');

  await page.reload();
  await expect(card.getByTestId(`pipeline-live-${projectId}`)).toContainText('Published: release 2', { timeout: 15_000 });
  await card.getByTestId(`pipeline-releases-${projectId}`).click();
  const drawer = page.getByTestId('releases-drawer');
  await expect(drawer.getByTestId('release-row-2')).toContainText('Newest', { timeout: 15_000 });
  await expect(drawer.getByTestId('release-row-2')).toContainText('Archive only');
  // A release older than the one published is offered as a roll back.
  await expect(drawer.getByTestId('release-publish-1')).toHaveText('Roll back…');

  // Compared: the release against the one chosen.
  await drawer.getByTestId('release-compare-2').click();
  const compare = page.getByTestId('release-compare');
  await compare.getByLabel('Compare release 2 with').click();
  await page.locator('.ant-select-item-option').filter({ hasText: 'Release 1' }).click();
  await expect(compare.getByText('Release 2 and release 1')).toBeVisible();
  await expect(compare.getByText('The two releases could not be compared.')).toHaveCount(0);
  await compare.locator('.ant-modal-close').click();
  await expect(page.getByRole('dialog', { name: 'Release 2 and release 1' })).toHaveCount(0);

  // Rolled back from the drawer: the dialog says what rolling back means, and the job applies it.
  await drawer.getByTestId('release-publish-1').click();
  const publishing = page.getByTestId('publish-dialog');
  await expect(publishing.getByText('Roll back to release 1')).toBeVisible();
  await expect(publishing.getByTestId('publish-rollback-warning')).toBeVisible();
  await expect(publishing.getByText('What is listed here is checked again when the files have been copied.')).toBeVisible({ timeout: 15_000 });
  // antd puts a checkbox's test id on its input.
  for (const power of await publishing.locator('input[type="checkbox"][data-testid^="publish-power-"]').all()) {
    await power.check();
  }
  await publishing.getByTestId('publish-confirm').click();
  await expect(publishing.getByTestId('publish-result')).toContainText('Release 1 is published.', { timeout: 60_000 });
  await publishing.locator('.ant-modal-footer').getByRole('button', { name: 'Close' }).click();

  await expect(card.getByTestId(`pipeline-live-${projectId}`)).toContainText('Published: release 1', { timeout: 15_000 });
  await drawer.getByTestId('releases-publications-tab').click();
  const publications = drawer.getByTestId('publications-table');
  await expect(publications.locator('tbody tr.ant-table-row')).toHaveCount(2, { timeout: 15_000 });
});

/**
 * The scans a repository's pipeline file names. The browser lane has neither a compiler nor a scans
 * worker, so what is proved through the whole server is the way from the file to the card — a scan
 * that is not one of the cave's is listed as not found, and the build and its release are what they
 * would be without it. What the release says of a scan that is there is invented here and answered in
 * the browser: that its page offers to have it prepared and asks for it, and that a distance over the
 * limit is said before publishing and stops nothing. The figures themselves are proved by the
 * server's own tests.
 */
test("a scan named by the pipeline file is listed on the card, and a release says how far its survey is from it", async ({ page }, testInfo) => {
  test.setTimeout(180_000);
  const directory = testInfo.outputPath('repository');
  mkdirSync(directory, { recursive: true });
  writeFileSync(
    path.join(directory, 'silexgis.pipeline.yaml'),
    'version: 1\nkind: therion-project\nextends: silexgis/default@1\ninputs:\n  thconfig: thconfig\nscans:\n  - id: old\n    scan: 0193f0c2-1111-7222-8333-444455556666\n    warn-over: 0.5\n',
  );
  const url = inventedRepository(directory);
  await login(page);
  await createCave(page, `E2E Scans Cave ${Date.now()}`);

  const card = page.getByTestId('cave-repositories');
  await expect(card).toBeVisible({ timeout: 15_000 });
  await card.getByTestId('pipeline-add').click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Name', { exact: true }).fill('Invented repository');
  await dialog.getByLabel('Repository address').fill(url);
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

  await page.reload();
  await card.getByRole('button', { name: /expand row/i }).first().click();
  const named = card.getByTestId('pipeline-scan-old');
  await expect(named).toContainText('No such scan was found among this repository', { timeout: 15_000 });
  await expect(named).toContainText('from the file');

  // From here on the scan is there, and the release holds a survey: both invented in the browser.
  const line = (measured: boolean) => ({
    name: 'old',
    targetId: 'main',
    warnOver: 0.5,
    fromFile: true,
    scan: {
      caveFeatureId: '00000000-0000-7000-8000-000000000001',
      caveName: 'Invented cave',
      caveSurveyId: '0193f0c2-1111-7222-8333-444455556666',
      scanModelId: '00000000-0000-7000-8000-000000000002',
      title: 'Invented scan',
      scannedAt: '2026-05-02',
      addedAt: '2026-06-01T00:00:00Z',
    },
    status: measured ? 'done' : 'refused',
    errorCode: measured ? null : 'scan_comparison.outline_missing',
    figures: measured
      ? {
          cellM: 0.1, stations: 40, covered: 31, nineOfTenM: 0.82, worstM: 1.4, worstStation: 'made.up.7',
          legs: 39, legsThrough: 2, placedOnStations: 0, fittedStations: 0, heightShiftM: null,
        }
      : null,
    age: 'current',
    warned: measured,
    mayCompare: true,
    finishedAt: '2026-06-02T00:00:00Z',
  });
  let measured = false;
  await page.route(`**${project}/releases/1/scans`, (route) => route.fulfill({ json: [line(measured)] }));
  await page.route(`**${project}/releases/1/scans/*/comparison?*`, (route) => {
    expect(new URL(route.request().url()).searchParams.get('Target')).toBe('main');
    measured = true;
    return route.fulfill({ status: 202, json: line(true) });
  });
  await page.route(new RegExp(`${project}/releases(\\?.*)?$`), async (route) => {
    const response = await route.fetch();
    const answer = await response.json();
    await route.fulfill({ response, json: { ...answer, items: answer.items.map((release: object) => ({ ...release, archiveOnly: false })) } });
  });

  await card.getByTestId(`pipeline-releases-${projectId}`).click();
  const drawer = page.getByTestId('releases-drawer');
  await drawer.getByTestId('release-scans-1').click();
  const scans = page.getByTestId('release-scans');
  await expect(scans.getByTestId('release-scan-unprepared-old')).toContainText('The scan is not prepared for comparing.', { timeout: 15_000 });
  await scans.getByRole('button', { name: 'Prepare the scan' }).click();
  await expect(scans.getByTestId('release-scan-figures-old')).toContainText('Nine of ten are within 0.82 m of scanned rock');
  await expect(scans.getByTestId('release-scan-warned-old')).toHaveText('Over 0.5 m');
  await scans.locator('.ant-modal-close').click();
  await expect(page.getByRole('dialog', { name: 'Release 1 and the scans' })).toHaveCount(0);

  // Said before publishing, and it stops nothing: the release is published by the server.
  await drawer.getByTestId('release-publish-1').click();
  const publishing = page.getByTestId('publish-dialog');
  await expect(publishing.getByTestId('publish-note-scan-file-main-old')).toContainText('within 0.82 m of the scan “old”', { timeout: 15_000 });
  await expect(publishing.getByTestId('publish-note-scan-file-main-old')).toContainText('31 of 40 stations have scanned rock near them');
  await expect(publishing.getByTestId('publish-note-scan-file-main-old')).toContainText('You can publish all the same.');
  for (const power of await publishing.locator('input[type="checkbox"][data-testid^="publish-power-"]').all()) {
    await power.check();
  }
  await publishing.getByTestId('publish-confirm').click();
  await expect(publishing.getByTestId('publish-result')).toContainText('Release 1 is published.', { timeout: 60_000 });
});
