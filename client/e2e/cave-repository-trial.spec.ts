// SPDX-License-Identifier: AGPL-3.0-or-later
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { randomUUID } from 'node:crypto';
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
 * A build whose map was too large for its page, offered a smaller scale on the repository's card,
 * and a trial build's scale shown as the line of the repository to change.
 *
 * The installation the suite runs against has no Therion compiler, so no build of it draws a map,
 * too large or not. The repository is linked and built through the whole server; the list of its
 * builds is then answered with the real build said to have drawn its map too large, and a trial
 * of it beside it. Starting a trial goes to the real server, which refuses it in its own words —
 * the build drew no map — and that refusal is what the card says.
 */
test('a map too large for its page is tried at a smaller scale, and a trial says which line of the repository to change', async ({
  page,
  consoleErrors,
}, testInfo) => {
  consoleErrors.allow(
    /\/api\/v1\/pipeline-runs\/[^/]+\/trial/,
    'the suite has no compiler, so the server refuses a trial of a build that drew no map, and the card says so',
  );
  const url = inventedRepository(testInfo.outputPath('repository'));
  await login(page);
  await createCave(page, `E2E Trial Cave ${Date.now()}`);

  const card = page.getByTestId('cave-repositories');
  await expect(card).toBeVisible({ timeout: 15_000 });
  await card.getByTestId('pipeline-add').click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Name', { exact: true }).fill('Invented repository');
  await dialog.getByLabel('Repository address').fill(url);
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();
  await card.getByRole('button', { name: 'Build now' }).click();
  await card.getByRole('button', { name: /expand row/i }).click();
  const runs = card.locator('[data-testid^="pipeline-runs-"]');
  await expect(runs.locator('[data-testid^="pipeline-run-status-"]').first()).toHaveText('Built', { timeout: 90_000 });

  const trialId = randomUUID();
  const tooLarge = {
    drawnAt: 500,
    pageLongestM: 6.6,
    maximalScale: null,
    proposals: [
      { scale: 1000, widthM: 3.3, heightM: 1.3 },
      { scale: 2000, widthM: 1.7, heightM: 0.7 },
      { scale: 2500, widthM: 1.3, heightM: 0.5 },
    ],
    noScaleFits: false,
  };
  // The answer extends the server's own list. Were that list empty, there would be no build to say
  // was too large: the list is passed on as it is, and the spec fails saying so, rather than the
  // page being handed a half-made build.
  let emptyAnswers = 0;
  await page.route('**/api/v1/pipeline-projects/*/runs?*', async (route) => {
    const answer = (await (await route.fetch()).json()) as Record<string, unknown>[];
    if (answer.length === 0) {
      emptyAnswers += 1;
      await route.fulfill({ json: answer });
      return;
    }
    const built = { ...answer[0], mapTooLarge: tooLarge, canTryScale: true };
    const trial = {
      ...answer[0],
      id: trialId,
      surveyUploadId: null,
      definitionSource: 'repository',
      trialScale: 2000,
      mapTooLarge: null,
      canTryScale: false,
      canUseScale: false,
      canRetry: false,
    };
    await route.fulfill({ json: [trial, built, ...answer.slice(1)] });
  });
  await page.route(`**/api/v1/pipeline-runs/${trialId}/scale-change`, (route) =>
    route.fulfill({
      json: {
        scale: 2000,
        where: 'pipeline-file',
        path: 'silexgis.pipeline.yaml',
        line: 5,
        text: 'scale: 2000',
        adds: false,
        inSettings: false,
        canEdit: true,
      },
    }),
  );
  const listed = page.waitForResponse((response) => /\/api\/v1\/pipeline-projects\/[^/]+\/runs\?/.test(response.url()));
  await page.reload();
  await card.getByRole('button', { name: /expand row/i }).click();
  await listed;
  expect(emptyAnswers, 'the server listed no build of the repository after one was built').toBe(0);

  // The build: why its map is missing, and the scales to try.
  const builtId = (await runs.locator('[data-testid^="pipeline-try-scale-"]').getAttribute('data-testid'))!.replace('pipeline-try-scale-', '');
  await expect(card.getByTestId(`pipeline-run-too-large-${builtId}`)).toContainText('too large for a page at 1:500');
  await card.getByTestId(`pipeline-try-scale-${builtId}`).click();
  const trying = page.getByRole('dialog', { name: 'Try a smaller scale' });
  await expect(trying.getByText('1:1000 — about 3.3 × 1.3 m')).toBeVisible();
  await expect(trying.getByText(/does not change the repository or the survey/)).toBeVisible();
  await trying.getByText('1:2000 — about 1.7 × 0.7 m').click();
  await trying.getByTestId('pipeline-trial-start').click();
  await expect(page.getByText('Every map of this build was drawn; there is no smaller scale to try.')).toBeVisible();
  await trying.getByRole('button', { name: 'Cancel' }).click();
  await expect(trying).toBeHidden();

  // The trial: marked with its scale, and its scale named as a line of the repository to change.
  await expect(card.getByTestId(`pipeline-run-trial-${trialId}`)).toHaveText('Trial 1:2000');
  await card.getByTestId(`pipeline-use-scale-${trialId}`).click();
  const using = page.getByRole('dialog', { name: 'Use 1:2000 from now on' });
  await expect(using.getByText('The repository sets the scale itself. Change line 5 of silexgis.pipeline.yaml to:')).toBeVisible();
  await expect(using.getByTestId('pipeline-scale-change-text')).toContainText('scale: 2000');
  await expect(using.getByTestId('pipeline-use-scale-confirm')).toHaveCount(0);
});
