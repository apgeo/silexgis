// SPDX-License-Identifier: AGPL-3.0-or-later
import { writeFileSync } from 'node:fs';
import {
  test as base,
  type Browser,
  type BrowserContext,
  type Page,
  type Request,
  type TestInfo,
} from '@playwright/test';
import {
  fingerprintOf,
  normalizeMessage,
  stripUrls,
  topAppFrame,
  withoutEchoes,
  type ErrorKind,
  type ErrorRecord,
} from '../src/diagnostics/errorIdentity.ts';
import { CHOICE_KEY } from '../src/i18n/languageStorage.ts';
import { WELCOME_SEEN_KEY } from '../src/components/welcomeSeen.ts';
import { adminEmail } from './helpers.ts';

// Every browser error the suite walks past, recorded.
//
// What counts as "the same defect" is NOT decided here. It comes from the application's own
// diagnostics module, because the application reports its own errors too while somebody is using it —
// and if these two observers identified a defect even slightly differently, everything seen both ways
// would be recorded twice and nothing could say whether a defect was new. There is one rule and this
// imports it.
//
// A spec asserts what it was written to assert, so a page that throws while doing it passes as
// readily as one that does not: nothing in Playwright fails a test because the application
// reported an error to its console. That gap is why errors are found by a person browsing and
// reported by hand. These flows already walk most of the application, so watching the console
// while they do costs one listener and turns each pass into a sweep.
//
// Two modes, chosen by SILEXGIS_CONSOLE_GATE:
//
//   enforce (the default) — errors are recorded, printed, written next to the test's other
//     artifacts, and a test that saw one nobody explained fails. A green run means a silent
//     browser.
//   report — the same without the failure: the run's result is unchanged. For looking at
//     everything a sweep finds across a whole run rather than at the first of it per test.
//
// It was the other way round for its first two months, deliberately: a gate that failed the
// whole suite on the day it was added would have been turned off on the day it was added. The
// default moved once every defect the sweeps had found was fixed — and it is only worth as much
// as that stays true, so an error that appears is fixed or declared, never waited out.
//
// What a test EXPECTS to see is declared in the test, with its reason — see `allow` below. What
// no test should have to declare is in ALLOWED_EVERYWHERE. Nothing else is filtered: an error
// that turns out to be harmless is either explained in one of those two places or it is a
// defect, and "we have all seen that one before" is not a third category.
const gateMode = process.env.SILEXGIS_CONSOLE_GATE === 'report' ? 'report' : 'enforce';

/**
 * Errors no test should have to excuse, each with the reason it is here.
 *
 * An entry earns its place by being understood — a browser or library reporting something the
 * application cannot act on — and never by being frequent. It was empty until the first such
 * report was understood, and each entry says what it is.
 */
const ALLOWED_EVERYWHERE: { pattern: RegExp; reason: string }[] = [
  {
    pattern: /net::ERR_NETWORK_CHANGED/,
    reason:
      "the browser reporting that the machine's network interfaces changed while a request was in " +
      'flight — a container starting or stopping somewhere on the host is enough — which says ' +
      'nothing about the application and which it can do nothing about; a page that needed the ' +
      'request it lost still fails on what the test asked of it',
  },
];

/**
 * The mark left on a test during which the browser cut a request off because the machine's network
 * changed under it.
 *
 * The entry above keeps the browser's line about it from failing the test. That is not the same as
 * the test passing: a page that was loading at that moment has lost part of its own code and never
 * starts, and the test fails on whatever it then asked of an empty screen. Nothing in that failure
 * names its cause, so it is named here. The suite's runner reads this word off the run's report,
 * runs a failure that carries it again on its own, and takes the second result as the verdict —
 * which it does for no other failure. A script test holds the two spellings of the word together.
 */
const NETWORK_CHANGED = 'network-changed';

/** Whether a preferences write carries nothing but object selectors in the state they start in. */
function onlySelectorsAtTheirStart(body: string | null): boolean {
  try {
    const preferences = (JSON.parse(body ?? '') as { preferences?: Record<string, unknown> }).preferences;
    if (preferences === undefined || Object.keys(preferences).join() !== 'selectors') {
      return false;
    }
    return Object.values(preferences.selectors as Record<string, unknown>).every(
      (entry) => JSON.stringify(entry) === JSON.stringify({ activeScopeIds: [], sort: 'updated', descending: true }),
    );
  } catch {
    return false;
  }
}

