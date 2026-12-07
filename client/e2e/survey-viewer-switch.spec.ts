// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect, type Locator, type Page } from '@playwright/test';
import { asPerson, tryAsPerson } from './arrange.ts';
import { openModel } from './caveviewLabelSizeFlow.ts';
import { test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';
import { apiJson, bearerToken, expectPinCount, relationId, uploadMapPng } from './rastermapApi.ts';
import {
  agreeOnNoFormat,
  caveViewShown,
  caveWithModel,
  followLinkToStation,
  pressUntil,
  secondViewerShown,
  stationsOf,
  switchTo,
} from './surveyViewerFlow.ts';
import { countGraphicsContexts, graphics, pane } from './workspaceFlow.ts';
import { FORMATS_WITH_AGREED_NAMES } from '../src/caveview/secondViewerRelease.ts';

/**
 * The switch between the two survey viewers at the places that offer both: the survey model
 * window, the pane beside the map and the pop-out window. (The page of an upload's results has a
 * spec of its own, beside the second viewer's library.)
 *
 * What only a browser can show: that a flip takes one viewer down and draws the other in its
 * place, giving its drawing context back each time; that a choice is where the next place starts;
 * that a link to a station of the model lands in either viewer, and a link to one it lacks is said
 * in either; that a station pressed in the second viewer arms a map's pin, and its station list
 * feeds the typeahead; that an entrance pressed in the second viewer of the pop-out window flies
 * the main window's map; and, for a file whose names the two viewers are not shown to agree on, that
 * the second viewer shows it and says it cannot name its stations. The model is upstream
 * CaveView's demonstration survey.
 */

const madeCaves: string[] = [];

test.afterEach(async ({ page }) => {
  for (const caveId of madeCaves.splice(0)) {
    await tryAsPerson(page, 'DELETE', `/api/v1/caves/${caveId}`);
  }
});

/** No word of the trial the second viewer was before it had a switch. */
async function noTrialWording(scope: Locator) {
  await expect(scope.getByText(/trial|de probă/i)).toHaveCount(0);
}

/** The station a reader pressed in the second viewer, from the offer to link it; null when none was offered. */
async function pressStationInSecondViewer(page: Page, dialog: Locator): Promise<string | null> {
  const offer = dialog.getByRole('alert').filter({ hasText: /^Station / });
  await pressUntil(page, dialog.getByTestId('second-viewer-library'), async () => (await offer.count()) > 0);
  if ((await offer.count()) === 0) {
    return null;
  }
  return /^Station (.+?)\s*Link this/.exec((await offer.innerText()).replace(/\n/g, ' '))?.[1]?.trim() ?? null;
}

test('the model window flips between the two viewers, one drawing at a time, and remembers the choice', async ({ page }) => {
  test.setTimeout(900_000);
  await countGraphicsContexts(page);
  await login(page);
  const { caveId } = await caveWithModel(page, madeCaves);

  // ---- CaveView first, for a reader who never chose ----
  await openModel(page, caveId);
  // The dialog itself: the locator the helper answers with is the one holding CaveView's surface.
  let dialog = page.getByRole('dialog');
  const switcher = dialog.getByTestId('survey-viewer-switch');
  await expect(switcher).toBeVisible();
  await expect(switcher.locator('.ant-segmented-item-selected')).toHaveText('CaveView');
  await caveViewShown(dialog);
  await noTrialWording(dialog);
  const base = (await graphics(page)).alive;

  // ---- Three flips: the other viewer drawn in place of the first, never both ----
  for (const [turn, viewer] of (['LochViewer', 'CaveView', 'LochViewer'] as const).entries()) {
    await switchTo(dialog, viewer);
    if (viewer === 'LochViewer') {
      await secondViewerShown(page, dialog);
      await expect(dialog.getByTestId('caveview-container')).toHaveCount(0);
    } else {
      await caveViewShown(dialog);
      await expect(dialog.getByTestId('second-viewer')).toHaveCount(0);
    }
    await expect
      .poll(async () => (await graphics(page)).alive, {
        timeout: 30_000,
        message: `flip ${turn + 1}: a drawing context more or less than one viewer's`,
      })
      .toBe(base);
    await noTrialWording(dialog);
    await test.info().attach(`model window, ${viewer}`, { body: await dialog.screenshot(), contentType: 'image/png' });
  }

  // ---- Station names agreed for the file, and nothing else to miss here: nothing said ----
  if (FORMATS_WITH_AGREED_NAMES.has('.3d')) {
    await expect(dialog.getByTestId('survey-viewer-without')).toHaveCount(0);
  } else {
    await expect(dialog.getByTestId('survey-viewer-without')).toContainText('cannot name its stations');
  }

  // ---- The choice is where the next model window starts ----
  await dialog.getByRole('button', { name: 'Close' }).first().click();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  dialog = await openSecondModelWindow(page, caveId);
  await secondViewerShown(page, dialog);
  await switchTo(dialog, 'CaveView');
  await caveViewShown(dialog);
  await dialog.getByRole('button', { name: 'Close' }).first().click();
  await openModel(page, caveId);
  await expect(page.getByRole('dialog').getByTestId('survey-viewer-switch').locator('.ant-segmented-item-selected')).toHaveText('CaveView');
});

/** Opens the cave's survey in its window again, for a window that opens in the second viewer. */
async function openSecondModelWindow(page: Page, caveId: string): Promise<Locator> {
  await gotoRoute(page, `/caves/${caveId}`);
  await page
    .locator('.ant-card', { hasText: '3D survey models' })
    .getByRole('row')
    .filter({ hasText: 'Label sizes' })
    .getByRole('button', { name: 'View in 3D' })
    .click();
  return page.getByRole('dialog');
}

test('a file whose station names the viewers are not shown to agree on is shown in the second viewer, which says so and names nothing', async ({ page }) => {
  test.skip(process.env.SILEXGIS_E2E_BUNDLE === 'production', 'the agreed formats are emptied through the development server');
  test.setTimeout(900_000);
  await agreeOnNoFormat(page);
  await login(page);
  const { caveId } = await caveWithModel(page, madeCaves);
  await openModel(page, caveId);
  const dialog = page.getByRole('dialog');
  await switchTo(dialog, 'LochViewer');
  await secondViewerShown(page, dialog);
  await expect(dialog.getByTestId('survey-viewer-without')).toContainText('cannot name its stations');
  // A press names nothing: no offer to link a part.
  await pressUntil(page, dialog.getByTestId('second-viewer-library'), async () => false, 12);
  await expect(dialog.getByRole('button', { name: /Link this/ })).toHaveCount(0);
  // Back in CaveView the line is gone: CaveView names every station.
  await switchTo(dialog, 'CaveView');
  await caveViewShown(dialog);
  await expect(dialog.getByTestId('survey-viewer-without')).toHaveCount(0);
});

test('a station is linked in either viewer and a link lands in the other', async ({ page }) => {
  test.setTimeout(900_000);
  expect(FORMATS_WITH_AGREED_NAMES.has('.3d'), 'the demonstration survey\'s format is not agreed').toBe(true);
  await login(page);
  const { caveId, modelId } = await caveWithModel(page, madeCaves);
  // An entrance is a station of the cave in both viewers' reading of a Survex file.
  const entrance = (await stationsOf(page, modelId)).find((name) => name.length > 0);
  expect(entrance, 'the survey lists no station').toBeTruthy();

  await openModel(page, caveId);
  const dialog = page.getByRole('dialog');
  await switchTo(dialog, 'LochViewer');
  await secondViewerShown(page, dialog);
  // Agreed: nothing is said to be missing.
  await expect(dialog.getByTestId('survey-viewer-without')).toHaveCount(0);

  // ---- Pressed in the second viewer: offered to be linked, by its name ----
  const pressed = await pressStationInSecondViewer(page, dialog);
  expect(pressed, 'no press on the drawing was offered as a station to link').not.toBeNull();
  await expect(dialog.getByRole('button', { name: /Link this/ })).toBeVisible();

  // ---- A link to it followed in CaveView, and one to a station from CaveView's spelling followed here ----
  await switchTo(dialog, 'CaveView');
  await caveViewShown(dialog);
  // The offer made in the other viewer is still there.
  await expect(dialog.getByRole('button', { name: /Link this/ })).toBeVisible();
  await followLinkToStation(page, modelId, pressed!);
  await page.waitForTimeout(3_000);
  await expect(dialog.getByTestId('caveview-missing-part')).toHaveCount(0);
  await followLinkToStation(page, modelId, 'no.such.station.zz9');
  await expect(dialog.getByTestId('caveview-missing-part')).toBeVisible({ timeout: 30_000 });
  await dialog.getByTestId('caveview-missing-part').getByRole('button', { name: /close/i }).click();

  await switchTo(dialog, 'LochViewer');
  await secondViewerShown(page, dialog);
  await followLinkToStation(page, modelId, pressed!);
  await page.waitForTimeout(3_000);
  await expect(dialog.getByTestId('caveview-missing-part')).toHaveCount(0);
  await followLinkToStation(page, modelId, entrance!);
  await page.waitForTimeout(3_000);
  await expect(dialog.getByTestId('caveview-missing-part')).toHaveCount(0);
  await followLinkToStation(page, modelId, 'no.such.station.zz9');
  await expect(dialog.getByTestId('caveview-missing-part')).toBeVisible({ timeout: 30_000 });
  await test.info().attach('model window, LochViewer, a station pressed', { body: await dialog.screenshot(), contentType: 'image/png' });
});

/**
 * Takes the station squares off through the second viewer's own strip, as a reader would: its
 * "Stations" control stands on the strip, or, on a narrow strip, in its "Layers" menu.
 */
async function hideStationSquares(page: Page, scope: Locator) {
  const strip = scope.getByTestId('second-viewer-library').locator('.lv-strip');
  await expect(strip).toBeVisible({ timeout: 30_000 });
  const onStrip = strip.getByRole('button', { name: 'Stations', exact: true });
  const layers = strip.getByRole('button', { name: 'Layers', exact: true });
  const inMenu = (await onStrip.count()) === 0;
  if (inMenu) {
    await layers.click();
  }
  const control = inMenu
    ? scope.getByTestId('second-viewer-library').locator('.lv-strip-menu').getByRole('menuitemcheckbox', { name: 'Stations', exact: true })
    : onStrip;
  const shown = async () => ((await control.getAttribute('aria-pressed')) ?? (await control.getAttribute('aria-checked'))) === 'true';
  if (await shown()) {
    await control.click();
  }
  await expect.poll(shown, { message: 'the strip still shows the station squares' }).toBe(false);
  if (inMenu && (await control.isVisible())) {
    await layers.click();
  }
  // The squares gone from the drawing before any press is aimed at it.
  await page.waitForTimeout(1_000);
}

test('in the second viewer a station pressed with its squares hidden is still offered to be linked', async ({ page }) => {
  test.setTimeout(900_000);
  await login(page);
  const { caveId } = await caveWithModel(page, madeCaves);
  await openModel(page, caveId);
  const dialog = page.getByRole('dialog');
  await switchTo(dialog, 'LochViewer');
  await secondViewerShown(page, dialog);

  await hideStationSquares(page, dialog);
  const pressed = await pressStationInSecondViewer(page, dialog);
  expect(pressed, 'no press on the drawing with the station squares hidden was offered as a station to link').not.toBeNull();
  await expect(dialog.getByRole('button', { name: /Link this/ })).toBeVisible();
  await test.info().attach('model window, LochViewer, squares hidden, a station pressed', { body: await dialog.screenshot(), contentType: 'image/png' });
});

/** A map sheet of this run's own declared as a plan of the model, as the declare dialog would write it. */
async function declaredMap(page: Page, modelId: string): Promise<{ name: string; documentId: string; token: string }> {
  const name = `E2E viewer switch sheet ${Date.now()}`;
  const token = await bearerToken(page);
  const mapFile = await uploadMapPng(page, token, `${name}.png`);
  const relationTypes = (await apiJson(page, token, 'GET', '/api/v1/reslinks/relation-types')) as { id: number; code: string }[];
  const member = (targetType: string, targetId: string, sortOrder: number) => ({
    targetType, targetId, isMain: sortOrder === 0, sortOrder, note: null, anchorKind: 'whole', anchor: null, anchorFileId: null,
  });
  await apiJson(page, token, 'POST', '/api/v1/reslinks', {
    relationTypeId: relationId(relationTypes, 'map-plan-of'),
    description: null,
    members: [member('document', mapFile.documentId, 0), member('surveyModel', modelId, 1)],
  });
  return { name, documentId: mapFile.documentId, token };
}

test('in the second viewer a pressed station arms a map\'s pin, and the typeahead lists the second viewer\'s stations', async ({ page }) => {
  test.setTimeout(900_000);
  await login(page);
  const { caveId, modelId } = await caveWithModel(page, madeCaves);
  const map = await declaredMap(page, modelId);

  await openModel(page, caveId);
  const dialog = page.getByRole('dialog');
  await switchTo(dialog, 'LochViewer');
  await secondViewerShown(page, dialog);
  const mapTab = dialog.getByRole('tab', { name: new RegExp(map.name) });
  const modelTab = dialog.getByRole('tab', { name: 'Survey model' });
  const armed = page.getByTestId('rastermap-armed');

  // ---- Define points on the map: the typeahead offers the stations the second viewer listed ----
  await mapTab.click();
  const sheet = dialog.getByTestId('rastermap-map');
  await expect(sheet.locator('canvas').first()).toBeAttached({ timeout: 30_000 });
  await dialog.getByTestId('rastermap-define').click();
  await expect(page.getByTestId('rastermap-authoring')).toBeVisible();
  const search = page.getByTestId('rastermap-station-search').locator('input');
  await search.click();
  await search.pressSequentially('p8.97', { delay: 40 });
  await expect(
    page.locator('.ant-select-item-option[title="p8.p8.97"]'),
    'the typeahead does not offer a station the second viewer listed',
  ).toBeVisible({ timeout: 30_000 });
  await page.locator('.ant-select-item-option[title="p8.p8.97"]').click();
  await expect(armed).toContainText('p8.p8.97');
  await page.getByTestId('rastermap-disarm').click();
  await expect(armed).toHaveCount(0);

  // ---- A station pressed in the second viewer arms the pin, by the name it stores ----
  await modelTab.click();
  await expect(dialog.getByTestId('second-viewer')).toHaveAttribute('data-status', 'loaded');
  await pressUntil(page, dialog.getByTestId('second-viewer-library'), async () => (await armed.count()) > 0);
  await expect(armed, 'no press on the second viewer\'s drawing armed a station').toHaveCount(1);
  const pressed = /^Placing (.+?) — click/.exec(await armed.innerText())?.[1]?.trim() ?? '';
  expect(pressed, 'the armed banner names no station').not.toBe('');
  await test.info().attach('model window, LochViewer, a station armed for a map', { body: await dialog.screenshot(), contentType: 'image/png' });

  // ---- And the pin lands on the map under that name ----
  await mapTab.click();
  await expect(armed).toContainText(pressed);
  const box = (await sheet.boundingBox())!;
  await sheet.click({ position: { x: box.width / 2, y: box.height / 2 } });
  await expectPinCount(page, map.token, modelId, map.documentId, pressed, 1);
});

test('the pane beside the map flips between the viewers, and a link to a station lands in either', async ({ page }) => {
  test.setTimeout(900_000);
  await countGraphicsContexts(page);
  await login(page);
  const { modelId } = await caveWithModel(page, madeCaves);
  const station = (await stationsOf(page, modelId))[0]!;

  await gotoRoute(page, `/map?model=${modelId}`);
  const surveyPane = pane(page, 'caveview');
  await caveViewShown(surveyPane);
  await noTrialWording(surveyPane);
  const base = (await graphics(page)).alive;
  await followLinkToStation(page, modelId, station);
  await page.waitForTimeout(3_000);
  await expect(surveyPane.getByTestId('caveview-missing-part')).toHaveCount(0);
  await test.info().attach('pane, CaveView', { body: await surveyPane.screenshot(), contentType: 'image/png' });

  await switchTo(surveyPane, 'LochViewer');
  await secondViewerShown(page, surveyPane);
  await expect.poll(async () => (await graphics(page)).alive, { timeout: 30_000 }).toBe(base);
  await noTrialWording(surveyPane);
  if (!FORMATS_WITH_AGREED_NAMES.has('.3d')) {
    await expect(surveyPane.getByTestId('survey-viewer-without')).toContainText('cannot name its stations');
  } else {
    await followLinkToStation(page, modelId, station);
    await page.waitForTimeout(3_000);
    await expect(surveyPane.getByTestId('caveview-missing-part')).toHaveCount(0);
  }
  await test.info().attach('pane, LochViewer', { body: await surveyPane.screenshot(), contentType: 'image/png' });

  await switchTo(surveyPane, 'CaveView');
  await caveViewShown(surveyPane);
  await expect.poll(async () => (await graphics(page)).alive, { timeout: 30_000 }).toBe(base);
});

test('the pop-out window flips between the viewers, and an entrance pressed in the second viewer flies the main window\'s map', async ({
  page,
  context,
}) => {
  test.setTimeout(900_000);
  await login(page);
  const { caveId, modelId } = await caveWithModel(page, madeCaves);
  // Somewhere for the map to fly: an entrance pressed in the model that no entrance of the cave is
  // named after flies the map to the cave's own place, which its main entrance gives it.
  const entranceTypes = await asPerson<{ id: number }[]>(page, 'GET', '/api/v1/entrance-types');
  await asPerson(page, 'POST', `/api/v1/caves/${caveId}/entrances`, {
    entranceTypeId: entranceTypes[0]!.id,
    isMain: true,
    geom: { type: 'Point', coordinates: [22.5, 45.5] },
    positionQuality: 'Gps',
  });

  const window3d = await context.newPage();
  // A window of its own, as the map's pop-out opens it: it signs itself in through the session.
  await window3d.goto(`/panel/viewer3d?model=${modelId}`);
  const body = window3d.locator('body');
  await caveViewShown(body);
  await noTrialWording(body);
  // What this window says to the others: listened for as the main window's map does.
  await window3d.evaluate(() => {
    const heard: unknown[] = [];
    (window as unknown as { heard: unknown[] }).heard = heard;
    new BroadcastChannel('silexgis-workspace').onmessage = (message) => heard.push(message.data);
  });
  const flewTheMap = async () =>
    window3d.evaluate(() =>
      (window as unknown as { heard: { kind: string }[] }).heard.some((event) => event.kind === 'fly-to'),
    );
  const forget = () => window3d.evaluate(() => ((window as unknown as { heard: unknown[] }).heard.length = 0));

  // Recorded, not asserted: in the embedded viewer's build vendored here a press on an entrance's
  // drawn label, or anywhere around its station, reports the station and never the entrance, so
  // no press can be relied on to fly the map from it.
  await pressUntil(window3d, window3d.getByTestId('caveview-container'), flewTheMap, 80);
  const caveViewFlew = await flewTheMap();
  await test.info().attach('pop-out, CaveView', { body: await window3d.screenshot(), contentType: 'image/png' });

  await forget();
  await switchTo(body, 'LochViewer');
  await secondViewerShown(window3d, body);
  await noTrialWording(body);
  await pressUntil(window3d, window3d.getByTestId('second-viewer-library'), flewTheMap, 80);
  const secondFlew = await flewTheMap();
  await test.info().attach('pop-out, LochViewer', { body: await window3d.screenshot(), contentType: 'image/png' });
  test.info().annotations.push({
    type: 'entrance pressed',
    description: `an entrance press flew the map: CaveView ${caveViewFlew}, LochViewer ${secondFlew}`,
  });
  expect(secondFlew, 'no press on the second viewer\'s drawing was an entrance that flew the map').toBe(true);
  await window3d.close();
});
