// SPDX-License-Identifier: AGPL-3.0-or-later
//
// Stand up everything the browser leg needs, run it, and take it down again.
//
//   node scripts/e2e.mjs                     # the whole suite
//   node scripts/e2e.mjs smoke trips         # only these spec files
//   node scripts/e2e.mjs --keep              # leave the stack up afterwards
//   node scripts/e2e.mjs --project=desktop   # one Playwright project
//   node scripts/e2e.mjs --mode fast         # the quick look: desktop only, no 3D scenes
//
// --mode fast (or SILEXGIS_TEST_MODE=fast) is the form for a look taken while work is in
// progress. It leaves out the three phone projects and the few specs that draw a 3D scene, which
// this machine renders in software — a large share of a run's time for a small share of what
// most changes touch. It is less coverage, not the same coverage sooner, and the run's first and
// last lines say what did not run; a spec named on the command line runs whatever the mode.
// What it leaves out, and why, is in e2e-mode.mjs. Without it the run is the whole suite.
//
//   node scripts/e2e.mjs --affected master   # only the specs that answer for the change
//
// --affected <base> runs the specs the working tree's changes against <base> select — and the
// smoke spec, always — by the map in e2e-affected.map.mjs. A change wider than the map is not run
// under this name: the runner says why and exits 10, and the whole suite is the command without
// the option. It combines with --mode fast, which is the quickest look there is.
//
// Why this exists. Every piece of the browser leg was already here — the browsers are
// installed, the specs are written, the config knows how to start Vite — and it was still
// skipped batch after batch, always for the same reason: standing up a database, a migrated
// API on the right port with the right non-default settings, and a seeded demo dataset is
// four commands nobody has written down, and getting one of them subtly wrong produces a
// suite that fails for reasons that have nothing to do with the change under test. So the
// four commands are written down here, once.
//
// It runs on its own ports and its own database container by default, so it cannot collide
// with a dev stack somebody is using, and cannot be the run that quietly migrates the shared
// dev database. Set SILEXGIS_E2E_REUSE=1 to point it at an already-running stack instead.
//
// A failure during which the browser reported the machine's network changing under it is run
// again on its own, and that second result is its verdict; every other failure stands as it
// fell. Why, and exactly which failures, is in e2e-verdict.mjs. The exit code is non-zero
// whenever Playwright's report holds a failing, interrupted or retried test, an error outside any
// test, or a failing status it does not explain — whatever a second run of the cut-off ones said.
//
// Exit codes: 0 green; 1 anything red; 10 an --affected selection wider than the map; 11 a port the
// run needs is already listening, or belongs to another browser run that is still going, or is not
// a usable port number, so nothing was started.
//
// Cross-platform: no shell-isms, paths joined rather than concatenated, and every child
// process spawned with an argument array rather than a command line.
import { spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import process from 'node:process';

import { pruneDependencyCaches } from './dependency-caches.mjs';
import { selectionFor } from './e2e-affected.mjs';
import { forTheApi, leftoverApiPid, playwrightCommand, processStartTime } from './e2e-env.mjs';
import { describeFast, fastRun, modeOf, suiteOf } from './e2e-mode.mjs';
import { REFUSED_EXIT_CODE, portRefusal } from './e2e-ports.mjs';
import { claim, clearTheWay, sameProcess, thisRun } from './e2e-runs.mjs';
import {
  ATTEMPTS,
  canBeJudged,
  describe,
  judgeRun,
  readReport,
  withReport,
} from './e2e-verdict.mjs';

const repoRoot = join(dirname(fileURLToPath(import.meta.url)), '..');
const clientDir = join(repoRoot, 'client');
const apiDir = join(repoRoot, 'server', 'src', 'SilexGis.Api');

// Deliberately not 5432/5080/5173. Those belong to whatever the developer is already running,
// and the failure mode of borrowing them is not an error — it is a suite that passes or fails
// against somebody else's data.
const DB_PORT = process.env.SILEXGIS_E2E_DB_PORT ?? '5447';
const API_PORT = process.env.SILEXGIS_E2E_API_PORT ?? '5081';
const DEV_PORT = process.env.SILEXGIS_E2E_DEV_PORT ?? '5174';
// Named after its port, not a constant. The ports are what make two runs independent, and a
// fixed container name quietly undid that: a second run's `docker rm -f` removed the first
// run's database out from under it, and the first died at "seeding failed" with nothing
// pointing at the other run. Two checkouts compared side by side is exactly what this script
// is for, so the isolation it advertises has to hold for the container too. What the container
// says about its run, and why the name alone is not enough, is in e2e-runs.mjs.
const DB_NAME = `silexgis-e2e-db-${DB_PORT}`;
const PORTS = { db: DB_PORT, api: API_PORT, dev: DEV_PORT };

const ADMIN_EMAIL = 'admin@dev.local';
const ADMIN_PASSWORD = 'dev-admin-pass-1';

// Where the API's process id is left between runs.
//
// This exists because the first thing this script did in practice was leave an API behind: killed
// mid-run, the `finally` never ran, and the *next* run found something already answering on its
// port and reported "API: ready after 0s" — serving the whole suite from the previous run's
// process. That is the failure this project has been bitten by before, and it is worse than a
// crash: the run is green, and green about the wrong build.
// Per API port, for the same reason the container is: two runs that differ only by port must
// not find each other's pid here and kill it. That is not hypothetical even within one
// checkout — a worktree created for a side-by-side comparison may symlink `node_modules`, which
// makes this literally the same file in both trees.
const PID_FILE = join(
  repoRoot, 'client', 'node_modules', '.cache', `silexgis-e2e-api-${API_PORT}.pid`);

/**
 * Kill an API this script left behind, so a stale one can never quietly serve the run — but only
 * when the pid still names that API. The file survives a reboot, after which its number belongs
 * to whatever process was given it, perhaps another checkout's test host; so the start time
 * recorded with the pid has to match too. Anything else is left alone, and the port check that
 * follows refuses the run if the port is taken. So is the API of a run that is still going, which
 * is named in the same file: that one is not left behind, whatever port this run was given.
 */
function killPreviousApi() {
  if (!existsSync(PID_FILE)) return;
  const recorded = readFileSync(PID_FILE, 'utf8');
  const [, , runner, runnerStart] = recorded.trim().split(/\s+/);
  if (runner && sameProcess(Number(runner), runnerStart)) return;
  const pid = leftoverApiPid(recorded);
  if (pid !== null) {
    try {
      process.kill(pid);
      console.log(`Stopped an API left by an earlier run (pid ${pid}).`);
    } catch {
      // Already gone, which is the normal case.
    }
  }
  rmSync(PID_FILE, { force: true });
}

const args = process.argv.slice(2);
const keep = args.includes('--keep');
const reuse = process.env.SILEXGIS_E2E_REUSE === '1';
// Everything except this script's own flag goes to Playwright untouched. Filtering to an
// allow-list is what the first version did, and it silently swallowed `--repeat-each=3` —
// the run reported one pass where three were asked for, which reads as a settled answer
// rather than as a dropped argument. Passing the rest through means `-g`, `--repeat-each`,
// `--headed`, `--project` and anything Playwright grows later all work without being listed.
let passthrough = args.filter((a) => a !== '--keep');

// The fast form, when asked for: fewer projects and fewer specs, worked out before anything is
// started so that a request it cannot meet costs nobody a database and a build.
let fastLeftOut = null;
try {
  const { mode, rest } = modeOf(passthrough);
  passthrough = rest;
  const { specs, phoneOnly } = suiteOf(clientDir, join);

  const affectedAt = passthrough.indexOf('--affected');
  if (affectedAt !== -1) {
    const base = passthrough[affectedAt + 1];
    if (!base || base.startsWith('-')) throw new Error('--affected takes the ref to compare with, as in --affected master');
    passthrough.splice(affectedAt, 2);
    const selection = selectionFor(base, join(clientDir, 'e2e'));
    console.log(`against ${selection.base}: ${selection.changed} changed files`);
    for (const reason of selection.reasons) console.log(`  - ${reason}`);
    if (selection.whole) {
      console.log('The whole suite is not run under this name: run it without --affected.');
      process.exit(10);
    }
    // The fast form has one project, and a phone spec has no test in it.
    const isPhoneOnly = (name) => phoneOnly.some((pattern) => pattern.test(name));
    const selected = selection.specs.filter((name) => mode !== 'fast' || !isPhoneOnly(name));
    console.log(`${selected.length} specs answer for it: ${selected.join(', ')}`);
    const dropped = selection.specs.filter((name) => !selected.includes(name));
    if (dropped.length > 0) console.log(`not run in the fast form (phone specs): ${dropped.join(', ')}`);
    passthrough = [...passthrough, ...selected.map((name) => `e2e/${name}`)];
  }

  if (mode === 'fast') {
    const fast = fastRun(passthrough, specs, phoneOnly);
    if (fast.refusal) throw new Error(fast.refusal);
    passthrough = fast.argv;
    fastLeftOut = fast.leftOut;
  }
} catch (error) {
  console.error(`e2e: ${error.message}`);
  process.exit(1);
}

// The scan worker's hand-off directory, per API port for the same reason the pid file is. The
// browser lane runs no scan worker, so nothing processes a point cloud or a recording here; what
// is put in it is only the file an HDMapping worker writes when it starts — the installed
// program's default parameters — taken from an invented fixture, so the processing-profile pages
// can check an imported parameter file against something, as they do on an installation whose
// worker has run once. Processing stays off: a recording still stops where odometry would start.
const SCAN_HANDOFF_DIR = join(
  repoRoot, 'client', 'node_modules', '.cache', `silexgis-e2e-scans-${API_PORT}`);

// The karstnet worker's, likewise: empty, and per API port.
const KARSTNET_HANDOFF_DIR = join(
  repoRoot, 'client', 'node_modules', '.cache', `silexgis-e2e-karstnet-${API_PORT}`);

/** Puts the invented HDMapping defaults where the API reads a worker's, replacing any earlier run's. */
function prepareScanHandoff() {
  rmSync(SCAN_HANDOFF_DIR, { recursive: true, force: true });
  rmSync(KARSTNET_HANDOFF_DIR, { recursive: true, force: true });
  const defaults = join(SCAN_HANDOFF_DIR, 'defaults');
  mkdirSync(defaults, { recursive: true });
  writeFileSync(
    join(defaults, 'hdmapping.odometry.json'),
    readFileSync(join(repoRoot, 'client', 'e2e', 'fixtures', 'e2e-hdmapping-odometry-defaults.json')));
}

const apiEnv = forTheApi(process.env, {
  ASPNETCORE_ENVIRONMENT: 'Development',
  ASPNETCORE_URLS: `http://localhost:${API_PORT}`,
  SILEXGIS__Db__ConnectionString:
    `Host=localhost;Port=${DB_PORT};Database=silexgis;Username=silexgis;Password=silexgis`,
  // The bootstrap administrator the specs sign in as. Demo credentials against a throwaway
  // database on loopback; there is nothing here worth protecting and the specs need to know
  // them, so they are the same well-known pair `client/e2e/helpers.ts` names.
  SILEXGIS__Admin__Email: ADMIN_EMAIL,
  SILEXGIS__Admin__Password: ADMIN_PASSWORD,
  // Off by default, and one flow needs it: nothing but self-registration mints the second
  // account that flow requires, and it fails rather than skipping without it.
  SILEXGIS__Auth__OpenRegistration: 'true',
  // Sign-in throttling allows sixty calls a minute per address, and the sixty-first is refused
  // (measured: sixty answers, then 429). Every worker of a run reaches the API from this one
  // machine, every test signs in afresh, and a sign-in is two of those calls — the credentials
  // and the code exchange — so the whole run shares thirty sign-ins a minute. Two workers never
  // get near that; the sixteen this machine starts by default do, and what a refused sign-in
  // looks like from a test is a map that never appears, with nothing naming the throttle. The
  // throttle is a property the integration tests prove with limits of their own; here it would
  // only measure how fast the suite runs. The integration factory lifts it the same way.
  SILEXGIS__Auth__RateLimitPerMinute: '100000',
  // No grace after a watch closes. The archive of a cave's past trips lists a closed trip only once
  // it has left the live window; the spec that stands a real archive up closes its trip a moment
  // before reading it, and fails rather than skipping where a grace is set. None is what an
  // installation has when it sets nothing — written out here so that the spec does not come to
  // depend on a default. Nothing else in the suite reads a closed trip's public link from the
  // server, so nothing else notices the difference.
  SILEXGIS__TripTracking__ShareGraceAfterClose: '00:00:00',
  // The SPA is served from the e2e dev port, so that is where the authorization server has to
  // be willing to send a browser back to. Without this every sign-in dies at the redirect.
  SILEXGIS__Auth__AdditionalRedirectUris__0: `http://localhost:${DEV_PORT}/auth/callback`,
  SILEXGIS__Scans__HandoffRoot: SCAN_HANDOFF_DIR,
  // Building a cave's survey from a git repository is off unless switched on, and its spec links a
  // repository the spec itself makes on this machine, which only a local address can name. No
  // watch: a build starts when the spec asks for one, so nothing runs on a schedule of its own.
  SILEXGIS__Pipeline__Enabled: 'true',
  SILEXGIS__Pipeline__AllowLocalRepositories: 'true',
  SILEXGIS__Pipeline__PollInterval: '00:00:00',
  // The analyses of a passage network are offered only where the karstnet worker is switched on. The
  // browser lane runs none, so one that is asked for waits, which is what its spec looks at; what a
  // worker makes of one is the server suite's to prove, against the real container.
  SILEXGIS__Karstnet__Enabled: 'true',
  SILEXGIS__Karstnet__HandoffRoot: KARSTNET_HANDOFF_DIR,
});

function run(cmd, argv, opts = {}) {
  const r = spawnSync(cmd, argv, { stdio: 'inherit', ...opts });
  if (r.error) throw r.error;
  return r.status ?? 1;
}

function step(message) {
  console.log(`\n=== ${message}`);
}

async function waitFor(label, check, timeoutMs = 180_000) {
  const started = Date.now();
  while (Date.now() - started < timeoutMs) {
    if (await check()) {
      console.log(`${label}: ready after ${Math.round((Date.now() - started) / 1000)}s`);
      return;
    }
    await new Promise((r) => setTimeout(r, 1000));
  }
  throw new Error(`${label}: not ready within ${timeoutMs / 1000}s`);
}

function teardown() {
  if (reuse) {
    // A reused stack belongs to whoever stood it up, and is reused precisely so the next run can be
    // pointed at it too. Removing its database here would leave the API still answering on its port
    // with nothing behind it, and the next run would fail at sign-in for no reason it could name.
    console.log(`\nReused stack left standing: API :${API_PORT}, database :${DB_PORT} (${DB_NAME}).`);
    return;
  }
  if (keep) {
    console.log(`\nLeft standing (--keep): API :${API_PORT}, database :${DB_PORT} (${DB_NAME}).`);
    console.log(`Remove it with: docker rm -f -v ${DB_NAME}`);
    return;
  }
  step('Tearing the stack down');
  if (api?.pid) {
    // By the handle this script owns, never by process name: other checkouts on this machine
    // run their own API and their own test suites, and killing "dotnet" would take them too.
    try { process.kill(api.pid); } catch { /* already gone */ }
  }
  rmSync(PID_FILE, { force: true });
  // By id, and only the one this run started: the name may be another run's by now. `-v` because
  // the PostGIS image keeps its cluster in an anonymous volume, which a plain `rm` leaves behind.
  if (databaseId) spawnSync('docker', ['rm', '-f', '-v', databaseId], { stdio: 'ignore' });
}

/** Ends the run before it has started anything of its own that is still standing. */
function refuse(refusal) {
  console.error(`e2e: ${refusal.message}`);
  process.exit(REFUSED_EXIT_CODE);
}

/**
 * One Playwright run, with its report written beside its artifacts in `outputDir`.
 *
 * The report's place is named through the environment rather than in the configuration, so that
 * the first run and a run made to judge it cannot write over each other.
 */
function browserRun(argv, outputDir) {
  const reportFile = join(clientDir, outputDir, 'report.json');
  rmSync(reportFile, { force: true });
  const playwright = playwrightCommand(clientDir, withReport(argv));
  const status = run(playwright.command, playwright.args, {
    cwd: clientDir,
    env: {
      ...process.env,
      SILEXGIS_DEV_PORT: DEV_PORT,
      // Tells the Playwright config not to adopt a dev server it did not start. Without this a
      // Vite left over from an earlier run serves the previous code, and the run reports on
      // assets that are no longer on disk.
      SILEXGIS_E2E_MANAGED: '1',
      SILEXGIS_API_TARGET: `http://localhost:${API_PORT}`,
      PLAYWRIGHT_JSON_OUTPUT_FILE: reportFile,
    },
  });
  return { status, report: readReport(reportFile) };
}

/**
 * The exit code of a run, after its failures have been told apart (see judgeRun).
 *
 * The failures the browser put down to a network change are run again, one worker, each in the
 * project it failed in, against the stack that is still standing. Their artifacts go to a
 * directory of their own per attempt and project: Playwright empties the directory it is given
 * before it starts, and the first run's traces are the evidence for every failure that stands.
 */
function judged(first, judgeable) {
  const againRoot = 'test-results-again';
  const result = judgeRun({
    status: first.status,
    report: first.report,
    judgeable,
    announce: (attempt, pending) => {
      // Only a run that has something to run again leaves this directory behind, and it starts empty.
      if (attempt === 1) rmSync(join(clientDir, againRoot), { recursive: true, force: true });
      step(`${pending.length} failure(s) were cut off by a network change; `
        + `running them again on their own (${attempt} of ${ATTEMPTS})`);
      for (const test of pending) console.log(`  ${describe(test)}`);
    },
    rerun: (project, places, attempt) => {
      const outputDir = join(againRoot, String(attempt), project);
      return browserRun(
        [...places, `--project=${project}`, '--workers=1', `--output=${outputDir}`], outputDir);
    },
  });
  if (result.lines.length > 0) {
    step('What the failures were');
    for (const line of result.lines) console.log(line);
  }
  return result.exitCode;
}

let api;
let databaseId;
let exitCode = 1;
try {
  if (!reuse) {
    killPreviousApi();
    // Whatever else is listening on a port this run needs is not ours to stop. Refusing is the only
    // honest option — running anyway would test whatever is there and call the result ours. The API
    // and development-server ports are asked first, before Docker is asked anything.
    const early = await portRefusal(PORTS, undefined, ['api', 'dev']);
    if (early) refuse(early);
    // Free ports do not mean that no run has taken them: one that is still building listens on none
    // but its database's. A living run is refused here by what its container says; what an earlier
    // --keep or a killed run left under this name is removed, as it would otherwise hold the port
    // and make the check below refuse for something no run needs any more.
    const blocked = clearTheWay(DB_NAME, PORTS);
    if (blocked) refuse(blocked);
    const late = await portRefusal(PORTS, undefined, ['db']);
    if (late) refuse(late);
  }
  if (!existsSync(join(clientDir, 'node_modules'))) {
    console.error('client/node_modules is missing — run `npm ci` in client/ first.');
    process.exit(1);
  }
  // Every dev server keeps a dependency cache of its own, and a checkout that is removed leaves
  // its caches in the node_modules it shared. This is the one place every checkout passes through.
  for (const checkout of pruneDependencyCaches(join(clientDir, 'node_modules', '.vite'))) {
    console.log(`Removed the dependency cache of a checkout that is gone: ${checkout}`);
  }

  if (!reuse) {
    step(`Database on :${DB_PORT}`);
    const claimed = claim(DB_NAME, thisRun(PORTS, repoRoot), (labels) => run('docker', [
      'run', '-d', '--name', DB_NAME, ...labels,
      // Loopback only: a published port bypasses the host firewall's input chain, so a bare
      // mapping would offer this well-known-password database to the whole tailnet.
      '-p', `127.0.0.1:${DB_PORT}:5432`,
      '-e', 'POSTGRES_DB=silexgis',
      '-e', 'POSTGRES_USER=silexgis',
      '-e', 'POSTGRES_PASSWORD=silexgis',
      'postgis/postgis:17-3.5',
    ]));
    if (claimed.refusal) refuse(claimed.refusal);
    if (!claimed.id) throw new Error('could not start the database');
    databaseId = claimed.id;

    // Asked over TCP, not over the socket: while the image sets a new database up it runs a
    // temporary server that answers on the socket alone and is then stopped. Taken for the real one
    // on a busy disk, it ends the seeding's first connection half-way.
    await waitFor('database', () =>
      spawnSync('docker', ['exec', DB_NAME, 'pg_isready', '-h', '127.0.0.1', '-U', 'silexgis'],
        { stdio: 'ignore' }).status === 0, 60_000);

    // The API project and what it references, not the solution: the browser leg runs no test
    // assembly, and building them all costs a gigabyte of output and a third of the build's time
    // on every run and every CI job for nothing it uses.
    step('Building the API');
    if (run('dotnet', ['build', join(apiDir, 'SilexGis.Api.csproj')]) !== 0) {
      throw new Error('the API did not build');
    }

    // Migrations run at start-up, so seeding is what forces them: this both creates the
    // schema and loads the demo dataset the specs read, and it exits when it is done.
    prepareScanHandoff();
    step('Migrating and seeding the demo dataset');
    if (run('dotnet', ['run', '--no-build', '--no-launch-profile', '--', 'seed-demo'],
      { cwd: apiDir, env: apiEnv }) !== 0) {
      throw new Error('seeding failed');
    }

    step(`API on :${API_PORT}`);
    // --no-launch-profile, because launchSettings.json pins :5080 and would silently override
    // the port this whole run is addressed at.
    api = spawn('dotnet', ['run', '--no-build', '--no-launch-profile'],
      { cwd: apiDir, env: apiEnv, stdio: 'ignore', detached: false });
    mkdirSync(dirname(PID_FILE), { recursive: true });
    // Written before the wait, not after: a run killed while the API is still starting is exactly
    // the case that strands one, and a pid recorded only on success would miss it.
    // With this run's own beside it, so that another run can tell a stranded API from one in use.
    const recorded = [api.pid, process.pid].map((pid) => `${pid} ${processStartTime(pid) ?? '-'}`);
    writeFileSync(PID_FILE, recorded.join(' '));
    await waitFor('API', async () => {
      try {
        const r = await fetch(`http://localhost:${API_PORT}/openapi/v1.json`);
        return r.ok;
      } catch { return false; }
    });
  }

  step('Running the browser leg');
  if (fastLeftOut) console.log(describeFast(fastLeftOut));
  const first = browserRun(passthrough, 'test-results');
  // Always judged, a run that exited 0 included: the exit code is Playwright's report read through
  // judgeRun, never Playwright's status alone and never a re-run's result alone.
  exitCode = judged(first, canBeJudged(passthrough));
  // Last, where a verdict is read: a pass in this form is not the suite's.
  if (fastLeftOut) console.log(`\n${describeFast(fastLeftOut)}`);
} catch (error) {
  console.error(`\n${error.message}`);
} finally {
  teardown();
}

process.exit(exitCode);
