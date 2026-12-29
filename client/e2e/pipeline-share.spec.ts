// SPDX-License-Identifier: AGPL-3.0-or-later
import { execFileSync } from 'node:child_process';
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { expect, type Page } from '@playwright/test';
import { asPerson } from './arrange.ts';
import { ownContext, test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';
import { caveViewShown } from './surveyViewerFlow.ts';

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

/**
 * The page behind a public share of a repository's published files, opened by somebody who is not
 * signed in.
 *
 * The first test runs against a fulfilled answer, named here with its reason: the installation the
 * suite runs against has no Therion compiler, so no release of it holds a file that may be shared
 * publicly, and no share of it could ever open. The answer carries markup in its title and text,
 * which the page must show as the characters typed. The second drives the real route: an address
 * no share has is the page's one sentence, whatever the server's sharing switch says.
 */
test('a public share opens without signing in and shows its files, and its text as text', async ({ browser, consoleErrors }) => {
  consoleErrors.allow(
    /\/api\/v1\/public\/builds\/[^/?:\s]+(\?|:|$)/,
    'a token that names no share is answered 404, which the page turns into its own sentence',
  );
  const visitor = await ownContext(browser);
  try {
    const anonymous = await visitor.newPage();
    // Fulfilled: no release of the suite's server holds a shareable file (it has no compiler).
    await anonymous.route('**/api/v1/public/builds/stub-token', (route) =>
      route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({
          title: 'Invented share <b>bold</b>',
          text: 'Invented text <img src=x>',
          caves: ['Invented stub cave'],
          expiresAt: '2027-01-31T00:00:00Z',
          items: [
            {
              slug: 'main-plan',
              label: 'Invented plan',
              fileName: 'plan.pdf',
              sizeBytes: 2048,
              sha256: 'a'.repeat(64),
              releaseNumber: 12,
              publishedAt: '2026-12-20T10:00:00Z',
              url: 'http://127.0.0.1:1/api/v1/public/builds/stub-token/files/main-plan',
            },
          ],
          fixed: null,
          archive: null,
        }),
      }),
    );

    await anonymous.goto('/p/builds/stub-token');
    await expect(anonymous.getByTestId('public-build-share')).toBeVisible({ timeout: 30_000 });
    expect(new URL(anonymous.url()).pathname).toBe('/p/builds/stub-token');
    await expect(anonymous.getByTestId('public-build-share-title')).toHaveText('Invented share <b>bold</b>');
    await expect(anonymous.getByTestId('public-build-share-text')).toHaveText('Invented text <img src=x>');
    await expect(anonymous.locator('[data-testid="public-build-share"] b')).toHaveCount(0);
    await expect(anonymous.getByTestId('public-build-share-caves')).toContainText('Invented stub cave');
    await expect(anonymous.getByTestId('public-build-share-item-main-plan')).toContainText('Release 12');
    const download = anonymous.getByTestId('public-build-share-download-main-plan');
    await expect(download).toHaveAttribute('href', 'http://127.0.0.1:1/api/v1/public/builds/stub-token/files/main-plan');
    await expect(download).toHaveAttribute('rel', 'noopener noreferrer');
    await expect(anonymous.locator('meta[name="referrer"]')).toHaveAttribute('content', 'no-referrer');
    await expect(anonymous.getByText(/protect/i)).toHaveCount(0);
    await expect(anonymous.getByTestId('public-build-share-archive'), 'one file needs no zip').toHaveCount(0);
    await expect(anonymous.getByTestId('public-build-share-view-main-plan'), 'a plan is no model').toHaveCount(0);

    // The real route: a token no share has.
    await anonymous.goto('/p/builds/no-such-share-token-of-forty-three-characters');
    await expect(anonymous.getByTestId('public-build-share-unavailable')).toBeVisible({ timeout: 30_000 });
    await expect(anonymous.getByTestId('public-build-share-unavailable')).toContainText('This address does not lead anywhere.');
  } finally {
    await visitor.close();
  }
});

/** Upstream CaveView's own demonstration survey, which this suite uses wherever a model is drawn. */
const MODEL = path.join(path.dirname(fileURLToPath(import.meta.url)), 'fixtures', 'P8_Master.3d');

/**
 * Fulfilled, for the reason given above: a share with a plan and a model, fixed to a version a
 * newer one has followed, and the model's bytes at the share's own route.
 */
