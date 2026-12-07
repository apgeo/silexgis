// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect, type Page } from '@playwright/test';
import { test } from './consoleGuard.ts';
import {
  deleteFeature, gotoRoute, login, longPressMap, mapAddress, overlayTreeNode, pixelOnMap, tapMap,
} from './helpers.ts';

// Where the demonstration data puts the main entrance of Peștera Demo Mare.
const DEMO_CAVE_ENTRANCE = { lat: 45.5312, lon: 25.4472 };
// Far enough back that the server aggregates: it hands the map clusters below zoom eleven, in
// cells some fifty kilometres across at this one, which holds every demonstration cave near here.
const CLUSTERED_ZOOM = 7;

// Runs in the `mobile-android` project only (Pixel 7, 412x915, touch). These cover the
// phone layout — the docks-as-drawers swap and the chrome that has to step aside at this
// width — and full editing by finger, which is the point of the phone support rather than
// a nice-to-have: every tool a cursor has must be reachable without one.

/** Arms drawing for a feature type through the palette, the way a thumb reaches it. */
async function armType(page: Page, typeName: string) {
  // On a phone the editing bar waits behind Edit, and its tools behind Tools.
  await page.getByTestId('edit-start').click();
  await page.getByTestId('edit-tools').click();
  await page.locator('.map-edit-overlay').getByTestId('feature-palette-trigger').click();
  await page.getByRole('button', { name: typeName }).click();
}

test('docks become drawers, and the details drawer opens when something is picked', async ({ page }) => {
  await login(page);

  // Neither dock is mounted at this width — the map gets the whole canvas.
  await expect(page.getByText('Base layers')).toHaveCount(0);
  await expect(page.locator('.map-workspace-panel')).toHaveCount(0);

  // The same dock toggle that collapses the pane on desktop opens the drawer here.
  await page.getByTestId('map-dock-toggle-left').click();
  await expect(page.getByText('Base layers')).toBeVisible();

  // The layer composer is fully usable from inside the drawer.
  const entrances = overlayTreeNode(page, 'Cave entrances');
  await expect(entrances.locator('.ant-tree-checkbox-checked')).toBeVisible();
  await entrances.locator('.ant-tree-checkbox').click();
  await expect(entrances.locator('.ant-tree-checkbox-checked')).toHaveCount(0);
  await entrances.locator('.ant-tree-checkbox').click();
  await expect(entrances.locator('.ant-tree-checkbox-checked')).toBeVisible();

  // Close it by tapping the map beside the drawer, the way a thumb would. The mask spans
  // the viewport but the 320px panel sits on top of most of it, so aim at the strip of
  // mask the panel leaves exposed rather than at its centre.
  await page.locator('.ant-drawer-mask').click({ position: { x: 370, y: 400 } });
  await expect(page.getByText('Base layers')).toBeHidden();

  // Stand back over the demo cave, to where the server hands the map clusters instead of single
  // entrances — by address, so the camera is known exactly, and the cluster is then found from
  // what the server said it drew. It used to be taken to be under the middle of the screen, which
  // held only while the demonstration caves were alone out there: the day another spec left a
  // cave eleven kilometres off, the cluster's centre moved and the middle of the screen was a
  // different cave.
  const camera = { ...DEMO_CAVE_ENTRANCE, zoom: CLUSTERED_ZOOM };
  const answered = page.waitForResponse((response) => {
    const url = new URL(response.url());
    return (
      url.pathname === '/api/v1/map/cave-entrances' &&
      url.searchParams.get('zoom') === String(CLUSTERED_ZOOM) &&
      response.ok()
    );
  });
  await gotoRoute(page, mapAddress(camera));
  const drawn = (await (await answered).json()) as {
    features: { properties: { cluster?: boolean }; geometry: { coordinates: [number, number] } }[];
  };
  const clusters = drawn.features
    .filter((feature) => feature.properties.cluster === true)
    .map((feature) => ({ lon: feature.geometry.coordinates[0], lat: feature.geometry.coordinates[1] }));
  expect(clusters.length, 'the map should be handed clusters at this zoom').toBeGreaterThan(0);
  // The cave's own cluster is the nearest one: a cluster stands at the middle of its members, and
  // every member of this one is within a few pixels of the cave at this zoom.
  const off = (place: { lon: number; lat: number }) =>
    Math.hypot(place.lon - camera.lon, place.lat - camera.lat);
  const cluster = clusters.reduce((nearest, place) => (off(place) < off(nearest) ? place : nearest));
  const spot = await pixelOnMap(page, camera, cluster.lat, cluster.lon);

  // Picking on the map opens the details drawer by itself: with no dock on screen, a
  // selection would otherwise appear to do nothing at all. Only the tap is retried, for the
  // frame between the server's answer arriving and the map having drawn it.
  await expect(async () => {
    await page.touchscreen.tap(spot.x, spot.y);
    await expect(page.getByText(/entrances in this area/)).toBeVisible({ timeout: 2_000 });
  }).toPass({ timeout: 30_000 });

  // ...and it is a sheet over the lower half of the map, not the desktop pane, and with no mask:
  // the map above it is still there to tap.
  await expect(page.locator('.ant-drawer-bottom')).toBeVisible();
  await expect(page.locator('.map-details-sheet .ant-drawer-mask')).toHaveCount(0);
  await expect(page.locator('.map-workspace-panel')).toHaveCount(0);

  // The cluster's members are reachable and select their entrance from in there. Named exactly
  // rather than taken as the first: at this zoom the cluster holds the other demo caves' entrances
  // too, listed alphabetically, so "the first entrance" is whichever cave sorts ahead and not the
  // one this test centred on. "Main entrance" is the demo cave's own.
  await page.getByRole('button', { name: 'Main entrance', exact: true }).click();
  await expect(page.getByRole('heading', { name: /Peștera Demo Mare/ })).toBeVisible({ timeout: 15_000 });
});

