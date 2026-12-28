// SPDX-License-Identifier: AGPL-3.0-or-later

// The whole API integration suite on one machine, dealt into shards that run side by side.
//
// A full run started the ordinary way is one test process against one PostGIS container, and a
// test process does not use the machine it is given. Measured over this suite: the tests' own
// time is about a tenth of a run, the rest goes between them — chiefly to building a host for
// each test — and a process doing that used about two cores with four test threads to spend.
// Threads do not spread that work; processes do. So this starts several, each given a share of
// the classes by the same deal the integration workflow uses for its hosted runners
// (scripts/gate-shard.mjs — every class in exactly one shard) and each standing up a database
// server of its own. Eight of them ran 2,614 tests in fifty-four minutes on a machine where the
// single process had been taking a day beside other work.
//
// The whole suite is dealt into more shards than run at once: --count says how many processes run
// side by side, and the deal has four times as many, the next one starting when one ends. The suite
// outgrew one deal of eight: on a busy machine its slowest shard took over two hours and a half
// while the quickest had been done for an hour and a half, and a process that old is taken for a
// stalled one — a watchdog that ends long-running processes with nothing written to disk for two
// minutes ended a healthy shard five times in three days, by SIGTERM and then SIGKILL, and what it
// had not run yet had no result. Shorter processes stay well under such a limit, lose less when one
// does die, and leave no processor idle behind the slowest. The price is a database server started
// per shard, a quarter of a minute each.
//
// One kind of class is kept out of the deal: a member of the suite's serial collection asserts
// that something stays responsive, which measures the machine as much as the code, and the suite
// runs such a class with nothing beside it in its process. Beside seven other processes that
// would mean nothing, so those classes run last and alone, once every shard has ended.
//
// It builds nothing. The assemblies it runs are the ones already built for the project, so that
// what was built and what was tested are the same thing; build first.
//
// Usage, from the repository root:
//   node scripts/gate-sharded.mjs [--count 8] [--threads 4] [--results <dir>] [--project <csproj>]
//                                 [--only 2,5,quiet] [--mode precise|fast]
//                                 [--classes A,B,C | --affected <base>]
//
// --classes deals only the named classes, for a run that is not the whole suite, and --affected
// deals the classes that answer for the working tree's changes against <base>, as
// scripts/gate-affected.mjs selects them: they cost the same per test as any others, and several
// processes pay it side by side just as well for forty classes as for all of them. Fewer
// processes are started for fewer classes, since each stands up a database server before its
// first test; --count is then the most there may be. A change that selects the whole suite is
// not run under this name: the runner says so and exits 10, as gate-affected does.
//
// --mode says how much of its surroundings each test has to itself. `precise`, the default, is the
// suite as written: an application built for every test. `fast` lets the tests of a class take
// turns on one running application where they ask for the same one, which is several times
// quicker and proves less — see TestMode in the test project's Support directory. The mode is
// handed to the test processes as SILEXGIS_TEST_MODE, printed first and last in the output, and
// checked afterwards against what the processes say they did: how many applications they built,
// and how many times a test was handed one already running.
//
// --only runs just those shards of the deal (and `quiet`, the classes that run alone), by the
// numbers in the names of their results and with the same --count, for the one that died of something other than its tests. The classes are read from beside the project
// that is run, so a project in another checkout is dealt by that checkout's classes.
//
// Each run writes `shard-<n>.trx` and `shard-<n>.log` (`quiet.trx`, `quiet.log`) into the results
// directory. When the last one ends, the runner's own summary line of every one is printed again,
// one per line, so that whatever reads this output for a verdict — scripts/gate-lock.mjs does —
// adds up the same lines it would have read from a single run. The exit code is 0 only when every
// one's was.

