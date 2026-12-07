// SPDX-License-Identifier: AGPL-3.0-or-later
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, type Locator, type Page } from '@playwright/test';
import { asPerson, surveyRead } from './arrange.ts';
import { caveWithSurvey } from './caveviewLabelSizeFlow.ts';
import type { SeededUpload } from './surveyUploads.ts';

/**
 * What the specs of the switch between the two survey viewers share: a cave with the committed
 * demonstration survey on it, the switch pressed, a viewer waited for until it has drawn, points of
 * the drawing pressed, and a link to a part of the model followed as another window would send it.
 */

export type SurveyViewerName = 'CaveView' | 'LochViewer';

const fixture = path.join(path.dirname(fileURLToPath(import.meta.url)), 'fixtures', 'P8_Master.3d');
const MODEL_URL = '/api/v1/files/e2e-survey-viewer-model/content?token=e2e';

/** The model among what an upload's run produced, as the server lists an artefact. */
export const UPLOAD_MODEL_ARTEFACT = {
  kind: '3d', name: 'P8_Master.3d', sizeBytes: 1, contentUrl: MODEL_URL, surveyModelId: null, documentId: null,
  surveySourceId: null, viewUrl: null, modelStatus: null, error: null,
};

/**
 * The upload's answer with upstream CaveView's demonstration survey among what its run produced,
 * and that survey's bytes at its address: this suite has no survey compiler to make one.
 */
export async function withUploadModel(page: Page, upload: SeededUpload, publicToken?: string) {
  const answer = publicToken === undefined
    ? `**/api/v1/survey-uploads/${upload.id}`
    : `**/api/v1/public/survey-uploads/${publicToken}`;
  await page.route(answer, async (route) => {
    const response = await route.fetch();
    const body = await response.json();
    body.artefacts = [...body.artefacts, UPLOAD_MODEL_ARTEFACT];
    await route.fulfill({ response, json: body });
  });
  await page.route(`**${MODEL_URL}`, (route) =>
    route.fulfill({ status: 200, contentType: 'application/octet-stream', body: fs.readFileSync(fixture) }),
  );
}

/** A cave of this run's own with upstream CaveView's demonstration survey on it; the caller removes the cave. */
export async function caveWithModel(page: Page, made: string[]): Promise<{ caveId: string; modelId: string }> {
  const caveId = await caveWithSurvey(page, made);
  const models = await asPerson<{ id: string }[]>(page, 'GET', `/api/v1/caves/${caveId}/survey-models`);
  // Read into its stations by the server before anything asks it for them.
  await surveyRead(page, models[0]!.id);
  return { caveId, modelId: models[0]!.id };
}

/**
 * Makes the page believe no format's station names are agreed between the two viewers — what it
 * believes of a format the browser test comparing them has not passed — so what the second viewer
 * does with a file it may show but not name can be driven with the one demonstration survey this
 * suite has, whose format is agreed. Only the development server serves the module this rewrites;
 * the packaged bundle has no such file to answer.
 */
export async function agreeOnNoFormat(page: Page) {
  await page.route('**/src/caveview/secondViewerRelease.ts*', async (route) => {
    const response = await route.fetch();
    const source = await response.text();
    const agreed = source.replace(/(FORMATS_WITH_AGREED_NAMES\s*=\s*new Set\()\[[^\]]*\]\)/, '$1[])');
    expect(agreed, 'the list of agreed formats is no longer a list literal to empty').not.toBe(source);
    await route.fulfill({ response, body: agreed });
  });
}

/** Presses one viewer of the switch within `scope`. */
export async function switchTo(scope: Locator, viewer: SurveyViewerName) {
  await scope.getByTestId('survey-viewer-switch').getByText(viewer, { exact: true }).click();
}

/** Waits until the embedded viewer within `scope` has a drawing surface and has loaded its model. */
export async function caveViewShown(scope: Locator) {
  await expect(scope.getByTestId('caveview-container').locator('canvas').first()).toBeAttached({ timeout: 60_000 });
  await expect(scope.getByTestId('caveview-loading')).toHaveCount(0, { timeout: 120_000 });
}

