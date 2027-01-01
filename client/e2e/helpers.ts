// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect, type CDPSession, type Locator, type Page } from '@playwright/test';
import { bearerToken } from './rastermapApi.ts';

// Demo credentials/data: `dotnet run -- seed-demo` with the dev admin bootstrap.
// The full OIDC code+PKCE flow runs in the real browser.
export const adminEmail = 'admin@dev.local';
export const adminPassword = 'dev-admin-pass-1';

/**
 * The dialog on top of the page, once it has finished opening.
 *
 * A dialog opens with a zoom: it is put on the page at its full size but transparent, and the zoom
 * from a fifth of that size starts a frame later — many frames later on a busy machine. Playwright
 * finds a button in it visible and still during that wait, so a click made then can be a press on
 * the button and a release, once the zoom has started, on the backdrop the button has shrunk away
 * from. The browser sends that click to neither: the dialog stays open with nothing done and nothing
 * said. So a dialog is pressed in only once its opening motion has ended.
 */
export async function openedDialog(page: Page) {
  const dialog = page.getByRole('dialog');
  await expect(dialog).toBeVisible();
  await expect(dialog).not.toHaveClass(/ant-zoom-(appear|enter)/, { timeout: 15_000 });
  return dialog;
}

/** Waits until every popup and dialog of the page has finished opening. */
async function overlaysOpened(page: Page) {
  await expect(
    page.locator(
      [
        '[class*="ant-zoom-appear"]',
        '[class*="ant-zoom-enter"]',
        '[class*="ant-zoom-big-appear"]',
        '[class*="ant-zoom-big-enter"]',
        '[class*="ant-zoom-big-fast-appear"]',
        '[class*="ant-zoom-big-fast-enter"]',
      ].join(', '),
    ),
  ).toHaveCount(0, { timeout: 15_000 });
}

/**
 * Presses the OK of a confirmation — a Popconfirm beside the button that asked, or a modal — once
 * every overlay on the page has finished opening.
 *
 * A Popconfirm opens with the same zoom a dialog does: its root is put on the page transparent at
 * full size, and the scale animation from nothing starts a frame later, many frames later on a busy
 * machine. Playwright finds the OK button visible and still during that wait, so a click made then
 * is a press on the button and a release on whatever the shrinking popup left under the pointer —
 * and the browser delivers that click to neither. The page stays as it was, no request is sent and
 * nothing says why. So the button is waited for first (the overlay is then on the page), the
 * opening motion of every overlay is waited out, and only then is the button pressed.
 *
 * The check is page-wide on purpose: the same race applies to any confirmation, and an overlay that
 * is still opening is never what a test wants to press into. `scope` narrows which button is pressed
 * when more than one is on the page, the way a plain locator would; it does not narrow the wait.
 * `name` is for a confirmation whose button says something other than OK.
 */
export async function confirmOk(
  page: Page,
  options: { scope?: Page | Locator; exact?: boolean; name?: string } = {},
) {
  const ok = (options.scope ?? page).getByRole('button', {
    name: options.name ?? 'OK',
    ...(options.exact ? { exact: true } : {}),
  });
  await expect(ok).toBeVisible({ timeout: 15_000 });
  await overlaysOpened(page);
  await ok.click();
}

/**
 * Opens a page from one of the side menu's groups, once the group has finished opening.
 *
 * The narrow side menu opens a group as a popup beside itself, with the zoom a dialog has, and an
 * entry pressed during it can lose its click in the same way: the popup closes, the page stays where
 * it was and nothing says why. The entry is waited for first, so that the popup is on the page.
 */
export async function openFromSideMenu(page: Page, group: string, entry: string) {
  await page.getByRole('menuitem', { name: new RegExp(`${group}$`) }).click();
  const item = page.getByRole('menuitem', { name: entry });
  await expect(item).toBeVisible();
  await overlaysOpened(page);
  await item.click();
}

/**
 * Opens the menu behind a button and presses one of its entries, once the menu has finished opening.
 *
 * A menu slides open by growing from no height, and its entries move while it does. A press made then
 * can go down on the entry and come up beside it: the entry has the focus, the menu stays open, and
 * nothing was chosen.
 */
export async function chooseFromMenu(page: Page, button: Locator, entry: string) {
  await button.click();
  const item = page.getByRole('menuitem', { name: entry });
  await expect(item).toBeVisible();
  await expect(page.locator('.ant-dropdown[class*="-enter"], .ant-dropdown[class*="-appear"]')).toHaveCount(0, {
    timeout: 15_000,
  });
  await item.click();
}

/**
 * Opens a folded section of a page by its heading and waits until it has finished unfolding.
 *
 * A section unfolds by growing from no height with its contents clipped. Bringing a control inside
 * it into view scrolls the clipped part as well, and that scroll is taken back as the section grows,
 * so the control moves under the pointer: a press made then goes down on the button and comes up on
 * something else, and the browser delivers a click to neither. Nothing happens and nothing says why.
 */
export async function openSection(page: Page, heading: string) {
  const header = page.locator('.ant-collapse-header', { hasText: heading });
  await header.click();
  await expect(header).toHaveAttribute('aria-expanded', 'true');
  await expect(page.locator('.ant-motion-collapse')).toHaveCount(0);
}

/**
 * Presses one item of a page header's "More" menu: the actions a trip or camp page does not keep
 * in view, Delete always the last of them.
 */
