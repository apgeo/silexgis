// SPDX-License-Identifier: AGPL-3.0-or-later
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { expect, type Page } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { login, pickCaveType } from './helpers.ts';

async function createCave(page: Page, name: string) {
  await page.goto('/caves/new');
  await page.getByLabel('Name', { exact: true }).fill(name);
  await pickCaveType(page);
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('heading', { name })).toBeVisible({ timeout: 15_000 });
}

/** A git repository of an invented Therion project, made on this machine for the spec. */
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