/**
 * Whether a request writes the account preferences of the administrator every spec signs in as.
 *
 * Preferences belong to the account, not to the browser: a pinned shortcut, a panel arrangement or
 * a theme chosen as the shared administrator is on screen in every other test signing in as the
 * administrator at the same moment, in another worker. A test that changes one and puts it back
 * afterwards still changes it for whatever runs in between — that is how seven tests once found
 * two buttons of the same name. So a test that changes a preference does it as an account of its
 * own (`registerAccount`), and this is what refuses the ones that do not.
 *
 * Read from the request alone: the access token is a signed, unencrypted token that names the
 * account's address, so nothing has to be asked of the server, and the answer is the same whether
 * the write was made from the test's own page or from a window the application opened.
 *
 * One write is passed over, and only in its exact form: the object selector on the map writes its
 * starting state — no scope chosen, newest first — to the account the first time it is drawn for an
 * account that has none stored, whatever the test does. That is the application writing on a visit,
 * not a test changing anything; it changes nothing anybody sees, and it happens once per account,
 * so it would fail whichever test of a run reached the map first. A selector left in any other state
 * is still refused. The exemption goes when the selector stops writing a state nobody chose.
 */
export function writesSharedAccountPreferences(
  request: Pick<Request, 'method' | 'url' | 'headers' | 'postData'>,
): boolean {
  if (request.method() !== 'PATCH' || new URL(request.url()).pathname !== '/api/v1/me/preferences') {
    return false;
  }
  if (onlySelectorsAtTheirStart(request.postData())) {
    return false;
  }
  const bearer = /^Bearer (.+)$/i.exec(request.headers()['authorization'] ?? '')?.[1];
  const payload = bearer?.split('.')[1];
  if (payload === undefined) {
    return false;
  }
  try {
    const claims = JSON.parse(Buffer.from(payload, 'base64url').toString('utf8')) as { email?: unknown };
    return typeof claims.email === 'string' && claims.email.toLowerCase() === adminEmail;
  } catch {
    return false;
  }
}

/**
 * One error as the suite saw it — the shared record shape, with the suite's own fields filled in.
 *
 * The same shape the application writes when it reports an error about itself, so that both end up in
 * one place and group by the same key. `spec`, `test` and `project` are what only this observer knows;
 * breadcrumbs and a component stack are what only the other one does.
 */
export type CapturedError = ErrorRecord;

export interface ConsoleErrorGuard {
  /**
   * Declares that this test expects an error matching `pattern`, and why.
   *
   * For the flows that drive a failure on purpose — a refused request, a viewer told to open
   * something broken — where the error in the console is the application behaving correctly.
   * The reason is required because it is the only thing separating this from silencing a defect,
   * and it is recorded in the run's artifacts so a later reader can judge it.
   *
   * May be called at any point in the test, including after the error has already appeared:
   * what was allowed is applied when the test ends, not when the error arrives.
   *
   * The pattern is tried against the error's text and, for a console line, against the address
   * the browser says it came from (`url:line:column`). A failed request is reported only as
   * "status of 404" with the route in its location, so naming the route is the only way to
   * declare that one request's failure without excusing every other 404 in the test.
   */
  allow(pattern: RegExp, reason: string): void;
  /** Everything captured so far that no `allow` and no global entry accounts for. */
  captured(): readonly CapturedError[];
}

/**
 * Where the browser said a console line came from, unstripped, kept beside the record rather than
 * in it: the record is what gets filed, and its stack has addresses removed so that the same defect
 * reads the same on every run, while a declaration needs the address itself.
 */
const reportedFrom = new WeakMap<CapturedError, string>();

/** Whether a declared pattern accounts for an error, by its text or by where it was reported from. */
function accountsFor(pattern: RegExp, error: CapturedError): boolean {
  if (pattern.test(error.message)) {
    return true;
  }
  const where = reportedFrom.get(error);
  return where !== undefined && pattern.test(where);
}