import { spawn, spawnSync } from 'node:child_process';
import { createWriteStream, existsSync, mkdirSync, readFileSync, rmSync, statSync } from 'node:fs';
import { availableParallelism, constants } from 'node:os';
import { delimiter, dirname, join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import process from 'node:process';

import { filterExpression, selectionFor } from './gate-affected.mjs';
import { listClasses, shard, testDir } from './gate-shard.mjs';

/**
 * The classes that must run with nothing beside them: the members of the serial collection.
 *
 * Read from the sources, where the membership is declared, so that a class joining the collection
 * tomorrow is kept out of the deal without anybody remembering to say so here.
 */
export function quietClasses(dir, classes) {
  return classes.filter((name) =>
    /\[Collection\(SerialCollection\.Name\)\]/.test(readFileSync(join(dir, `${name}.cs`), 'utf8')));
}

/** The runner's last summary line in a shard's output, or null when it never printed one. */
export function summaryLineOf(output) {
  const lines = (output || '').match(
    /^\s*(?:Passed|Failed|Skipped)!\s*-\s*Failed:\s*\d+,\s*Passed:\s*\d+,\s*Skipped:\s*\d+,\s*Total:\s*\d+.*$/gm,
  );
  return lines ? lines.at(-1).trim() : null;
}

/** Whether the runner says its test process went away under it; the summary counts only what had ended by then. */
export function diedEarly(output) {
  return /Test process crashed|Test host process crashed|The active test run was aborted/i.test(output || '');
}

/**
 * How many test threads each shard gets when the caller does not say.
 *
 * The machine's cores shared out, and never fewer than two: a class waits on its database far
 * more than it computes, so a shard with one thread spends most of its time idle.
 */
export function threadsFor(count, cores = availableParallelism()) {
  // And never more than eight, the suite's own setting: past that a single process was measured
  // gaining nothing, so a lone shard is not handed the whole machine to idle on.
  return Math.min(8, Math.max(2, Math.floor(cores / count)));
}

/** How many shards of the whole suite are dealt for each process that runs side by side. */
export const ShardsPerProcess = 4;

/**
 * How many shards a run is dealt into: of the whole suite, `ShardsPerProcess` for each of the
 * `count` that run at once; of some classes, `count` at most and no more than they are worth.
 *
 * Every shard starts a database server and builds the schema into it before its first test —
 * a quarter of a minute nobody gets back. In precise mode a class is minutes of application
 * building, so a process for every two classes still pays; in fast mode a class is seconds, and
 * it takes half a dozen to be worth a server.
 */
export function sharesFor(count, classes, { restricted, mode }) {
  if (!restricted) return count * ShardsPerProcess;
  return Math.max(1, Math.min(count, Math.ceil(classes / (mode === 'fast' ? 6 : 2))));
}

/** Reads `--name value` options; anything it does not know is an error rather than a guess. */
export function parseArguments(argv) {
  const options = {
    count: 8, threads: null, results: null, project: null, only: null, mode: null, classes: null,
    affected: null,
  };
  const known = [
    '--count', '--threads', '--results', '--project', '--only', '--mode', '--classes', '--affected',
  ];
  for (let index = 0; index < argv.length; index += 1) {
    const name = argv[index];
    const value = argv[index + 1];
    if (!known.includes(name) || value === undefined) {
      throw new Error(`unknown or incomplete argument: ${name}`);
    }
    index += 1;
    if (name === '--count' || name === '--threads') {
      const number = Number(value);
      if (!Number.isInteger(number) || number < 1) {
        throw new Error(`${name} takes a whole number of at least 1, not "${value}"`);
      }
      options[name.slice(2)] = number;
    } else if (name === '--classes') {
      const classes = value.split(',').map((word) => word.trim()).filter(Boolean);
      if (classes.length === 0 || classes.some((word) => !/^[A-Za-z0-9]+Tests$/.test(word))) {
        throw new Error(`--classes takes test class names separated by commas, not "${value}"`);
      }
      options.classes = classes;
    } else if (name === '--mode') {
      if (value !== 'fast' && value !== 'precise') {
        throw new Error(`--mode is fast or precise, not "${value}"`);
      }
      options.mode = value;
    } else if (name === '--only') {
      const chosen = value.split(',').map((word) => (word === 'quiet' ? word : Number(word)));
      if (chosen.some((n) => n !== 'quiet' && (!Number.isInteger(n) || n < 0))) {
        throw new Error(
          `--only takes shard numbers from 0 and the word quiet, separated by commas, not "${value}"`);
      }
      options.only = chosen;
    } else {
      options[name.slice(2)] = value;
    }
  }
  const most = options.count * ShardsPerProcess;
  if (options.only?.some((n) => n !== 'quiet' && n >= most)) {
    throw new Error(`--only names a shard the deal does not have: there are ${most}, numbered from 0`);
  }
  if (options.classes && options.affected) {
    throw new Error('--classes names the classes and --affected has them worked out; say one of them');
  }
  return options;
}

/**
 * The mode a run is in: what it was told on the command line, or failing that what the
 * environment says, or failing that precise.
 *
 * Told two different things, it refuses. A run labelled one way and executed the other is the one
 * mistake here that nothing downstream could notice.
 */
export function modeOf(options, environment = process.env) {
  const fromEnvironment = (environment.SILEXGIS_TEST_MODE ?? '').trim().toLowerCase() || null;
  if (fromEnvironment !== null && fromEnvironment !== 'fast' && fromEnvironment !== 'precise') {
    throw new Error(`SILEXGIS_TEST_MODE is fast or precise, not "${environment.SILEXGIS_TEST_MODE}"`);
  }
  if (options.mode && fromEnvironment && options.mode !== fromEnvironment) {
    throw new Error(
      `--mode ${options.mode} was asked for while SILEXGIS_TEST_MODE says ${fromEnvironment}; say one of them`);
  }
  return options.mode ?? fromEnvironment ?? 'precise';
}

/**
 * Whether the tests that run the real survey compiler in its sandbox must run: `require` on Linux,
 * where the compiler and bubblewrap are what this gate's machine is expected to have, unless the
 * environment already says otherwise (any value — `SILEXGIS_TEST_THERION=skip` lets a machine
 * without them run the gate and see those tests skipped). Elsewhere the sandbox does not exist and
 * nothing is required.
 *
 * Those are the only tests that start the sandbox at all, and they skip themselves where the
 * programs are missing; a gate that could pass them by not running them would say nothing about
 * the one boundary that stands between an uploaded survey and the server's files.
 */
export function therionRequirementOf(environment = process.env, platform = process.platform) {
  if (environment.SILEXGIS_TEST_THERION !== undefined) return environment.SILEXGIS_TEST_THERION;
  return platform === 'linux' ? 'require' : undefined;
}

/**
 * Whether the tests that run the real WhiteboxTools program must run. The environment's word wins
 * (a path to the program, `require`, or `skip`). Otherwise they are required on Linux wherever the
 * program is on the search path, so that a machine that has it cannot pass them by not running
 * them — a missing sandbox, for one, is then a failure rather than a skip. Unlike the survey
 * compiler the program is not expected on every gate machine, so where it is absent the run says
 * that those tests were skipped (see {@link whiteboxNoticeOf}) instead of failing them.
 */
export function whiteboxRequirementOf(
  environment = process.env,
  platform = process.platform,
  onPath = programOnPath,
) {
  if (environment.SILEXGIS_TEST_WHITEBOX !== undefined) return environment.SILEXGIS_TEST_WHITEBOX;
  return platform === 'linux' && onPath('whitebox_tools', environment) ? 'require' : undefined;
}

/** The line a run prints when the real-program WhiteboxTools tests will be skipped, or null. */
export function whiteboxNoticeOf(requirement) {
  if (requirement !== undefined && requirement.trim() !== '' && requirement.trim().toLowerCase() !== 'skip') {
    return null;
  }
  return 'WhiteboxTools: no whitebox_tools on the search path and SILEXGIS_TEST_WHITEBOX not naming one; '
    + 'the tests that run the real program are SKIPPED in this run';
}

function programOnPath(name, environment) {
  const extensions = process.platform === 'win32' ? ['.exe', ''] : [''];
  for (const directory of (environment.PATH ?? '').split(delimiter)) {
    if (!directory) continue;
    for (const extension of extensions) {
      const candidate = join(directory, name + extension);
      try {
        if (statSync(candidate).isFile()) return true;
      } catch {
        // Not here.
      }
    }
  }
  return false;
}

/**
 * What the test processes say they did, added up: applications built, and times a test was
 * handed one already running. Null where a process left no account — an older test project, or
 * one that died.
 */
export function hostsOf(accounts) {
  const read = accounts.filter((account) => account !== null);
  if (read.length === 0) return null;
  const because = {};
  const classes = {};
  for (const account of read) {
    for (const [reason, count] of Object.entries(account.because ?? {})) {
      because[reason] = (because[reason] ?? 0) + count;
    }
    for (const [name, made] of Object.entries(account.classes ?? {})) {
      const sum = (classes[name] ??= { built: 0, borrowed: 0, because: {} });
      sum.built += made.built ?? 0;
      sum.borrowed += made.borrowed ?? 0;
      for (const [reason, count] of Object.entries(made.because ?? {})) {
        sum.because[reason] = (sum.because[reason] ?? 0) + count;
      }
    }
  }
  return {
    processes: read.length,
    missing: accounts.length - read.length,
    built: read.reduce((sum, account) => sum + (account.built ?? 0), 0),
    borrowed: read.reduce((sum, account) => sum + (account.borrowed ?? 0), 0),
    modes: [...new Set(read.map((account) => account.mode))],
    because,
    classes,
  };
}

/**
 * Where a fast run still built applications, in lines for the end of its output: the reasons,
 * most frequent first, and the classes that built the most.
 *
 * A fast run is as quick as the number of applications it did not build. This is the list of
 * the ones it did, so that the next thing worth making shareable is read off a run rather than
 * guessed at.
 */
export function whereApplicationsWereBuilt(hosts, most = 8) {
  const byCount = (a, b) => b[1] - a[1] || a[0].localeCompare(b[0]);
  const lines = Object.entries(hosts.because ?? {})
    .sort(byCount)
    .map(([reason, count]) => `  ${String(count).padStart(5)}  ${reason}`);
  const builders = Object.entries(hosts.classes ?? {})
    .map(([name, made]) => [name, made.built, made])
    .filter(([, built]) => built > 1)
    .sort(byCount)
    .slice(0, most);
  for (const [name, built, made] of builders) {
    const why = Object.entries(made.because).sort(byCount).map(([reason, count]) => `${count} ${reason}`);
    lines.push(`  ${String(built).padStart(5)}  built by ${name} (handed one ${made.borrowed} times): ${why.join('; ')}`);
  }
  return lines;
}

/**
 * What is wrong with a run's account of itself, in words, or null when nothing is.
 *
 * A fast run of the whole suite in which no test was ever handed a running application did not do
 * what it was asked; a precise run in which one was, or a process that ran in the other mode, did
 * something it was not asked. Either way the result would be read as something it is not. A fast
 * run of a few classes may honestly share nothing — one test each, or every test asking for an
 * application of its own — so only the whole suite is held to it.
 */
export function modeComplaint(mode, hosts, { whole = true } = {}) {
  if (hosts === null) return null;
  const strangers = hosts.modes.filter((ran) => ran !== mode);
  if (strangers.length > 0) {
    return `asked for ${mode}, and ${strangers.join(' and ')} is what some test processes say they ran in`;
  }
  if (mode === 'fast' && hosts.borrowed === 0 && whole) {
    return 'asked for fast, and no test was handed a running application: every one built its own';
  }
  if (mode === 'precise' && hosts.borrowed > 0) {
    return `asked for precise, and ${hosts.borrowed} tests were handed an application another test had used`;
  }
  return null;
}

const elapsed = (sinceMs) => {
  const minutes = Math.round((Date.now() - sinceMs) / 60000);
  return minutes >= 60 ? `${Math.floor(minutes / 60)} h ${minutes % 60} min` : `${minutes} min`;
};

/**
 * The test processes still running, and what the runner does when it is told to stop.
 *
 * A runner killed by pid — by the lock's watch on the assemblies, by a harness timeout, by an
 * operator — used to die alone, and its shards ran on for tens of minutes with their database
 * servers while the lock it had held was free for the next whole suite: exactly the collision the
 * lock exists to prevent. So each shard is started as the head of a process group of its own (on
 * POSIX), which takes in the test host `dotnet test` starts, and a stop signals the whole group.
 * Being in a group of its own also means a terminal's Ctrl-C no longer reaches a shard directly,
 * which is why SIGINT is handled here like the others.
 *
 * The test host stops its own database container when it exits normally, which a SIGTERM allows;
 * one that has to be killed outright cannot, so every container a shard starts carries a label
 * naming this run, and whatever is left under that label is removed last.
 */
const live = new Set();
let stopping = false;
const ShardGraceMs = Number(process.env.SILEXGIS_SHARD_GRACE_MS || 60_000);
export const ContainerLabel = 'silexgis.test-run';

/** Signals a shard and everything it started. */
export function stopTree(child, signal, platform = process.platform) {
  if (child.exitCode !== null || child.signalCode !== null) return;
  if (platform === 'win32') {
    // No process groups to signal: taskkill walks the tree. It cannot ask politely, so a Windows
    // stop is always the outright kind and the label clean-up below does the containers' part.
    spawnSync('taskkill', ['/pid', String(child.pid), '/T', '/F'], { stdio: 'ignore' });
    return;
  }
  try {
    process.kill(-child.pid, signal);
  } catch {
    // The group is already gone.
  }
}

/** Removes every container a test process of this run started and left behind. */
export function removeContainers(runId) {
  const listed = spawnSync('docker', ['ps', '-aq', '--filter', `label=${ContainerLabel}=${runId}`], { encoding: 'utf8' });
  if (listed.error || listed.status !== 0) return 0;
  const ids = listed.stdout.split(/\s+/).filter(Boolean);
  // `-v`: the PostGIS image's data directory is an anonymous volume, kept by a plain `rm`.
  if (ids.length > 0) spawnSync('docker', ['rm', '-f', '-v', ...ids], { stdio: 'ignore' });
  return ids.length;
}

async function stopEverything(signal, runId) {
  if (stopping) return;
  stopping = true;
  console.log(`${signal}: stopping ${live.size} test process${live.size === 1 ? '' : 'es'}`);
  for (const child of live) stopTree(child, 'SIGTERM');
  const deadline = Date.now() + ShardGraceMs;
  while (live.size > 0 && Date.now() < deadline) {
    await new Promise((wait) => setTimeout(wait, 200));
  }
  for (const child of live) stopTree(child, 'SIGKILL');
  const removed = removeContainers(runId);
  if (removed > 0) console.log(`removed ${removed} container${removed === 1 ? '' : 's'} the test processes left`);
  process.exit(128 + (constants.signals[signal] ?? 15));
}

/**
 * Runs `start(item)` for every item, at most `atOnce` of them at a time, and resolves with their
 * results in the order of the items. `pauseMs` passes between one start and the next.
 */
export async function runAtMost(atOnce, items, start, { pauseMs = 0 } = {}) {
  const results = [];
  let next = 0;
  let turn = Promise.resolve();
  const worker = async () => {
    while (next < items.length) {
      const at = next;
      next += 1;
      const mine = turn;
      turn = mine.then(() => new Promise((wait) => setTimeout(wait, pauseMs)));
      await mine;
      results[at] = await start(items[at]);
    }
  };
  await Promise.all(Array.from({ length: Math.min(atOnce, items.length) }, worker));
  return results;
}

/** One `dotnet test` over `classes`, its output kept in `<name>.log`; resolves when it ends. */
function run({ name, classes, project, results, threads, startedAt, mode, runId }) {
  const log = join(results, `${name}.log`);
  const account = join(results, `${name}.hosts.json`);
  if (stopping) return Promise.resolve({ name, log, account, exitCode: 1 });
  rmSync(account, { force: true });
  const out = createWriteStream(log);
  const child = spawn(
    'dotnet',
    [
      'test', project, '--no-build',
      '--filter', filterExpression(classes, dirname(project)),
      '--results-directory', results,
      '--logger', `trx;LogFileName=${name}.trx`,
      ...(threads ? ['--', `xUnit.MaxParallelThreads=${threads}`] : []),
    ],
    {
      stdio: ['ignore', 'pipe', 'pipe'],
      detached: process.platform !== 'win32',
      env: {
        ...process.env,
        SILEXGIS_TEST_MODE: mode,
        SILEXGIS_TEST_CONTAINER_LABEL: runId,
        SILEXGIS_TEST_HOST_STATS: account,
        ...(therionRequirementOf() === undefined ? {} : { SILEXGIS_TEST_THERION: therionRequirementOf() }),
        ...(whiteboxRequirementOf() === undefined ? {} : { SILEXGIS_TEST_WHITEBOX: whiteboxRequirementOf() }),
      },
    },
  );
  live.add(child);
  child.stdout.pipe(out, { end: false });
  child.stderr.pipe(out, { end: false });
  return new Promise((done) => {
    child.on('error', (error) => {
      live.delete(child);
      console.log(`${name}: could not start (${error.message})`);
      done({ name, log, account, exitCode: 1 });
    });
    child.on('close', (code) => {
      live.delete(child);
      out.end();
      console.log(`${name}: exit ${code ?? 1} after ${elapsed(startedAt)} (${classes.length} classes)`);
      done({ name, log, account, exitCode: code ?? 1 });
    });
  });
}

async function main() {
  const options = parseArguments(process.argv.slice(2));
  const mode = modeOf(options);
  const project = resolve(options.project ?? join(testDir, 'SilexGis.Api.Tests.csproj'));
  if (!existsSync(project)) {
    throw new Error(`no test project at ${project}`);
  }
  const results = resolve(options.results ?? join(dirname(project), 'TestResults', 'shards'));
  const wanted = (which) => !options.only || options.only.includes(which);
  const every = listClasses(dirname(project));
  let named = options.classes;
  if (options.affected) {
    const selection = await selectionFor(options.affected);
    console.log(
      `against ${selection.base}: ${selection.changed} changed files select `
        + (selection.mode === 'targeted' ? `${selection.classes.length} classes` : selection.mode === 'full' ? 'the whole suite' : 'no class'),
    );
    for (const reason of selection.reasons) console.log(`  - ${reason}`);
    if (selection.mode === 'full') {
      console.log(
        'The whole suite is not run under this name: run it without --affected, under '
          + '`gate-lock.mjs run --full`.',
      );
      process.exit(10);
    }
    if (selection.mode === 'none') {
      console.log('Nothing to run: the change is outside what the integration classes answer for.');
      process.exit(0);
    }
    named = selection.classes;
  }
  const unknown = (named ?? []).filter((name) => !every.includes(name));
  if (unknown.length > 0) {
    // A name that matches nothing would otherwise run nothing and be reported as a pass.
    throw new Error(`no such test class beside ${project}: ${unknown.join(', ')}`);
  }
  const all = named ? every.filter((name) => named.includes(name)) : every;
  const quiet = quietClasses(dirname(project), all);
  const dealt = all.filter((name) => !quiet.includes(name));
  const count = sharesFor(options.count, dealt.length, { restricted: named !== null, mode });
  if (options.only?.some((n) => n !== 'quiet' && n >= count)) {
    throw new Error(`--only names a shard this deal does not have: these classes make ${count}, numbered from 0`);
  }
  const shards = Array.from({ length: count }, (_, index) => index).filter(wanted);
  const atOnce = Math.max(1, Math.min(options.count, shards.length));
  const threads = options.threads ?? threadsFor(atOnce);
  mkdirSync(results, { recursive: true });

  console.log(
    `${dealt.length} classes in ${count} shards`
      + (options.only ? `, of which only ${options.only.join(', ')} run` : '')
      + (atOnce < shards.length ? `, ${atOnce} at a time` : '')
      + `; ${threads} test threads each; ${quiet.length} more run alone afterwards`
      + `; results in ${results}`,
  );
  console.log(`test mode: ${mode}`);
  const whiteboxNotice = whiteboxNoticeOf(whiteboxRequirementOf());
  if (whiteboxNotice) console.log(whiteboxNotice);
  const startedAt = Date.now();
  const runId = `${process.pid}-${startedAt}`;
  for (const signal of ['SIGINT', 'SIGTERM', 'SIGHUP']) {
    process.on(signal, () => void stopEverything(signal, runId));
  }

  const dealtOut = shards
    .map((index) => ({ name: `shard-${index}`, classes: shard(dealt, index, count) }))
    .filter(({ classes }) => classes.length > 0);
  // A moment between starts: each shard asks the container runtime for a database server of its
  // own as its first act, and eight such requests in one instant is the one place the shards would
  // otherwise contend before any test has run. Once a stop is under way, `run` starts nothing.
  const ended = await runAtMost(
    atOnce,
    dealtOut,
    ({ name, classes }) => run({ name, classes, project, results, threads, startedAt, mode, runId }),
    { pauseMs: 3000 });
  // A stop in progress ends the process itself once its clean-up is done; carrying on from here
  // would print a verdict and exit before the containers were removed.
  const halt = () => (stopping ? new Promise(() => {}) : null);
  await halt();
  if (shards.length > 0) {
    console.log(`all shards ended after ${elapsed(startedAt)}`);
  }

  if (wanted('quiet') && quiet.length > 0) {
    // Its own thread count is the suite's: nothing is beside it now, in this process or another.
    ended.push(
      await run({ name: 'quiet', classes: quiet, project, results, threads: null, startedAt, mode, runId }));
  }

  await halt();
  console.log(`\neverything ended after ${elapsed(startedAt)}`);
  const hosts = hostsOf(
    ended.map(({ account }) => {
      try {
        return JSON.parse(readFileSync(account, 'utf8'));
      } catch {
        return null;
      }
    }),
  );
  if (hosts === null) {
    console.log(`test mode: ${mode} (the test processes left no account of the applications they built)`);
  } else {
    console.log(
      `test mode: ${mode} — ${hosts.built} applications built, a running one handed to a test `
        + `${hosts.borrowed} times, by the account of ${hosts.processes} test processes`
        + (hosts.missing > 0 ? ` (${hosts.missing} left none)` : ''),
    );
  }
  if (hosts !== null && mode === 'fast') {
    console.log('applications built, by why they could not be one already running:');
    for (const line of whereApplicationsWereBuilt(hosts)) console.log(line);
  }
  const complaint = modeComplaint(mode, hosts, { whole: named === null && !options.only });
  if (complaint) {
    console.log(`THE MODE IS NOT WHAT WAS ASKED FOR: ${complaint}`);
  }
  let failed = ended.length === 0 || complaint !== null;
  for (const { name, log, exitCode } of ended) {
    const output = readFileSync(log, 'utf8');
    const summary = summaryLineOf(output);
    if (summary) {
      console.log(summary);
    } else {
      console.log(`${name}: the runner printed no summary (exit ${exitCode}); see ${log}`);
    }
    if (diedEarly(output)) {
      console.log(`${name}: its test process died before it had ended, so tests dealt to it may have no result: compare ${name}.trx with \`dotnet test --list-tests\`. Exit code 137 is a kill from outside: the system journal of that minute says whose (short of memory, or a watchdog for processes it takes for stalled)`);
    }
    if (exitCode !== 0 || !summary) failed = true;
  }
  process.exit(failed ? 1 : 0);
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? '').href) {
  main().catch((error) => {
    console.error(error.message);
    process.exit(2);
  });
}
