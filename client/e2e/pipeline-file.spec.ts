// SPDX-License-Identifier: AGPL-3.0-or-later
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { AxeBuilder } from '@axe-core/playwright';
import { expect, type Page, type TestInfo } from '@playwright/test';
import { asPerson } from './arrange.ts';
import { test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';

/**
 * A git repository of an invented Therion project, made on this machine for the spec. Kept here
 * rather than shared with the other repository specs: a support file under the specs' folder is
 * read as shared by every spec, so sharing it would put the whole browser suite behind any change
 * to it.
 */
function inventedRepository(directory: string): string {
  mkdirSync(directory, { recursive: true });
  writeFileSync(path.join(directory, 'thconfig'), 'encoding utf-8\nsource cave.th\nexport map -proj plan -o plan.pdf\n');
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

/** A cave of its own, on its page. */
async function openCave(page: Page, what: string) {
  await login(page);
  const caveTypes = await asPerson<{ id: number }[]>(page, 'GET', '/api/v1/cave-types');
  const cave = await asPerson<{ id: string }>(page, 'POST', '/api/v1/caves', {
    name: `E2E ${what} Cave ${Date.now()}`,
    caveTypeId: caveTypes[0].id,
    visibility: 'authenticated',
    locationProtected: false,
    explorationStatus: 'unknown',
    isShowCave: false,
  });
  await gotoRoute(page, `/caves/${cave.id}`);
  const card = page.getByTestId('cave-repositories');
  await expect(card).toBeVisible({ timeout: 30_000 });
  return { cave, card };
}

/** The dialog of a new repository, its name and address filled in. */
async function newRepository(page: Page, testInfo: TestInfo) {
  await page.getByTestId('cave-repositories').getByTestId('pipeline-add').click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Name', { exact: true }).fill('Invented repository');
  await dialog.getByLabel('Repository address').fill(inventedRepository(testInfo.outputPath('repository')));
  return dialog;
}

/**
 * The pipeline file written in the code editor, by keyboard alone once it is reached: names offered
 * from the server's published schema, a mistake the server finds marked in the text and reached
 * with a key, Tab leaving the text, and the plain text box holding the same text. All of it the
 * whole server's; nothing is fulfilled.
 */
test('a pipeline file is written in the code editor with the keyboard, and in a plain box', async ({ page }, testInfo) => {
  test.setTimeout(150_000);
  const { card } = await openCave(page, 'Editor');
  const dialog = await newRepository(page, testInfo);
  await dialog.getByTestId('pipeline-definition-level').getByText('Text', { exact: true }).click();
  const editor = dialog.getByTestId('code-editor');
  await expect(editor).toBeVisible({ timeout: 30_000 });
  const text = editor.getByRole('textbox', { name: 'Pipeline file' });

  // A name the file may hold, chosen from what the schema offers.
  await text.fill('version: 1\nkind: therion-project\ntargets:\n  - id: main\n    thconfig: thconfig\n');
  await page.keyboard.press('Control+End');
  await page.keyboard.type('chec');
  await page.keyboard.press('Control+Space');
  const offered = page.getByRole('option', { name: /^checks/ });
  await expect(offered).toBeVisible();
  // The editor takes no key for a choice in the first moments a list is there.
  await page.waitForTimeout(150);
  await page.keyboard.press('Enter');
  await expect(text).toContainText('checks:');

  // A mistake is found after a pause, marked, listed with its place, and reached with F8.
  await text.fill('version: 1\nkind: therion-project\ntargets:\n  - id: main\n    thconfig: thconfig\nstagess: []\n');
  await expect(dialog.getByTestId('definition-text-problems')).toBeVisible({ timeout: 20_000 });
  await expect(editor.locator('.cm-lintRange-error')).toHaveText('stagess');
  await text.press('F8');
  await expect(page.locator('.cm-tooltip-lint')).toBeVisible();
  // Escape closes the sentence and not the dialog, which would take the text with it.
  await page.keyboard.press('Escape');
  await expect(page.locator('.cm-tooltip-lint')).toHaveCount(0);
  await expect(dialog).toBeVisible();

  // Colour contrast is left out as in the scan of every other screen: the editor takes the theme's own
  // colours, and with them those of the higher-contrast appearance.
  const scan = await new AxeBuilder({ page })
    .include('[data-testid="definition-text"]')
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'])
    .disableRules(['color-contrast'])
    .analyze();
  expect(scan.violations.flatMap((v) => v.nodes.map((n) => `${v.id} at ${n.target.join(' ')}`))).toEqual([]);

  // Tab goes on to the next field, and is not typed.
  await text.focus();
  await page.keyboard.press('Tab');
  await expect(text).not.toBeFocused();
  await expect(dialog.getByRole('checkbox', { name: 'Plain text box' })).toBeFocused();

  // The same text in a plain box, chosen with the keyboard, and corrected there.
  await page.keyboard.press('Space');
  await expect(editor).toHaveCount(0);
  const box = dialog.getByRole('textbox', { name: 'Pipeline file' });
  await expect(box).toHaveValue(/stagess: \[\]/);
  await box.fill('version: 1\nkind: therion-project\ntargets:\n  - id: main\n    thconfig: thconfig\nchecks:\n  - uses: quality.therion-log\n    with: { fail-on: { errors: 0 } }\n');
  await dialog.getByTestId('definition-check').click();
  await expect(dialog.getByTestId('definition-check-valid')).toBeVisible({ timeout: 15_000 });
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();
  await expect(card.getByText('Invented repository')).toBeVisible();
});

/**
 * A full administrator lets a repository's commands run, and a release is moved to a stage.
 *
 * The cave and its repository are the whole server's. Fulfilled in the browser, named here with the
 * reason: the installation the suite runs against offers no image for commands and has no Therion
 * compiler, so it refuses the switch and no release of it is ever made. What the screens send is
 * read from the requests they made. Every name and id is invented.
 */
test('commands are allowed after a confirmation, and a release is moved to a stage', async ({ page }, testInfo) => {
  test.setTimeout(150_000);
  const { cave, card } = await openCave(page, 'Stages');
  const dialog = await newRepository(page, testInfo);
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();
  const projectId = (await card.locator('[data-testid^="pipeline-build-"]').first().getAttribute('data-testid'))!.replace('pipeline-build-', '');

  let allowed = false;
  const commandsSent: unknown[] = [];
  const movesSent: unknown[] = [];
  await page.route('**/api/v1/pipelines/status', async (route) => {
    const answer = (await (await route.fetch()).json()) as Record<string, unknown>;
    await route.fulfill({ json: { ...answer, shellImages: ['tools'] } });
  });
  await page.route(
    (url) => url.pathname === `/api/v1/caves/${cave.id}/pipeline-projects`,
    async (route) => {
      const answer = (await (await route.fetch()).json()) as { id: string }[];
      await route.fulfill({
        json: answer.map((project) => ({ ...project, commands: { allowed, by: null, at: null, canSet: true } })),
      });
    },
  );
  await page.route(
    (url) => url.pathname === `/api/v1/pipeline-projects/${projectId}/commands`,
    async (route) => {
      commandsSent.push(route.request().postDataJSON());
      allowed = true;
      await route.fulfill({ json: { allowed, by: null, at: '2026-12-20T10:00:00Z', canSet: true } });
    },
  );
  const stages = () => {
    const moved = movesSent.length > 0;
    return [{ id: 'review', title: 'For review', inDefinition: true, releaseNumber: moved ? 1 : null, movedAt: moved ? '2026-12-20T10:00:00Z' : null, movedBy: null }];
  };
  await page.route(
    (url) => url.pathname === `/api/v1/pipeline-projects/${projectId}/releases`,
    (route) => {
      const moved = movesSent.length > 0;
      return route.fulfill({
        json: {
          page: 1,
          pageSize: 50,
          totalItems: 1,
          items: [
            {
              number: 1,
              sourceRef: 'refs/heads/main',
              commitSha: 'a'.repeat(40),
              commitTime: null,
              createdAt: '2026-12-20T09:00:00Z',
              origin: 'build',
              archiveOnly: false,
              filesAvailable: true,
              liveFor: [],
              isNewest: true,
              targets: [],
              missing: [],
              runId: null,
              checks: [
                {
                  check: 'quality.therion-log',
                  targetId: 'main',
                  outcome: 'failed',
                  reason: null,
                  holdsBack: true,
                  findings: [{ kind: 'errors', level: 'fail', found: 3, limit: 0 }],
                },
              ],
              stages: [{ id: 'review', title: 'For review', here: moved, been: moved, mayMove: !moved, refusal: null, missing: [] }],
            },
          ],
        },
      });
    },
  );
  await page.route(
    (url) => url.pathname.startsWith(`/api/v1/pipeline-projects/${projectId}/stages`),
    async (route, request) => {
      if (request.method() === 'POST') {
        movesSent.push([new URL(request.url()).pathname.split('/').at(-2), request.postDataJSON()]);
      }
      await route.fulfill({ json: stages() });
    },
  );
  await page.reload();

  await card.getByTestId(`pipeline-commands-set-${projectId}`).click();
  const commands = page.getByRole('dialog').filter({ hasText: 'Commands of' });
  await expect(commands).toContainText('Images this server offers: tools');
  await expect(commands.getByTestId('commands-save')).toBeDisabled();
  await commands.getByRole('checkbox').check();
  await commands.getByTestId('commands-save').click();
  await expect(card.getByTestId(`pipeline-commands-${projectId}`)).toHaveText('Commands allowed');
  expect(commandsSent).toEqual([{ allowed: true, confirmed: true }]);
  await expect(commands).toBeHidden();

  await card.getByTestId(`pipeline-releases-${projectId}`).click();
  const drawer = page.getByRole('dialog').filter({ hasText: 'Stages' });
  await expect(drawer.getByTestId('pipeline-stage-review')).toHaveText('For review: no release yet');
  await drawer.getByTestId('release-checks-1').click();
  await expect(page.getByTestId('build-checks')).toContainText('Errors: 3 (at most 0 allowed)');
  await drawer.getByTestId('release-stages-1').click();
  await page.getByTestId('release-move-1-review').click();
  await expect(drawer.getByTestId('pipeline-stage-review')).toHaveText('For review: release 1');
  await expect(drawer.getByTestId('release-stage-1-review')).toHaveText('On For review');
  expect(movesSent).toEqual([['review', { release: 1 }]]);
});
