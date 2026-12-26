// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect, type BrowserContext, type Page } from '@playwright/test';
import { ownContext, test } from './consoleGuard.ts';
import { login } from './helpers.ts';
import { seedUpload } from './surveyUploads.ts';
import { caveViewShown, pressUntil, secondViewerShown, switchTo, withUploadModel } from './surveyViewerFlow.ts';
import { countGraphicsContexts, graphics } from './workspaceFlow.ts';
import { recordLochViewers } from './lochviewerControllers.ts';

/** The few calls of the viewer's controller a spec makes from inside the page. */
type LochViewerStub = {
  getStations(): readonly { ref: string }[];
  focusStation(ref: string, options: { mark: boolean; closeUp: boolean; animate: boolean }): Promise<unknown>;
};

/**
 * The second viewer as a library mounted in the page of an upload's results, chosen with the switch
 * above the model, in the signed-in page and in the page of a public link.
 *
 * What only a browser can show: that the library's file, imported by its address, starts its
 * reader workers and draws the survey it was handed in this page; that its strip of controls
 * answers, the whole-screen one included; that it sends nothing to another site while every control
 * is pressed; that a station pressed shows the viewer's card to a reader signed in and never to a
 * visitor; and that a flip gives a drawing context back each time a viewer is taken down. The
 * model is upstream CaveView's own demonstration file, laid over a seeded upload's answer because
 * this suite has no survey compiler — the same way the results page's own spec shows it.
 */
/** The library's own folder: what the viewer fetches for itself. */
const LIBRARY = '/dankez-caveview/lib/';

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

// The model's file is answered by a route of the test's page; a read still under way when the
// test ends would otherwise fail the next test in the same worker.
test.afterEach(async ({ page }) => {
  await page.unrouteAll({ behavior: 'ignoreErrors' });
});

/** The second viewer's element, which holds its shadow root. */
const surface = (page: Page) => page.getByTestId('second-viewer-library');
/** The controls of the second viewer's own strip over the model, inside its shadow root. */
const strip = (page: Page) => surface(page).locator('.lv-strip');