export async function pressMore(page: Page, moreTestId: string, itemTestId: string) {
  await page.getByTestId(moreTestId).click();
  const item = page.getByTestId(itemTestId);
  await expect(item).toBeVisible({ timeout: 15_000 });
  await item.click();
}

/** Confirms a Delete pressed from a "More" menu: a dialog whose button says Delete. */
export async function confirmDelete(page: Page) {
  await confirmOk(page, { scope: page.getByRole('dialog'), name: 'Delete', exact: true });
}

/**
 * Moves a trip or camp through the page's one stage control. Announcing is a button of its own
 * beside it and is pressed directly; every other move is listed under the stage.
 */
export async function moveStage(page: Page, name: string) {
  await page.getByTestId('activity-stage').click();
  const move = page.getByTestId('activity-stage-moves').getByRole('button', { name, exact: true });
  await expect(move).toBeVisible({ timeout: 15_000 });
  await move.click();
}

/**
 * Closes a window the application opened (a pane sent to its own window), and waits a bounded time
 * for it to be gone.
 *
 * Playwright's own close waits until the window's process has let go of everything, and a window
 * holding a 3D scene on this software-rendered graphics stack has been seen to take six minutes
 * over that under a whole run's load — the test then dies on whatever line comes next with the
 * application having done nothing wrong. So the close is started and waited for up to half a
 * minute, which an ordinary close takes a fraction of; past that the window's page has already
 * unloaded and only the browser's teardown is left. Not waiting at all is wrong the other way: a
 * window still running while the test rearranges the workspace writes its own arrangement back.
 */
export async function closeOwnWindow(win: Page) {
  const closing = win.close().catch(() => {});
  await Promise.race([closing, new Promise((resolve) => setTimeout(resolve, 30_000))]);
}

/**
 * Signs in, as the demo administrator unless another account is named. A flow that has to
 * show one person's content to a different person needs a second account, and the sign-in
 * itself is identical for both — only the credentials differ.
 */
export async function login(page: Page, email = adminEmail, password = adminPassword) {
  await page.goto('/');
  // Unauthenticated → OIDC authorize → SPA login page with returnUrl. Bounded: a page that never
  // started redirects nowhere, and without a bound the test waits out its whole time for it —
  // six minutes in the specs that ask for that long — to report the same thing a minute would.
  await page.waitForURL(/\/login\?returnUrl=/, { timeout: 60_000 });
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  // Authorize completes, callback exchanges the code, workspace renders. The wait is generous
  // because signing in is a redirect chain through the server and then a first paint of the
  // map, and every worker in the run starts with one: on a machine running the whole suite in
  // parallel this is the slowest moment of any test, and a tighter bound fails tests that have
  // nothing wrong with them.
  await expect(page.locator('.ol-viewport')).toBeVisible({ timeout: 45_000 });
}

/**
 * Goes to a route by address and waits until the application is really on it.
 *
 * Reaching a route this way is a full sign-in round trip: the session is held in memory, so a
 * hard navigation drops it and the application fetches a new one through the authorization
 * server before it renders anything. Looking for a row before that round trip has finished
 * looks for it on the redirect pages, where it will never be — and because a click waits for
 * its target, the test does not fail at the mistake. It hangs until its whole time is gone and
 * then blames the row.
 */
export async function gotoRoute(page: Page, path: string) {
  await page.goto(path);
  // The address alone cannot say the round trip is over: the page first loads AT the route, finds
  // no session and only then leaves for the authorization server, so a wait on the address can be
  // satisfied before the trip has even begun. The application's frame can say it — it is drawn
  // only for a signed-in session, on every route this is used for.
  await expect(page.getByTestId('app-sider')).toBeAttached({ timeout: 60_000 });
  // A query string is part of what was asked for, not of the route arrived at.
  const pathname = new URL(path, 'http://route.invalid').pathname;
  await page.waitForURL((url) => url.pathname === pathname, { timeout: 60_000 });
}

/**
 * A feature type's entry in the edit toolbar's palette — not a toolbar shortcut pinned for the same
 * type, which carries the same name. Pinned types are kept with the account, so a shortcut another
 * spec pinned for the administrator can be on screen while this one runs.
 */
export function paletteEntry(page: Page, typeName: string) {
  return page.getByRole('button', { name: typeName }).and(page.locator('.feature-palette-item'));
}

/**
 * A spot on the workspace map that no other worker is using.
 *
 * Features are drawn on the shared demonstration map and selected again by clicking where they were
 * drawn, so two tests that save a feature at the same pixel at the same time select each other's:
 * the panel then names a feature the test never made. Tests that run at once are on different
 * workers, so the worker's index is what separates them — a grid thirty pixels apart, wider than a
 * point's hit area, inside the part of the map no dock or toolbar covers.
 */
export function ownMapPoint(parallelIndex: number): { x: number; y: number } {
  return { x: 330 + (parallelIndex % 8) * 30, y: 230 + (Math.floor(parallelIndex / 8) % 3) * 30 };
}

/** A named overlay row in the layer composer tree (left dock). */
export function overlayTreeNode(page: Page, name: string) {
  return page.locator('.layer-composer .ant-tree-treenode').filter({ hasText: name });
}

/**
 * Removes a surface feature through the registry table — cleanup for flows that save one.
 *
 * The registry shows a page at a time, so the row is narrowed to by name first: whether it
 * happens to be on the first page is a fact about how many other features sort ahead of it,
 * not about the one being removed.
 */
