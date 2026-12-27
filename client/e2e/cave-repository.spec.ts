// SPDX-License-Identifier: AGPL-3.0-or-later
import { execFileSync } from 'node:child_process';
import { mkdirSync, statSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { expect, type Locator, type Page } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { asPerson } from './arrange.ts';
import { gotoRoute, login, pickCaveType } from './helpers.ts';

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
 * A repository linked to a cave, built and published, through the whole server: the link saved, a
 * build asked for, git reading the branch, the snapshot recorded as a release of the link, and the
 * release published into a version of a survey of the cave. A build alone writes nothing to the
 * cave; publishing is what does. The publication is asked for through the API, as the card's own
 * publish dialog asks (the dialog itself is driven in the publishing spec), so what is proven here
 * is the server's path end to end and the cave page showing its outcome. The installation the suite runs against has no Therion compiler, so the
 * build is archived and says it was not compiled — which is the path a club without a compiler
 * takes, and the one a unit test with a hand-written answer cannot show.
 */
test('a linked repository is built into a release, and publishing it makes a version of a survey of the cave', async ({ page }, testInfo) => {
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
  await chooseArchiveTemplate(page);
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();
  await expect(card.getByText('Invented repository')).toBeVisible();
  const projectId = (await card.locator('[data-testid^="pipeline-build-"]').first().getAttribute('data-testid'))!.replace('pipeline-build-', '');

  await card.getByRole('button', { name: 'Build now' }).click();
  await card.getByRole('button', { name: /expand row/i }).click();
  const runs = card.locator('[data-testid^="pipeline-runs-"]');
  // The build's own status: the same word is the label of each step that succeeded, which the first
  // step to end would satisfy while the build still runs.
  await expect(runs.locator('[data-testid^="pipeline-run-status-"]').first()).toHaveText('Built', { timeout: 90_000 });
  await expect(runs.getByText('By hand')).toBeVisible();

  // Built, and nothing of it in the cave yet: a build only records a release.
  await expect(page.getByTestId('cave-surveys')).toHaveCount(0);

  // Publishing is given on the link by a rule carrying Share, never by owning the link or
  // administering the installation, so the administrator who made it gives it to themselves first.
  const project = `/api/v1/pipeline-projects/${projectId}`;
  const me = await asPerson<{ id: string }>(page, 'GET', '/api/v1/me');
  await asPerson(page, 'PUT', `/api/v1/objects/pipelineProject/${projectId}/access`, {
    entries: [{ subjectKind: 'user', subjectId: me.id, effect: 'allow', actions: 'read, share', scopeKind: 'object' }],
  });

  // A build that ended as built has committed its release already.
  expect((await asPerson<{ items: unknown[] }>(page, 'GET', `${project}/releases`)).items).toHaveLength(1);

  // Published: the powers the preview asks are agreed to, each once, and the job applies it.
  const preview = await asPerson<{ refusal: string | null; powersAsked: { name: string }[] }>(page, 'GET', `${project}/releases/1/publish-preview`);
  expect(preview.refusal).toBeNull();
  const publication = await asPerson<{ number: number }>(page, 'POST', `${project}/publications`, {
    release: 1,
    acknowledge: [...new Set(preview.powersAsked.map((power) => power.name))],
  });
  await expect
    .poll(async () => (await asPerson<{ status: string }>(page, 'GET', `${project}/publications/${publication.number}`)).status, {
      timeout: 60_000,
    })
    .toBe('applied');

  // The version the publication made joins the cave's surveys, from Therion, and holds the snapshot;
  // the card says what is published.
  await page.reload();
  await expect(card.getByTestId(`pipeline-live-${projectId}`)).toContainText('Published: release 1', { timeout: 15_000 });
  const surveys = page.getByTestId('cave-surveys');
  await expect(surveys).toBeVisible({ timeout: 30_000 });
  await expect(surveys.getByText('Therion')).toBeVisible();
  await surveys.getByRole('button', { name: /expand row/i }).first().click();
  await surveys.getByRole('link', { name: 'Status page' }).first().click();
  await expect(page).toHaveURL(/\/caves\/[^/]+\/surveys\/[^/]+\/uploads\/[^/]+$/);
  await expect(page.getByRole('cell', { name: 'repository.tar', exact: true })).toBeVisible({ timeout: 15_000 });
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

  // 1. Fetched and recorded as a release, and said to be archived rather than compiled.
  const first = await buildAndWait(card, [], 'Built', buildNow);
  const firstSteps = await openRun(card, first);
  await expect(firstSteps.getByTestId(`pipeline-step-status-${first}-fetch`)).toContainText('Built');
  await expect(firstSteps.getByTestId(`pipeline-step-status-${first}-release`)).toContainText('Built');
  await expect(card.getByTestId(`pipeline-run-warning-${first}`)).toContainText('Archived, not compiled');

  // The opened build keeps to the card, however wide the table of builds is: its steps' columns are
  // reached by scrolling the steps, not by scrolling every table around them. The window is narrow
  // enough for the table of builds to be wider than the card, or this proves nothing.
  const viewport = page.viewportSize()!;
  await page.setViewportSize({ width: 1000, height: viewport.height });
  const cardWidth = async () => (await card.boundingBox())!.width;
  const runs = card.getByTestId(`pipeline-runs-${projectId}`).locator('table').first();
  await expect.poll(async () => (await runs.evaluate((table) => table.scrollWidth)) - (await cardWidth())).toBeGreaterThan(50);
  await expect.poll(async () => (await firstSteps.boundingBox())!.width - (await cardWidth())).toBeLessThanOrEqual(0);
  await page.setViewportSize(viewport);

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

  // 5. The same commit built again takes the earlier release's record instead of making it again.
  const again = await buildAndWait(card, [first, refused, described], 'Built', buildNow);
  const againDetail = await openRun(card, again);
  await expect(againDetail.getByTestId(`pipeline-step-status-${again}-release`)).toContainText('Reused');

  // 6. Run again from the release: a new build, whose release step is run rather than reused.
  const retried = await buildAndWait(card, [first, refused, described, again], 'Built', async () => {
    await againDetail.getByTestId(`pipeline-retry-from-${again}-release`).click();
  });
  await expect(card.locator(`tr[data-row-key="${retried}"]`)).toContainText('Run again');
  const retriedDetail = await openRun(card, retried);
  await expect(retriedDetail.getByTestId(`pipeline-step-status-${retried}-fetch`)).toContainText('Built');
  await expect(retriedDetail.getByTestId(`pipeline-step-status-${retried}-release`)).toHaveText('Built');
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

/**
 * A repository whose definition builds two targets feeds a second cave once its second target is
 * bound there: bound through the card's dialog on the first cave's page, the repository is then
 * listed on the second cave's page too, naming the cave it hangs from. The caves and the link are
 * made through the API, as the card's link dialog would make them (that dialog is driven above);
 * nothing is built, because the targets a link's stored settings name are listed before any build.
 */
test("binding a repository's second target to a second cave lists the repository on that cave's page", async ({ page }, testInfo) => {
  test.setTimeout(120_000);
  await login(page);
  const caveTypes = await asPerson<{ id: number }[]>(page, 'GET', '/api/v1/cave-types');
  const stamp = Date.now();
  const newCave = (name: string) =>
    asPerson<{ id: string }>(page, 'POST', '/api/v1/caves', {
      name,
      caveTypeId: caveTypes[0].id,
      visibility: 'authenticated',
      locationProtected: false,
      explorationStatus: 'unknown',
      isShowCave: false,
    });
  const firstName = `E2E Bound First ${stamp}`;
  const secondName = `E2E Bound Second ${stamp}`;
  const first = await newCave(firstName);
  const second = await newCave(secondName);
  const link = await asPerson<{ id: string }>(page, 'POST', `/api/v1/caves/${first.id}/pipeline-projects`, {
    name: 'Invented repository of two targets',
    repositoryUrl: inventedRepository(testInfo.outputPath('repository')),
    branch: 'main',
    clearToken: false,
    watching: false,
    definition: {
      version: 1,
      kind: 'therion-project',
      targets: [
        { id: 'main', thconfig: 'thconfig', outputs: ['lox'] },
        { id: 'annex', thconfig: 'thconfig', outputs: ['plan-pdf'] },
      ],
    },
  });

  await gotoRoute(page, `/caves/${first.id}`);
  const card = page.getByTestId('cave-repositories');
  await expect(card).toBeVisible({ timeout: 30_000 });
  await card.getByRole('button', { name: /expand row/i }).first().click();
  const targets = card.getByTestId(`pipeline-targets-${link.id}`);
  await expect(targets.getByTestId('target-cave-main')).toContainText(firstName, { timeout: 15_000 });
  await expect(targets.getByTestId('target-cave-annex')).toContainText(firstName);

  await targets.getByTestId('target-cave-annex').getByTestId('target-cave-bind-open').click();
  const dialog = page.getByTestId('target-cave-dialog');
  await expect(dialog.getByTestId('target-cave-warning')).toBeVisible();
  await dialog.getByTestId('target-cave-select').click();
  await page.getByTestId('target-cave-select-input').fill(secondName);
  const row = page.getByTestId('target-cave-select-row').filter({ hasText: secondName });
  await expect(row).toBeVisible({ timeout: 30_000 });
  await row.click();
  await expect(dialog.getByTestId('target-cave-picked')).toHaveText(secondName);
  await dialog.getByRole('button', { name: 'Bind' }).click();
  await expect(dialog).toBeHidden();

  const annex = targets.getByTestId('target-cave-annex');
  await expect(annex).toContainText(secondName);
  await expect(annex.getByTestId('target-cave-bound')).toBeVisible();
  await expect(targets.getByTestId('target-cave-main')).toContainText(firstName);

  // On the second cave's page the repository is listed too, saying which cave it hangs from.
  await gotoRoute(page, `/caves/${second.id}`);
  const there = page.getByTestId('cave-repositories');
  await expect(there).toBeVisible({ timeout: 30_000 });
  await expect(there.getByText('Invented repository of two targets')).toBeVisible();
  await expect(there.getByTestId('pipeline-linked-on')).toHaveText(`Linked on ${firstName}`);
});

test("on a phone the titles of the repository card and the 3D model card stand clear of their buttons", async ({ page }) => {
  await login(page);
  await createCave(page, `E2E Narrow Card Cave ${Date.now()}`);
  for (const [title, card] of [
    ['Repositories', page.getByTestId('cave-repositories')],
    ['3D survey models', page.locator('.ant-card').filter({ has: page.getByTestId('survey-model-upload-point-cloud') })],
  ] as const) {
    const head = card.locator('.ant-card-head');
    for (const width of [390, 360]) {
      await page.setViewportSize({ width, height: 844 });
      await expect(head.getByRole('button')).toHaveCount(2, { timeout: 15_000 });
      // Measured in one go: the words, not the box they are in, which is as narrow as it is made.
      const boxes = await head.evaluate((element) => {
        const words = document.createRange();
        words.selectNodeContents(element.querySelector('.ant-card-head-title')!);
        const box = ({ left, right, top, bottom }: DOMRect) => ({ left, right, top, bottom });
        return {
          title: element.querySelector('.ant-card-head-title')!.getBoundingClientRect().width,
          words: Array.from(words.getClientRects(), box),
          buttons: Array.from(element.querySelectorAll('button'), (button) => box(button.getBoundingClientRect())),
          head: box(element.getBoundingClientRect()),
        };
      });
      const crossed = boxes.words.filter((word) =>
        boxes.buttons.some((b) => word.left < b.right && b.left < word.right && word.top < b.bottom && b.top < word.bottom));
      expect(crossed, `words of “${title}” under a button at ${width} px`).toEqual([]);
      expect(boxes.title, `the room “${title}” has at ${width} px`).toBeGreaterThan(80);
      for (const button of boxes.buttons) {
        expect(button.right).toBeLessThanOrEqual(boxes.head.right);
        expect(button.left).toBeGreaterThanOrEqual(boxes.head.left);
      }
    }
  }
});

/**
 * A cave with a survey model, on an installation that builds no repositories. The one the suite runs
 * against builds them, so the answer that says so is changed on its way to the page; the page must
 * then ask nothing else about repositories, which such an installation would refuse, each refusal an
 * error in the browser's console.
 */
test('where repositories are not built, a cave page asks nothing about them', async ({ page }) => {
  await login(page);
  const found = await asPerson<{ items: { id: string }[] }>(page, 'GET', `/api/v1/caves?search=${encodeURIComponent('Peștera Demo')}&pageSize=50`);
  let cave: string | undefined;
  let model = '';
  for (const { id } of found.items) {
    const models = await asPerson<{ name: string }[]>(page, 'GET', `/api/v1/caves/${id}/survey-models`);
    if (models.length > 0) {
      cave = id;
      model = models[0].name;
      break;
    }
  }
  expect(cave, 'the demonstration data holds no cave with a survey model').toBeTruthy();

  await page.route((url) => url.pathname === '/api/v1/pipelines/status', async (route) => {
    await route.fulfill({ json: { ...((await (await route.fetch()).json()) as object), enabled: false } });
  });
  const asked: string[] = [];
  page.on('request', (request) => {
    const { pathname } = new URL(request.url());
    if (pathname.startsWith('/api/') && pathname.includes('pipeline')) {
      asked.push(pathname);
    }
  });
  await gotoRoute(page, `/caves/${cave}`);
  await expect(page.locator('.ant-card').filter({ hasText: '3D survey models' }).getByText(model, { exact: true })).toBeVisible({ timeout: 30_000 });
  await page.waitForLoadState('networkidle');
  expect([...new Set(asked)]).toEqual(['/api/v1/pipelines/status']);
  await expect(page.getByTestId('cave-repositories')).toHaveCount(0);
});