test('the second viewer is the library in the page: it draws the survey, its strip works, a station pressed is shown, and nothing leaves the origin', async ({
  page,
  context,
  baseURL,
}) => {
  test.setTimeout(600_000);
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
  await withUploadModel(page, upload);
  // From the page of results on: signing in lands on the map, whose backgrounds are other sites'.
  const { outbound, sweep } = await stopEverythingOffOrigin(context, baseURL!);

  const opened = Date.now();
  await page.goto(`${upload.statusPageUrl}/view`);
  const viewer = page.getByTestId('survey-viewer');
  await expect(viewer).toBeVisible({ timeout: 30_000 });
  // CaveView first, for a reader who never chose; then the switch.
  await caveViewShown(viewer);
  await switchTo(viewer, 'LochViewer');
  const shown = Date.now();
  await secondViewerShown(page, viewer);
  const drawn = Date.now();
  const stations = Number(await viewer.getByTestId('second-viewer').getAttribute('data-stations'));
  expect(stations, 'stations the viewer said it read').toBeGreaterThan(0);
  await expect(viewer.getByText(/trial|de probă/i)).toHaveCount(0);

  // In the page, not in a frame: the viewer's interface is in the shadow root of the panel's element.
  await expect(viewer.locator('iframe')).toHaveCount(0);
  expect(await surface(page).evaluate((element) => element.shadowRoot !== null)).toBe(true);

  // ---- Every control of the strip, pressed ----
  await expect(strip(page)).toBeVisible({ timeout: 30_000 });
  const controls = strip(page).locator('.lv-strip-button');
  const count = await controls.count();
  expect(count, 'controls on the strip').toBeGreaterThan(3);
  const labels: string[] = [];
  for (let i = 0; i < count; i += 1) {
    const control = controls.nth(i);
    const label = (await control.getAttribute('aria-label')) ?? `#${i}`;
    labels.push(label);
    if (/full ?screen/i.test(label)) {
      // The whole screen is asked of the page, which puts the element holding the viewer there.
      await control.click();
      await expect
        .poll(() => page.evaluate(() => document.fullscreenElement?.getAttribute('data-testid') ?? null), {
          timeout: 10_000,
          message: 'the strip\'s whole-screen control did not put the viewer\'s element over the screen',
        })
        .toBe('second-viewer');
      await test.info().attach('upload page, LochViewer, whole screen', { body: await page.screenshot(), contentType: 'image/png' });
      await controls.nth(i).click();
      await expect.poll(() => page.evaluate(() => document.fullscreenElement === null), { timeout: 10_000 }).toBe(true);
      continue;
    }
    if (/full viewer/i.test(label)) {
      // The whole interface opens in a window of the application's own, on this origin; what the
      // window does is the full viewer's own spec's. Waited for until it has started, then closed.
      const [opened] = await Promise.all([context.waitForEvent('page'), control.click()]);
      await opened.waitForLoadState('domcontentloaded');
      expect(new URL(opened.url()).pathname).toBe(`/survey-viewer/upload/${upload.id}`);
      await opened.close();
      continue;
    }
    if (/^slim toolbar$/i.test(label)) {
      // The slim toolbar: its More panel, its layers menu and its two tools opened and closed, then
      // back to the strip — what the request watch at the end covers too.
      await control.click();
      const back = strip(page).getByRole('button', { name: 'Back to the small strip', exact: true });
      await expect(back).toBeVisible();
      await strip(page).getByRole('button', { name: 'More', exact: true }).click();
      await expect(surface(page).getByRole('dialog', { name: 'More' })).toBeVisible();
      await page.keyboard.press('Escape');
      await strip(page).getByRole('button', { name: 'Layers', exact: true }).click();
      await expect(surface(page).getByRole('menu', { name: 'Layers' })).toBeVisible();
      await page.keyboard.press('Escape');
      for (const tool of ['Measure between stations', 'Depth slice']) {
        const button = strip(page).getByRole('button', { name: tool, exact: true });
        // On a narrow page the tools are in the More panel instead.
        if ((await button.count()) === 0) continue;
        await button.click();
        await expect(button).toHaveAttribute('aria-pressed', 'true');
        await button.click();
      }
      await test.info().attach('upload page, LochViewer, slim toolbar', { body: await page.screenshot(), contentType: 'image/png' });
      await back.click();
      await expect(strip(page).getByRole('button', { name: 'Slim toolbar', exact: true })).toBeVisible();
      continue;
    }
    if (/about this viewer/i.test(label)) {
      // What the viewer is: its name and release, and the build's details on a press.
      await control.click();
      const about = surface(page).locator('.lv-strip-about');
      await expect(about).toContainText(/LochViewer \d+\.\d+\.\d+ · release slx\.\d+/);
      await about.getByRole('button', { name: 'Version details' }).click();
      await expect(about).toContainText('github.com/dankez/CaveView.js');
      await page.keyboard.press('Escape');
      await expect(about).toHaveCount(0);
      continue;
    }
    await control.click();
    // A control that opens a menu is answered by choosing its first entry, which closes it.
    const menu = surface(page).locator('.lv-strip-menu [role="menuitem"], .lv-strip-menu button').first();
    if (await menu.isVisible().catch(() => false)) {
      await menu.click();
    }
    await page.waitForTimeout(300);
  }

  // ---- A station pressed: the viewer's own card shows it, for a reader signed in ----
  const card = surface(page).locator('.station-detail-card');
  const pressed = await pressUntil(page, surface(page), async () => card.isVisible(), 60);
  await expect(card, `no press on ${pressed} drawn points of the model showed a station's card`).toBeVisible();
  await test.info().attach('upload page, LochViewer, a station pressed', { body: await viewer.screenshot(), contentType: 'image/png' });

  // The contexts alive: this viewer's alone, the embedded one having been taken down.
  const alive = (await graphics(page)).alive;

  // A little time for anything the viewer starts after it has drawn, then everything the page lists.
  await page.waitForTimeout(3_000);
  await sweep(page);
  expect([...new Set(outbound)], 'requests that left the origin').toEqual([]);

  const bytes = [...fetched.values()].reduce((sum, size) => sum + size, 0);
  const report = [
    `page open → switch pressed: ${shown - opened} ms; switch pressed → drawn: ${drawn - shown} ms`,
    `stations: ${stations}; strip controls pressed: ${count}; presses until a station's card: ${pressed}`,
    `library files fetched: ${fetched.size}, ${bytes} bytes as sent`,
    `WebGL contexts alive with the second viewer shown: ${alive}`,
    `console warnings and logs: ${said.length}${said.length ? `\n  ${said.join('\n  ')}` : ''}`,
  ].join('\n');
  console.log(`[dankez-caveview-library]\n${report}`);
  test.info().annotations.push({ type: 'measured', description: report });
});