export async function deleteFeature(page: Page, featureName: string) {
  await page.goto('/features');
  // The pointer does not move when a page does. Whatever was last clicked leaves the virtual
  // mouse at those coordinates, and if this page happens to put its export button there, the
  // menu opens on hover and covers the table underneath — so the row's own delete button is
  // clicked at, retried against the menu, and the test's clock runs out on a cleanup step that
  // has nothing to do with what it is cleaning up. Parking the pointer in the corner first is
  // the whole fix; nothing about the application is involved.
  await page.mouse.move(0, 0);
  await page.getByPlaceholder('Search by name').fill(featureName);
  const row = page.getByRole('row', { name: new RegExp(featureName) });
  await expect(row).toBeVisible({ timeout: 15_000 });
  await row.getByRole('button', { name: 'delete' }).click();
  await confirmOk(page);
  await expect(page.getByText('Deleted.')).toBeVisible({ timeout: 15_000 });
}

/**
 * Puts the workspace map over the demo cave. Search cannot do this: its results carry no
 * coordinates by design, so picking one opens the record instead of moving the map. The
 * feature list's "show on map" fits the map to the row's geometry and goes there.
 */
export async function centreOnDemoCave(page: Page) {
  await page.goto('/features');
  await page.getByPlaceholder('Search by name').fill('Peștera Demo Mare');
  const row = page.getByRole('row', { name: /Peștera Demo Mare/ });
  await expect(row).toBeVisible({ timeout: 15_000 });
  // Icon-only antd button: its accessible name is the label it is given.
  await row.getByRole('button', { name: 'Show on map' }).click();
  await expect(page.locator('.map-canvas')).toBeVisible({ timeout: 15_000 });
}

/** Where the workspace map looks, and how closely. */
export interface MapCamera {
  lat: number;
  lon: number;
  zoom: number;
}

/**
 * The map's address with its camera somewhere, in the form the map reads from its hash.
 *
 * Signing in again carries the hash through, so this can be gone to like any other route. A
 * camera put somewhere this way is known exactly, which one read back off a map still moving is
 * not.
 */
export function mapAddress({ lat, lon, zoom }: MapCamera): string {
  return `/map#${zoom.toFixed(2)}/${lat.toFixed(5)}/${lon.toFixed(5)}`;
}

/**
 * Where on the page the map draws a place, for a camera put there by `mapAddress`.
 *
 * The map keeps its own objects to itself, so a test cannot ask it where something is. It does
 * not have to: the projection is the web's ordinary one, the camera is the middle of the map's
 * box, and each step of zoom halves the ground a pixel covers.
 */
export async function pixelOnMap(page: Page, camera: MapCamera, lat: number, lon: number) {
  const box = (await page.locator('.ol-viewport').boundingBox())!;
  const halfTheWorld = 20037508.342789244;
  const metresPerPixel = (2 * halfTheWorld) / 256 / 2 ** camera.zoom;
  const east = (degrees: number) => (degrees * halfTheWorld) / 180;
  const north = (degrees: number) =>
    (Math.log(Math.tan(((90 + degrees) * Math.PI) / 360)) * halfTheWorld) / Math.PI;
  return {
    x: box.x + box.width / 2 + (east(lon) - east(camera.lon)) / metresPerPixel,
    y: box.y + box.height / 2 - (north(lat) - north(camera.lat)) / metresPerPixel,
  };
}

// Where the demonstration data puts the main entrance of Peștera Demo Mare.
const DEMO_CAVE_ENTRANCE = { lat: 45.5312, lon: 25.4472 };
// Far enough back that the server aggregates: it hands the map clusters below zoom eleven, in
// cells some fifty kilometres across at this one, which holds every demonstration cave near here.
const CLUSTERED_ZOOM = 7;

/**
 * Puts the map over the demonstration cave at a zoom where its entrances are one cluster, and
 * answers where on the page that cluster is drawn.
 *
 * By address, so the camera is known exactly, and the cluster is then found from what the server
 * said it drew. It used to be taken to be under the middle of the screen, which held only while the
 * demonstration caves were alone out there: the day another spec left a cave eleven kilometres off,
 * the cluster's centre moved and the middle of the screen was a different cave. Nor can the zoom be
 * reached by pressing Zoom out so many times: a press that arrives while the map is still moving
 * counts from wherever it has got to, so the same dozen presses end at one zoom on a quiet machine
 * and several further out on a busy one.
 */
export async function overDemoCaveCluster(page: Page): Promise<{ x: number; y: number }> {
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
  return pixelOnMap(page, camera, cluster.lat, cluster.lon);
}

/** Taps the map at a viewport-relative point, the way a finger places a vertex. */
export async function tapMap(page: Page, x: number, y: number) {
  const box = (await page.locator('.map-canvas').boundingBox())!;
  await page.touchscreen.tap(box.x + x, box.y + y);
}

/**
 * Presses and holds the map, the gesture that opens the context menu on a phone.
 *
 * Dispatched rather than performed with a real touch: a genuine hold makes Android
 * Chromium raise its own `contextmenu`, which would prove nothing about the timer the app
 * has to run for iOS Safari — where no such event ever arrives. This drives that timer.
 * The threshold and cancel rules themselves are unit-tested with a fake clock.
 */
export async function longPressMap(page: Page, x: number, y: number) {
  // The listener sits on OL's viewport; the canvas element below it would not bubble up.
  const viewport = page.locator('.ol-viewport');
  const box = (await viewport.boundingBox())!;
  const at = { pointerType: 'touch', isPrimary: true, clientX: box.x + x, clientY: box.y + y };
  await viewport.dispatchEvent('pointerdown', at);
  // Held until the app's own timer has opened the menu, which is what makes the press a long one.
  await expect(page.getByRole('menuitem', { name: 'Copy coordinates' })).toBeVisible();
  await viewport.dispatchEvent('pointerup', at);
}

