// SPDX-License-Identifier: AGPL-3.0-or-later
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, type Page } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { inventedLox } from './loxFixture.ts';
import type { Controller, SurveyNode, ViewOptions, mount } from '../src/caveview/lochviewer.js';
import {
  DANKEZ_CAVEVIEW_LIBRARY,
  FORMATS_WITH_AGREED_NAMES,
  SECOND_VIEWER_DECLARED,
} from '../src/caveview/secondViewerRelease.ts';

/**
 * Whether the two survey viewers name the stations of a file alike — the evidence the application
 * stores names on.
 *
 * Every anchor, pin, station picture and reported position keeps a station's dotted full path as
 * the embedded viewer (CaveView.js) spells it. The second viewer (dankez-caveview, LochViewer)
 * says its readers produce the same path; the application believes it for a format only once this
 * spec has put the same bytes through both viewers and found:
 *
 * 1. the same set of stations, none of them met twice on either side;
 * 2. each at the same place, to a centimetre, in the file's own coordinates;
 * 3. the same surveys;
 * 4. that a station pressed in either viewer is reported by a name of that set, at its listed
 *    place — save one quirk of the embedded viewer, counted apart (below) — and that a sample of names — the first and last, the deepest, one per top survey, one
 *    outside ASCII, a short name met in two surveys, a name holding a full stop — is flown to by
 *    both, while a name in neither is refused by both;
 * 5. that a leg pressed in the second viewer names a pair of stations the embedded viewer joins.
 *
 * The quirk: the embedded viewer's picking also reaches a few stations its own station list leaves
 * out (a point no shot ends at that the file flags as an entrance or gives a cross-section), and
 * its own lookup refuses those names. A press of the embedded viewer naming a station outside the
 * embedded viewer's own list is therefore printed and annotated, but is no disagreement between the
 * viewers: the application never stores such a name from either of them. A press of the embedded
 * viewer naming a listed station at another place, and any press of the second viewer naming a
 * station outside the common set, still fail.
 *
 * The list of formats the application believes (`FORMATS_WITH_AGREED_NAMES`) must be exactly the
 * formats that passed: a format listed that failed is a broken link waiting to happen, and one that
 * passed and is not listed is picking turned off for nothing.
 *
 * The viewers are driven directly, one after the other in a page of their own — the bundles are
 * what is measured, not the panels around them — on upstream CaveView's demonstration files and a
 * file this suite invents. <b>Only counts are printed, never a name</b>: the same comparison run
 * on a club's own model must not put its stations in a log.
 */

const here = path.dirname(fileURLToPath(import.meta.url));

/** Where the embedded viewer's bundle is served from, read off the constant the application loads it by. */
const CAVEVIEW_HOME = (() => {
  const source = fs.readFileSync(path.join(here, '..', 'src', 'caveview', 'loadCaveView.ts'), 'utf8');
  const home = /export const CAVEVIEW_HOME = '([^']+)'/.exec(source)?.[1];
  if (home === undefined) {
    throw new Error('CAVEVIEW_HOME is no longer a plain string constant in loadCaveView.ts');
  }
  return home;
})();

interface Fixture {
  name: string;
  format: string;
  bytes: Buffer;
}

const FIXTURES: readonly Fixture[] = [
  // Upstream CaveView's own demonstration survey.
  { name: 'P8_Master.3d', format: '.3d', bytes: fs.readFileSync(path.join(here, 'fixtures', 'P8_Master.3d')) },
  // Invented here, with every awkward naming case once.
  { name: 'pestera_inventata.lox', format: '.lox', bytes: inventedLox() },
  // A branch of the compiled Therion model CaveView publishes as its Cheddar demonstration survey,
  // read from the server's fixtures (credited there) rather than copied.
  {
    name: 'Cheddar-Whitebeam.lox',
    format: '.lox',
    bytes: fs.readFileSync(
      path.join(here, '..', '..', 'server', 'tests', 'SilexGis.Api.Tests', 'Fixtures', 'Cheddar-Whitebeam.lox'),
    ),
  },
];

const FORMATS = [...new Set(FIXTURES.map((fixture) => fixture.format))];

/** How far apart one station may be placed by the two viewers, in metres, on each axis. */
const SAME_PLACE = 0.01;
/** How many distinct stations a run of presses has to have reported in each viewer. */
const PRESSED_STATIONS = 3;
/**
 * How far from every drawn station square, in pixels, a press aimed at a leg is made: past the
 * second viewer's reach for a station (10 px from its place), with room for half the square.
 */
