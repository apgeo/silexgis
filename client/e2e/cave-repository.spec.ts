// SPDX-License-Identifier: AGPL-3.0-or-later
import { execFileSync } from 'node:child_process';
import { mkdirSync, statSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { expect, type Locator, type Page } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { login, pickCaveType } from './helpers.ts';

async function createCave(page: Page, name: string) {
  await page.goto('/caves/new');
  await page.getByLabel('Name', { exact: true }).fill(name);
  await pickCaveType(page);
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('heading', { name })).toBeVisible({ timeout: 15_000 });
}

/** Runs git in an invented repository as an invented author. */
function gitIn(directory: string, ...args: string[]) {
  return execFileSync(
    'git',
    ['-c', 'user.name=Test Author', '-c', 'user.email=author@t.local', '-c', 'commit.gpgsign=false', ...args],
    { cwd: directory, env: { ...process.env, GIT_CONFIG_NOSYSTEM: '1' } },
  );
}

/** Writes one file into an invented repository and commits it. */
function commitFile(directory: string, name: string, text: string) {
  writeFileSync(path.join(directory, name), text);
  gitIn(directory, 'add', '--all');
  gitIn(directory, 'commit', '--quiet', '-m', `invented change to ${name}`);
}

/** A git repository of an invented Therion project, made on this machine for the spec. */
function inventedRepository(directory: string): string {
  mkdirSync(directory, { recursive: true });
  writeFileSync(path.join(directory, 'thconfig'), 'encoding utf-8\nsource cave.th\nexport map -o cave.pdf\n');
  writeFileSync(
    path.join(directory, 'cave.th'),
    'encoding utf-8\nsurvey invented_cave\n  centreline\n    data normal from to length compass clino\n    1 2 10.0 0 0\n  endcentreline\nendsurvey\n',
  );
  const git = (...args: string[]) => gitIn(directory, ...args);
  git('init', '--quiet', '--initial-branch', 'main');
  git('add', '--all');
  git('commit', '--quiet', '-m', 'invented survey');
  return pathToFileURL(directory).href;
}

/**
 * A repository linked to a cave and built, through the whole server: the link saved, a build
 * asked for, git reading the branch, the snapshot archived as a version of a survey of the cave,
 * and the version reachable from the build. The installation the suite runs against has no
 * Therion compiler, so the build is archived and says it was not compiled — which is the path a
 * club without a compiler takes, and the one a unit test with a hand-written answer cannot show.
 */
test('a linked repository is built into a version of a survey of the cave', async ({ page }, testInfo) => {
  const url = inventedRepository(testInfo.outputPath('repository'));
  const caveName = `E2E Repository Cave ${Date.now()}`;
  await login(page);
  await createCave(page, caveName);

  const card = page.getByTestId('cave-repositories');
  await expect(card).toBeVisible({ timeout: 15_000 });
  await card.getByTestId('pipeline-add').click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Name', { exact: true }).fill('Invented repository');
  await dialog.getByLabel('Repository address').fill(url);
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();
  await expect(card.getByText('Invented repository')).toBeVisible();

  await card.getByRole('button', { name: 'Build now' }).click();
  await card.getByRole('button', { name: /expand row/i }).click();
  const runs = card.locator('[data-testid^="pipeline-runs-"]');
  await expect(runs.getByText('Built')).toBeVisible({ timeout: 90_000 });
  await expect(runs.getByText('By hand')).toBeVisible();

  // The version the build became joins the cave's surveys, from Therion.
  const surveys = page.getByTestId('cave-surveys');
  await expect(surveys).toBeVisible({ timeout: 30_000 });
  await expect(surveys.getByText('Therion')).toBeVisible();

  await runs.getByRole('link', { name: 'Open the version' }).click();
  await expect(page).toHaveURL(/\/caves\/[^/]+\/surveys\/[^/]+\/uploads\/[^/]+$/);
  await expect(page.getByText('repository.tar')).toBeVisible({ timeout: 15_000 });
});