test('desktop-only chrome steps aside and the save cluster outlives the tool strip', async ({ page }) => {
  await login(page);

  // Pop-out windows and the jump-to-scale combo are meaningless/clutter at this width.
  await expect(page.getByTestId('map-popout-registry')).toHaveCount(0);
  await expect(page.getByTestId('map-popout-viewer3d')).toHaveCount(0);
  await expect(page.getByTestId('map-popout-scene3d')).toHaveCount(0);
  // A second renderer beside the map is a desktop arrangement: there is no width to split here,
  // and the 3D view keeps its own full-screen route for a phone.
  await expect(page.getByTestId('map-scene3d-toggle')).toHaveCount(0);
  await expect(page.locator('.map-scale-overlay')).toHaveCount(0);
  // Locate-me stays: it is more useful on a phone than anywhere else.
  await expect(page.locator('.map-popout-overlay')).toBeVisible();

  // Search takes the width the pop-outs gave up.
  const search = page.getByPlaceholder('Search features, trips or places…');
  await expect(search).toBeVisible();
  const searchWidth = (await search.boundingBox())!.width;
  expect(searchWidth).toBeGreaterThan(200);
  // ...but not the zoom buttons' corner: both still take a press rather than sitting under the
  // search strip or the collapsed menu's tab. A trial press runs every check a real one does,
  // including what the point it would land on belongs to, and changes nothing.
  await page.locator('.ol-zoom-in').click({ trial: true });
  await page.locator('.ol-zoom-out').click({ trial: true });

  // The edit bar waits behind Edit, so a map opened to read is not covered by it; editing pins
  // Save and Discard in sight and keeps the tools behind Tools.
  await expect(page.getByTestId('edit-tool-strip')).toHaveCount(0);
  await page.getByTestId('edit-start').click();
  await page.getByTestId('edit-tools').click();
  // Opened, the tools are a strip that scrolls, and the save cluster does not.
  const strip = page.getByTestId('edit-tool-strip');
  const saveCluster = page.getByTestId('edit-save-cluster');
  await expect(strip).toBeVisible();
  await expect(saveCluster).toBeVisible();

  // The strip really does overflow at this width — otherwise the rest of this proves
  // nothing about scrolling.
  expect(await strip.evaluate((el) => el.scrollWidth > el.clientWidth)).toBe(true);

  // Scrolled to its far end, every tool has been reachable and Save is still on screen.
  await strip.evaluate((el) => el.scrollTo({ left: el.scrollWidth }));
  await expect(strip.getByTestId('tool-add-entrance')).toBeInViewport();
  await expect(saveCluster.getByRole('button', { name: /Save/ })).toBeInViewport();
});