const CLEAR_OF_STATIONS = 13;
/** How much closer the model is brought before its legs are pressed: long enough to press clear of their ends. */
const LEGS_CLOSER = 3;
/** How much of the model, in metres, a flight to a station aimed at leaves in view. */
const AIM_SPAN = 60;
/** The element both viewers are mounted in, in turn. */
const MOUNT = { width: 900, height: 640 };

type Xyz = [number, number, number];

interface Pick {
  ref: string | null;
  at: Xyz | null;
}

interface Measured {
  /** Every station: its full path and its place. */
  stations: { ref: string; at: Xyz }[];
  /** Every survey below the root, by full path. */
  surveys: string[];
  /** Stations a press reported. */
  picks: Pick[];
}

interface CaveViewMeasured extends Measured {
  /** Every passage leg, as the full paths of its two ends. */
  legs: [string, string][];
  /** Presses made at the middle of the drawing after flying to a listed station. */
  aimed: number;
}

interface LibraryMeasured extends Measured {
  /** Every station's path split into its names, by full path. */
  paths: Map<string, string[]>;
  capabilities: string[];
  options: string[];
  /** What the library said of the file: that its names may be stored. */
  stationRefs: boolean;
  /** Legs a press reported, as the full paths of their two ends. */
  legPicks: [string, string][];
}

/** What the embedded viewer's bundle answers with, as far as this spec asks it. */
interface CaveViewStation {
  name(): string;
  coordinates(): { x: number; y: number; z: number };
}
interface CaveViewTreeNode {
  children?: CaveViewTreeNode[];
  isStation(): boolean;
  getPath(): string;
}
interface CaveViewLike {
  addEventListener(type: string, listener: (event: never) => void): void;
  forEachStation(visit: (station: CaveViewStation) => void): void;
  forEachLeg(visit: (leg: { start(): CaveViewStation; end(): CaveViewStation }) => void): void;
  getSurveyTree(): CaveViewTreeNode;
  focusStation(ref: string, options?: { span?: number }): Promise<unknown>;
  stations: boolean;
}

/** What a page of this spec keeps of the viewer mounted in it. */
interface Held {
  caveView?: { viewer: CaveViewLike; ui: { dispose(): void } };
  controller?: Controller;
  picks: Pick[];
  legPicks: [string, string][];
}

/** A page of this origin with nothing drawing in it, and an element to mount a viewer in. */
async function blankPage(page: Page) {
  await page.goto('/login');
  await page.evaluate(({ width, height }) => {
    const element = document.createElement('div');
    element.id = 'conformance-viewer';
    Object.assign(element.style, {
      position: 'fixed',
      left: '0',
      top: '0',
      width: `${width}px`,
      height: `${height}px`,
      zIndex: '100000',
      background: '#000',
    });
    document.body.append(element);
    (window as unknown as { __conformance: Held }).__conformance = { picks: [], legPicks: [] };
  }, MOUNT);
}

const held = (page: Page) =>
  page.evaluate(() => {
    const { picks, legPicks } = (window as unknown as { __conformance: Held }).__conformance;
    return { picks, legPicks, distinct: new Set(picks.map((pick) => pick.ref)).size };
  });

/**
 * The points of the mount element that are drawn on rather than its background, in page
 * coordinates, nearest the middle first — where to press to find a station or a leg. The edges are
 * left out: a viewer's compass, scale and colour key sit there.
 */