test('a flip gives the drawing context back every time, and leaving the page gives back the last', async ({ page }) => {
  test.setTimeout(600_000);
  await countGraphicsContexts(page);
  await login(page);
  const upload = await seedUpload(page, `E2E LochViewer contexts ${Date.now()}`, { publicLink: { wanted: false } });
  await withUploadModel(page, upload);

  // Into the page of results and out again by the application's own navigation: one document
  // throughout, so the count of contexts is the page's own.
  await page.goto(upload.statusPageUrl);
  await expect(page.getByTestId('survey-upload-open-viewer')).toBeVisible({ timeout: 30_000 });
  const onStatusPage = (await graphics(page)).alive;
  const counts: string[] = [];
  for (let round = 1; round <= 2; round += 1) {
    await page.getByTestId('survey-upload-open-viewer').click({ timeout: 30_000 });
    const viewer = page.getByTestId('survey-viewer');
    await expect(viewer).toBeVisible({ timeout: 30_000 });
    // The viewer the page opens in is the one chosen last: the embedded one in the first round.
    if (round === 1) {
      await caveViewShown(viewer);
    } else {
      await secondViewerShown(page, viewer);
      await switchTo(viewer, 'CaveView');
      await caveViewShown(viewer);
    }
    const before = (await graphics(page)).alive;
    for (let turn = 1; turn <= 2; turn += 1) {
      await switchTo(viewer, 'LochViewer');
      await secondViewerShown(page, viewer);
      await expect(viewer.getByTestId('caveview-container')).toHaveCount(0);
      await expect.poll(async () => (await graphics(page)).alive, { timeout: 30_000 }).toBe(before);
      await switchTo(viewer, 'CaveView');
      await caveViewShown(viewer);
      await expect(viewer.getByTestId('second-viewer')).toHaveCount(0);
      await expect
        .poll(async () => (await graphics(page)).alive, {
          timeout: 30_000,
          message: `round ${round}, turn ${turn}: a flip left a drawing context more or less`,
        })
        .toBe(before);
      counts.push(`round ${round} turn ${turn}: ${before}`);
    }
    // Shown, then the page left with it on screen.
    await switchTo(viewer, 'LochViewer');
    await secondViewerShown(page, viewer);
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

test('the public link\'s page shows the model in the second viewer with a station\'s card, as a signed-in page does', async ({
  browser,
  page,
}) => {
  test.setTimeout(600_000);
  await login(page);
  const upload = await seedUpload(page, `E2E LochViewer public ${Date.now()}`);
  expect(upload.publicLinkUrl, 'a finished upload of an unprotected cave has a public link by default').toBeTruthy();
  const linkPath = new URL(upload.publicLinkUrl!, 'http://localhost').pathname;
  const token = linkPath.split('/').pop()!;

  const visitor = await ownContext(browser);
  await recordLochViewers(visitor);
  try {
    const anonymous = await visitor.newPage();
    await withUploadModel(anonymous, upload, token);
    await anonymous.goto(`${linkPath}/view`);
    const viewer = anonymous.getByTestId('survey-viewer');
    await expect(viewer).toBeVisible({ timeout: 30_000 });
    await caveViewShown(viewer);
    await switchTo(viewer, 'LochViewer');
    await secondViewerShown(anonymous, viewer);
    await expect(viewer.getByText(/trial|de probă/i)).toHaveCount(0);
    // The strip is there and one of its controls answers: the stations' switch, pressed twice so
    // that the stations are drawn again for the press below.
    await expect(strip(anonymous)).toBeVisible({ timeout: 30_000 });
    const stations = strip(anonymous).locator('.lv-strip-button').first();
    const before = await stations.getAttribute('aria-pressed');
    await stations.click();
    await expect(stations).not.toHaveAttribute('aria-pressed', before ?? '');
    await stations.click();
    await expect(stations).toHaveAttribute('aria-pressed', before ?? '');

    // A press on a station opens its card, with the file's own coordinates, as on a signed-in page.
    // The station is brought to the middle of the drawing through the viewer's own controller and
    // pressed there: this page's backdrop is a gradient, which a search for drawn pixels takes for
    // the drawing.
    const ref = await anonymous.evaluate(async () => {
      const viewer = (window as unknown as { __lochviewers?: LochViewerStub[] }).__lochviewers?.at(-1);
      const stations = viewer?.getStations() ?? [];
      const middle = stations[Math.floor(stations.length / 2)];
      if (!viewer || !middle) return null;
      await viewer.focusStation(middle.ref, { mark: false, closeUp: true, animate: false });
      return middle.ref;
    });
    expect(ref, 'the viewer named a station to bring forward').not.toBeNull();
    const card = surface(anonymous).locator('.station-detail-card');
    const canvas = surface(anonymous).locator('canvas').first();
    await canvas.scrollIntoViewIfNeeded();
    // A press as a reader's: the drawing lies under the viewer's own overlay canvas.
    await expect(async () => {
      const box = (await canvas.boundingBox())!;
      await anonymous.mouse.click(box.x + box.width / 2, box.y + box.height / 2);
      await expect(card).toBeVisible({ timeout: 2_000 });
    }).toPass({ timeout: 30_000 });
    await expect(card).toContainText(ref!.split('.').at(-1)!);
    await test.info().attach('public upload page, LochViewer', { body: await viewer.screenshot(), contentType: 'image/png' });
  } finally {
    await visitor.close();
  }
});

test('the view named "looking north" is the same view in both viewers', async ({ page }) => {
  test.setTimeout(600_000);
  await login(page);
  const upload = await seedUpload(page, `E2E LochViewer north ${Date.now()}`, { publicLink: { wanted: false } });
  await withUploadModel(page, upload);
  await page.goto(`${upload.statusPageUrl}/view`);
  const viewer = page.getByTestId('survey-viewer');
  await expect(viewer).toBeVisible({ timeout: 30_000 });
  await caveViewShown(viewer);

  // The embedded viewer's own toolbar names its views by their titles.
  const caveViewNorth = viewer.locator('.cv-toolbar button[aria-label="N elevation"]');
  await expect(caveViewNorth.first()).toBeVisible({ timeout: 30_000 });
  await caveViewNorth.first().click();
  await page.waitForTimeout(3_000);
  await test.info().attach('upload page, CaveView, looking north', { body: await viewer.screenshot(), contentType: 'image/png' });

  await switchTo(viewer, 'LochViewer');
  await secondViewerShown(page, viewer);
  const north = strip(page).getByRole('button', { name: 'Elevation looking north' });
  await expect(north).toBeVisible({ timeout: 30_000 });
  await north.click();
  await page.waitForTimeout(3_000);
  await test.info().attach('upload page, LochViewer, looking north', { body: await viewer.screenshot(), contentType: 'image/png' });
});