/**
 * Waits until the scene is drawing and a load of its cave data has started and answered. A test
 * that slows the page on purpose passes a longer patience; the default is for a page running at
 * the machine's speed.
 *
 * "Not loading" alone is not enough: it is also what the view says in the moment between the scene
 * starting and its first load going out, and a test that went on from there would be looking at a
 * view with nothing in it yet.
 */
export async function waitForScene3dReady(page: Page, timeout = 30_000) {
  // The engine owns the canvas inside our element; its presence is the scene having started.
  await expect(page.getByTestId('scene3d-container').locator('canvas').first()).toBeAttached({
    timeout,
  });
  await expect(page.getByText('The 3D view could not be started')).toHaveCount(0);
  await expect(page.getByTestId('scene3d-data')).toHaveAttribute('data-loaded', 'true', { timeout });
  await expect(page.getByTestId('scene3d-data')).toHaveAttribute('data-loading', 'false', {
    timeout,
  });
}

/** Opens the 3D route on its opening view and waits for it. */
export async function openScene3d(page: Page) {
  await page.goto('/map3d');
  await waitForScene3dReady(page);
}

/**
 * Opens the scene looking straight down at a place, through the address bar the view honours.
 *
 * The blank page in the middle is not ceremony. The position is read out of the address bar when
 * the scene is built, and changing only the hash of the page already open is a navigation within
 * the same document: nothing reloads, the camera stays where it was, and the view goes on showing
 * — and asking the server about — somewhere else entirely.
 */
export async function openScene3dAt(page: Page, lat: number, lon: number) {
  await page.goto('about:blank');
  await page.goto(`/map3d#3d/${lat.toFixed(5)}/${lon.toFixed(5)}/900/0.0/-90.0`);
  await waitForScene3dReady(page);
}

/** The scene's drawing surface, which is the element every 3D gesture is measured against. */
export function scene3dSurface(page: Page) {
  return page.getByTestId('scene3d-surface');
}

/** Taps the scene at a point measured from the top left of its drawing surface. */
export async function tapScene3d(page: Page, x: number, y: number) {
  const box = (await scene3dSurface(page).boundingBox())!;
  await page.touchscreen.tap(box.x + x, box.y + y);
}

// ---- gestures a finger makes, and why they are not made with the mouse ------
//
// Playwright's public touch API is a tap and nothing else. Reaching for `page.mouse` to make up
// the difference does NOT work here and passes while doing nothing: a touch-enabled browser
// context does not turn injected mouse input into touch, so `page.mouse.down/move/up` produce
// pointer events of type `mouse` even on a phone profile — verified against the browser this
// suite runs. The engine branches on exactly that field before it does anything else, so a drag
// made that way is driven through the desktop path, which the desktop project already covers.
// What would go untested is everything that only a real touch sequence exercises: the engine's
// own bookkeeping of which finger is which, the gestures that need two of them, and — the reason
// this matters most — whether the browser hands the gesture to the page at all rather than taking
// it as a scroll, which is decided by a `touch-action` rule that mouse input is not subject to.
//
// So these speak to the browser's input pipeline directly, which is the same route the tap above
// already takes and the only one that produces genuine touch pointers. Two consequences: this is
// a chromium-only facility and must not be used from a WebKit project, and the coordinates are
// viewport pixels exactly as the tap's are.

/** One touch point, in the shape the browser's input pipeline expects. */
function finger(x: number, y: number) {
  return { x, y, radiusX: 12, radiusY: 12, force: 1 };
}

/**
 * How long the fingers rest where they finished before they are lifted, and how many times that
 * resting position is repeated.
 *
 * A gesture that ENDS AT SPEED is not the same input as one that comes to rest first, and the
 * difference is not cosmetic. Moves injected one after another arrive microseconds apart, so a
 * release straight after the last of them reads as an enormous velocity, the browser starts a fling
 * from it, and the NEXT TAP — anywhere on the page, on any element, however long afterwards — is
 * eaten to stop that fling instead of being delivered as a press. What that looks like from here is
 * a button that reports every pointer and touch event of a tap and no `click` at all, so nothing
 * bound to a click runs and the panel it opens never appears. Measured, sideways, dragging the
 * scene and then tapping a button: released at speed, six taps in ten were lost; rested first,
 * none of ten were. Waiting after the release does not help — a fling is not a timer, it is
 * cancelled by the tap. Resting first is also simply what a finger does.
 *
 * The rest is written into the times the events carry, not waited out. The browser reads a
 * gesture's speed off those times rather than off when the events happened to arrive, so a rest
 * stated there is the same rest to it, and it is the same length on a loaded machine as on an idle
 * one.
 */
const GESTURE_REST_MILLISECONDS = 60;
const GESTURE_REST_SAMPLES = 2;
/** The time between two moves of a stepped gesture: how often a 60 Hz touch screen reports. */
const GESTURE_STEP_MILLISECONDS = 16;

/**
 * The times one gesture's events carry, in the seconds the browser's input protocol takes.
 *
 * Laid out in the past and ending now. A time ahead of the clock would put whatever the test does
 * next — the tap that follows a drag, above all — before the end of this gesture, and the browser
 * would read the two out of order.
 */
