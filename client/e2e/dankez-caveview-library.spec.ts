// SPDX-License-Identifier: AGPL-3.0-or-later
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, type BrowserContext, type Locator, type Page } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { login } from './helpers.ts';
import { seedUpload, type SeededUpload } from './surveyUploads.ts';
import { countGraphicsContexts, graphics } from './workspaceFlow.ts';

/**
 * The second viewer as a library mounted in the page of an upload's results, rather than as its
 * own application in a frame.
 *
 * What only a browser can show: that the library's file, imported by its address, starts its
 * reader workers and draws the survey it was handed in this page; that it sends nothing to another
 * site while doing so; and that it gives its drawing context back each time it is taken down. The
 * model is upstream CaveView's own demonstration file, laid over a seeded upload's answer because
 * this suite has no survey compiler — the same way the results page's own spec shows it.
 */
const fixtures = path.join(path.dirname(fileURLToPath(import.meta.url)), 'fixtures');
const MODEL_URL = '/api/v1/files/e2e-dankez-library-model/content?token=e2e';
/** The library's own folder: what the viewer fetches for itself. */
const LIBRARY = '/dankez-caveview/lib/';

/** The upload's answer with a model among what its run produced, and that model's bytes. */
async function withModel(page: Page, upload: SeededUpload) {
  await page.route(`**/api/v1/survey-uploads/${upload.id}`, async (route) => {
    const response = await route.fetch();
    const body = await response.json();
    body.artefacts = [
      ...body.artefacts,
      { kind: '3d', name: 'P8_Master.3d', sizeBytes: 1, contentUrl: MODEL_URL, surveyModelId: null, documentId: null, surveySourceId: null, viewUrl: null, modelStatus: null, error: null },
    ];
    await route.fulfill({ response, json: body });
  });
  await page.route(`**${MODEL_URL}`, (route) =>
    route.fulfill({ status: 200, contentType: 'application/octet-stream', body: fs.readFileSync(path.join(fixtures, 'P8_Master.3d')) }),
  );
}

/**
 * From here on, every request of the browser context and every websocket bound for another origin
 * is recorded and stopped before it is sent; `sweep` adds what a page lists as loaded, in case a
 * request was not reported.
 */
async function stopEverythingOffOrigin(context: BrowserContext, baseURL: string) {
  const origin = new URL(baseURL);
  const outbound: string[] = [];
  const leaves = (raw: string) => {
    if (/^(data|blob|about):/.test(raw)) {
      return false;
    }
    const url = new URL(raw);
    const scheme = url.protocol.replace(/^ws(s?):$/, 'http$1:');
    return scheme !== origin.protocol || url.host !== origin.host;
  };
  const note = (raw: string) => {
    if (leaves(raw)) {
      outbound.push(raw);
    }
  };
  await context.route(
    (url) => leaves(url.href),
    (route) => {
      note(route.request().url());
      return route.abort('blockedbyclient');
    },
  );
  await context.routeWebSocket(
    (url) => leaves(url.href),
    (socket) => {
      note(socket.url());
      return socket.close();
    },
  );
  await context.addInitScript(() => performance.setResourceTimingBufferSize(100_000));
  context.on('request', (request) => note(request.url()));
  context.on('page', (page) => page.on('websocket', (socket) => note(socket.url())));
  return {
    outbound,
    sweep: async (page: Page) => {
      const loaded = await page.evaluate(() => performance.getEntriesByType('resource').map((entry) => entry.name));
      loaded.forEach(note);
    },
  };
}

/** The canvas the viewer draws in, inside the shadow root of its element. */
const viewerCanvas = (page: Page) => page.getByTestId('dankez-caveview-library').locator('canvas').first();

/**
 * How much of the middle of the drawing surface is not its background — the compass, scale and
 * legend sit at its edges, the model in its middle — and where those points are, to press them.
 */
async function drawnMiddle(page: Page, canvas: Locator): Promise<{ share: number; points: { x: number; y: number }[] }> {
  const box = await canvas.boundingBox();
  if (box === null || box.width < 50 || box.height < 50) {
    return { share: 0, points: [] };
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
      let drawn = 0;
      let looked = 0;
      const points: { x: number; y: number }[] = [];
      for (let y = Math.floor(height * 0.25); y < height * 0.75; y += 1) {
        for (let x = Math.floor(width * 0.25); x < width * 0.75; x += 1) {
          const i = (y * width + x) * 4;
          looked += 1;
          const off =
            Math.abs(pixels[i]! - ((background >> 16) & 255)) +
            Math.abs(pixels[i + 1]! - ((background >> 8) & 255)) +
            Math.abs(pixels[i + 2]! - (background & 255));
          if (off > 60) {
            drawn += 1;
            if (x % 7 === 0 && y % 7 === 0) points.push({ x: box.x + x / scale, y: box.y + y / scale });
          }
        }
      }
      return { share: drawn / looked, points };
    },
    { data: picture.toString('base64'), box },
  );
}

