// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect, type BrowserContext, type Page } from '@playwright/test';

/**
 * The second viewer's controllers, as the pages of a browser context mount them, for a spec that
 * must read what only the viewer knows — where its camera is, which station was marked on it, what
 * its strip's control for the whole interface handed over.
 *
 * The library is served unchanged except for its few-hundred-byte entry module, whose `mount` is
 * wrapped on its way to the page: every controller it answers is kept on the page's
 * `window.__lochviewers`, its `markStation` calls recorded with their answers, and the last
 * `fullInterface` request it raised kept. Nothing of the application is changed, and no state of
 * the viewer is written anywhere the application could read it.
 */

/** What one wrapped controller recorded. */
export interface RecordedViewer {
  marks: { ref: string; ok: boolean }[];
  fullInterface: unknown;
}

const ENTRY = '**/dankez-caveview/lib/*/lochviewer.js';

/** Wraps the library's `mount` for every page of `context`, popups included. */
export async function recordLochViewers(context: BrowserContext) {
  await context.route(ENTRY, async (route) => {
    const response = await route.fetch();
    const source = await response.text();
    const wrapped = source.replace(/export\{([^}]*)\b(\w+) as mount\b([^}]*)\}/, (_all, before: string, inner: string, after: string) =>
      [
        `const __mount=(...a)=>{const c=${inner}(...a);`,
        'const r={marks:[],fullInterface:null};c.__recorded=r;',
        'const m=c.markStation.bind(c);c.markStation=(ref)=>{const ok=m(ref);r.marks.push({ref:String(ref),ok});return ok;};',
        "c.on('fullInterface',(e)=>{r.fullInterface=e;});",
        '(window.__lochviewers??=[]).push(c);return c;};',
        `export{${before}__mount as mount${after}}`,
      ].join(''),
    );
    expect(wrapped, 'the library\'s entry module no longer exports `mount` in a form this helper can wrap').not.toBe(source);
    await route.fulfill({ response, body: wrapped, contentType: 'text/javascript' });
  });
}

type Pose = { azimuth: number; polar: number; zoom: number; target: { x: number; y: number; z: number }; projection: string };

/** The camera of the last viewer mounted on `page`, or null. */
export async function lastCamera(page: Page): Promise<Pose | null> {
  return page.evaluate(() => {
    const all = (window as unknown as { __lochviewers?: { getCamera(): unknown }[] }).__lochviewers ?? [];
    return (all.at(-1)?.getCamera() ?? null) as Pose | null;
  });
}

/** What the last viewer mounted on `page` recorded. */
export async function lastRecorded(page: Page): Promise<RecordedViewer | null> {
  return page.evaluate(() => {
    const all = (window as unknown as { __lochviewers?: { __recorded: RecordedViewer }[] }).__lochviewers ?? [];
    return all.at(-1)?.__recorded ?? null;
  });
}

/** How many viewers were mounted on `page`. */
export async function viewersMounted(page: Page): Promise<number> {
  return page.evaluate(() => ((window as unknown as { __lochviewers?: unknown[] }).__lochviewers ?? []).length);
}

/** Calls the last viewer's `resetView()` and answers the camera once it has settled. */
export async function cameraAfterReset(page: Page): Promise<Pose | null> {
  await page.evaluate(() => {
    const all = (window as unknown as { __lochviewers?: { resetView(): Promise<unknown> | void }[] }).__lochviewers ?? [];
    return Promise.resolve(all.at(-1)?.resetView()).catch(() => undefined);
  });
  return settledCamera(page);
}

/** The last viewer's camera once two reads two seconds apart agree: a flight or a resize is over. */
export async function settledCamera(page: Page): Promise<Pose | null> {
  let last = await lastCamera(page);
  for (let i = 0; i < 30; i += 1) {
    await page.waitForTimeout(2_000);
    const next = await lastCamera(page);
    if (next !== null && last !== null && samePose(next, last)) {
      return next;
    }
    last = next;
  }
  return last;
}

/**
 * Whether two poses are the same view within what the library promises a resumed one keeps:
 * 0.001 rad of turn and tilt, 1 % of zoom and 1 cm of target, in the same projection.
 */
export function samePose(a: Pose, b: Pose): boolean {
  return (
    a.projection === b.projection &&
    Math.abs(a.azimuth - b.azimuth) <= 0.001 &&
    Math.abs(a.polar - b.polar) <= 0.001 &&
    Math.abs(a.zoom - b.zoom) <= 0.01 * Math.abs(b.zoom) &&
    Math.hypot(a.target.x - b.target.x, a.target.y - b.target.y, a.target.z - b.target.z) <= 0.01
  );
}

/** How two poses differ, in the units {@link samePose} measures — for a failure's message, never a pose itself. */
export function poseDifference(a: Pose, b: Pose): string {
  return [
    `projection ${a.projection === b.projection ? 'same' : 'differs'}`,
    `turn ${Math.abs(a.azimuth - b.azimuth).toFixed(4)} rad`,
    `tilt ${Math.abs(a.polar - b.polar).toFixed(4)} rad`,
    `zoom ${((100 * Math.abs(a.zoom - b.zoom)) / Math.abs(b.zoom)).toFixed(2)} %`,
    `target ${Math.hypot(a.target.x - b.target.x, a.target.y - b.target.y, a.target.z - b.target.z).toFixed(3)} m`,
  ].join(', ');
}