async function shareWithModel(page: Page) {
  const base = '/api/v1/public/builds/stub-token';
  const file = (slug: string, fileName: string) => ({
    slug, label: `Invented ${slug}`, fileName, sizeBytes: 2048, sha256: 'a'.repeat(64), releaseNumber: 3,
    publishedAt: '2026-12-20T10:00:00Z', url: `http://127.0.0.1:1${base}/files/${slug}`,
  });
  await page.route(`**${base}`, (route) =>
    route.fulfill({
      json: {
        title: 'Invented share', text: null, caves: ['Invented stub cave'], expiresAt: null,
        items: [file('main-plan', 'plan.pdf'), file('main-model', 'cave.3d')],
        fixed: { releaseNumber: 3, publishedAt: '2026-12-20T10:00:00Z', newerExists: true },
        archive: { url: `http://127.0.0.1:1${base}/archive`, sizeBytes: 4096 },
      },
    }),
  );
  await page.route(`**${base}/files/main-model`, (route) =>
    route.fulfill({ contentType: 'application/octet-stream', body: readFileSync(MODEL) }),
  );
  await page.goto('/p/builds/stub-token');
  await expect(page.getByTestId('public-build-share')).toBeVisible({ timeout: 30_000 });
}

test('a shared model is drawn when a visitor asks for it, from the share alone, and its controls work', async ({ browser }) => {
  test.setTimeout(240_000);
  const visitor = await ownContext(browser);
  try {
    const page = await visitor.newPage();
    const asked: string[] = [];
    const elsewhere: string[] = [];
    page.on('request', (request) => {
      const address = new URL(request.url());
      asked.push(address.pathname);
      if (/^(https?|wss?):$/.test(address.protocol) && address.origin !== new URL(page.url()).origin) {
        elsewhere.push(address.origin);
      }
    });
    const api = () => asked.filter((address) => address.startsWith('/api/'));
    const viewerCode = () => asked.filter((address) => /caveview|PublicShareModelViewer/i.test(address));
    await shareWithModel(page);

    // What the share is, beside its files: one version, and that there is a newer one, without a way to it.
    await expect(page.getByTestId('public-build-share-fixed')).toContainText('release 3');
    await expect(page.getByTestId('public-build-share-newer')).toBeVisible();
    await expect(page.getByTestId('public-build-share-fixed').getByRole('link')).toHaveCount(0);
    await expect(page.getByTestId('public-build-share-archive'))
      .toHaveAttribute('href', 'http://127.0.0.1:1/api/v1/public/builds/stub-token/archive');

    // Nothing of the viewer, and not the model, until it is asked for.
    await page.waitForLoadState('networkidle');
    expect(viewerCode()).toEqual([]);
    expect(api().filter((address) => address.includes('/files/'))).toEqual([]);

    asked.length = 0;
    elsewhere.length = 0;
    await page.getByTestId('public-build-share-view-main-model').click();
    const viewer = page.getByTestId('public-build-share-viewer-main-model');
    await caveViewShown(viewer);
    await expect(viewer.getByTestId('caveview-error')).toHaveCount(0);

    // Its own controls take a press: nothing of the page lies over them, and the viewer answers.
    const names = viewer.locator('.cv-toolbar-stationLabels');
    await expect(names).toBeVisible({ timeout: 30_000 });
    const before = await names.getAttribute('aria-pressed');
    await names.click();
    await expect(names).toHaveAttribute('aria-pressed', before === 'true' ? 'false' : 'true');
    await viewer.locator('.cv-toolbar-viewNorth').click();
    await viewer.locator('.cv-toolbar-viewPlan').click();

    await page.waitForLoadState('networkidle');
    expect(viewerCode().length, 'the check above looks for the names the viewer really has').toBeGreaterThan(0);
    expect([...new Set(api())], 'the share\'s own file, and nothing else of the installation')
      .toEqual(['/api/v1/public/builds/stub-token/files/main-model']);
    expect(elsewhere, 'nothing is asked of any other server: no map, no height, no font').toEqual([]);

    await page.getByTestId('public-build-share-view-main-model').click();
    await expect(viewer).toHaveCount(0);
  } finally {
    await visitor.close();
  }
});