/** A page's console and its uncaught errors, recorded into `into`. */
function watchPage(page: Page, into: CapturedError[], testInfo: TestInfo) {
  const record = (kind: ErrorKind, name: string, message: string, stack: string, where?: string) => {
    const normalized = normalizeMessage(message);
    const frame = topAppFrame(stack || message);
    const entry: CapturedError = {
      fingerprint: fingerprintOf({ kind, name, normalized, frame }),
      source: 'sweep',
      kind,
      name,
      message,
      normalized,
      frame,
      stack: stripUrls(stack),
      // Read rather than awaited: a listener that awaits anything can be running while the page
      // is being closed, and `url()` is the one accessor that cannot fail for that reason.
      pageUrl: page.url(),
      project: testInfo.project.name,
      spec: testInfo.titlePath[0] ?? '',
      test: testInfo.title,
      at: new Date().toISOString(),
    };
    if (where) {
      reportedFrom.set(entry, where);
    }
    into.push(entry);
  };

  // A throw and a rejection nothing handled both arrive here, which is why this is not just a
  // console listener: an uncaught error is reported to the console too, but only this event
  // carries the error object, and with it the stack the frame is read from.
  page.on('pageerror', (error) => {
    record('uncaught', error.name, error.message, error.stack ?? '');
  });

  page.on('console', (message) => {
    if (message.type() !== 'error') {
      return;
    }
    // An uncaught error arrives here as well, as the line the browser prints about it, and that
    // line is worth strictly less: it carries no error object, so no stack, so no frame in our own
    // code. It is recorded anyway and dropped when the test ends — see `withoutEchoes`, which can
    // compare the two without depending on which event the browser raises first.
    const where = message.location();
    const address = where.url ? `${where.url}:${where.lineNumber}:${where.columnNumber}` : '';
    record('console', '', message.text(), address ? `\n    at ${address}` : '', address);
  });
}

/**
 * The suite's `test`, with the console watched for every test that uses it.
 *
 * Specs import `test` from here rather than from Playwright directly. That is a real cost — a
 * new spec that forgets is silently unwatched — and it is the only way Playwright offers to
 * reach every page a test opens. The step that groups a run's recorded errors reports any spec
 * that is not importing this, so the omission surfaces when the errors are read rather than
 * staying invisible forever.
 */
/** Records the language choice on a context, before any page of it exists. */
async function readEnglish(context: BrowserContext) {
  await context.addInitScript(
    ({ key, language, welcomeKey }) => {
      try {
        window.localStorage.setItem(key, language);
        // Every account the suite signs in with was made for the run, so each is new enough to be
        // greeted; the greeting is a dialog over whatever page the spec opened. It is marked as
        // already shown, and a spec about the greeting itself removes the mark.
        window.localStorage.setItem(welcomeKey, '1');
      } catch {
        // Private windows and blocked site data throw. The suite then runs in the default
        // language and fails on a label, which is the same visible outcome as before this
        // existed — there is nothing better to do here.
      }
    },
    { key: CHOICE_KEY, language: 'en', welcomeKey: WELCOME_SEEN_KEY },
  );
}

/**
 * How the test now running in this worker watches a context, or null between tests.
 *
 * A worker runs one test at a time, so "the test now running" is one value. It is set when the
 * guard's fixture starts and cleared when it ends, and it exists for `ownContext` below: a context
 * a test makes for itself is not the fixture's, and nothing else would ever look at its pages.
 */
let watchForRunningTest: ((context: BrowserContext) => void) | null = null;

/**
 * A browser context of the test's own — a second person signed in beside the first, or a visitor
 * holding nothing but a link — made the way the fixture's context is.
 *
 * Two things are true of the fixture's context that a bare `browser.newContext()` gets neither
 * of. It reads English: the application opens in Romanian, and a context without the recorded
 * choice dies at the sign-in form waiting for a password field labelled in another language,
 * naming only the locator. And it is watched: the guard records what the fixture's pages report,
 * so whatever a second person's screen reported was seen by nobody, in the very flows that are
 * about what one person sees of what another did. Every context a spec makes comes from here, and
 * a script test fails the gate on one that does not.
 *
 * The caller closes it, as it would one of its own.
 */
