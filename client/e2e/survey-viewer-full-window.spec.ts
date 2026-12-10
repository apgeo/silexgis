// SPDX-License-Identifier: AGPL-3.0-or-later
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, type BrowserContext, type Locator, type Page } from '@playwright/test';
import { asPerson, tryAsPerson } from './arrange.ts';
import { openModel } from './caveviewLabelSizeFlow.ts';
import { ownContext, test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';
import {
  cameraAfterReset,
  lastRecorded,
  poseDifference,
  recordLochViewers,
  samePose,
  settledCamera,
} from './lochviewerControllers.ts';
import { seedUpload, type SeededUpload } from './surveyUploads.ts';
import {
  caveViewShown,
  caveWithModel,
  followLinkToStation,
  secondViewerShown,
  stationsOf,
  switchTo,
  UPLOAD_MODEL_ARTEFACT,
} from './surveyViewerFlow.ts';
import { pane } from './workspaceFlow.ts';

/**
 * The second viewer's whole interface — its panels and toolbars — in a window of its own, opened
 * from the places that show the survey with the viewer's small strip (the model window, an upload's
 * results) or with the 3D view alone (the pane beside the map, the pop-out window).
 *
 * What only a browser can show: that the strip's control, or the place's own button, opens a real
 * window inside the press; that the window draws the full interface and continues at the same view
 * with the same station marked, handed over without the address; that a reloaded window opens at
 * the model's own view; that nothing offers the window under CaveView; that a public link's page
 * offers it too, as a page of that link a visitor without an account opens; and that the signed-in
 * window's address refuses a visitor who is not signed in. The model is upstream
 * CaveView's demonstration survey.
 */

const madeCaves: string[] = [];

test.afterEach(async ({ page }) => {
  await page.unrouteAll({ behavior: 'ignoreErrors' });
  for (const caveId of madeCaves.splice(0)) {
    await tryAsPerson(page, 'DELETE', `/api/v1/caves/${caveId}`);
  }
});

/** The strip's control for the whole interface, inside the viewer's shadow root. */
const stripControl = (scope: Locator) =>
  scope.getByTestId('second-viewer-library').getByRole('button', { name: 'Open the full viewer', exact: true });

/** Waits until the window has drawn the full interface, continued or not as `resumed` says. */
async function fullWindowShown(full: Page, resumed: 'true' | 'false') {
  const window = full.getByTestId('survey-viewer-window');
  await expect(window).toHaveAttribute('data-status', /loaded|failed|cannotShow/, { timeout: 240_000 });
  expect(await window.getAttribute('data-error-code'), 'the window\'s viewer failed').toBeNull();
  await expect(window).toHaveAttribute('data-status', 'loaded');
  await expect(window).toHaveAttribute('data-resumed', resumed);
  const library = full.getByTestId('second-viewer-library');
  // The full interface: its top bar and its side panel, not the strip of the places.
  await expect(library.locator('.topbar'), 'the window shows no top bar of the full interface').toBeVisible({ timeout: 60_000 });
  await expect(library.locator('.navigation-sidebar'), 'the window shows no side panel of the full interface').toBeVisible();
  await expect(library.locator('.lv-strip')).toHaveCount(0);
  // The window fills its page.
  const box = await library.boundingBox();
  const viewport = full.viewportSize()!;
  expect(box!.width, 'the viewer does not fill the window\'s width').toBeGreaterThan(viewport.width * 0.95);
  expect(box!.height, 'the viewer does not fill the window\'s height').toBeGreaterThan(viewport.height * 0.9);
}

/** The window continued where the place was: the same view within the library's promise, and the same station marked. */
async function continuedFrom(full: Page, place: { camera: Parameters<typeof samePose>[0]; mark: string }) {
  const resumed = await settledCamera(full);
  expect(resumed, 'the window\'s viewer answers no camera').not.toBeNull();
  expect(samePose(resumed!, place.camera), `the window is not at the place's view: ${poseDifference(resumed!, place.camera)}`).toBe(true);
  const recorded = await lastRecorded(full);
  expect(recorded?.marks, 'the window did not mark the station the place had marked').toContainEqual({ ref: place.mark, ok: true });
  return resumed!;
}

/** The address names the survey and nothing else: no view, no station. */
function addressNamesOnly(full: Page, expected: string) {
  const url = new URL(full.url());
  expect(url.pathname).toBe(expected);
  expect(url.search).toBe('');
  expect(url.hash).toBe('');
}

test('the model window\'s strip opens the full viewer in a window at the same view and station; reloaded, the window opens at the model\'s own view', async ({
  page,
  context,
}) => {
  test.setTimeout(900_000);
  await recordLochViewers(context);
  await login(page);
  const { caveId, modelId } = await caveWithModel(page, madeCaves);
  const station = (await stationsOf(page, modelId)).find((name) => name.length > 0)!;
  const cave = await asPerson<{ name: string }>(page, 'GET', `/api/v1/caves/${caveId}`);

  await openModel(page, caveId);
  const dialog = page.getByRole('dialog');
  // Under CaveView there is no other interface to open.
  await expect(dialog.getByRole('button', { name: 'Open the full viewer' })).toHaveCount(0);
  await expect(dialog.getByTestId('survey-viewer-full-view')).toHaveCount(0);
  await switchTo(dialog, 'LochViewer');
  await secondViewerShown(page, dialog);

  // A station the place marks: a link to it followed, as from another window.
  await followLinkToStation(page, modelId, station);
  const atPress = await settledCamera(page);
  expect(atPress).not.toBeNull();
  await expect(stripControl(dialog)).toBeVisible({ timeout: 30_000 });
  await test.info().attach('model window, LochViewer, before the press', { body: await dialog.screenshot(), contentType: 'image/png' });

  const [full] = await Promise.all([context.waitForEvent('page'), stripControl(dialog).click()]);
  // What the strip handed over is where the place was, and its station.
  const handed = (await lastRecorded(page))?.fullInterface as { camera: Parameters<typeof samePose>[0]; mark: string | null } | null;
  expect(handed?.mark, 'the press handed over no marked station').toBe(station);
  expect(samePose(handed!.camera, atPress!), 'the press handed over another view than the one shown').toBe(true);

  await fullWindowShown(full, 'true');
  addressNamesOnly(full, `/survey-viewer/model/${modelId}`);
  await expect(full).toHaveTitle(new RegExp(`${cave.name} — `));
  const resumed = await continuedFrom(full, { camera: handed!.camera, mark: station });
  await test.info().attach('full window from the model window', { body: await full.screenshot(), contentType: 'image/png' });

  // ---- Reloaded: nothing is handed over again, and the model opens at its own view ----
  await full.reload();
  await fullWindowShown(full, 'false');
  const bare = await settledCamera(full);
  expect((await lastRecorded(full))?.marks, 'a reloaded window marked a station').toEqual([]);
  expect(samePose(bare!, resumed), 'a reloaded window is still at the handed-over view').toBe(false);
  const own = await cameraAfterReset(full);
  expect(samePose(bare!, own!), `a reloaded window is not at the model's own view: ${poseDifference(bare!, own!)}`).toBe(true);
  await full.close();
});

test('the pane beside the map opens the full viewer from its own button, at the same view and station, and offers none under CaveView', async ({
  page,
  context,
}) => {
  test.setTimeout(900_000);
  await recordLochViewers(context);
  await login(page);
  const { modelId } = await caveWithModel(page, madeCaves);
  const station = (await stationsOf(page, modelId)).find((name) => name.length > 0)!;

  await gotoRoute(page, `/map?model=${modelId}`);
  const surveyPane = pane(page, 'caveview');
  await caveViewShown(surveyPane);
  const button = surveyPane.getByTestId('survey-viewer-full-view');
  await expect(button).toHaveCount(0);

  await switchTo(surveyPane, 'LochViewer');
  await secondViewerShown(page, surveyPane);
  await expect(button).toBeVisible({ timeout: 30_000 });
  await followLinkToStation(page, modelId, station);
  const atPress = await settledCamera(page);
  await test.info().attach('pane, LochViewer, before the press', { body: await surveyPane.screenshot(), contentType: 'image/png' });

  const [full] = await Promise.all([context.waitForEvent('page'), button.click()]);
  await fullWindowShown(full, 'true');
  addressNamesOnly(full, `/survey-viewer/model/${modelId}`);
  await continuedFrom(full, { camera: atPress!, mark: station });
  await test.info().attach('full window from the pane', { body: await full.screenshot(), contentType: 'image/png' });
  await full.close();

  // Back under CaveView, the button goes with the viewer that had something to open.
  await switchTo(surveyPane, 'CaveView');
  await caveViewShown(surveyPane);
  await expect(button).toHaveCount(0);
});

test('the pop-out window offers the full viewer beside its switch under the second viewer only', async ({ page, context }) => {
  test.setTimeout(600_000);
  await login(page);
  const { modelId } = await caveWithModel(page, madeCaves);
  const window3d = await context.newPage();
  await window3d.goto(`/panel/viewer3d?model=${modelId}`);
  const body = window3d.locator('body');
  await caveViewShown(body);
  const button = body.getByTestId('survey-viewer-full-view');
  await expect(button).toHaveCount(0);
  await switchTo(body, 'LochViewer');
  await secondViewerShown(window3d, body);
  await expect(button).toBeVisible({ timeout: 30_000 });
  await window3d.close();
});

/** The model laid over an upload's answer for every page of the context, the full viewer's window included. */
async function withUploadModelEverywhere(context: BrowserContext, upload: SeededUpload) {
  const fixture = path.join(path.dirname(fileURLToPath(import.meta.url)), 'fixtures', 'P8_Master.3d');
  await context.route(`**/api/v1/survey-uploads/${upload.id}`, async (route) => {
    const response = await route.fetch();
    const body = await response.json();
    body.artefacts = [...body.artefacts, UPLOAD_MODEL_ARTEFACT];
    await route.fulfill({ response, json: body });
  });
  await context.route(`**${new URL(UPLOAD_MODEL_ARTEFACT.contentUrl, 'http://localhost').pathname}*`, (route) =>
    route.fulfill({ status: 200, contentType: 'application/octet-stream', body: fs.readFileSync(fixture) }),
  );
}

/** The public link's answer carries the demonstration model, for every page of the visitor's context. */
async function withPublicUploadModelEverywhere(context: BrowserContext, token: string) {
  const fixture = path.join(path.dirname(fileURLToPath(import.meta.url)), 'fixtures', 'P8_Master.3d');
  await context.route(`**/api/v1/public/survey-uploads/${token}`, async (route) => {
    const response = await route.fetch();
    const body = await response.json();
    body.artefacts = [...body.artefacts, UPLOAD_MODEL_ARTEFACT];
    await route.fulfill({ response, json: body });
  });
  await context.route(`**${new URL(UPLOAD_MODEL_ARTEFACT.contentUrl, 'http://localhost').pathname}*`, (route) =>
    route.fulfill({ status: 200, contentType: 'application/octet-stream', body: fs.readFileSync(fixture) }),
  );
}

test('an upload\'s results offer the full viewer to a signed-in reader, and on the public link\'s page as a page of the link', async ({
  browser,
  page,
  context,
}) => {
  test.setTimeout(900_000);
  await login(page);
  const upload = await seedUpload(page, `E2E full viewer ${Date.now()}`);
  expect(upload.publicLinkUrl, 'a finished upload of an unprotected cave has a public link by default').toBeTruthy();
  const linkPath = new URL(upload.publicLinkUrl!, 'http://localhost').pathname;
  const token = linkPath.split('/').pop()!;

  // ---- The public link's page: the strip carries the window, which is a page of the link ----
  const visitor = await ownContext(browser);
  try {
    await withPublicUploadModelEverywhere(visitor, token);
    const anonymous = await visitor.newPage();
    await anonymous.goto(`${linkPath}/view`);
    const viewer = anonymous.getByTestId('survey-viewer');
    await caveViewShown(viewer);
    await switchTo(viewer, 'LochViewer');
    await secondViewerShown(anonymous, viewer);
    await expect(viewer.getByTestId('second-viewer-library').locator('.lv-strip')).toBeVisible({ timeout: 30_000 });
    // The switch to the whole interface in the place itself is there too.
    await expect(viewer.getByTestId('second-viewer-whole-interface')).toBeVisible();
    await expect(stripControl(viewer)).toBeVisible({ timeout: 30_000 });
    const [full] = await Promise.all([visitor.waitForEvent('page'), stripControl(viewer).click()]);
    await fullWindowShown(full, 'true');
    addressNamesOnly(full, `${linkPath}/full`);
    await expect(full).toHaveTitle(new RegExp(`${upload.caveName} — `));
    // Never the signed-in window, and never the sign-in page.
    expect(new URL(full.url()).pathname).not.toMatch(/^\/(survey-viewer|login)/);
  } finally {
    await visitor.close();
  }

  // ---- Signed in: the strip carries it, and the window shows the upload's model ----
  await withUploadModelEverywhere(context, upload);
  await page.goto(`${upload.statusPageUrl}/view`);
  const viewer = page.getByTestId('survey-viewer');
  await caveViewShown(viewer);
  await switchTo(viewer, 'LochViewer');
  await secondViewerShown(page, viewer);
  await expect(stripControl(viewer)).toBeVisible({ timeout: 30_000 });
  const [full] = await Promise.all([context.waitForEvent('page'), stripControl(viewer).click()]);
  await fullWindowShown(full, 'true');
  addressNamesOnly(full, `/survey-viewer/upload/${upload.id}`);
  await expect(full).toHaveTitle(new RegExp(`${upload.caveName} — `));
  await full.close();
});

test('the full viewer\'s address sends a visitor who is not signed in to sign in', async ({ browser, page }) => {
  test.setTimeout(300_000);
  await login(page);
  const { modelId } = await caveWithModel(page, madeCaves);
  const visitor = await ownContext(browser);
  try {
    const anonymous = await visitor.newPage();
    await anonymous.goto(`/survey-viewer/model/${modelId}`);
    await expect(anonymous).toHaveURL(/\/login\?returnUrl=/, { timeout: 60_000 });
    await expect(anonymous.getByTestId('survey-viewer-window')).toHaveCount(0);
  } finally {
    await visitor.close();
  }
});