async function drawnPoints(page: Page): Promise<{ x: number; y: number }[]> {
  const box = await page.locator('#conformance-viewer').boundingBox();
  if (box === null) {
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
      for (let y = Math.floor(height * 0.12); y < height * 0.88; y += 3) {
        for (let x = Math.floor(width * 0.12); x < width * 0.88; x += 3) {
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

/** A picture of the mount element, with where it lies on the page. */
async function viewerPicture(page: Page): Promise<{ data: string; box: { x: number; y: number; width: number; height: number } }> {
  const box = (await page.locator('#conformance-viewer').boundingBox())!;
  return { data: (await page.screenshot({ clip: box })).toString('base64'), box };
}

/**
 * The points, in page coordinates, where two pictures of the mount element differ — what was
 * drawn in the first and taken off for the second. The edges are left out, as in `drawnPoints`.
 */
async function changedPoints(
  page: Page,
  first: Awaited<ReturnType<typeof viewerPicture>>,
  second: Awaited<ReturnType<typeof viewerPicture>>,
): Promise<{ x: number; y: number }[]> {
  return page.evaluate(
    async ({ first, second, box }) => {
      const pixelsOf = async (data: string) => {
        const bytes = Uint8Array.from(atob(data), (c) => c.charCodeAt(0));
        const bitmap = await createImageBitmap(new Blob([bytes], { type: 'image/png' }));
        const surface = new OffscreenCanvas(bitmap.width, bitmap.height);
        const context = surface.getContext('2d')!;
        context.drawImage(bitmap, 0, 0);
        return context.getImageData(0, 0, bitmap.width, bitmap.height);
      };
      const a = await pixelsOf(first);
      const b = await pixelsOf(second);
      const { width, height } = a;
      const scale = width / box.width;
      const points: { x: number; y: number }[] = [];
      for (let y = Math.floor(height * 0.12); y < height * 0.88; y += 2) {
        for (let x = Math.floor(width * 0.12); x < width * 0.88; x += 2) {
          const i = (y * width + x) * 4;
          const off =
            Math.abs(a.data[i]! - b.data[i]!) + Math.abs(a.data[i + 1]! - b.data[i + 1]!) + Math.abs(a.data[i + 2]! - b.data[i + 2]!);
          if (off > 60) {
            points.push({ x: box.x + x / scale, y: box.y + y / scale });
          }
        }
      }
      return points;
    },
    { first: first.data, second: second.data, box: first.box },
  );
}

/**
 * Presses drawn points, spread over the model, until `enough` says the presses have been
 * answered enough, or the points run out. Answers how many presses it took. `points` are the
 * points to press, the whole drawing's when not given.
 */
async function pressUntil(
  page: Page,
  enough: () => Promise<boolean>,
  presses = 120,
  points?: readonly { x: number; y: number }[],
): Promise<number> {
  points ??= await drawnPoints(page);
  // Spread: every point would press the same few pixels of one leg over and over.
  const step = Math.max(1, Math.floor(points.length / presses));
  let pressed = 0;
  for (let i = 0; i < points.length && pressed < presses; i += step) {
    pressed += 1;
    await page.mouse.click(points[i]!.x, points[i]!.y);
    await page.waitForTimeout(250);
    if (await enough()) {
      break;
    }
  }
  return pressed;
}

/** The embedded viewer, built in a blank page and handed the file. */
async function mountCaveView(page: Page, fixture: Fixture) {
  await blankPage(page);
  await page.evaluate(
    async ({ home, name, data }) => {
      const css = document.createElement('link');
      css.rel = 'stylesheet';
      css.href = `${home}css/caveview.css`;
      document.head.append(css);
      await new Promise<void>((resolve, reject) => {
        const script = document.createElement('script');
        script.src = `${home}js/CaveView2.min.js`;
        script.onload = () => resolve();
        script.onerror = () => reject(new Error('the embedded viewer bundle did not load'));
        document.head.append(script);
      });
      const CV2 = (window as unknown as {
        CV2: {
          CaveViewer: new (id: string, options: object) => CaveViewLike;
          CaveViewUI: new (viewer: CaveViewLike) => { dispose(): void; loadCave(file: File): void };
        };
      }).CV2;
      const state = (window as unknown as { __conformance: Held }).__conformance;
      const viewer = new CV2.CaveViewer('conformance-viewer', {
        home,
        language: 'en',
        // No coordinate system is resolved: the coordinates compared are the file's own.
        crsLookup: async () => null,
      });
      const ui = new CV2.CaveViewUI(viewer);
      viewer.addEventListener('station', ((event: { node?: CaveViewStation; handled?: boolean }) => {
        // Handled: the station's card would cover the model the next press aims at.
        event.handled = true;
        const at = event.node?.coordinates();
        state.picks.push({ ref: event.node?.name() ?? null, at: at ? [at.x, at.y, at.z] : null });
      }) as (event: never) => void);
      // An entrance's label pressed would otherwise select that entrance's part of the survey and
      // fly there, which turns the flights the presses below rely on into something else.
      viewer.addEventListener('entrance', ((event: { handled?: boolean }) => {
        event.handled = true;
      }) as (event: never) => void);
      const loaded = new Promise<void>((resolve, reject) => {
        viewer.addEventListener('newCave', ((event: { survey?: unknown }) => {
          if (event.survey !== undefined) resolve();
        }) as (event: never) => void);
        // A file the viewer cannot read ends in nothing at all: no model and no error.
        setTimeout(() => reject(new Error(`the embedded viewer did not open ${name}`)), 120_000);
      });
      ui.loadCave(new File([Uint8Array.from(atob(data), (c) => c.charCodeAt(0))], name));
      await loaded;
      // Picking finds only stations that are drawn.
      viewer.stations = true;
      state.caveView = { viewer, ui };
    },
    { home: CAVEVIEW_HOME, name: fixture.name, data: fixture.bytes.toString('base64') },
  );
  // Drawn when the element is no longer all background.
  await expect.poll(async () => (await drawnPoints(page)).length, { timeout: 120_000 }).toBeGreaterThan(20);
}

/** The embedded viewer, handed the file and asked. */
async function throughCaveView(page: Page, fixture: Fixture): Promise<CaveViewMeasured> {
  await mountCaveView(page, fixture);
  const walked = await page.evaluate(() => {
    const { viewer } = (window as unknown as { __conformance: Held }).__conformance.caveView!;
    const stations: { ref: string; at: [number, number, number] }[] = [];
    viewer.forEachStation((station) => {
      const at = station.coordinates();
      stations.push({ ref: station.name(), at: [at.x, at.y, at.z] });
    });
    const surveys: string[] = [];
    const root = viewer.getSurveyTree();
    const walk = (node: CaveViewTreeNode) => {
      if (node !== root && !node.isStation()) surveys.push(node.getPath());
      (node.children ?? []).forEach(walk);
    };
    walk(root);
    const legs: [string, string][] = [];
    viewer.forEachLeg((leg) => legs.push([leg.start().name(), leg.end().name()]));
    return { stations, surveys, legs };
  });
  const listed = new Set(walked.stations.map((station) => station.ref));
  const enough = async () => distinctIn((await held(page)).picks, listed) >= PRESSED_STATIONS;
  await pressUntil(page, enough);
  // Presses spread over the drawing can keep landing on the points the embedded viewer picks but
  // does not list (in a file whose every station carries a cross-section they are most of what is
  // drawn). Then stations of its own list are aimed at: flown to, close enough that no other
  // station is near the middle of the drawing (a flight to a station already in view does not move
  // the camera at all), and pressed there — still a reader's press, answered by the viewer's own
  // picking.
  let aimed = 0;
  const targets = walked.stations.filter((_, i, all) => i % Math.max(1, Math.floor(all.length / 12)) === 0);
  for (const target of targets) {
    if (await enough()) {
      break;
    }
    await caveViewFocuses(page, [target.ref], AIM_SPAN);
    await page.waitForTimeout(1_000);
    const box = (await page.locator('#conformance-viewer').boundingBox())!;
    await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);
    await page.waitForTimeout(250);
    aimed += 1;
  }
  const { picks } = await held(page);
  await endCaveView(page);
  return { ...walked, picks, aimed };
}

/** Asks the embedded viewer to fly to each name; answers which of them it reached. */
async function caveViewFocuses(page: Page, refs: readonly string[], span?: number): Promise<boolean[]> {
  return page.evaluate(async ({ refs, span }) => {
    const { viewer } = (window as unknown as { __conformance: Held }).__conformance.caveView!;
    // A move that never ends is a move that did not arrive.
    const settledWithin = (move: Promise<unknown>) =>
      Promise.race([move.then(() => true, () => false), new Promise<boolean>((resolve) => setTimeout(() => resolve(false), 20_000))]);
    const reached: boolean[] = [];
    for (const ref of refs) {
      reached.push(await settledWithin(viewer.focusStation(ref, span === undefined ? undefined : { span })));
    }
    return reached;
  }, { refs, span });
}

/** Ends the embedded viewer and gives its drawing context back. */
async function endCaveView(page: Page) {
  await page.evaluate(() => {
    const { ui } = (window as unknown as { __conformance: Held }).__conformance.caveView!;
    const canvas = document.querySelector<HTMLCanvasElement>('#conformance-viewer canvas');
    ui.dispose();
    canvas?.getContext('webgl2')?.getExtension('WEBGL_lose_context')?.loseContext();
  });
}

/** The second viewer, mounted from the vendored library, handed the same bytes, and asked. */
async function throughLibrary(page: Page, fixture: Fixture, baseURL: string): Promise<LibraryMeasured> {
  await blankPage(page);
  const told = await page.evaluate(
    async ({ address, name, data }) => {
      const library = (await import(/* @vite-ignore */ address)) as { mount: typeof mount };
      const state = (window as unknown as { __conformance: Held }).__conformance;
      const controller = library.mount(document.getElementById('conformance-viewer')!, {
        chrome: 'none',
        fileControls: false,
      });
      state.controller = controller;
      const ready = await controller.whenReady();
      controller.on('station', (pick) => state.picks.push({ ref: pick.ref, at: [pick.x, pick.y, pick.z] }));
      controller.on('leg', (leg) => state.legPicks.push([leg.from, leg.to]));
      const loaded = await controller.open({ name, bytes: Uint8Array.from(atob(data), (c) => c.charCodeAt(0)) });
      await controller.whenDrawn();
      controller.setOptions({ stations: true });
      const stations = controller.getStations().map((station) => ({
        ref: station.ref,
        path: station.path,
        at: [station.x, station.y, station.z] as [number, number, number],
      }));
      const surveys: string[] = [];
      const walk = (node: SurveyNode, root: boolean) => {
        if (!root) surveys.push(node.ref);
        node.children.forEach((child) => walk(child, false));
      };
      const tree = controller.getSurveyTree();
      if (tree !== null) walk(tree, true);
      return {
        stations,
        surveys,
        capabilities: [...ready.capabilities],
        options: [...ready.options] as string[],
        stationRefs: loaded.stationRefs,
      };
    },
    { address: new URL(DANKEZ_CAVEVIEW_LIBRARY, baseURL).href, name: fixture.name, data: fixture.bytes.toString('base64') },
  );
  await expect.poll(async () => (await drawnPoints(page)).length, { timeout: 120_000 }).toBeGreaterThan(20);
  await pressUntil(page, async () => (await held(page)).distinct >= PRESSED_STATIONS);

  // Legs. A press within reach of a station reports the station, its square shown or not, and on a
  // model of short legs much of a leg is within reach of one of its ends. So the model is brought
  // closer, the squares and the legs are each found as what the picture loses when they are taken
  // off, and only the points of legs well clear of every square are pressed, with the squares off.
  const setOptions = async (options: Partial<ViewOptions>) => {
    await page.evaluate((options) => (window as unknown as { __conformance: Held }).__conformance.controller!.setOptions(options), options);
    await page.waitForTimeout(500);
  };
  await page.evaluate((closer) => {
    const { controller } = (window as unknown as { __conformance: Held }).__conformance;
    const camera = controller!.getCamera();
    if (camera !== null) {
      controller!.setCamera({ zoom: camera.zoom * closer });
    }
  }, LEGS_CLOSER);
  await page.waitForTimeout(1_000);
  const withSquares = await viewerPicture(page);
  await setOptions({ stations: false });
  const withoutSquares = await viewerPicture(page);
  await setOptions({ legs: false });
  const withoutLegs = await viewerPicture(page);
  await setOptions({ legs: true });
  const squares = await changedPoints(page, withSquares, withoutSquares);
  const legs = await changedPoints(page, withoutSquares, withoutLegs);
  const legsClearOfStations = legs.filter((point) =>
    squares.every((square) => Math.hypot(square.x - point.x, square.y - point.y) > CLEAR_OF_STATIONS),
  );
  await pressUntil(page, async () => (await held(page)).legPicks.length >= 1, 120, legsClearOfStations);
  const { picks, legPicks } = await held(page);

  return {
    stations: told.stations.map(({ ref, at }) => ({ ref, at })),
    paths: new Map(told.stations.map(({ ref, path }) => [ref, path])),
    surveys: told.surveys,
    capabilities: told.capabilities,
    options: told.options,
    stationRefs: told.stationRefs,
    picks,
    legPicks,
  };
}

async function libraryFocuses(page: Page, refs: readonly string[]): Promise<boolean[]> {
  return page.evaluate(async (refs) => {
    const { controller } = (window as unknown as { __conformance: Held }).__conformance;
    // A move that never ends is a move that did not arrive.
    const settledWithin = (move: Promise<unknown>) =>
      Promise.race([move.then(() => true, () => false), new Promise<boolean>((resolve) => setTimeout(() => resolve(false), 20_000))]);
    const reached: boolean[] = [];
    for (const ref of refs) {
      reached.push(await settledWithin(controller!.focusStation(ref, { animate: false })));
    }
    return reached;
  }, refs);
}

async function endLibrary(page: Page) {
  await page.evaluate(() => (window as unknown as { __conformance: Held }).__conformance.controller!.destroy());
}

const duplicates = (refs: readonly string[]) => refs.length - new Set(refs).size;
/** How many distinct stations of `listed` the presses named. */
const distinctIn = (picks: readonly Pick[], listed: ReadonlySet<string>) =>
  new Set(picks.flatMap((pick) => (pick.ref !== null && listed.has(pick.ref) ? [pick.ref] : []))).size;
const differs = (a: Xyz, b: Xyz) => a.some((value, axis) => Math.abs(value - b[axis]!) > SAME_PLACE);

/**
 * The names a click and a link have to reach in both viewers: the first and the last, the deepest,
 * one per top survey, one outside ASCII, every station whose short name is met in another survey,
 * and one whose own name holds a full stop.
 */
function sampleOf(common: readonly string[], paths: ReadonlyMap<string, string[]>): string[] {
  const pathOf = (ref: string) => paths.get(ref) ?? ref.split('.');
  const sample = new Set<string>();
  if (common.length === 0) {
    return [];
  }
  sample.add(common[0]!);
  sample.add(common[common.length - 1]!);
  sample.add([...common].sort((a, b) => pathOf(b).length - pathOf(a).length)[0]!);
  const tops = new Map<string, string>();
  common.forEach((ref) => {
    const top = pathOf(ref)[0]!;
    if (pathOf(ref).length > 1 && !tops.has(top)) tops.set(top, ref);
  });
  tops.forEach((ref) => sample.add(ref));
  const nonAscii = common.find((ref) => /[^ -~]/.test(ref));
  if (nonAscii !== undefined) sample.add(nonAscii);
  const byShortName = new Map<string, string[]>();
  common.forEach((ref) => {
    const short = pathOf(ref).at(-1)!;
    byShortName.set(short, [...(byShortName.get(short) ?? []), ref]);
  });
  const repeated = [...byShortName.values()].find((refs) => refs.length > 1);
  repeated?.forEach((ref) => sample.add(ref));
  const withFullStop = common.find((ref) => pathOf(ref).at(-1)!.includes('.'));
  if (withFullStop !== undefined) sample.add(withFullStop);
  return [...sample];
}

/** One fixture through both viewers: the counts of each check, and whether all of them held. */
async function compare(page: Page, fixture: Fixture, baseURL: string) {
  const caveView = await throughCaveView(page, fixture);
  const library = await throughLibrary(page, fixture, baseURL);

  // 0. What the library says it can do is what the application predicts it can.
  const declared = {
    capabilities: [...SECOND_VIEWER_DECLARED.capabilities].sort(),
    options: [...SECOND_VIEWER_DECLARED.options].sort(),
  };
  expect(
    { capabilities: [...library.capabilities].sort(), options: [...library.options].sort() },
    'what the vendored library reports when ready is not what the application declares of it',
  ).toEqual(declared);

  // 1. The same stations.
  const caveViewRefs = new Set(caveView.stations.map((station) => station.ref));
  const libraryRefs = new Set(library.stations.map((station) => station.ref));
  const onlyCaveView = [...caveViewRefs].filter((ref) => !libraryRefs.has(ref)).length;
  const onlyLibrary = [...libraryRefs].filter((ref) => !caveViewRefs.has(ref)).length;
  const twiceCaveView = duplicates(caveView.stations.map((station) => station.ref));
  const twiceLibrary = duplicates(library.stations.map((station) => station.ref));
  const common = caveView.stations.map((station) => station.ref).filter((ref) => libraryRefs.has(ref));
  const commonSet = new Set(common);
  // What a station listed on one side only is, without naming it: another name for a place the
  // other viewer lists under a name of its own, or a place the other viewer does not list at all.
  const oneSided = (
    mine: readonly { ref: string; at: Xyz }[],
    theirs: readonly { ref: string; at: Xyz }[],
    theirRefs: ReadonlySet<string>,
  ) => {
    const only = mine.filter((station) => !theirRefs.has(station.ref));
    const elsewhere = only.filter((station) => theirs.some((other) => !differs(station.at, other.at))).length;
    return { aliases: elsewhere, unplaced: only.length - elsewhere };
  };
  const onlyLibraryShape = oneSided(library.stations, caveView.stations, caveViewRefs);
  const onlyCaveViewShape = oneSided(caveView.stations, library.stations, libraryRefs);

  // 2. At the same places — in the file's own coordinates, or, failing that, about their middle.
  const caveViewAt = new Map(caveView.stations.map((station) => [station.ref, station.at]));
  const libraryAt = new Map(library.stations.map((station) => [station.ref, station.at]));
  const misplaced = common.filter((ref) => differs(caveViewAt.get(ref)!, libraryAt.get(ref)!)).length;
  const middle = (at: ReadonlyMap<string, Xyz>) =>
    [0, 1, 2].map((axis) => common.reduce((sum, ref) => sum + at.get(ref)![axis]!, 0) / Math.max(1, common.length)) as Xyz;
  const caveViewMiddle = middle(caveViewAt);
  const libraryMiddle = middle(libraryAt);
  const misplacedAboutMiddle = common.filter((ref) =>
    differs(
      caveViewAt.get(ref)!.map((value, axis) => value - caveViewMiddle[axis]!) as Xyz,
      libraryAt.get(ref)!.map((value, axis) => value - libraryMiddle[axis]!) as Xyz,
    ),
  ).length;

  // 3. The same surveys.
  const caveViewSurveys = new Set(caveView.surveys);
  const librarySurveys = new Set(library.surveys);
  const surveysOnlyCaveView = [...caveViewSurveys].filter((ref) => !librarySurveys.has(ref)).length;
  const surveysOnlyLibrary = [...librarySurveys].filter((ref) => !caveViewSurveys.has(ref)).length;

  // 4. A press says the same, and a link lands in both.
  const pickProblems = (picks: readonly Pick[], at: ReadonlyMap<string, Xyz>) =>
    picks.filter((pick) => pick.ref === null || !commonSet.has(pick.ref) || pick.at === null || differs(pick.at, at.get(pick.ref)!)).length;
  // The embedded viewer's presses that name a station its own list leaves out: counted apart.
  const caveViewOffList = caveView.picks.filter((pick) => pick.ref !== null && !caveViewRefs.has(pick.ref));
  const caveViewOffListStations = new Set(caveViewOffList.map((pick) => pick.ref)).size;
  const caveViewOnList = caveView.picks.filter((pick) => pick.ref === null || caveViewRefs.has(pick.ref));
  const caveViewPicked = distinctIn(caveView.picks, caveViewRefs);
  const libraryPicked = new Set(library.picks.map((pick) => pick.ref)).size;
  const caveViewBadPicks = pickProblems(caveViewOnList, caveViewAt);
  const libraryBadPicks = pickProblems(library.picks, libraryAt);
  const sample = sampleOf(common, library.paths);
  const nowhere = 'no.such.survey.anywhere.zz9';
  const libraryReached = await libraryFocuses(page, [...sample, nowhere]);
  await endLibrary(page);
  // The embedded viewer again, for the links: one viewer in the page at a time.
  await mountCaveView(page, fixture);
  const caveViewReached = await caveViewFocuses(page, [...sample, nowhere]);
  await endCaveView(page);
  const unreachedLibrary = libraryReached.slice(0, -1).filter((reached) => !reached).length;
  const unreachedCaveView = caveViewReached.slice(0, -1).filter((reached) => !reached).length;
  const nowhereRefused = !libraryReached.at(-1) && !caveViewReached.at(-1);

  // 5. A pressed leg joins two stations the embedded viewer joins.
  const joined = new Set(caveView.legs.flatMap(([a, b]) => [`${a}\n${b}`, `${b}\n${a}`]));
  const strangeLegs = library.legPicks.filter(([a, b]) => !joined.has(`${a}\n${b}`)).length;

  const checks = {
    '1 same stations': onlyCaveView === 0 && onlyLibrary === 0 && twiceCaveView === 0 && twiceLibrary === 0,
    '2 same places': misplaced === 0,
    '3 same surveys': surveysOnlyCaveView === 0 && surveysOnlyLibrary === 0,
    '4 presses and links':
      caveViewPicked >= PRESSED_STATIONS &&
      libraryPicked >= PRESSED_STATIONS &&
      caveViewBadPicks === 0 &&
      libraryBadPicks === 0 &&
      unreachedLibrary === 0 &&
      unreachedCaveView === 0 &&
      nowhereRefused,
    '5 legs': library.legPicks.length >= 1 && strangeLegs === 0,
  };
  const passed = Object.values(checks).every(Boolean);
  const report = [
    `${fixture.name} (${fixture.format}): ${passed ? 'AGREE' : 'DISAGREE'}`,
    `  stations: CaveView ${caveView.stations.length}, LochViewer ${library.stations.length}; in common ${common.length}; only in CaveView ${onlyCaveView}, only in LochViewer ${onlyLibrary}; met twice in CaveView ${twiceCaveView}, in LochViewer ${twiceLibrary}`,
    `  one side only: of LochViewer's, ${onlyLibraryShape.aliases} at a place CaveView lists under another name and ${onlyLibraryShape.unplaced} at a place it does not list; of CaveView's, ${onlyCaveViewShape.aliases} and ${onlyCaveViewShape.unplaced}`,
    `  places: ${misplaced} of ${common.length} more than ${SAME_PLACE} m apart in the file's coordinates; ${misplacedAboutMiddle} about the common middle`,
    `  surveys: CaveView ${caveViewSurveys.size}, LochViewer ${librarySurveys.size}; only in CaveView ${surveysOnlyCaveView}, only in LochViewer ${surveysOnlyLibrary}`,
    `  presses: CaveView reported ${caveViewPicked} stations of its own list (${caveViewBadPicks} presses not a common name at its listed place), LochViewer ${libraryPicked} (${libraryBadPicks})`,
    `  CaveView presses naming a station outside CaveView's own list (counted apart, no disagreement): ${caveViewOffList.length} presses, ${caveViewOffListStations} stations; presses aimed at a listed station flown to first: ${caveView.aimed}`,
    `  links: a sample of ${sample.length}; not reached by CaveView ${unreachedCaveView}, by LochViewer ${unreachedLibrary}; a name in neither refused by both: ${nowhereRefused}`,
    `  legs: LochViewer reported ${library.legPicks.length}, ${strangeLegs} joining stations CaveView does not join (CaveView has ${caveView.legs.length} legs)`,
    `  the library's own claim for this file (loaded.stationRefs): ${library.stationRefs}${library.stationRefs !== passed ? ' — DIFFERS from what was measured' : ''}`,
    `  checks: ${Object.entries(checks).map(([name, held]) => `${name} ${held ? 'held' : 'FAILED'}`).join('; ')}`,
  ].join('\n');
  return {
    passed,
    report,
    claimDiffers: library.stationRefs !== passed,
    caveViewOffList: { presses: caveViewOffList.length, stations: caveViewOffListStations },
  };
}

test.describe('the two survey viewers name the stations of a file alike', () => {
  for (const format of FORMATS) {
    test(`${format} files`, async ({ page, baseURL }) => {
      test.setTimeout(30 * 60_000);
      await page.setViewportSize({ width: MOUNT.width + 100, height: MOUNT.height + 100 });
      const results = [];
      for (const fixture of FIXTURES.filter((candidate) => candidate.format === format)) {
        results.push(await compare(page, fixture, baseURL!));
      }
      const passed = results.every((result) => result.passed);
      const report = [
        ...results.map((result) => result.report),
        `${format}: ${passed ? 'the viewers agree' : 'the viewers DISAGREE'}; listed as agreed: ${FORMATS_WITH_AGREED_NAMES.has(format)}`,
      ].join('\n');
      console.log(`[survey-viewer-conformance]\n${report}`);
      test.info().annotations.push({ type: 'measured', description: report });
      const offList = results.filter((result) => result.caveViewOffList.presses > 0);
      if (offList.length > 0) {
        test.info().annotations.push({
          type: 'CaveView presses outside its own list',
          description: `${format}: ${offList.reduce((sum, result) => sum + result.caveViewOffList.stations, 0)} stations in ${offList.length} file(s), counted apart`,
        });
      }
      if (results.some((result) => result.claimDiffers)) {
        test.info().annotations.push({
          type: 'library claim',
          description: `${format}: the library's own stationRefs differs from what was measured`,
        });
      }
      // The one assertion: the list the application believes is the list this measured.
      expect(
        FORMATS_WITH_AGREED_NAMES.has(format),
        `${format}: listed as agreed must equal measured as agreed (measured ${passed})`,
      ).toBe(passed);
    });
  }
});