function gestureClock(steps: number) {
  let at =
    Date.now() -
    steps * GESTURE_STEP_MILLISECONDS -
    (GESTURE_REST_SAMPLES + 1) * GESTURE_REST_MILLISECONDS;
  return (after: number) => {
    at += after;
    return at / 1000;
  };
}

/**
 * Drags one finger across the scene, stepped, from one point to another.
 *
 * Both points are measured from the top left of the drawing surface. Stepped because a gesture is
 * read out of a sequence of moves: one jump from corner to corner is not a drag to anything.
 */
export async function dragScene3dWithFinger(
  page: Page,
  from: { x: number; y: number },
  to: { x: number; y: number },
  steps = 10,
) {
  const box = (await scene3dSurface(page).boundingBox())!;
  const clock = gestureClock(steps);
  const cdp = await page.context().newCDPSession(page);
  try {
    await cdp.send('Input.dispatchTouchEvent', {
      type: 'touchStart',
      touchPoints: [finger(box.x + from.x, box.y + from.y)],
      timestamp: clock(0),
    });
    for (let step = 1; step <= steps; step += 1) {
      const fraction = step / steps;
      await cdp.send('Input.dispatchTouchEvent', {
        type: 'touchMove',
        touchPoints: [
          finger(
            box.x + from.x + (to.x - from.x) * fraction,
            box.y + from.y + (to.y - from.y) * fraction,
          ),
        ],
        timestamp: clock(GESTURE_STEP_MILLISECONDS),
      });
    }
    await restAndLift(cdp, clock, () => [finger(box.x + to.x, box.y + to.y)]);
  } finally {
    await cdp.detach();
  }
}

/**
 * Holds the fingers still where the gesture left them, then lifts them.
 *
 * The extra samples are what make the browser read the release as still rather than fast; see
 * `GESTURE_REST_MILLISECONDS`.
 */
async function restAndLift(
  cdp: CDPSession,
  clock: (after: number) => number,
  at: () => ReturnType<typeof finger>[],
): Promise<void> {
  for (let sample = 0; sample < GESTURE_REST_SAMPLES; sample += 1) {
    await cdp.send('Input.dispatchTouchEvent', {
      type: 'touchMove',
      touchPoints: at(),
      timestamp: clock(GESTURE_REST_MILLISECONDS),
    });
  }
  await cdp.send('Input.dispatchTouchEvent', {
    type: 'touchEnd',
    touchPoints: [],
    timestamp: clock(GESTURE_REST_MILLISECONDS),
  });
}

/**
 * Pinches two fingers together or apart about the middle of the scene, which is how a phone zooms.
 *
 * `from` and `to` are how far apart the two fingers are, in pixels; apart is a zoom in. This is the
 * one gesture with no mouse equivalent at all, so nothing else in the suite can stand in for it.
 */
export async function pinchScene3d(page: Page, from: number, to: number, steps = 10) {
  const box = (await scene3dSurface(page).boundingBox())!;
  const middle = { x: box.x + box.width / 2, y: box.y + box.height / 2 };
  const pair = (gap: number) => [
    finger(middle.x - gap / 2, middle.y),
    finger(middle.x + gap / 2, middle.y),
  ];
  const clock = gestureClock(steps);
  const cdp = await page.context().newCDPSession(page);
  try {
    await cdp.send('Input.dispatchTouchEvent', {
      type: 'touchStart',
      touchPoints: pair(from),
      timestamp: clock(0),
    });
    for (let step = 1; step <= steps; step += 1) {
      await cdp.send('Input.dispatchTouchEvent', {
        type: 'touchMove',
        touchPoints: pair(from + ((to - from) * step) / steps),
        timestamp: clock(GESTURE_STEP_MILLISECONDS),
      });
    }
    await restAndLift(cdp, clock, () => pair(to));
  } finally {
    await cdp.detach();
  }
}

// ---- watching the scene draw ------------------------------------------------
//
// Counting what the 3D view draws from a test is harder than it looks, and the obvious way is
// wrong. Importing the scene module inside `page.evaluate` and taking a hold on "the" scene does
// NOT join the one the application is running: the development server hands the test a second
// instance of the module, whose singleton is its own, so the hold builds a SECOND drawing context
// inside the same element. Measured: one canvas in the surface before, two after acquiring, one
// again after releasing. Every number taken that way describes a scene that was built for the
// measurement and torn down after it — including, memorably, a steady five frames a second of
// "idle" cost that was entirely the second scene starting up over and over.
//
// So nothing here reaches for the module. The instrument is the graphics context itself: every
// draw the engine issues goes through one of four calls, and counting them needs no cooperation
// from the application, no module identity and no second scene. Zero draw calls is zero frames.

/**
 * Starts counting draw calls, before any application code runs.
 *
 * Must be called before the page is navigated — it patches the prototype the engine's context will
 * inherit from, and a context created earlier keeps the original methods.
 */
export async function watchScene3dDrawing(page: Page) {
  await page.addInitScript(() => {
    const counter = { calls: 0 };
    (window as unknown as { __drawCalls: { calls: number } }).__drawCalls = counter;
    const prototype = WebGL2RenderingContext.prototype as unknown as Record<string, unknown>;
    for (const name of [
      'drawElements',
      'drawArrays',
      'drawElementsInstanced',
      'drawArraysInstanced',
    ]) {
      const original = prototype[name];
      if (typeof original === 'function') {
        prototype[name] = function patched(this: unknown, ...args: unknown[]) {
          counter.calls += 1;
          return (original as (...a: unknown[]) => unknown).apply(this, args);
        };
      }
    }
  });
}

