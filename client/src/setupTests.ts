// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, configure } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';
import { afterAll, afterEach, vi } from 'vitest';
import { installConsoleErrorReport, noteConsoleError } from './testConsoleErrors.ts';

// Every other console.error a test provokes is recorded and summed up at the end of the run (see
// `testConsoleErrors.ts`). Registered first so that its "after" hooks run last and also hear what
// the unmount below provokes.
installConsoleErrorReport();

// How long `waitFor` and the `findBy…` queries go on asking. The library gives up after one second,
// and one answer to a click on a real antd tree can take longer than that when the runner shares
// its processors: a few tests then failed per run, different ones each time, with "unable to find"
// for something that was about to be drawn. A wait still ends as soon as what it waits for is
// there, so this only decides when a missing thing is reported. It stays below the time limit of a
// whole test (`testTimeout` in the Vite configuration), so that the report still names what was
// missing.
configure({ asyncUtilTimeout: 10_000 });

// Testing Library registers its own automatic unmount only when the runner exposes its hooks
// as globals, and this project keeps them as explicit imports. Without that unmount, every
// component a test file renders stays mounted for the life of the file, and React's concurrent
// scheduler keeps posting work for them on the macrotask queue. When the DOM environment is
// disposed at the end of the file, a callback that is still queued wakes to find no `window`
// and throws an unhandled ReferenceError — attributed to whichever file happened to finish
// last, which is why it moved between runs and never pointed at the file that caused it.
// Unmounting after each test drains that work while the environment still exists.
afterEach(cleanup);

// Work that the last test's unmount itself queued (an effect cleanup that sets state, a timer a
// library re-arms, a query settling) is posted to the macrotask queue by the very call above, so
// it is still waiting when the file's last test ends. Letting two turns of that queue run here, in
// a hook that belongs to the file, delivers those callbacks while `window` still exists instead of
// leaving them to wake after the environment is disposed. A file that left fake timers installed
// would never see its turn arrive, so the real ones are put back first.
//
// This is hardening against a suspected mechanism, not a diagnosed fix: the crash it targets (the
// run exits 1 over a green summary) was not reproduced in the runs made, so it has not been shown
// to cure it. If the exit code goes red again with a green summary, the cause is still open.
afterAll(async () => {
  vi.useRealTimers();
  for (let turn = 0; turn < 2; turn += 1) {
    await new Promise<void>((resolve) => setTimeout(resolve, 0));
  }
});
import i18n from './i18n';
import { ICON_ONLY_UNLABELLED } from './components/Button.tsx';
import { forgetSurveyFiles } from './caveview/surveyFileDownload.ts';

// Survey files are kept for the life of a page, and a test file is one page: a model one test read
// through its own stubbed fetch would otherwise be handed to the next test, whose stub is never
// asked — every assertion on what was fetched would then be about the test before it.
afterEach(forgetSurveyFiles);

// A component library's deprecation notice fails the test that provoked it.
//
// antd announces a renamed prop by writing to `console.error` and carrying on, so nothing fails
// when one is used: the old name stays in the surrounding code to copy from, and a rename made
// once across the whole client was undone by new work within weeks, twice. The browser suite
// records these notices too, but only for the pages a flow visits; here every component a unit
// test renders answers for itself. The library says each notice once per process, so it is the
// first test in a file to render the old name that fails — which is enough to turn the file red.
const antdDeprecations: string[] = [];
// The same way, an icon-only button with no label of its own (see `components/Button.tsx`).
const unlabelledIconButtons: string[] = [];
const reportError = console.error.bind(console);
console.error = (...args: unknown[]) => {
  const line = args.map(String).join(' ');
  const deprecated = /\[antd: [^\]]+\].*deprecated/.test(line);
  if (deprecated) {
    antdDeprecations.push(line);
  }
  const unlabelled = line.startsWith(ICON_ONLY_UNLABELLED);
  if (unlabelled) {
    unlabelledIconButtons.push(line);
  }
  // Those two already fail the test; everything else goes to the report-only record.
  if (!deprecated && !unlabelled) {
    noteConsoleError(args);
  }
  reportError(...args);
};
afterEach(() => {
  const seen = antdDeprecations.splice(0);
  if (seen.length > 0) {
    throw new Error(
      `this test rendered a component through a prop antd has deprecated:\n${seen.join('\n')}`,
    );
  }
  const unlabelled = unlabelledIconButtons.splice(0);
  if (unlabelled.length > 0) {
    throw new Error(`this test rendered a button with an icon and no label:\n${unlabelled.join('\n')}`);
  }
});

// The application opens in Romanian; the tests read English.
//
// Almost every assertion about the interface names a string, and those strings are English in
// the file that asserts them. Left to the default, each one would have to be written in the
// other language or matched by key, which is how a suite stops saying what it means. That the
// default *is* Romanian is asserted where it is decided, in the i18n tests, rather than by a
// hundred files happening to be written in it.
await i18n.changeLanguage('en');

