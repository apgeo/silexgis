// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { tryAsPerson } from './arrange.ts';
import { caveWithSurvey, openModel } from './caveviewLabelSizeFlow.ts';
import { test } from './consoleGuard.ts';
import { login } from './helpers.ts';

// The second viewer, opened on a survey in the model window, asks no server but this application's
// own for anything: not its fonts, not a map tile, nothing. Every request leaves a trace of what is
// being looked at, and a map request says where the cave is. What only a browser can show is what
// the vendored bundle really does once it runs — its own unit tests run against its source, not
// against the build this application ships.

/** The caves this file made, removed again when the test that made them ends — passed or failed. */
const madeCaves: string[] = [];

test.afterEach(async ({ page }) => {
  for (const caveId of madeCaves.splice(0)) {
    await tryAsPerson(page, 'DELETE', `/api/v1/caves/${caveId}`);
  }
});

test('the second viewer draws the survey and sends nothing to another site', async ({
  page,
  context,
  baseURL,
  consoleErrors,
}) => {
  test.setTimeout(300_000);
  // This application forbids framing its pages, the viewer's included, as the packaged web server
  // does; the tab's frame stays empty and the browser says why. The viewer is reached through the
  // tab's button, in a window of its own, which is sent the survey the same way.
  consoleErrors.allow(/frame-ancestors 'none'/, 'the trial tab frames a page this application forbids framing');
  await login(page);
  const caveId = await caveWithSurvey(page, madeCaves);
  const dialog = await openModel(page, caveId);

  // From here on, every request of the browser context — this page's, the frame's, and the
  // viewer's window — and every websocket of either page. Each one bound for another origin is
  // recorded and stopped before it is sent, so a failing run tells nobody anything either.
  const origin = new URL(baseURL!);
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
  // The viewer's window is opened after this, so it lists every resource it loads, not only the
  // first 250.
  await context.addInitScript(() => performance.setResourceTimingBufferSize(100_000));
  context.on('request', (request) => note(request.url()));
  page.on('websocket', (socket) => note(socket.url()));

  await dialog.getByRole('tab', { name: 'Alternative viewer (trial)' }).click();
  const [viewer] = await Promise.all([
    context.waitForEvent('page'),
    dialog.getByTestId('dankez-caveview-open-window').click(),
  ]);
  viewer.on('websocket', (socket) => note(socket.url()));
  // The viewer draws the survey it was sent: its canvas is there only once a model is open.
  await expect(viewer.locator('#main-cave-canvas canvas, #nextgen-cave-canvas canvas').first()).toBeVisible({
    timeout: 120_000,
  });
  await expect(viewer.getByText('Label sizes.3d').first()).toBeVisible({ timeout: 30_000 });

  // Its fonts are loaded, from this application: the icon font draws icons, not their names.
  await viewer.evaluate(() => document.fonts.ready);
  const fonts = await viewer.evaluate(() => {
    const loaded: string[] = [];
    document.fonts.forEach((face) => {
      if (face.status === 'loaded') {
        loaded.push(face.family.replace(/"/g, ''));
      }
    });
    return loaded;
  });
  expect(fonts).toEqual(expect.arrayContaining(['Inter', 'Material Symbols Outlined']));

  // A little time for anything the viewer starts after it has drawn, then everything either page
  // lists as loaded, in case a request was not reported.
  await viewer.waitForTimeout(3_000);
  for (const target of [page, viewer]) {
    const loaded = await target.evaluate(() => performance.getEntriesByType('resource').map((entry) => entry.name));
    loaded.forEach(note);
  }
  expect([...new Set(outbound)], 'requests that left the origin').toEqual([]);
});