/** Draw calls issued over a span of time. Requires `watchScene3dDrawing` before the navigation. */
export async function countScene3dDrawCalls(page: Page, milliseconds: number): Promise<number> {
  return page.evaluate(async (duration) => {
    const counter = (window as unknown as { __drawCalls?: { calls: number } }).__drawCalls;
    if (!counter) {
      throw new Error('draw calls are not being watched; call watchScene3dDrawing first');
    }
    const before = counter.calls;
    await new Promise((resolve) => setTimeout(resolve, duration));
    return counter.calls - before;
  }, milliseconds);
}

/**
 * Waits until the scene has stopped drawing.
 *
 * Opening the view is not idle and is not meant to be: the loader answers, the batches go to the
 * renderer and each of them asks for the frame that shows it, and a second load follows the first
 * because the opening flight settles the camera. Waiting a fixed number of seconds races that and
 * measures the burst instead of the rest.
 */
export async function waitForScene3dQuiet(page: Page, timeoutMilliseconds = 60_000) {
  const deadline = Date.now() + timeoutMilliseconds;
  for (;;) {
    if ((await countScene3dDrawCalls(page, 3_000)) === 0) {
      return;
    }
    if (Date.now() > deadline) {
      throw new Error('the 3D scene never stopped drawing');
    }
  }
}

/**
 * A named, individually served entrance out of the seeded data, with where it is.
 *
 * Read out of the response the application itself asked for rather than written down here, so this
 * does not need editing every time the demo data changes — and read from the application's own
 * request rather than a request of this test's, because the endpoint wants the session's bearer
 * token and only the running application is holding one.
 *
 * The list is watched at a close zoom, where the server serves entrances one by one. At anything
 * wider it aggregates them into counted cells, and a cell has no name for a label to be checked
 * against.
 *
 * `nothingDrawnOver` is for a test that clicks the middle of a scene opened over the entrance and
 * expects the entrance to be what it picks. A cave with a survey has its centerline drawn from its
 * entrance — the seeded demo survey starts at the demo cave's main entrance, and other specs of a
 * whole run upload surveys and walls of their own — so a click there can land on the line or the
 * walls instead, and which entrance a run chose would decide whether the test passed. With it set,
 * an entrance that has a centerline or walls near it is passed over for the next most isolated.
 */
export async function entranceToPick(page: Page, { nothingDrawnOver = false } = {}) {
  interface Entrance {
    geometry: { type: string; coordinates: number[] };
    properties: Record<string, unknown>;
  }
  const named: Entrance[] = [];
  page.on('response', (response) => {
    if (!response.url().includes('/api/v1/map/cave-entrances') || !response.ok()) {
      return;
    }
    void response
      .json()
      .then((collection: { features?: Entrance[] }) => {
        for (const feature of collection.features ?? []) {
          if (
            feature.properties.cluster !== true &&
            feature.geometry.type === 'Point' &&
            typeof feature.properties.name === 'string' &&
            feature.properties.name !== ''
          ) {
            named.push(feature);
          }
        }
      })
      .catch(() => {
        // A response that cannot be read is simply not a source of entrances.
      });
  });

  // Read off the FLAT map rather than the 3D view, and framed by the demo cave's own geometry
  // rather than by a position written down here. Both matter: the 3D view's box is sized from its
  // viewport, so a phone asks about a patch of ground small enough to miss an entrance a desktop
  // would have found, and the wider views the server answers with counted cells instead of names.
  // Fitting the map to the cave puts the camera where the entrances certainly are, at whatever
  // size the screen happens to be.
  await centreOnDemoCave(page);
  await expect
    .poll(() => named.length, {
      timeout: 30_000,
      message: 'the seeded demo data served no individually named entrance to pick',
    })
    .toBeGreaterThan(0);

  // The most isolated entrance, not whichever one arrived first.
  //
  // Which entrance arrives first depends on the order the responses land, so taking the first
  // returns a different place from run to run and makes every assertion about the name downstream
  // of a race. Farthest from any other is a property of the data rather than of the network, so it
  // names the same place every run — and it is the one worth choosing on its own merits, because
  // entrances are grouped server-side by how much ground is on screen and an entrance with a close
  // neighbour is served by name at one size and as a count at another.
  const unique = [...new Map(named.map((f) => [f.geometry.coordinates.join(), f])).values()];
  const distanceToNearestOther = (feature: Entrance) =>
    Math.min(
      ...unique
        .filter((other) => other !== feature)
        // Raw degrees are enough to rank: every candidate sits in one demo dataset, so the
        // latitude scaling that would matter across a continent is the same for all of them.
        .map((other) =>
          Math.hypot(
            other.geometry.coordinates[0] - feature.geometry.coordinates[0],
            other.geometry.coordinates[1] - feature.geometry.coordinates[1],
          ),
        ),
      Number.POSITIVE_INFINITY,
    );
  // Ties are broken by coordinates, so equal isolation cannot reintroduce the arrival order.
  const ranked = unique
    .map((candidate) => ({ candidate, isolation: distanceToNearestOther(candidate) }))
    .sort(
      (a, b) =>
        b.isolation - a.isolation ||
        a.candidate.geometry.coordinates.join().localeCompare(b.candidate.geometry.coordinates.join()),
    )
    .map(({ candidate }) => candidate);
  let feature = ranked[0];
  if (nothingDrawnOver) {
    let clear: Entrance | undefined;
    for (const candidate of ranked) {
      if (!(await surveyDrawnNear(page, candidate.geometry.coordinates))) {
        clear = candidate;
        break;
      }
    }
    // A short, wide screen framed on the demo cave can be served a single named entrance — the
    // cave's own, which its survey starts from — with every other one counted into a cell. The
    // neighbourhood is then asked for directly, at a zoom where the server names entrances one by
    // one, nearest first so the same run picks the same place.
    let asked = 0;
    if (!clear && ranked.length > 0) {
      const [lon, lat] = ranked[0].geometry.coordinates;
      const reach = 0.05;
      const bbox = [lon - reach, lat - reach, lon + reach, lat + reach].map((n) => n.toFixed(5)).join(',');
      const response = await page.request.get(`/api/v1/map/cave-entrances?bbox=${bbox}&zoom=16`, {
        headers: { Authorization: `Bearer ${await bearerToken(page)}` },
      });
      expect(response.ok(), `the entrances near the demo cave answered ${response.status()}`).toBeTruthy();
      const nearby = (((await response.json()) as { features?: Entrance[] }).features ?? [])
        .filter(
          (f) =>
            f.properties.cluster !== true &&
            f.geometry.type === 'Point' &&
            typeof f.properties.name === 'string' &&
            f.properties.name !== '',
        )
        .map((f) => ({
          f,
          distance: Math.hypot(f.geometry.coordinates[0] - lon, f.geometry.coordinates[1] - lat),
        }))
        .sort((a, b) => a.distance - b.distance || a.f.geometry.coordinates.join().localeCompare(b.f.geometry.coordinates.join()))
        .map(({ f }) => f);
      asked = nearby.length;
      for (const candidate of nearby) {
        if (!(await surveyDrawnNear(page, candidate.geometry.coordinates))) {
          clear = candidate;
          break;
        }
      }
    }
    expect(
      clear,
      `every one of the ${ranked.length} named entrances served, and the ${asked} named around them, ` +
        'has a survey drawn over it',
    ).toBeDefined();
    feature = clear!;
  }
  return {
    lon: feature.geometry.coordinates[0],
    lat: feature.geometry.coordinates[1],
    name: feature.properties.name as string,
  };
}