/** Links the repository at `url` to a new cave and answers the cave's repositories card. */
async function linkToNewCave(page: Page, url: string): Promise<Locator> {
  await login(page);
  await createCave(page, `E2E Repository Cave ${Date.now()}`);
  const card = page.getByTestId('cave-repositories');
  await expect(card).toBeVisible({ timeout: 15_000 });
  await card.getByTestId('pipeline-add').click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Name', { exact: true }).fill('Invented repository');
  await dialog.getByLabel('Repository address').fill(url);
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();
  await expect(card.getByText('Invented repository')).toBeVisible();
  return card;
}

/**
 * Starts a build and waits until a build other than those in `seen` has ended with `status`;
 * answers its id. The newest build is listed first.
 */
async function buildAndWait(card: Locator, seen: string[], status: string, start: () => Promise<void>): Promise<string> {
  await start();
  const runs = card.locator('[data-testid^="pipeline-runs-"]');
  const newest = runs.locator('[data-testid^="pipeline-run-status-"]').first();
  await expect
    .poll(async () => (await newest.getAttribute('data-testid'))?.replace('pipeline-run-status-', ''), { timeout: 30_000 })
    .not.toBeUndefined();
  await expect.poll(async () => seen.includes((await newest.getAttribute('data-testid'))!.replace('pipeline-run-status-', '')), { timeout: 30_000 }).toBe(false);
  const id = (await newest.getAttribute('data-testid'))!.replace('pipeline-run-status-', '');
  await expect(card.getByTestId(`pipeline-run-status-${id}`)).toHaveText(status, { timeout: 90_000 });
  return id;
}

/** Opens a build's row to its steps. */
async function openRun(card: Locator, runId: string): Promise<Locator> {
  const detail = card.getByTestId(`pipeline-run-detail-${runId}`);
  if (!(await detail.isVisible())) {
    await card.locator(`tr[data-row-key="${runId}"]`).getByRole('button', { name: /expand row/i }).click();
  }
  await expect(detail).toBeVisible();
  return detail;
}

/**
 * A build on the step engine, as the card shows it, on the path an installation without a compiler
 * takes: the steps a build ran, a step's log, a pipeline file the build refuses with the line it
 * refuses it at, one that describes the build, a build of an unchanged commit that reuses what it
 * can, and a build run again from one of its steps. Stopping a build is not here: without a
 * compiler every step ends before a click could land on it.
 */
test('a build shows its steps and their logs, a pipeline file describes it or is refused, and it is run again from a step', async ({ page }, testInfo) => {
  const directory = testInfo.outputPath('repository');
  const card = await linkToNewCave(page, inventedRepository(directory));
  const projectId = (await card.locator('[data-testid^="pipeline-build-"]').first().getAttribute('data-testid'))!.replace('pipeline-build-', '');
  const buildNow = async () => card.getByRole('button', { name: 'Build now' }).click();
  await card.getByRole('button', { name: /expand row/i }).first().click();

  // 1. Fetched and stored, and said to be archived rather than compiled.
  const first = await buildAndWait(card, [], 'Built', buildNow);
  const firstSteps = await openRun(card, first);
  await expect(firstSteps.getByTestId(`pipeline-step-status-${first}-fetch`)).toContainText('Built');
  await expect(firstSteps.getByTestId(`pipeline-step-status-${first}-ingest`)).toContainText('Built');
  await expect(card.getByTestId(`pipeline-run-warning-${first}`)).toContainText('Archived, not compiled');

  // 2. The fetch's log says which commit it read.
  await firstSteps.getByTestId(`pipeline-log-${first}-fetch`).click();
  const drawer = page.getByTestId('pipeline-log-drawer');
  await expect(drawer.getByTestId('pipeline-log-text')).toContainText('Commit ', { timeout: 15_000 });
  await page.keyboard.press('Escape');
  await expect(drawer).toBeHidden();

  // 3. A pipeline file that gives a key twice fails the build, at the line that does.
  commitFile(directory, 'silexgis.pipeline.yaml', 'version: 1\nkind: therion-project\nversion: 1\n');
  const refused = await buildAndWait(card, [first], 'Failed', buildNow);
  const refusedDetail = await openRun(card, refused);
  const problems = refusedDetail.getByTestId(`pipeline-run-problems-${refused}`);
  await expect(problems).toContainText('3:1');
  await expect(problems).toContainText('gives the same key twice');

  // 4. A file that is right describes the build, and the repository's row says so.
  commitFile(directory, 'silexgis.pipeline.yaml', 'version: 1\nkind: therion-project\ninputs: { thconfig: thconfig }\n');
  const described = await buildAndWait(card, [first, refused], 'Built', buildNow);
  await expect(card.getByTestId(`pipeline-from-file-${projectId}`)).toContainText('silexgis.pipeline.yaml');

  // 5. The same commit built again takes the earlier import instead of making it again.
  const again = await buildAndWait(card, [first, refused, described], 'Built', buildNow);
  const againDetail = await openRun(card, again);
  await expect(againDetail.getByTestId(`pipeline-step-status-${again}-ingest`)).toContainText('Reused');

  // 6. Run again from the import: a new build, whose import is run rather than reused.
  const retried = await buildAndWait(card, [first, refused, described, again], 'Built', async () => {
    await againDetail.getByTestId(`pipeline-retry-from-${again}-ingest`).click();
  });
  await expect(card.locator(`tr[data-row-key="${retried}"]`)).toContainText('Run again');
  const retriedDetail = await openRun(card, retried);
  await expect(retriedDetail.getByTestId(`pipeline-step-status-${retried}-fetch`)).toContainText('Built');
  await expect(retriedDetail.getByTestId(`pipeline-step-status-${retried}-ingest`)).toHaveText('Built');
});

