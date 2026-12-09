// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect, type Locator, type Page } from '@playwright/test';
import { tryAsPerson } from './arrange.ts';
import { openModel } from './caveviewLabelSizeFlow.ts';
import { test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';
import { poseDifference, recordLochViewers, samePose, settledCamera } from './lochviewerControllers.ts';
import {
  caveViewShown,
  caveWithModel,
  followLinkToStation,
  secondViewerShown,
  stationsOf,
  switchTo,
} from './surveyViewerFlow.ts';
import { pane } from './workspaceFlow.ts';

/**
 * The second viewer's whole interface — its panels and toolbars — shown in the place itself by the
 * switch in the corner of the model, and taken away again, on the same model at the same view.
 *
 * What only a browser can show: that the switch is pressed over the model and the library's own
 * levels follow it (its top bar and side panel come, its strip goes, and the other way back), that
 * the view the reader was at stays through both switches, and that nothing offers the switch under
 * CaveView. The model is upstream CaveView's demonstration survey.
 */

const madeCaves: string[] = [];

test.afterEach(async ({ page }) => {
  for (const caveId of madeCaves.splice(0)) {
    await tryAsPerson(page, 'DELETE', `/api/v1/caves/${caveId}`);
  }
});

const library = (scope: Locator) => scope.getByTestId('second-viewer-library');
const wholeSwitch = (scope: Locator) => scope.getByTestId('second-viewer-whole-interface');

async function wholeShown(scope: Locator) {
  await expect(library(scope).locator('.topbar'), 'no top bar of the whole interface').toBeVisible({ timeout: 60_000 });
  await expect(library(scope).locator('.lv-strip')).toHaveCount(0);
  await expect(wholeSwitch(scope)).toHaveAttribute('aria-pressed', 'true');
}

async function sameView(page: Page, before: Parameters<typeof samePose>[0], what: string) {
  const after = await settledCamera(page);
  expect(after, 'the viewer answers no camera').not.toBeNull();
  expect(samePose(after!, before), `${what}: ${poseDifference(after!, before)}`).toBe(true);
}

test('the model window switches the second viewer to its whole interface and back, at the same view', async ({ page, context }) => {
  test.setTimeout(900_000);
  await recordLochViewers(context);
  await login(page);
  const { caveId, modelId } = await caveWithModel(page, madeCaves);
  const station = (await stationsOf(page, modelId)).find((name) => name.length > 0)!;

  await openModel(page, caveId);
  const dialog = page.getByRole('dialog');
  // Under CaveView there is no other interface to switch to.
  await expect(wholeSwitch(dialog)).toHaveCount(0);
  await switchTo(dialog, 'LochViewer');
  await secondViewerShown(page, dialog);
  await expect(library(dialog).locator('.lv-strip')).toBeVisible({ timeout: 30_000 });
  await expect(wholeSwitch(dialog)).toBeVisible({ timeout: 30_000 });
  await expect(wholeSwitch(dialog)).toHaveAttribute('aria-pressed', 'false');
  await expect(wholeSwitch(dialog)).toHaveText('Full interface');

  await followLinkToStation(page, modelId, station);
  const atPress = await settledCamera(page);
  expect(atPress).not.toBeNull();

  await wholeSwitch(dialog).click();
  await wholeShown(dialog);
  await expect(library(dialog).locator('.navigation-sidebar'), 'no side panel of the whole interface').toBeVisible();
  await expect(wholeSwitch(dialog)).toHaveText('Slim view');
  await sameView(page, atPress!, 'the whole interface is not at the view the reader was at');
  await test.info().attach('model window, whole interface', { body: await dialog.screenshot(), contentType: 'image/png' });

  await wholeSwitch(dialog).click();
  await expect(library(dialog).locator('.lv-strip')).toBeVisible({ timeout: 60_000 });
  await expect(library(dialog).locator('.topbar')).toHaveCount(0);
  await expect(wholeSwitch(dialog)).toHaveAttribute('aria-pressed', 'false');
  await sameView(page, atPress!, 'back on the strip, the viewer is not at the view the reader was at');
  // The size of names stays beside it.
  await expect(dialog.getByTestId('caveview-label-scale')).toBeVisible();
  await test.info().attach('model window, back on the strip', { body: await dialog.screenshot(), contentType: 'image/png' });

  // Back under CaveView, the switch goes with the viewer that had something to show.
  await switchTo(dialog, 'CaveView');
  await caveViewShown(dialog);
  await expect(wholeSwitch(dialog)).toHaveCount(0);
});

test('the pane beside the map switches the 3D view alone to the whole interface and back', async ({ page, context }) => {
  test.setTimeout(900_000);
  await recordLochViewers(context);
  await login(page);
  const { modelId } = await caveWithModel(page, madeCaves);

  await gotoRoute(page, `/map?model=${modelId}`);
  const surveyPane = pane(page, 'caveview');
  await caveViewShown(surveyPane);
  await expect(wholeSwitch(surveyPane)).toHaveCount(0);
  await switchTo(surveyPane, 'LochViewer');
  await secondViewerShown(page, surveyPane);
  await expect(wholeSwitch(surveyPane)).toBeVisible({ timeout: 30_000 });
  // The 3D view alone: neither the strip nor the whole interface.
  await expect(library(surveyPane).locator('.lv-strip')).toHaveCount(0);
  await expect(library(surveyPane).locator('.topbar')).toHaveCount(0);
  const before = await settledCamera(page);
  expect(before).not.toBeNull();

  await wholeSwitch(surveyPane).click();
  await wholeShown(surveyPane);
  await sameView(page, before!, 'the whole interface is not at the view the reader was at');
  await test.info().attach('pane, whole interface', { body: await surveyPane.screenshot(), contentType: 'image/png' });

  await wholeSwitch(surveyPane).click();
  await expect(library(surveyPane).locator('.topbar')).toHaveCount(0, { timeout: 60_000 });
  await expect(library(surveyPane).locator('.lv-strip')).toHaveCount(0);
  await sameView(page, before!, 'back to the 3D view alone, the viewer is not at the view the reader was at');
});