export async function ownContext(
  browser: Browser,
  options?: Parameters<Browser['newContext']>[0],
): Promise<BrowserContext> {
  const context = await browser.newContext(options);
  await readEnglish(context);
  watchForRunningTest?.(context);
  return context;
}

/**
 * A browser that has never chosen a language here — somebody opening a link they were sent, on a
 * machine that has not seen this installation before.
 *
 * The one context in the suite that does not read English, for the one question the others
 * cannot ask: what does the application open in when nobody has said? Every other context has
 * the choice recorded before its first page exists, so a spec using them proves what follows a
 * choice and never what precedes one. Watched exactly as `ownContext` is; nothing in it can be
 * found by an English label until the page under test has been told to speak English.
 *
 * The caller closes it.
 */
export async function firstVisitContext(
  browser: Browser,
  options?: Parameters<Browser['newContext']>[0],
): Promise<BrowserContext> {
  const context = await browser.newContext(options);
  watchForRunningTest?.(context);
  return context;
}

export const test = base.extend<{ consoleErrors: ConsoleErrorGuard }>({
  /**
   * The browser reads English, because the specs are written in it.
   *
   * The application opens in Romanian. Every spec here finds its controls by their visible
   * label — `getByLabel('Password')`, `getByRole('button', { name: 'Sign in' })` — so without
   * this the whole suite fails at the login form and says only that it was waiting for a
   * password field, which is a long way from "the default language changed".
   *
   * This is the same decision the unit suite makes in `setupTests.ts`, and it is made in one
   * place for the same reason the error-identity rule above is imported rather than copied: two
   * observers that disagree are worse than either. The key comes from the application's own
   * module, so the language the switch writes and the one seeded here cannot drift apart.
   *
   * Seeded on the context, not the page: the init script has to be registered before any page
   * exists, or the first navigation happens in Romanian anyway. Overriding `context` rather than
   * adding an auto fixture guarantees that ordering — `page` is built from this context.
   *
   * A spec that wants to prove something about Romanian sets the key itself; this is the
   * starting language, not a lock.
   */
  // The second parameter is named `provide` rather than `use`, which is what the fixture below
  // calls it and what Playwright's own examples use. React 19 added a `use()` hook, so the lint
  // rule that enforces where hooks may be called reads `await use(context)` — a bare identifier
  // passed to `use` — as a hook called outside a component, and fails the build. Renaming the
  // parameter says the same thing to Playwright and nothing at all to that rule; suppressing the
  // rule here would have switched it off for a real mistake later in the same file.
  context: async ({ context }, provide) => {
    await readEnglish(context);
    await provide(context);
  },

  consoleErrors: [
    async ({ context }, use, testInfo) => {
      const captured: CapturedError[] = [];
      const allowed: { pattern: RegExp; reason: string }[] = [];
      const watched = new WeakSet<Page>();

      const watch = (page: Page) => {
        if (!watched.has(page)) {
          watched.add(page);
          watchPage(page, captured, testInfo);
        }
      };

      // The context rather than the page, so that a window the application pops out is watched
      // too — the multi-window flows are exactly where a second window's errors would otherwise
      // go unseen. Both routes are taken because which of them yields the first page depends on
      // whether this fixture is set up before Playwright creates it.
      // Requests the browser cut off because the network changed, across every page of every
      // watched context. The test is marked at the first of them and not when it ends: a test that
      // dies badly enough to skip its own ending is one of the tests the mark is for.
      let cutOff = 0;
      const noteCutOff = (request: Request) => {
        if (request.failure()?.errorText !== 'net::ERR_NETWORK_CHANGED') {
          return;
        }
        cutOff += 1;
        if (cutOff === 1) {
          testInfo.annotations.push({
            type: NETWORK_CHANGED,
            description: "the machine's network changed under the browser and cut requests off",
          });
        }
      };

      // Writes to the shared administrator's preferences, refused when the test ends.
      let sharedPreferenceWrites = 0;
      const notePreferenceWrite = (request: Request) => {
        if (writesSharedAccountPreferences(request)) {
          sharedPreferenceWrites += 1;
        }
      };

      const watchContext = (watchedContext: BrowserContext) => {
        watchedContext.on('page', watch);
        watchedContext.pages().forEach(watch);
        watchedContext.on('requestfailed', noteCutOff);
        watchedContext.on('request', notePreferenceWrite);
      };
      watchContext(context);
      // And any context the test goes on to make for itself, through `ownContext`.
      watchForRunningTest = watchContext;

      const unexplained = () =>
        withoutEchoes(captured).filter(
          (error) =>
            !allowed.some((entry) => accountsFor(entry.pattern, error)) &&
            !ALLOWED_EVERYWHERE.some((entry) => accountsFor(entry.pattern, error)),
        );

      await use({
        allow: (pattern, reason) => allowed.push({ pattern, reason }),
        captured: unexplained,
      });
      watchForRunningTest = null;

      // A handler that asks the server and changes its answer can still be waiting when a test ends.
      // Left in place it fails then, and the failure is put on whatever test this worker runs next.
      await Promise.all(context.pages().map((page) => page.unrouteAll({ behavior: 'ignoreErrors' })));

      // Not subject to the console gate's mode: this is not about what the application reported but
      // about one test reaching into every other test's screen, which no mode makes acceptable.
      // Checked last, so that the console's own report below is still made for the same test.
      const refuseSharedPreferenceWrites = () => {
        if (sharedPreferenceWrites > 0) {
          throw new Error(
            `${sharedPreferenceWrites} write(s) to the shared administrator's account preferences. ` +
              'Preferences follow the account into every other test signed in as the administrator: ' +
              "change them as an account of the test's own (registerAccount in arrange.ts) instead.",
          );
        }
      };

      if (cutOff > 0) {
        process.stdout.write(
          `\n  the network changed under the browser in "${testInfo.title}" ` +
            `[${testInfo.project.name}]: ${cutOff} request(s) cut off\n`,
        );
      }

      // What the global list passed over is still said, in one line: it is excused, not unseen.
      // The entry there stands for the machine's network changing under the browser, and what
      // follows such a change — a route that failed to load, a request that never came back — is
      // a failure with no cause in sight unless the change is named beside it.
      const passedOver = withoutEchoes(captured).filter((error) =>
        ALLOWED_EVERYWHERE.some((entry) => accountsFor(entry.pattern, error)),
      );
      if (passedOver.length > 0) {
        const note = `${passedOver.length} console error(s) passed over by the global list`;
        testInfo.annotations.push({ type: 'console-errors-allowed', description: note });
        process.stdout.write(
          `\n  ${note} in "${testInfo.title}" [${testInfo.project.name}]: ${[
            ...new Set(passedOver.map((error) => error.message.split('\n')[0])),
          ].join('; ')}\n`,
        );
      }

      const found = unexplained();
      if (found.length === 0) {
        refuseSharedPreferenceWrites();
        return;
      }

      // One line per error, in the test's own artifact directory — which Playwright empties
      // before each run, so what is there afterwards is this run and not an accumulation.
      const path = testInfo.outputPath('console-errors.jsonl');
      writeFileSync(path, `${found.map((error) => JSON.stringify(error)).join('\n')}\n`, 'utf8');
      await testInfo.attach('console-errors.jsonl', { path, contentType: 'application/x-ndjson' });

      const groups = [...new Set(found.map((error) => error.fingerprint))];
      const summary = `${found.length} console error(s), ${groups.length} distinct`;
      testInfo.annotations.push({ type: 'console-errors', description: summary });
      // Printed as well as attached: an artifact nobody opens is not a report, and the point of
      // either mode is that the errors are seen during an ordinary run.
      process.stdout.write(
        `\n  ${summary} in "${testInfo.title}" [${testInfo.project.name}]\n${found
          // The frame as well as the message: "a resource failed to load" says only that one did,
          // and the frame is the only thing separating one missing file from another.
          .map((error) => `    ${error.fingerprint}  ${error.message.split('\n')[0]} [${error.frame}]`)
          .join('\n')}\n`,
      );

      if (gateMode === 'enforce') {
        throw new Error(
          `${summary}. Fix them, or declare the expected ones with consoleErrors.allow(pattern, reason).\n` +
            found.map((error) => `  [${error.fingerprint}] ${error.message}`).join('\n'),
        );
      }
      refuseSharedPreferenceWrites();
    },
    { auto: true },
  ],
});