/**
 * An ended build lists the files its steps kept, and the commit's archive — the one file a build on
 * an installation without a compiler keeps — is saved from its button. The button fetches the file
 * with the account's token and hands it to the browser, so what is checked is the browser's own
 * download: a file of the archive's name that is not empty.
 */
test("an ended build lists its files and the commit's archive is downloaded from its button", async ({ page }, testInfo) => {
  const card = await linkToNewCave(page, inventedRepository(testInfo.outputPath('repository')));
  await card.getByRole('button', { name: /expand row/i }).first().click();
  const built = await buildAndWait(card, [], 'Built', async () => card.getByRole('button', { name: 'Build now' }).click());
  const detail = await openRun(card, built);

  const files = detail.getByTestId(`pipeline-run-files-${built}`);
  await expect(files).toBeVisible();
  const archive = files.getByRole('button', { name: /source\.tar/ });
  await expect(archive).toContainText('snapshot of the commit');
  // Never a link the browser could follow by itself: it would carry no token.
  await expect(files.locator('a[href*="/api/"]')).toHaveCount(0);

  const [download] = await Promise.all([page.waitForEvent('download'), archive.click()]);
  expect(download.suggestedFilename()).toBe('source.tar');
  const saved = await download.path();
  expect(statSync(saved).size).toBeGreaterThan(0);

  // An ended build is kept with a note, and the list of kept builds names it.
  await test.step('the build is kept and listed among the kept builds', async () => {
    await card.getByTestId(`pipeline-keep-${built}`).click();
    const keeping = page.getByRole('dialog', { name: 'Keep this build' });
    await keeping.getByTestId('pipeline-keep-note').fill('Invented reason to keep it');
    await keeping.getByRole('button', { name: 'Keep' }).click();
    await expect(keeping).toBeHidden();
    await expect(card.getByTestId(`pipeline-run-kept-${built}`)).toBeVisible();
    await expect(card.getByTestId(`pipeline-run-kept-note-${built}`)).toContainText('Invented reason to keep it');
    await expect(card.locator('[data-testid^="pipeline-store-"]').first()).toContainText('1 of 10 kept');

    await card.locator('[data-testid^="pipeline-kept-only-"]').check();
    const runs = card.locator('[data-testid^="pipeline-runs-"]');
    await expect(runs.locator(`tr[data-row-key="${built}"]`)).toBeVisible();
    await expect(runs.getByText('No build of this repository is kept.')).toHaveCount(0);
  });
});
