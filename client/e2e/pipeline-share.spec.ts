// SPDX-License-Identifier: AGPL-3.0-or-later
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { expect } from '@playwright/test';
import { asPerson } from './arrange.ts';
import { ownContext, test } from './consoleGuard.ts';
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

    // The real route: a token no share has.
    await anonymous.goto('/p/builds/no-such-share-token-of-forty-three-characters');
    await expect(anonymous.getByTestId('public-build-share-unavailable')).toBeVisible({ timeout: 30_000 });
    await expect(anonymous.getByTestId('public-build-share-unavailable')).toContainText('This address does not lead anywhere.');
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
 * invented.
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
    confirmedCaves: [caveName],
    items: [
      { slug: 'main-plan', label: null, targetId: 'main', outputId: 'plan', state: 'resolves', fileName: 'plan.pdf', sizeBytes: 2048, releaseNumber: 1 },
    ],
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
            ? { ...project, shares: { live: made ? 1 : 0, waiting: made ? 1 : 0 }, can: { ...project.can, share: true, manageShares: true } }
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
  await makeDialog.getByRole('checkbox', { name: /main \/ plan/ }).check();
  await expect(makeDialog.getByTestId('make-share-save')).toBeDisabled();
  await makeDialog.getByTestId('make-share-understood').getByRole('checkbox').check();
  await makeDialog.getByTestId('make-share-checked').getByRole('checkbox').check();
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
  });
  await expect(panel.getByTestId(`pipeline-share-state-${SHARE_ID}`)).toHaveText('Waiting for a full administrator');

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
  await admin.getByTestId(`public-share-open-${SHARE_ID}`).click();
  await page.getByRole('dialog').getByRole('button', { name: 'Open to the public' }).click();
  await expect.poll(() => opened).toBe(1);
  await expect(admin.getByTestId(`public-share-state-${SHARE_ID}`)).toHaveText('Open');
  await expect(admin.getByTestId(`public-share-waiting-${SHARE_ID}`)).toHaveCount(0);
});