test('the second viewer is the library in the page: it draws the survey it was handed, reports a station, and sends nothing to another site', async ({
  page,
  context,
  baseURL,
}) => {
  test.setTimeout(420_000);
  await countGraphicsContexts(page);
  // What the page and the viewer say on the console beyond errors, which the guard already
  // sweeps: two copies of React and of three.js in one page are where a warning would come from.
  const said: string[] = [];
  page.on('console', (message) => {
    if (message.type() === 'warning' || message.type() === 'log') said.push(`${message.type()}: ${message.text()}`);
  });
  const fetched = new Map<string, number>();
  context.on('requestfinished', async (request) => {
    const url = new URL(request.url());
    if (url.pathname.startsWith(LIBRARY)) {
      fetched.set(url.pathname, (await request.sizes()).responseBodySize);
    }
  });

  await login(page);
  const upload = await seedUpload(page, `E2E LochViewer ${Date.now()}`, { publicLink: { wanted: false } });
  await withModel(page, upload);
  // From the page of results on: signing in lands on the map, whose backgrounds are other sites'.
  const { outbound, sweep } = await stopEverythingOffOrigin(context, baseURL!);

  const opened = Date.now();
  await page.goto(`${upload.statusPageUrl}/view`);
  await expect(page.getByTestId('survey-viewer')).toBeVisible({ timeout: 30_000 });
  await page.getByTestId('survey-model-tabs').getByRole('tab', { name: 'Alternative viewer (trial)' }).click();
  const shown = Date.now();

  const status = page.getByTestId('dankez-caveview-status');
  await expect(status).not.toHaveAttribute('data-status', 'loading', { timeout: 240_000 });
  const loaded = Date.now();
  expect(await status.getAttribute('data-error-code'), `the viewer failed: ${await status.textContent()}`).toBeNull();
  await expect(status).toHaveAttribute('data-status', 'loaded');
  const stations = Number(/(\d+)/.exec((await status.textContent()) ?? '')?.[1]);
  expect(stations, 'stations the viewer said it read').toBeGreaterThan(0);

  // In the page, not in a frame: the viewer's interface is in the shadow root of the panel's element.
  const panel = page.getByTestId('dankez-caveview-panel');
  await expect(panel.locator('iframe')).toHaveCount(0);
  expect(await page.getByTestId('dankez-caveview-library').evaluate((element) => element.shadowRoot !== null)).toBe(true);

  // Drawn: the middle of the drawing surface is the model, not its empty background.
  const canvas = viewerCanvas(page);
  await expect(canvas).toBeVisible({ timeout: 60_000 });
  let drawing = { share: 0, points: [] as { x: number; y: number }[] };
  await expect
    .poll(async () => (drawing = await drawnMiddle(page, canvas)).share, {
      timeout: 120_000,
      message: 'the middle of the viewer stayed its background: no model was drawn',
    })
    .toBeGreaterThan(0.002);
  const drawn = Date.now();

  // A press on a drawn point of the model that lands on a station is reported by the viewer, and
  // the panel names the station. Points are tried from the middle out until one is a station.
  const middle = (await canvas.boundingBox())!;
  const centre = { x: middle.x + middle.width / 2, y: middle.y + middle.height / 2 };
  const tries = [...drawing.points]
    .sort((a, b) => Math.hypot(a.x - centre.x, a.y - centre.y) - Math.hypot(b.x - centre.x, b.y - centre.y))
    .filter((_, index) => index % 3 === 0)
    .slice(0, 40);
  const picked = page.getByTestId('dankez-caveview-station');
  let pressed = 0;
  for (const point of tries) {
    pressed += 1;
    await page.mouse.click(point.x, point.y);
    if (await picked.isVisible({ timeout: 1_500 }).catch(() => false)) break;
  }
  await expect(picked, `no press on ${pressed} drawn points of the model reported a station`).toBeVisible();
  await expect(picked).toContainText(/Station clicked: \S+/);

  // The contexts alive: the embedded viewer's, on its hidden tab, and this one.
  const alive = (await graphics(page)).alive;

  // A little time for anything the viewer starts after it has drawn, then everything the page lists.
  await page.waitForTimeout(3_000);
  await sweep(page);
  expect([...new Set(outbound)], 'requests that left the origin').toEqual([]);

  const bytes = [...fetched.values()].reduce((sum, size) => sum + size, 0);
  const report = [
    `page open → library viewer's tab pressed: ${shown - opened} ms`,
    `tab pressed → loaded: ${loaded - shown} ms`,
    `tab pressed → first drawn frame seen: ${drawn - shown} ms (page open → drawn: ${drawn - opened} ms)`,
    `stations: ${stations}; presses until a station: ${pressed}`,
    `library files fetched: ${fetched.size}, ${bytes} bytes as sent (${[...fetched.entries()].filter(([name]) => name.endsWith('.js')).reduce((sum, [, size]) => sum + size, 0)} of them JavaScript): ${[...fetched.entries()].map(([name, size]) => `${name.split('/').pop()} ${size}`).join(', ')}`,
    `WebGL contexts alive with both viewers mounted: ${alive}`,
    `console warnings and logs: ${said.length}${said.length ? `\n  ${said.join('\n  ')}` : ''}`,
  ].join('\n');
  console.log(`[dankez-caveview-library]\n${report}`);
  test.info().annotations.push({ type: 'measured', description: report });
});