test('the app declares itself installable, with icons that exist', async ({ page }) => {
  await login(page);

  // Every part of this is silent when broken: a bad path or a missing size does not fail the
  // page, it just quietly costs the install prompt or leaves a blank home-screen icon.
  await expect(page.locator('link[rel="manifest"]')).toHaveAttribute('href', '/manifest.webmanifest');
  await expect(page.locator('meta[name="theme-color"]')).toHaveAttribute('content', '#146262');

  const response = await page.request.get('/manifest.webmanifest');
  expect(response.status()).toBe(200);
  // The MIME type is part of the contract: `.webmanifest` is absent from common server MIME
  // tables (nginx's among them), and a manifest served as application/octet-stream is
  // ignored by some browsers without any visible error.
  expect(response.headers()['content-type']).toContain('application/manifest+json');
  const manifest = JSON.parse(await response.text()) as {
    name: string;
    start_url: string;
    display: string;
    icons: { src: string; sizes: string; purpose: string }[];
  };
  expect(manifest.name).toBe('SilexGIS');
  expect(manifest.start_url).toBe('/');
  expect(manifest.display).toBe('standalone');

  // Chrome needs a 192 and a 512 to offer installation at all, and a maskable set or Android
  // pads the icon into a white blob.
  const sizes = manifest.icons.map((icon) => `${icon.sizes} ${icon.purpose}`);
  expect(sizes).toEqual(
    expect.arrayContaining(['192x192 any', '512x512 any', '192x192 maskable', '512x512 maskable']),
  );

  for (const icon of manifest.icons) {
    const file = await page.request.get(icon.src);
    expect(file.status(), `${icon.src} is listed in the manifest`).toBe(200);
    expect(file.headers()['content-type']).toContain('image/png');
  }
});

test('a point feature is placed by long-pressing the map', async ({ page }) => {
  const featureName = `E2E Touch Point ${Date.now()}`;
  await login(page);

  // Long-press is the phone's right-click, and the only way to place a point exactly:
  // the feature lands where the finger pressed, not where a fat tap was guessed to be.
  await longPressMap(page, 200, 300);
  await expect(page.getByText('Copy coordinates')).toBeVisible();
  await page.getByText('Add feature').click();
  await page.getByRole('menuitem', { name: 'Sinkhole / Doline' }).click();

  const modal = page.getByRole('dialog');
  await expect(modal.getByText('New feature')).toBeVisible();
  await modal.getByLabel('Name').fill(featureName);
  await modal.getByRole('button', { name: 'OK' }).click();

  // ...and it saves through the same batched pipeline a mouse uses.
  const reloaded = page.waitForResponse((r) => r.url().includes('/api/v1/map/features') && r.ok());
  await page.getByTestId('edit-save-cluster').getByRole('button', { name: /Save/ }).click();
  await expect(page.getByText('Saved.')).toBeVisible({ timeout: 15_000 });
  await reloaded;

  await deleteFeature(page, featureName);
});