// antd relies on browser APIs that jsdom does not implement.
//
// jsdom's own matchMedia never evaluates the query — it answers `matches: false` for
// everything. antd's responsive observer resolves its breakpoints through it, so an
// always-false answer means no `min-width` breakpoint ever matches and components pick
// their phone layout in every test, silently. Evaluate width queries against
// window.innerWidth (jsdom defaults to 1024, a desktop) so tests see the layout their
// assertions assume. A test that wants the mobile layout mocks `useIsMobile`; the width
// here only has to put the default on the desktop side of the breakpoint.
window.matchMedia = ((query: string) => {
  const min = /\(min-width:\s*([\d.]+)px\)/.exec(query);
  const max = /\(max-width:\s*([\d.]+)px\)/.exec(query);
  // Non-width queries — `(hover: none)`, `(pointer: coarse)` — stay false: the test
  // environment is not a touch device.
  const matches =
    (min !== null || max !== null) &&
    (min === null || window.innerWidth >= Number.parseFloat(min[1])) &&
    (max === null || window.innerWidth <= Number.parseFloat(max[1]));
  return {
    matches,
    media: query,
    onchange: null,
    addListener: () => {},
    removeListener: () => {},
    addEventListener: () => {},
    removeEventListener: () => {},
    dispatchEvent: () => false,
  };
}) as unknown as typeof window.matchMedia;

if (!window.ResizeObserver) {
  class ResizeObserverStub {
    observe() {}
    unobserve() {}
    disconnect() {}
  }
  window.ResizeObserver = ResizeObserverStub as unknown as typeof ResizeObserver;
}

// A text box that grows with its text sizes itself from its own computed padding and border
// widths. jsdom answers a computed border width with its initial keyword, "medium", and a padding
// declared through a style variable with the variable, so the sum the box makes of them is NaN and
// React says on the console that NaN is no height — once in every file that renders such a box,
// whatever the test is about. A browser always answers those four in pixels; for a text box, a
// width jsdom cannot give as a number is answered as zero instead. Nothing else is changed.
{
  const computeStyle = window.getComputedStyle.bind(window);
  const SIZED_BY = /^(padding-(top|bottom)|border-(top|bottom)-width)$/;
  window.getComputedStyle = (element: Element, pseudo?: string | null) => {
    const style = computeStyle(element, pseudo);
    if (!(element instanceof HTMLTextAreaElement)) return style;
    const read = style.getPropertyValue.bind(style);
    style.getPropertyValue = (name: string) => {
      const value = read(name);
      return SIZED_BY.test(name) && Number.isNaN(Number.parseFloat(value)) ? '0px' : value;
    };
    return style;
  };
}

// jsdom lays nothing out, so nothing in it scrolls: an element can be asked where it is scrolled
// to and has no way to be told to move. The table component moves its own body through this
// call, and without it a list that opens on a particular row throws the moment it is mounted.
// It does nothing here — there is no layout for it to do anything to — and a test that cares
// whether a list was moved replaces it with a spy of its own.
if (typeof Element !== 'undefined' && !Element.prototype.scrollTo) {
  Element.prototype.scrollTo = () => {};
}

// jsdom ships no 2D canvas, so getContext('2d') returns null. OpenLayers' Heatmap
// builds its colour gradient through a canvas context the moment it is constructed,
// which would throw under jsdom. A minimal stub covering the handful of calls that
// gradient construction makes lets such layers be unit-tested without a real canvas.
//
// The stub also answers text measurement, which the charting library needs even when it
// draws vectors rather than pixels: it lays an axis out by asking how wide each label
// will be, and an unanswered question throws before anything is drawn. The width returned
// is proportional, not real — there are no fonts here to measure against. That is the
// right trade because nothing asserts on pixel positions; what matters is that layout
// completes, so the labels, boxes and paths become elements a test can look at. Anything
// that did depend on a true width would be depending on which fonts happen to be
// installed on the machine running the tests.
//
// The drawing no-ops below cover the same need for a component that paints a QR square, and
// for the texts a flyby writes over the 3D scene.
if (typeof HTMLCanvasElement !== 'undefined') {
  HTMLCanvasElement.prototype.getContext = function stubGetContext(this: HTMLCanvasElement) {
    const gradient = { addColorStop() {} };
    let font = '12px sans-serif';
    return {
      canvas: this,
      createLinearGradient: () => gradient,
      fillRect() {},
      clearRect() {},
      drawImage() {},
      putImageData() {},
      save() {},
      restore() {},
      beginPath() {},
      closePath() {},
      moveTo() {},
      lineTo() {},
      arcTo() {},
      arc() {},
      fillText() {},
      stroke() {},
      fill() {},
      translate() {},
      scale() {},
      rotate() {},
      setTransform() {},
      measureText: (text: string) => {
        const size = Number.parseFloat(/(\d+(?:\.\d+)?)px/.exec(font)?.[1] ?? '12');
        const width = text.length * size * 0.5;
        return {
          width,
          actualBoundingBoxLeft: 0,
          actualBoundingBoxRight: width,
          actualBoundingBoxAscent: size * 0.8,
          actualBoundingBoxDescent: size * 0.2,
          fontBoundingBoxAscent: size * 0.8,
          fontBoundingBoxDescent: size * 0.2,
        } as unknown as TextMetrics;
      },
      getImageData: (_x: number, _y: number, w: number, h: number) => ({
        data: new Uint8ClampedArray(Math.max(1, w * h * 4)),
      }),
      set font(v: string) {
        font = v;
      },
      get font() {
        return font;
      },
      set fillStyle(_v: unknown) {},
      get fillStyle() {
        return '';
      },
    } as unknown as CanvasRenderingContext2D;
  } as unknown as typeof HTMLCanvasElement.prototype.getContext;
}