test('leaving the second viewer gives its drawing context back, every time', async ({ page }) => {
  test.setTimeout(600_000);
  await countGraphicsContexts(page);
  await login(page);
  const upload = await seedUpload(page, `E2E LochViewer contexts ${Date.now()}`, { publicLink: { wanted: false } });
  await withModel(page, upload);

  // Into the page of results and out again by the application's own navigation: one document
  // throughout, so the count of contexts is the page's own.
  await page.goto(upload.statusPageUrl);
  const tabs = page.getByTestId('survey-model-tabs');
  const status = page.getByTestId('dankez-caveview-status');
  await expect(page.getByTestId('survey-upload-open-viewer')).toBeVisible({ timeout: 30_000 });
  const onStatusPage = (await graphics(page)).alive;
  const counts: string[] = [];
  let before = -1;
  for (let round = 1; round <= 3; round += 1) {
    await page.getByTestId('survey-upload-open-viewer').click({ timeout: 30_000 });
    await expect(page.getByTestId('survey-viewer')).toBeVisible({ timeout: 30_000 });
    // The embedded viewer, shown first, has drawn: its context is the page's baseline.
    await expect(page.getByTestId('caveview-container').locator('canvas').first()).toBeVisible({ timeout: 120_000 });
    const withEmbedded = (await graphics(page)).alive;
    if (round === 1) before = withEmbedded;
    expect(withEmbedded, `round ${round}: contexts alive with the embedded viewer alone`).toBe(before);

    // The second viewer shown, then the first again, twice: each time one context more, and back.
    for (let turn = 1; turn <= 2; turn += 1) {
      await tabs.getByRole('tab', { name: 'Alternative viewer (trial)' }).click();
      await expect(status).toHaveAttribute('data-status', 'loaded', { timeout: 240_000 });
      await expect(viewerCanvas(page)).toBeVisible({ timeout: 60_000 });
      await expect.poll(async () => (await graphics(page)).alive, { timeout: 30_000 }).toBe(before + 1);
      await tabs.getByRole('tab', { name: 'Survey model' }).click();
      await expect(page.getByTestId('dankez-caveview-panel')).toHaveCount(0);
      await expect
        .poll(async () => (await graphics(page)).alive, {
          timeout: 30_000,
          message: `round ${round}, turn ${turn}: the second viewer's context was not given back`,
        })
        .toBe(before);
      counts.push(`round ${round} turn ${turn}: ${before + 1} → ${before}`);
    }

    // Shown, then the page left with it on screen.
    await tabs.getByRole('tab', { name: 'Alternative viewer (trial)' }).click();
    await expect(status).toHaveAttribute('data-status', 'loaded', { timeout: 240_000 });
    await page.goBack();
    await expect(page.getByTestId('survey-viewer')).toHaveCount(0);
    await expect
      .poll(async () => (await graphics(page)).alive, {
        timeout: 30_000,
        message: `round ${round}: leaving the page kept a drawing context alive`,
      })
      .toBe(onStatusPage);
  }
  const { created } = await graphics(page);
  console.log(`[dankez-caveview-library] contexts: ${counts.join('; ')}; created over the run: ${created}`);
});