/**
 * Whether the 3D scene would draw a survey within about a hundred metres of a point: a centerline
 * of any cave, or a cave's walls. Asked of the same endpoints the scene loads them from, as the
 * signed-in person, so it answers for exactly what that person's scene would show.
 *
 * A hundred metres is far wider than a click's reach from a camera 900 m up, so a line passing just
 * beside the entrance counts as well as one that starts on it.
 */
async function surveyDrawnNear(page: Page, [lon, lat]: number[]): Promise<boolean> {
  const reach = 0.001;
  const bbox = [lon - reach, lat - reach, lon + reach, lat + reach].map((n) => n.toFixed(5)).join(',');
  const headers = { Authorization: `Bearer ${await bearerToken(page)}` };
  const read = async <T>(path: string): Promise<T> => {
    const response = await page.request.get(path, { headers });
    expect(response.ok(), `GET ${path} answered ${response.status()}`).toBeTruthy();
    return (await response.json()) as T;
  };
  const lines = await read<{ features: unknown[]; withheldCount: number }>(
    `/api/v1/map/cave-centerlines?bbox=${bbox}&zoom=17&z=true`,
  );
  const walls = await read<{ total: number }>(`/api/v1/map/cave-meshes?bbox=${bbox}`);
  return lines.features.length > 0 || lines.withheldCount > 0 || walls.total > 0;
}

/**
 * Chooses the cave form's type by its name, in the type list's own open dropdown, and reads the
 * choice back off the field.
 *
 * Named rather than "the first option on the page": another select's list left open, or a type
 * list whose order changes, would otherwise hand the cave whichever option happened to come
 * first. The default is the seeded "Cave", whose name is the same in every interface language.
 */
export async function pickCaveType(page: Page, name = 'Cave') {
  const field = page.getByLabel('Type', { exact: true });
  await field.click();
  const literal = name.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  await page
    .locator('.ant-select-dropdown:visible .ant-select-item-option')
    .filter({ hasText: new RegExp(`^${literal}$`) })
    .click();
  await expect(page.locator('.ant-form-item').filter({ has: field }).locator('.ant-select-content')).toHaveText(name);
}

/**
 * Chooses an option of a select by walking the keyboard highlight to it and taking it with Enter.
 *
 * The option lists commit on mousedown, so a click that straddles a re-render selects nothing and
 * the control quietly keeps what it had — and the failure then surfaces much later, as whatever
 * the choice was meant to cause not happening. The open list is waited for before any key is
 * pressed, because a key pressed into a list that has not opened moves a highlight over nothing.
 * Walked to rather than counted to: which row an option sits on is a fact about the vocabulary,
 * and a fixed number of presses would choose its neighbour the day the vocabulary grows. The
 * choice is read back off the control, so a lost one fails here, at its cause.
 */