test('a browser that cannot draw a shared model says so and keeps the download', async ({ browser }) => {
  const visitor = await ownContext(browser);
  try {
    const page = await visitor.newPage();
    await page.addInitScript(() => Reflect.deleteProperty(window, 'WebGL2RenderingContext'));
    const asked: string[] = [];
    page.on('request', (request) => asked.push(new URL(request.url()).pathname));
    await shareWithModel(page);

    await page.getByTestId('public-build-share-view-main-model').click();

    await expect(page.getByTestId('public-build-share-viewer-main-model'))
      .toHaveText('This browser cannot show 3D models. You can still download the file.');
    await expect(page.getByTestId('public-build-share-download-main-model')).toBeVisible();
    expect(asked.filter((address) => /caveview|PublicShareModelViewer|\/files\//i.test(address)), 'no large download for nothing').toEqual([]);
  } finally {
    await visitor.close();
  }
});

/**
 * A share made from a repository's card and opened from the full administrators' tab.
 *
 * The cave and its repository are the whole server's. The share routes are fulfilled in the browser,
 * named here with their reason: the installation the suite runs against does not share (sharing is
 * off by default) and has no Therion compiler, so no release of it holds a file that could be
 * shared. What the card and the tab send is read from the requests they made. Every name and id is
 * invented. The answers say the cave's location is protected, which adds the dialog's own step for
 * it and marks the share wherever it is listed.
 */
test('a share is made from the repository card and opened from the administrators\' tab', async ({ page }, testInfo) => {
  test.setTimeout(120_000);
  await login(page);
  const caveTypes = await asPerson<{ id: number }[]>(page, 'GET', '/api/v1/cave-types');
  const caveName = `E2E Share Cave ${Date.now()}`;
  const cave = await asPerson<{ id: string }>(page, 'POST', '/api/v1/caves', {
    name: caveName,
    caveTypeId: caveTypes[0].id,
    visibility: 'authenticated',
    locationProtected: false,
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
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();
  const projectId = (await card.locator('[data-testid^="pipeline-build-"]').first().getAttribute('data-testid'))!.replace('pipeline-build-', '');

  // The share as the server would answer it, kept as the requests change it.
  const SHARE_ID = '00000000-0000-4000-8000-0000000000a1';
  const HELD_ID = '00000000-0000-4000-8000-0000000000c1';
  let made: Record<string, unknown> | null = null;
  const sent: unknown[] = [];
  const share = (state: string) => ({
    id: SHARE_ID,
    title: 'Invented share',
    text: null,
    expiresAt: null,
    createdAt: '2026-12-20T10:00:00Z',
    createdBy: null,
    revokedAt: null,
    openedAt: state === 'open' ? '2026-12-20T11:00:00Z' : null,
    state,
    address: 'http://127.0.0.1:1/p/builds/invented-token',
    updatedAt: '2026-12-20T10:00:00Z',
    publishedSinceOpenedAt: null,
    changedSinceOpenedAt: null,
    confirmedCaves: [caveName],
    heldCaves: ['Invented older cave'],
    caveWithheld: false,
    items: [
      { slug: 'main-plan', label: null, targetId: 'main', outputId: 'plan', state: 'resolves', fileName: 'plan.pdf', sizeBytes: 2048, releaseNumber: 1, sha256: 'a'.repeat(64) },
    ],
    version: { publication: 1, releaseNumber: 1, publishedAt: '2026-12-20T09:00:00Z', newerExists: false },
    protection: {
      caves: [caveName],
      confirmedBy: { id: '00000000-0000-4000-8000-0000000000b1', name: 'Invented person' },
      confirmedAt: '2026-12-20T10:00:00Z',
      lapsedAt: null,
    },
  });

  // Fulfilled: the card's list with the shares this server would count, and the rights to share.
  await page.route(
    (url) => url.pathname === `/api/v1/caves/${cave.id}/pipeline-projects`,
    async (route) => {
      if (route.request().method() !== 'GET') {
        await route.fallback();
        return;
      }
      const answer = (await (await route.fetch()).json()) as { id: string; can: Record<string, unknown> }[];
      await route.fulfill({
        json: answer.map((project) =>
          project.id === projectId
            ? { ...project, shares: { live: made ? 1 : 0, waiting: made ? 1 : 0, fixed: made ? 1 : 0 }, can: { ...project.can, share: true, manageShares: true } }
            : project,
        ),
      });
    },
  );
  // Fulfilled: the link's shares, the dialog's choices, and making one.
  const shares = `/api/v1/pipeline-projects/${projectId}/shares`;
  await page.route(
    (url) => url.pathname.startsWith(shares),
    async (route, request) => {
      const rest = new URL(request.url()).pathname.slice(shares.length);
      if (request.method() === 'POST' && rest === '') {
        sent.push(request.postDataJSON());
        made = share('waitingForAdministrator');
        await route.fulfill({ status: 201, json: made });
        return;
      }
      if (rest === '/options') {
        await route.fulfill({
          json: {
            outputs: [{ targetId: 'main', outputId: 'plan', fileName: 'plan.pdf', latestReleaseNumber: 1 }],
            coveredCaves: [{ id: cave.id, name: caveName }],
            maxLifetimeDays: null,
            protectedCaves: [{ id: cave.id, name: caveName }],
            heldCaves: [{ id: HELD_ID, name: 'Invented older cave' }],
            versions: [{ publication: 1, releaseNumber: 1, publishedAt: '2026-12-20T09:00:00Z' }],
          },
        });
        return;
      }
      await route.fulfill({ json: { count: made ? 1 : 0, shares: made ? [made] : [], cannotShare: null } });
    },
  );

  await page.reload();
  await card.getByRole('button', { name: /expand row/i }).click();
  const panel = card.getByTestId(`pipeline-shares-${projectId}`);
  await expect(panel).toBeVisible({ timeout: 15_000 });
  await panel.getByTestId(`pipeline-share-make-${projectId}`).click();
  const makeDialog = page.getByTestId('make-share-dialog');
  await makeDialog.getByTestId('make-share-title').fill('Invented share');
  await makeDialog.getByRole('radio', { name: /one published version/i }).check();
  await makeDialog.getByTestId('make-share-version-pick').click();
  await page.locator('.ant-select-item-option', { hasText: 'Release 1' }).click();
  await makeDialog.getByRole('checkbox', { name: /main \/ plan/ }).check();
  await expect(makeDialog.getByTestId('make-share-save')).toBeDisabled();
  await makeDialog.getByTestId('make-share-understood').getByRole('checkbox').check();
  // The version was made while the repository was linked to a cave it is not linked to now.
  await expect(makeDialog.getByTestId('make-share-held')).toContainText('Invented older cave');
  await expect(makeDialog.getByTestId('make-share-checked')).toContainText('Invented older cave');
  await makeDialog.getByTestId('make-share-checked').getByRole('checkbox').check();
  // The two boxes every share needs are not enough for a cave whose location is protected.
  await expect(makeDialog.getByTestId('make-share-protected')).toContainText('A download cannot be taken back.');
  await expect(makeDialog.getByTestId('make-share-save')).toBeDisabled();
  await makeDialog.getByTestId('make-share-protected-confirm').getByRole('checkbox').check();
  await makeDialog.getByTestId('make-share-save').click();
  await expect.poll(() => sent.length).toBe(1);
  expect(sent[0]).toEqual({
    title: 'Invented share',
    text: null,
    expiresAt: null,
    items: [{ target: 'main', output: 'plan', label: null, slug: null }],
    understood: true,
    checked: true,
    coveredCaves: [cave.id],
    publication: 1,
    protectedCaves: [cave.id],
    heldCaves: [HELD_ID],
  });
  await expect(panel.getByTestId(`pipeline-share-state-${SHARE_ID}`)).toHaveText('Waiting for a full administrator');
  await expect(panel.getByTestId(`pipeline-share-protected-${SHARE_ID}`)).toContainText('Confirmed by Invented person');
  await expect(panel.getByTestId(`pipeline-share-version-${SHARE_ID}`)).toBeVisible();

  // Fulfilled: the full administrators' list, with the share waiting, and opening it.
  let opened = 0;
  await page.route(
    (url) => url.pathname.startsWith('/api/v1/admin/pipelines/shares'),
    async (route, request) => {
      if (request.method() === 'POST' && request.url().endsWith(`/${SHARE_ID}/open`)) {
        opened += 1;
        await route.fulfill({ json: { ...share('open') } });
        return;
      }
      const state = opened > 0 ? 'open' : 'waitingForAdministrator';
      await route.fulfill({
        json: {
          switchedOn: true,
          live: opened > 0 ? 1 : 0,
          waiting: opened > 0 ? 0 : 1,
          items: [
            {
              shareId: SHARE_ID,
              state,
              createdAt: '2026-12-20T10:00:00Z',
              expiresAt: null,
              projectId,
              projectName: 'Invented repository',
              caveId: cave.id,
              protectedCave: true,
              share: share(state),
            },
          ],
        },
      });
    },
  );
  await gotoRoute(page, '/admin/pipelines?tab=shares');
  const admin = page.getByTestId('public-shares-admin');
  await expect(admin).toBeVisible({ timeout: 30_000 });
  await expect(page.getByRole('tab', { name: 'Public shares', selected: true })).toBeVisible();
  await expect(admin.getByTestId(`public-share-protected-${SHARE_ID}`)).toBeVisible();
  await expect(admin.getByTestId(`public-share-waiting-${SHARE_ID}`).getByTestId(`pipeline-share-held-${SHARE_ID}`)).toContainText('Invented older cave');
  await admin.getByTestId(`public-share-open-${SHARE_ID}`).click();
  await expect(page.getByTestId('public-share-open-protected')).toContainText(caveName);
  await page.getByRole('dialog').getByRole('button', { name: 'Open to the public' }).click();
  await expect.poll(() => opened).toBe(1);
  await expect(admin.getByTestId(`public-share-state-${SHARE_ID}`)).toHaveText('Open');
  await expect(admin.getByTestId(`public-share-waiting-${SHARE_ID}`)).toHaveCount(0);
});