/** Waits until the second viewer within `scope` has loaded its model and drawn it. */
export async function secondViewerShown(page: Page, scope: Locator) {
  const panel = scope.getByTestId('second-viewer');
  await expect(panel).toHaveAttribute('data-status', /loaded|failed/, { timeout: 240_000 });
  expect(await panel.getAttribute('data-error-code'), 'the second viewer failed').toBeNull();
  await expect(panel).toHaveAttribute('data-status', 'loaded');
  await expect(scope.getByTestId('caveview-container')).toHaveCount(0);
  const surface = scope.getByTestId('second-viewer-library');
  await expect
    .poll(async () => (await drawnPoints(page, surface)).length, {
      timeout: 120_000,
      message: 'the second viewer drew nothing',
    })
    .toBeGreaterThan(20);
}

/**
 * The points of an element that are drawn on rather than its background, in page coordinates,
 * nearest the middle first — where to press to find a station, a leg or an entrance. Its edges are
 * left out: a viewer's compass, scale, colour key and controls sit there.
 */
export async function drawnPoints(page: Page, element: Locator): Promise<{ x: number; y: number }[]> {
  const box = await element.boundingBox();
  if (box === null || box.width < 50 || box.height < 50) {
    return [];
  }
  const picture = await page.screenshot({ clip: box });
  return page.evaluate(
    async ({ data, box }) => {
      const bytes = Uint8Array.from(atob(data), (c) => c.charCodeAt(0));
      const bitmap = await createImageBitmap(new Blob([bytes], { type: 'image/png' }));
      const surface = new OffscreenCanvas(bitmap.width, bitmap.height);
      const context = surface.getContext('2d')!;
      context.drawImage(bitmap, 0, 0);
      const { data: pixels, width, height } = context.getImageData(0, 0, bitmap.width, bitmap.height);
      const counts = new Map<number, number>();
      for (let i = 0; i < pixels.length; i += 4) {
        const key = (pixels[i]! << 16) | (pixels[i + 1]! << 8) | pixels[i + 2]!;
        counts.set(key, (counts.get(key) ?? 0) + 1);
      }
      const background = [...counts.entries()].sort((a, b) => b[1] - a[1])[0]![0];
      const scale = width / box.width;
      const points: { x: number; y: number; d: number }[] = [];
      for (let y = Math.floor(height * 0.15); y < height * 0.85; y += 3) {
        for (let x = Math.floor(width * 0.15); x < width * 0.85; x += 3) {
          const i = (y * width + x) * 4;
          const off =
            Math.abs(pixels[i]! - ((background >> 16) & 255)) +
            Math.abs(pixels[i + 1]! - ((background >> 8) & 255)) +
            Math.abs(pixels[i + 2]! - (background & 255));
          if (off > 60) {
            points.push({ x: box.x + x / scale, y: box.y + y / scale, d: Math.hypot(x - width / 2, y - height / 2) });
          }
        }
      }
      return points.sort((a, b) => a.d - b.d).map(({ x, y }) => ({ x, y }));
    },
    { data: picture.toString('base64'), box },
  );
}

/**
 * Presses drawn points of an element, spread over the drawing, until `enough` says a press was
 * answered, or `presses` have been made. Answers how many presses it took.
 */
export async function pressUntil(
  page: Page,
  element: Locator,
  enough: () => Promise<boolean>,
  presses = 80,
): Promise<number> {
  const points = await drawnPoints(page, element);
  const step = Math.max(1, Math.floor(points.length / presses));
  let pressed = 0;
  for (let i = 0; i < points.length && pressed < presses; i += step) {
    pressed += 1;
    await page.mouse.click(points[i]!.x, points[i]!.y);
    if (await enough()) {
      break;
    }
  }
  return pressed;
}

/**
 * Follows a link to a station of a model, as a link read in another window of the application
 * reaches this one: by the channel the windows share.
 */
export async function followLinkToStation(page: Page, modelId: string, station: string) {
  await page.evaluate(
    ({ modelId, station }) => {
      const channel = new BroadcastChannel('silexgis-workspace');
      channel.postMessage({
        kind: 'reveal',
        ref: { targetType: 'surveyModel', targetId: modelId, anchorKind: 'modelStation', anchor: { station } },
      });
      channel.close();
    },
    { modelId, station },
  );
}

/** The stations of the model as the server read them — for a `.3d` file the spelling both viewers use. */
export async function stationsOf(page: Page, modelId: string): Promise<string[]> {
  const answer = await asPerson<{ items: { name: string }[] }>(
    page,
    'GET',
    `/api/v1/survey-models/${modelId}/stations?page=1&pageSize=50`,
  );
  return answer.items.map((item) => item.name);
}