export async function chooseOption(
  page: Page,
  select: ReturnType<Page['locator']>,
  label: string,
) {
  await select.click();
  // The whole label and nothing else: "Coming" must not also find "Not coming".
  const literal = label.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  const option = page
    .locator('.ant-select-dropdown:visible .ant-select-item-option')
    .filter({ hasText: new RegExp(`^${literal}$`) });
  await expect(option).toBeVisible({ timeout: 15_000 });
  // Counted rather than read off the option: a list longer than its window keeps only the rows in
  // view, so on the way round to a row above the starting one that row is not on the page for a while.
  const active = page.locator('.ant-select-dropdown:visible .ant-select-item-option-active');
  const highlighted = option.and(active);
  for (let step = 0; step < 60; step++) {
    if ((await highlighted.count()) > 0) {
      break;
    }
    // One press at a time: on a busy machine a second press can land before the first has been
    // drawn, and the highlight then walks past the row without ever being seen on it.
    const before = (await active.allTextContents()).join('|');
    await page.keyboard.press('ArrowDown');
    await expect
      .poll(async () => (await active.allTextContents()).join('|'), { timeout: 2_000 })
      .not.toBe(before)
      // A list of one row keeps its highlight where it is.
      .catch(() => undefined);
  }
  await expect(option).toHaveClass(/ant-select-item-option-active/);
  await page.keyboard.press('Enter');
  await expect(select).toContainText(label);
}

/**
 * An option of a trip-listing facet that leaves some of the trips and not all of them, as the label
 * it is offered under and the count that label promises.
 *
 * Not simply the first option: on an archive where every trip shares a value, choosing it leaves
 * everything, and the listing then agrees with the promised count whether the filter was applied or
 * ignored — a check that passes either way. Read off the open list and closed again, so that the
 * choice itself can go through `chooseOption` and be read back off the control.
 */
export async function narrowingFacetOption(
  page: Page,
  facet: ReturnType<Page['locator']>,
  overall: number,
): Promise<{ label: string; count: number }> {
  await facet.click();
  const options = page.locator('.ant-select-dropdown:visible .ant-select-item-option');
  await expect(options.first()).toBeVisible({ timeout: 15_000 });
  const labels = (await options.allTextContents()).map((label) => label.trim());
  await page.keyboard.press('Escape');
  await expect(page.locator('.ant-select-dropdown:visible')).toHaveCount(0);
  for (const label of labels) {
    const count = Number((label.match(/\((\d+)\)$/) ?? [])[1]);
    if (count > 0 && count < overall) {
      return { label, count };
    }
  }
  throw new Error(`No option of this facet leaves some but not all of the ${overall} trips: ${labels.join(', ')}`);
}

/**
 * The surface-feature registry narrowed to one name, and the row that name leaves.
 *
 * The registry shows a page at a time, newest first, so whether a row is on screen without
 * narrowing is a fact about how many features were made after it — and in a whole run of the
 * suite dozens are, which is how a row of the demonstration data that every spec finds when run
 * alone is not there for the spec that runs fiftieth. A flow that looks a feature up narrows to
 * it first; whether the row is then there is for the flow to say.
 */
export async function registryRow(page: Page, name: string) {
  await page.goto('/features');
  await page.getByPlaceholder('Search by name').fill(name);
  return page.getByRole('row', { name: new RegExp(name.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')) });
}

/**
 * Opens a cave from the registry, narrowing the registry to its name first.
 *
 * The registry lists twenty caves at a time by name, and nearly every cave this suite makes is
 * called "E2E …", which sorts ahead of the demonstration caves. Run alone, a spec finds
 * "Peștera Demo Mare" on the first page; run after the specs that leave caves behind, it waits two
 * minutes for a name that is on the second. Narrowing first makes which page a cave is on nobody's
 * business.
 */
export async function openCaveFromRegistry(page: Page, name: string) {
  await gotoRoute(page, '/caves');
  await page.getByPlaceholder('Search name or toponym…').fill(name);
  await page.getByText(name).click();
}

/**
 * Searches the trip list for `word` and proves the server's answer to that search holds no trip.
 *
 * A row count of zero alone is no proof: a freshly opened list has no rows while its first request
 * is still on its way, so the count is zero before anything has been asked. The answer waited for
 * is the one asked with this search, and its items must be empty before the rows are counted.
 */
export async function searchFindsNoTrip(page: Page, word: string) {
  const answered = page.waitForResponse(
    (response) => {
      const url = new URL(response.url());
      return response.request().method() === 'GET'
        && url.pathname.replace(/\/$/, '') === '/api/v1/trip-logs'
        && url.searchParams.get('search') === word;
    },
    { timeout: 20_000 },
  );
  await page.getByPlaceholder('Search by title…').fill(word);
  const response = await answered;
  expect(response.ok()).toBe(true);
  expect((await response.json()).items).toEqual([]);
  await expect(page.getByTestId('trip-list-empty')).toBeVisible({ timeout: 15_000 });
}

/**
 * Searches the feature list for a name and waits for the server's answer to that exact search,
 * then asserts the answer is empty and the table shows no row for it. An empty or still-loading
 * table satisfies "no rows" on its own, so a check written only against the table passes before
 * the search has run — and passes for an undo that took nothing back.
 */
export async function searchFindsNoFeature(page: Page, name: string) {
  // The search reaches the list's address as a filter document first and the request carries
  // that same document, so the answer to wait for is the one asked under the address the page
  // shows. Before anything is typed the address has no filter, so the first load never matches.
  const answered = page.waitForResponse(
    (response) => {
      const url = new URL(response.url());
      const shown = new URL(page.url()).searchParams.get('filter');
      return response.request().method() === 'GET'
        && url.pathname.replace(/\/$/, '') === '/api/v1/features'
        && shown !== null
        && url.searchParams.get('filter') === shown;
    },
    { timeout: 20_000 },
  );
  await page.getByPlaceholder('Search by name').fill(name);
  const response = await answered;
  expect(response.ok()).toBe(true);
  expect((await response.json()).items).toEqual([]);
  await expect(page.getByRole('row', { name: new RegExp(name) })).toHaveCount(0);
}