test('a line is drawn, corrected and finished entirely by finger', async ({ page }) => {
  const featureName = `E2E Touch Line ${Date.now()}`;
  await login(page);

  await armType(page, 'Fracture line / Fault');
  const sketchBar = page.getByTestId('map-sketch-bar');
  await expect(sketchBar).toBeHidden();

  // Three taps, three vertices. The bar appears as soon as a shape is under way, because
  // from here there is no gesture that ends it: hitting the last vertex needs a cursor's
  // precision, and a double-tap is the map's zoom.
  await tapMap(page, 120, 300);
  await expect(sketchBar).toBeVisible();
  await tapMap(page, 200, 380);
  await tapMap(page, 280, 300);

  // Retract the mis-tapped last vertex, then place it again — the shape survives.
  await sketchBar.getByTestId('sketch-remove-point').click();
  await tapMap(page, 300, 420);
  await sketchBar.getByTestId('sketch-finish').click();
  await expect(sketchBar).toBeHidden();

  const modal = page.getByRole('dialog');
  await expect(modal.getByText('New feature')).toBeVisible();
  await modal.getByLabel('Name').fill(featureName);
  await modal.getByRole('button', { name: 'OK' }).click();

  const saveCluster = page.getByTestId('edit-save-cluster');
  await expect(saveCluster.locator('.ant-badge-count')).toHaveText('1'); // the dirty badge counts it
  const reloaded = page.waitForResponse((r) => r.url().includes('/api/v1/map/features') && r.ok());
  await saveCluster.getByRole('button', { name: /Save/ }).click();
  await expect(page.getByText('Saved.')).toBeVisible({ timeout: 15_000 });
  await reloaded;

  // The saved line is then reshaped by finger: touch a vertex and delete it from the bar.
  // Desktop deletes vertices with alt-click, which needs a keyboard the phone has not got.
  await page.getByTestId('edit-tool-strip').getByRole('button', { name: /^Modify/ }).click();
  await tapMap(page, 200, 380);
  await page.getByTestId('map-sketch-bar').getByTestId('sketch-delete-vertex').click();

  // The deletion is an ordinary pending geometry edit, so Save comes back to life for it.
  // Asserted on the button rather than on the dirty badge: the badge from the save above
  // animates away over a few hundred ms, and its lingering "1" answers a text assertion
  // truthfully enough to hide a Delete vertex that did nothing at all.
  await expect(saveCluster.getByRole('button', { name: /Save/ })).toBeEnabled({ timeout: 10_000 });
  const resaved = page.waitForResponse((r) => r.url().includes('/api/v1/map/features') && r.ok());
  await saveCluster.getByRole('button', { name: /Save/ }).click();
  await expect(page.getByText('Saved.').first()).toBeVisible({ timeout: 15_000 });
  await resaved;

  await deleteFeature(page, featureName);
});

test('cancelling a sketch abandons the shape but keeps the tool armed', async ({ page }) => {
  await login(page);

  await armType(page, 'Fracture line / Fault');
  const sketchBar = page.getByTestId('map-sketch-bar');
  await tapMap(page, 150, 300);
  await tapMap(page, 250, 380);
  await expect(sketchBar).toBeVisible();

  await sketchBar.getByTestId('sketch-cancel').click();

  // Nothing was drawn and nothing is pending — but the next tap starts a new line
  // without re-arming, so a mistake costs one button, not the whole setup.
  await expect(page.getByRole('dialog')).toBeHidden();
  await expect(page.getByTestId('edit-save-cluster').getByRole('button', { name: /Save/ })).toBeDisabled();
  await tapMap(page, 150, 300);
  await expect(sketchBar).toBeVisible();
});

test('a measurement is finished from the same sketch bar', async ({ page }) => {
  await login(page);

  // Measuring is a different interaction owned by a different component, but a finger
  // cannot end it either — so the one Finish button has to reach it too. The measuring tools
  // are in the editing bar's strip, behind Edit and Tools on a phone.
  await page.getByTestId('edit-start').click();
  await page.getByTestId('edit-tools').click();
  const strip = page.getByTestId('edit-tool-strip');
  await strip.getByRole('button', { name: 'Measure distance' }).click();
  const sketchBar = page.getByTestId('map-sketch-bar');
  await expect(sketchBar).toBeVisible();

  await tapMap(page, 120, 300);
  await tapMap(page, 260, 400);
  await sketchBar.getByTestId('sketch-finish').click();

  // A finished measurement parks its total in a static tooltip; an unfinished one only
  // ever has the dynamic one that trails the pointer.
  const total = page.locator('.react-geo-measure-tooltip-static');
  await expect(total.first()).toBeVisible({ timeout: 10_000 });
  await expect(total.first()).toContainText(/\d/);

  // Toggling the tool off clears the drawing and retires the bar with it.
  await strip.getByRole('button', { name: 'Measure distance' }).click();
  await expect(sketchBar).toBeHidden();
  await expect(total).toHaveCount(0);
});
