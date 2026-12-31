// SPDX-License-Identifier: AGPL-3.0-or-later

// Tests for the gate lock: taking it, queueing behind it in arrival order, taking over a holder
// that died or that is alive and doing nothing, honouring a lock an older copy of the tool took
// under the temporary directory, refusing an unfiltered full suite, the `run` form releasing
// the lock and recording a verdict whatever the command's outcome, and two targeted fast runs
// sharing the machine while gate.lock keeps naming a live run for copies that know one slot.
//
// Run from the repository root with `node --test "scripts/**/*.test.mjs"`. Each test points
// SILEXGIS_GATE_LOCK_DIR at its own temporary directory, and the whole file points the legacy
// location at an empty one, so nothing here can see or disturb a real integration run on the
// same machine.

import { strict as assert } from 'node:assert';
import { spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync, mkdirSync } from 'node:fs';
import { hostname, tmpdir } from 'node:os';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, describe, it } from 'node:test';

import {
  tryAcquire,
  release,
  readOwner,
  lockFile,
  liveTickets,
  legacyBlocker,
  isUnfilteredApiSuite,
  outputDirsFor,
  testModeOf,
  inMode,
  summarise,
  withExit,
  cpuSecondsOfTree,
  holderProgress,
  processStartTime,
  takeOverStale,
  secondSlotFile,
  readSlot,
  isShareable,
  renameDespiteReaders,
} from './gate-lock.mjs';

const script = join(dirname(fileURLToPath(import.meta.url)), 'gate-lock.mjs');
const scratch = mkdtempSync(join(tmpdir(), 'gate-lock-test-'));
after(() => rmSync(scratch, { recursive: true, force: true }));

const freshDir = (name) => join(scratch, name);
// The machine's real legacy lock may be held by a real run while these tests execute; every call
// in this file, in-process or spawned, looks at an empty stand-in instead.
process.env.SILEXGIS_GATE_LEGACY_DIR = freshDir('no-legacy-lock');
const envFor = (dir, extra = {}) => ({ ...process.env, SILEXGIS_GATE_LOCK_DIR: dir, ...extra });
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
/**
 * Waits for something to become true, and fails by name when it does not.
 *
 * The cases below start several processes and need them to have reached a known point — a ticket
 * taken, a lock held — before the next one starts. A fixed pause is right on an idle machine and
 * wrong on a busy one, where starting a process alone can outlast it; and this suite runs beside
 * whatever else the machine is doing.
 */
const until = async (what, check, timeoutMs = 30_000) => {
  const deadline = Date.now() + timeoutMs;
  while (!check()) {
    assert.ok(Date.now() < deadline, `timed out waiting for ${what}`);
    await sleep(50);
  }
};
const deadPid = () => spawnSync(process.execPath, ['-e', '']).pid;

describe('acquire and release', () => {
  it('a free lock is taken, a held lock is not, a released lock is free again', () => {
    const dir = freshDir('basic');
    assert.equal(tryAcquire(dir, 'first'), true);
    assert.equal(readOwner(dir).label, 'first');
    assert.equal(tryAcquire(dir, 'second'), false);
    release(dir);
    assert.equal(tryAcquire(dir, 'second'), true);
    release(dir);
  });

  it('the lock is one named file, and its directory outlives a release', () => {
    const dir = freshDir('shape');
    assert.equal(tryAcquire(dir, 'held'), true);
    assert.ok(existsSync(lockFile(dir)), 'the claim is the file');
    const record = JSON.parse(readFileSync(lockFile(dir), 'utf8'));
    assert.equal(record.pid, process.pid);
    assert.ok(record.cwd, 'the record names the worktree that holds it');
    release(dir);
    assert.equal(existsSync(lockFile(dir)), false, 'released means the file is gone');
    assert.ok(existsSync(dir), 'the data directory is not the lock and is not removed');
  });

  it('a holder whose process is gone is stale and is taken over', () => {
    const dir = freshDir('stale');
    mkdirSync(dir, { recursive: true });
    writeFileSync(
      lockFile(dir),
      JSON.stringify({ pid: deadPid(), host: 'gone', label: 'crashed run', since: '2026-01-01T00:00:00Z' }),
    );
    assert.equal(tryAcquire(dir, 'successor'), true);
    assert.equal(readOwner(dir).label, 'successor');
    release(dir);
  });

  it('a pid handed on to another process is no claim: the recorded start time must match too', {
    skip: processStartTime(process.pid) === null ? 'no /proc start times on this platform' : false,
  }, () => {
    const dir = freshDir('recycled');
    mkdirSync(dir, { recursive: true });
    // This test's own pid is alive, but not the process that started at tick 1 — as a dead
    // holder's pid looks once the system has given it to something else.
    writeFileSync(
      lockFile(dir),
      JSON.stringify({ pid: process.pid, start: '1', host: hostname(), label: 'before the reboot', since: '2026-01-01T00:00:00Z' }),
    );
    assert.equal(tryAcquire(dir, 'successor'), true);
    assert.equal(readOwner(dir).label, 'successor');
    assert.equal(readOwner(dir).start, processStartTime(process.pid), 'the new claim records its own start');
    release(dir);
  });

  it('a stale lock is removed only if it is still the one judged stale', () => {
    const dir = freshDir('takeover-race');
    mkdirSync(dir, { recursive: true });
    const fresh = JSON.stringify({ pid: process.pid, label: 'took it over a moment ago' });
    writeFileSync(lockFile(dir), fresh);
    // Another waiter judged a different (stale) record, then this fresh one replaced it: the
    // late remover must not carry the fresh claim off.
    assert.equal(takeOverStale(lockFile(dir), '{"pid":1,"label":"the corpse"}'), false);
    assert.equal(readFileSync(lockFile(dir), 'utf8'), fresh, 'the fresh claim was put back as it was');
    assert.equal(takeOverStale(lockFile(dir), fresh), true);
    assert.equal(existsSync(lockFile(dir)), false);
  });

  it('a release by somebody who does not hold the lock changes nothing', () => {
    const dir = freshDir('not-mine');
    assert.equal(tryAcquire(dir, 'mine'), true);
    assert.equal(release(dir, { heldByPid: 424242 }), false);
    assert.equal(readOwner(dir).label, 'mine');
    release(dir);
  });

  it('the command line refuses a held lock with exit 3 under --no-wait', () => {
    const dir = freshDir('cli');
    assert.equal(tryAcquire(dir, 'holder'), true);
    const r = spawnSync(process.execPath, [script, 'acquire', '--no-wait', '--label', 'late'], {
      env: envFor(dir),
      encoding: 'utf8',
    });
    assert.equal(r.status, 3);
    release(dir);
  });
});

describe('a lock an older copy of the tool took under the temporary directory', () => {
  // The changeover hazard: moving the lock while an older copy still holds the old one is two
  // mutually invisible locks, which is the failure that produced sixteen phantom failures over
  // three hours. So the old location is read and honoured until its holder is gone.
  it('blocks while its holder lives, and is cleared once the holder is gone', () => {
    const dir = freshDir('legacy');
    const legacy = freshDir('legacy-dir');
    const saved = process.env.SILEXGIS_GATE_LEGACY_DIR;
    process.env.SILEXGIS_GATE_LEGACY_DIR = legacy;
    try {
      mkdirSync(legacy);
      writeFileSync(join(legacy, 'owner.json'), JSON.stringify({ pid: process.pid, label: 'old tool', since: '2026-10-05T00:00:00Z' }));
      assert.equal(tryAcquire(dir, 'new tool'), false, 'a live legacy holder is a running suite');
      assert.equal(legacyBlocker().kind, 'legacy');
      assert.equal(existsSync(lockFile(dir)), false, 'nothing was written over it');

      writeFileSync(join(legacy, 'owner.json'), JSON.stringify({ pid: deadPid(), label: 'old tool', since: '2026-10-05T00:00:00Z' }));
      assert.equal(tryAcquire(dir, 'new tool'), true, 'a dead legacy holder is no claim');
      assert.equal(existsSync(legacy), false, 'and its corpse is cleared, because nothing else will');
      release(dir);
    } finally {
      process.env.SILEXGIS_GATE_LEGACY_DIR = saved;
    }
  });
});

describe('a rename that meets a reader', () => {
  const refusal = (code) => Object.assign(new Error(`${code}: operation not permitted, rename`), { code });

  for (const code of ['EPERM', 'EACCES', 'EBUSY']) {
    it(`is tried again on Windows after ${code}, and goes through once the file is let go`, () => {
      const calls = [];
      renameDespiteReaders('from', 'to', 'win32', (from, to) => {
        calls.push([from, to]);
        if (calls.length < 4) throw refusal(code);
      });
      assert.deepEqual(calls, Array(4).fill(['from', 'to']));
    });
  }

  it('is not tried again where a refusal is final, nor for a file that is not there', () => {
    for (const [platform, code] of [['linux', 'EPERM'], ['win32', 'ENOENT']]) {
      let calls = 0;
      assert.throws(
        () => renameDespiteReaders('from', 'to', platform, () => {
          calls += 1;
          throw refusal(code);
        }),
        { code },
      );
      assert.equal(calls, 1, `${platform} ${code}`);
    }
  });
});

describe('waiting in turn', () => {
  it('waiters take the lock in the order they arrived', async () => {
    const dir = freshDir('fifo');
    assert.equal(tryAcquire(dir, 'holder'), true);
    const env = envFor(dir);
    const order = [];
    const waiter = (label) => {
      const child = spawn(process.execPath, [script, 'acquire', '--label', label], { env });
      const exited = new Promise((r) => child.on('exit', r));
      child.stdout.on('data', (d) => {
        if (String(d).includes('acquired')) order.push(label);
      });
      return exited;
    };
    const queued = () => liveTickets(dir).map((t) => t.label);
    const a = waiter('A');
    await until('A to join the queue', () => queued().includes('A'));
    const b = waiter('B');
    await until('B to join the queue', () => queued().includes('B'));
    assert.deepEqual(queued(), ['A', 'B'], 'both are queued, A first');

    release(dir);
    // A takes the lock and exits holding it; its claim is then stale, which is B's cue.
    await a;
    await b;
    assert.deepEqual(order, ['A', 'B']);
    assert.deepEqual(liveTickets(dir), [], 'nobody is left in the queue');
    release(dir, { heldByPid: -1 });
  });
});

/**
 * A process that is doing nothing, handed over once it really is.
 *
 * Starting up costs a node process tens of milliseconds of CPU, and on a busy machine that start
 * can still be going on when a test begins to watch the process for idleness — which then reads as
 * an idle process burning CPU, about one run in four beside a full suite. So the child says when
 * it is up, and nobody looks at it before.
 */
function idleProcess() {
  const child = spawn(process.execPath, ['-e', "console.log('up'); setTimeout(() => {}, 60000);"], {
    stdio: ['ignore', 'pipe', 'ignore'],
  });
  return new Promise((resolve, reject) => {
    child.once('error', reject);
    child.stdout.once('data', () => resolve(child));
  });
}

describe('telling a wedged holder from a slow one', () => {
  // The lock already takes over from a holder that died. What it could not see is a holder still
  // running and doing nothing, which is what wedged this machine twice — eight and twelve hours
  // on the lock at around two per cent of a core, with other sessions queued behind it. Age does
  // not distinguish that from a full suite legitimately running for hours; CPU does.

  it('accounts for the CPU of a process and everything under it', () => {
    const own = cpuSecondsOfTree(process.pid);
    if (own === null) return; // no /proc: the caller treats this as "cannot tell"
    assert.ok(own >= 0, 'a running process has consumed some non-negative amount of CPU');
    assert.ok(Number.isFinite(own));
  });

  it('answers null for a pid that is not there, rather than zero', () => {
    if (cpuSecondsOfTree(process.pid) === null) return; // no /proc
    // Zero would read as "present and idle", which is the one conclusion that must not be
    // reached about a process that does not exist.
    assert.equal(cpuSecondsOfTree(0x7ffffff0), null);
  });

  it('sees a busy process as busy', async () => {
    const child = spawn(process.execPath, ['-e', 'const end = Date.now() + 5000; while (Date.now() < end);']);
    try {
      const p = await holderProgress(child.pid, { windowMs: 1500 });
      if (!p.known) return; // no /proc
      assert.ok(p.cpuSeconds > 0.2, `a spinning process should burn CPU, saw ${p.cpuSeconds}`);
    } finally {
      child.kill('SIGKILL');
    }
  });

  it('sees an idle process as idle', async () => {
    const child = await idleProcess();
    try {
      const p = await holderProgress(child.pid, { windowMs: 1500 });
      if (!p.known) return; // no /proc
      assert.ok(p.cpuSeconds < 0.05, `a sleeping process should burn none, saw ${p.cpuSeconds}`);
    } finally {
      child.kill('SIGKILL');
    }
  });

  it('refuses to steal from a holder whose pid the caller did not name', () => {
    const dir = freshDir('steal-unnamed');
    assert.ok(tryAcquire(dir, 'holder'));
    const r = spawnSync(process.execPath, [script, 'steal', '--pid', '424242'], {
      env: envFor(dir),
      encoding: 'utf8',
    });
    assert.equal(r.status, 3, 'naming the wrong holder must not release anybody else\'s lock');
    assert.ok(existsSync(lockFile(dir)), 'the lock is still held');
    release(dir);
  });

  it('steals from a holder that is doing nothing, and leaves its process alone', async () => {
    const dir = freshDir('steal-wedged');
    const child = await idleProcess();
    try {
      assert.ok(tryAcquire(dir, 'wedged'));
      // Rewrite the owner so the recorded holder is the idle child rather than this test.
      const owner = readOwner(dir);
      writeFileSync(lockFile(dir), JSON.stringify({ ...owner, pid: child.pid }));
      const r = spawnSync(process.execPath, [script, 'steal', '--pid', String(child.pid)], {
        env: envFor(dir, { GATE_LOCK_PROBE_MS: '1500' }),
        encoding: 'utf8',
      });
      if (cpuSecondsOfTree(process.pid) === null) return; // no /proc: steal cannot judge
      assert.equal(r.status, 0, r.stderr);
      assert.ok(!existsSync(lockFile(dir)), 'the lock is free');
      assert.equal(child.killed, false, 'stealing the lock does not kill the holder');
    } finally {
      child.kill('SIGKILL');
    }
  });

  it('a waiter takes over from a holder that burns no CPU for the whole window, by itself', async () => {
    const dir = freshDir('auto-takeover');
    const sleeper = await idleProcess();
    try {
      mkdirSync(dir, { recursive: true });
      writeFileSync(
        lockFile(dir),
        JSON.stringify({ pid: sleeper.pid, host: 'here', label: 'wedged suite', since: new Date().toISOString() }),
      );
      const r = spawnSync(process.execPath, [script, 'acquire', '--label', 'late'], {
        env: envFor(dir, { GATE_LOCK_WEDGED_MS: '2000', GATE_LOCK_PROBE_MS: '300' }),
        encoding: 'utf8',
        timeout: 40_000,
      });
      if (cpuSecondsOfTree(process.pid) === null) return; // no /proc: nothing can be judged wedged
      assert.equal(r.status, 0, r.stderr);
      assert.match(r.stderr, /WEDGED/, 'the takeover is said out loud');
      assert.equal(readOwner(dir).label, 'late');
      assert.equal(sleeper.killed, false, 'the wedged process is left alone');
    } finally {
      sleeper.kill('SIGKILL');
      release(dir, { heldByPid: -1 });
    }
  });
});

describe('a result says which test mode produced it', () => {
  const sharded = ['node', 'scripts/gate-sharded.mjs', '--count', '8'];
  const plain = ['dotnet', 'test', 'x.csproj', '--filter', 'A'];

  it('reads the mode from whichever of the three places says it, and is precise when none does', () => {
    assert.equal(testModeOf(sharded, {}), 'precise');
    assert.equal(testModeOf([...sharded, '--mode', 'fast'], {}), 'fast');
    assert.equal(testModeOf([...sharded, '--mode=fast'], {}), 'fast');
    assert.equal(testModeOf(sharded, { SILEXGIS_TEST_MODE: 'Fast' }), 'fast');
    assert.equal(testModeOf(plain, { SILEXGIS_TEST_MODE: 'fast' }), 'fast');
    assert.equal(testModeOf(plain, {}, 'fast'), 'fast');
    // Said twice and alike is said once.
    assert.equal(testModeOf([...sharded, '--mode', 'fast'], { SILEXGIS_TEST_MODE: 'fast' }, 'fast'), 'fast');
  });

  it('refuses a mode said two ways, and a mode there is not', () => {
    assert.throws(() => testModeOf([...sharded, '--mode', 'precise'], { SILEXGIS_TEST_MODE: 'fast' }), /two ways/);
    assert.throws(() => testModeOf(plain, { SILEXGIS_TEST_MODE: 'fast' }, 'precise'), /two ways/);
    assert.throws(() => testModeOf(plain, { SILEXGIS_TEST_MODE: 'quick' }), /fast or precise/);
    assert.throws(() => testModeOf(plain, {}, 'faster'), /fast or precise/);
  });

  it("leaves another tool's --mode alone", () => {
    // Only the sharded runner's option is the test mode; anybody else's is theirs.
    assert.equal(testModeOf(['npx', 'vite', 'build', '--mode', 'development'], {}), 'precise');
  });

  it('never calls a fast pass green', () => {
    const passed = summarise('Passed!  - Failed:     0, Passed:    33, Skipped:     0, Total:    33, Duration: 1 s - X.dll');
    assert.equal(passed.verdict, 'green');
    assert.equal(inMode(passed, 'precise').verdict, 'green');
    assert.equal(inMode(passed, 'fast').verdict, 'green-fast');
    assert.match(inMode(passed, 'fast').verdictReason, /precise run/);

    const failed = summarise('Failed!  - Failed:     2, Passed:    31, Skipped:     0, Total:    33, Duration: 1 s - X.dll');
    assert.equal(inMode(failed, 'fast').verdict, 'red');
    assert.match(inMode(failed, 'fast').verdictReason, /2 of 33 failed, in fast mode/);

    // Nothing ran is nothing ran, in either mode.
    assert.equal(inMode(summarise(''), 'fast').verdict, 'inconclusive');
  });

  const runIn = (name, options, environment, child) => {
    const dir = freshDir(name);
    const result = join(scratch, `${name}.json`);
    const r = spawnSync(
      process.execPath,
      [script, 'run', '--result', result, ...options, '--', process.execPath, '-e', child],
      // Whatever mode the shell running these tests happens to be in is not part of the question.
      { env: envFor(dir, { SILEXGIS_TEST_MODE: '', ...environment }), encoding: 'utf8' },
    );
    return { r, result };
  };
  const summaryOfAPass = "console.log('Passed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3, Duration: 1 s - X.dll')";

  it('writes the mode into the result file', () => {
    const { r, result } = runIn('mode-env', [], { SILEXGIS_TEST_MODE: 'fast' }, summaryOfAPass);
    assert.equal(r.status, 0, r.stderr);
    const written = JSON.parse(readFileSync(result, 'utf8'));
    assert.equal(written.testMode, 'fast');
    assert.equal(written.verdict, 'green-fast');
  });

  it('hands the mode it was asked for to the command, and records a precise pass as green', () => {
    const tellsItsMode = `console.log('mode=' + process.env.SILEXGIS_TEST_MODE); ${summaryOfAPass}`;
    const fast = runIn('mode-fast', ['--mode', 'fast'], {}, tellsItsMode);
    assert.equal(fast.r.status, 0, fast.r.stderr);
    assert.match(fast.r.stdout, /mode=fast/);
    assert.match(fast.r.stderr, /test mode fast/);
    assert.equal(JSON.parse(readFileSync(fast.result, 'utf8')).verdict, 'green-fast');

    const precise = runIn('mode-precise', [], {}, tellsItsMode);
    assert.equal(precise.r.status, 0, precise.r.stderr);
    assert.match(precise.r.stdout, /mode=precise/);
    assert.equal(JSON.parse(readFileSync(precise.result, 'utf8')).verdict, 'green');
    assert.equal(JSON.parse(readFileSync(precise.result, 'utf8')).testMode, 'precise');
  });

  it('starts nothing when the mode is said two ways', () => {
    const { r, result } = runIn('mode-twice', ['--mode', 'precise'], { SILEXGIS_TEST_MODE: 'fast' }, summaryOfAPass);
    assert.equal(r.status, 1);
    assert.match(r.stderr, /two ways/);
    assert.equal(existsSync(result), false);
  });

  it("does not take the wrapped command's --mode for its own", () => {
    // After the separator it is the command's: handed on untouched, and not the test mode.
    const dir = freshDir('mode-theirs');
    const result = join(scratch, 'mode-theirs.json');
    const r = spawnSync(
      process.execPath,
      [
        script, 'run', '--result', result, '--',
        process.execPath, '-e', `console.log(process.argv.slice(1).join(' ')); ${summaryOfAPass}`,
        // The second separator is node's own: what follows it is the script's, not node's.
        '--', '--mode', 'development',
      ],
      { env: envFor(dir, { SILEXGIS_TEST_MODE: '' }), encoding: 'utf8' },
    );
    assert.equal(r.status, 0, r.stderr);
    assert.match(r.stdout, /--mode development/);
    assert.equal(JSON.parse(readFileSync(result, 'utf8')).testMode, 'precise');
  });

  it('wants a mode after --mode', () => {
    const { r } = runIn('mode-missing', ['--mode'], {}, summaryOfAPass);
    assert.equal(r.status, 1);
    assert.match(r.stderr, /fast or precise/);
  });
});

describe('the whole API suite is a deliberate act', () => {
  it('knows the suite by its project, by its directory, and by the absence of a filter', () => {
    assert.equal(isUnfilteredApiSuite(['dotnet', 'test', 'tests/SilexGis.Api.Tests', '--no-build']), true);
    assert.equal(isUnfilteredApiSuite(['dotnet', 'test', 'tests/SilexGis.Api.Tests/']), true);
    assert.equal(
      isUnfilteredApiSuite(['C:\\Program Files\\dotnet\\dotnet.exe', 'test', 'C:\\x\\tests\\SilexGis.Api.Tests\\SilexGis.Api.Tests.csproj']),
      true,
    );
    assert.equal(isUnfilteredApiSuite(['dotnet', 'test', 'tests/SilexGis.Api.Tests', '--filter', 'FullyQualifiedName~X']), false);
    // An empty filter is what a change that selects every class prints, and it narrows nothing.
    assert.equal(isUnfilteredApiSuite(['dotnet', 'test', 'tests/SilexGis.Api.Tests', '--filter', '']), true);
    assert.equal(isUnfilteredApiSuite(['dotnet', 'test', 'tests/SilexGis.Api.Tests', '--filter=']), true);
    assert.equal(isUnfilteredApiSuite(['dotnet', 'test', 'tests/SilexGis.Api.Tests', '--list-tests']), false);
    assert.equal(isUnfilteredApiSuite(['dotnet', 'test', 'tests/SilexGis.Domain.Tests']), false);
    assert.equal(isUnfilteredApiSuite(['dotnet', 'build', 'tests/SilexGis.Api.Tests']), false);
    assert.equal(isUnfilteredApiSuite([process.execPath, '-e', '1']), false);
  });

  it('knows the suite by its other door, the runner that deals it into shards', () => {
    assert.equal(isUnfilteredApiSuite(['node', 'scripts/gate-sharded.mjs', '--count', '8']), true);
    assert.equal(
      isUnfilteredApiSuite([process.execPath, 'C:\\repo\\scripts\\gate-sharded.mjs', '--project', 'x.csproj']),
      true,
    );
    // Some shards of the deal are not the suite, as a filter is not; nor are some of its classes.
    assert.equal(isUnfilteredApiSuite(['node', 'scripts/gate-sharded.mjs', '--only', '3']), false);
    assert.equal(isUnfilteredApiSuite(['node', 'scripts/gate-sharded.mjs', '--classes', 'CalendarTests']), false);
    assert.equal(isUnfilteredApiSuite(['node', 'scripts/gate-sharded.mjs', '--affected', 'master']), false);
    assert.equal(isUnfilteredApiSuite(['node', 'scripts/gate-shard.mjs', '--index', '0', '--count', '8']), false);
  });

  it('guards the assemblies the sharded runner tests, whether or not it was told which', () => {
    const repo = freshDir('sharded-guard');
    const bin = join(repo, 'server', 'tests', 'SilexGis.Api.Tests', 'bin');
    mkdirSync(bin, { recursive: true });
    mkdirSync(join(repo, 'scripts'), { recursive: true });
    const elsewhere = join(freshDir('sharded-elsewhere'), 'tests', 'SilexGis.Api.Tests');
    mkdirSync(join(elsewhere, 'bin'), { recursive: true });
    writeFileSync(join(elsewhere, 'SilexGis.Api.Tests.csproj'), '<Project />');

    // Told nothing, it tests the project beside itself.
    assert.deepEqual(outputDirsFor(['node', join(repo, 'scripts', 'gate-sharded.mjs')], scratch), [bin]);
    // Told a project in another checkout, that is the one whose assemblies must not change.
    assert.deepEqual(
      outputDirsFor(
        ['node', join(repo, 'scripts', 'gate-sharded.mjs'), '--project', join(elsewhere, 'SilexGis.Api.Tests.csproj')],
        scratch,
      ),
      [join(elsewhere, 'bin')],
    );
  });

  it('refuses the whole suite without --full, before taking the lock or running anything', () => {
    const dir = freshDir('refuse');
    const result = join(scratch, 'refused.json');
    const r = spawnSync(
      process.execPath,
      [script, 'run', '--result', result, '--', 'dotnet', 'test', 'server/tests/SilexGis.Api.Tests/SilexGis.Api.Tests.csproj', '--no-build'],
      { env: envFor(dir), encoding: 'utf8' },
    );
    assert.equal(r.status, 3);
    assert.match(r.stderr, /--full/, 'it says what to type when the full suite is meant');
    assert.equal(existsSync(lockFile(dir)), false, 'no lock was taken');
    assert.equal(existsSync(result), false, 'no verdict was written');
  });
});

describe('run', () => {
  it('runs the command, records the verdict, propagates the exit code, and releases', () => {
    const dir = freshDir('run');
    const result = join(scratch, 'result.json');
    const r = spawnSync(
      process.execPath,
      [script, 'run', '--label', 'probe', '--result', result, '--', process.execPath, '-e', 'process.exit(3)'],
      { env: envFor(dir), encoding: 'utf8' },
    );
    assert.equal(r.status, 3);
    const verdict = JSON.parse(readFileSync(result, 'utf8'));
    assert.equal(verdict.exitCode, 3);
    assert.equal(verdict.label, 'probe');
    assert.equal(verdict.lock, lockFile(dir), 'the verdict names the lock it ran under');
    assert.ok(verdict.startedAt <= verdict.endedAt);
    assert.equal(existsSync(lockFile(dir)), false, 'the lock must be released after the run');
  });

  it('a green command reports exit 0 the same way', () => {
    const dir = freshDir('run-green');
    const result = join(scratch, 'result-green.json');
    const r = spawnSync(
      process.execPath,
      [script, 'run', '--result', result, '--', process.execPath, '-e', 'process.exit(0)'],
      { env: envFor(dir), encoding: 'utf8' },
    );
    assert.equal(r.status, 0);
    assert.equal(JSON.parse(readFileSync(result, 'utf8')).exitCode, 0);
    assert.equal(existsSync(lockFile(dir)), false);
  });

  it('a second run waits for the first and both record verdicts', async () => {
    const dir = freshDir('run-queue');
    const r1 = join(scratch, 'q1.json');
    const r2 = join(scratch, 'q2.json');
    const env = envFor(dir);
    const first = spawn(process.execPath, [script, 'run', '--result', r1, '--', process.execPath, '-e', 'setTimeout(() => {}, 2500)'], { env });
    // Listened for from the start: a process that ended before anybody listened is waited for for ever.
    const firstEnded = new Promise((r) => first.on('exit', r));
    await until('the first run to hold the lock', () => readOwner(dir)?.pid === first.pid);
    const second = spawn(process.execPath, [script, 'run', '--result', r2, '--', process.execPath, '-e', 'process.exit(0)'], { env });
    const secondEnded = new Promise((r) => second.on('exit', r));
    await firstEnded;
    await secondEnded;
    const v1 = JSON.parse(readFileSync(r1, 'utf8'));
    const v2 = JSON.parse(readFileSync(r2, 'utf8'));
    assert.ok(v2.startedAt >= v1.endedAt, 'the second started only once the first had finished');
    assert.equal(existsSync(lockFile(dir)), false);
  });
});

describe('a result file says what actually ran', () => {
  const runWith = (name, output) => {
    const dir = freshDir(`verdict-${name}`);
    const result = join(scratch, `result-${name}.json`);
    spawnSync(
      process.execPath,
      [script, 'run', '--result', result, '--', process.execPath, '-e', `console.log(${JSON.stringify(output)})`],
      { env: envFor(dir), encoding: 'utf8' },
    );
    return JSON.parse(readFileSync(result, 'utf8'));
  };

  it('a run whose tests all failed is not green, whatever it exited', () => {
    const r = runWith(
      'allfailed',
      'Failed!  - Failed:    36, Passed:     0, Skipped:     0, Total:    36, Duration: 9 s - A.dll',
    );
    assert.equal(r.exitCode, 0, 'the child deliberately exits 0 — this is the false-green case');
    assert.equal(r.verdict, 'red');
    assert.equal(r.failed, 36);
  });

  it('a filter that matched nothing is inconclusive, not green', () => {
    const r = runWith(
      'nothing',
      'Passed!  - Failed:     0, Passed:     0, Skipped:     0, Total:     0, Duration: 1 ms - A.dll',
    );
    assert.equal(r.verdict, 'inconclusive');
    assert.equal(r.total, 0);
  });

  it('a run with no summary at all is inconclusive and says so', () => {
    const r = runWith('nosummary', 'build noise and nothing else');
    assert.equal(r.verdict, 'inconclusive');
    assert.equal(r.summarySeen, false);
    assert.match(r.verdictReason, /no test-runner summary/);
  });

  it('a genuinely green run is green, and its counts are the runner\'s', () => {
    const r = runWith(
      'green',
      'Passed!  - Failed:     0, Passed:    33, Skipped:     2, Total:    35, Duration: 1 s - A.dll',
    );
    assert.equal(r.verdict, 'green');
    assert.equal(r.total, 35);
    assert.equal(r.passed, 33);
    assert.equal(r.skipped, 2);
  });

  // A sharded run prints the summaries of the shards that finished and exits non-zero for the one
  // that died without a summary (an out-of-memory kill at the suite's peak, say). The summaries on
  // their own read green; the exit code is the only witness of the shard that is missing.
  const runExiting = (name, output, code, extra = []) => {
    const dir = freshDir(`verdict-${name}`);
    const result = join(scratch, `result-${name}.json`);
    spawnSync(
      process.execPath,
      [script, 'run', ...extra, '--result', result, '--', process.execPath, '-e',
        `console.log(${JSON.stringify(output)}); process.exit(${code})`],
      { env: envFor(dir), encoding: 'utf8' },
    );
    return JSON.parse(readFileSync(result, 'utf8'));
  };
  const passingLines =
    'Passed!  - Failed:     0, Passed:    10, Skipped:     0, Total:    10, Duration: 1 s - A.dll\n'
      + 'Passed!  - Failed:     0, Passed:     5, Skipped:     0, Total:     5, Duration: 1 s - B.dll';

  it('a run that exited non-zero is red even when every summary it printed passed', () => {
    const r = runExiting('green-exit1', passingLines, 1);
    assert.equal(r.exitCode, 1);
    assert.equal(r.verdict, 'red');
    assert.match(r.verdictReason, /exited 1/);
    assert.equal(r.failed, 0, 'the counts stay the runner\'s own');
  });

  it('a fast run that exited non-zero is red, not green-fast', () => {
    const r = runExiting('fast-exit1', passingLines, 1, ['--mode', 'fast']);
    assert.equal(r.verdict, 'red');
    assert.match(r.verdictReason, /exited 1/);
  });

  it('a run that exited non-zero with no summary at all is red', () => {
    const r = runExiting('nosummary-exit2', 'the test host died', 2);
    assert.equal(r.verdict, 'red');
    assert.match(r.verdictReason, /exited 2/);
    assert.match(r.verdictReason, /no test-runner summary/);
  });

  it('withExit leaves a zero exit alone and keeps a red reason it already had', () => {
    const green = summarise(passingLines);
    assert.equal(withExit(green, 0).verdict, 'green');
    const failed = summarise('Failed!  - Failed:     2, Passed:    31, Skipped:     0, Total:    33, Duration: 1 s - X.dll');
    const r = withExit(failed, 1);
    assert.equal(r.verdict, 'red');
    assert.match(r.verdictReason, /2 of 33 failed/);
  });

  it('several assemblies are summed rather than the last one winning', () => {
    const r = runWith(
      'multi',
      'Passed!  - Failed:     0, Passed:    10, Skipped:     0, Total:    10, Duration: 1 s - A.dll\n'
        + 'Passed!  - Failed:     0, Passed:     5, Skipped:     1, Total:     6, Duration: 1 s - B.dll',
    );
    assert.equal(r.assemblies, 2);
    assert.equal(r.total, 16);
    assert.equal(r.verdict, 'green');
  });
});

// Two full runs were destroyed by this and neither reported anything wrong: another worktree's
// build rewrote the `.dll` files a run was executing, hours in, and the run carried on and produced
// a verdict describing a mixture of two builds. It was only ever visible afterwards, by noticing
// the test *total* disagreed with neighbouring runs. So the guard has to be the thing that notices.
describe('assemblies swapped under a run', () => {
  const project = (name) => {
    const root = join(scratch, name);
    const bin = join(root, 'bin', 'Debug', 'net10.0');
    mkdirSync(bin, { recursive: true });
    writeFileSync(join(root, `${name}.csproj`), '<Project />');
    writeFileSync(join(bin, 'Suite.dll'), 'build one');
    return { root, csproj: join(root, `${name}.csproj`), dll: join(bin, 'Suite.dll') };
  };

  it('is caught, killed, and reported void rather than passed off as a verdict', () => {
    const dir = freshDir('swap');
    const result = join(scratch, 'result-swap.json');
    const p = project('Swapped');
    // The command outlives the first check, so the rewrite lands mid-run exactly as a sibling
    // worktree's build does.
    const r = spawnSync(
      process.execPath,
      [script, 'run', '--label', 'swap', '--result', result, '--',
        process.execPath, '-e', `setTimeout(() => {}, 4000); require('fs').writeFileSync(${JSON.stringify(p.dll)}, 'build two')`],
      {
        env: envFor(dir, { GATE_LOCK_ASSEMBLY_CHECK_MS: '150' }),
        cwd: p.root,
        encoding: 'utf8',
      },
    );

    const verdict = JSON.parse(readFileSync(result, 'utf8'));
    assert.equal(verdict.verdict, 'void', 'a run whose assemblies changed is not a verdict');
    assert.match(verdict.verdictReason, /assemblies changed/);
    assert.equal(verdict.assemblySwap.file, p.dll);
    assert.notEqual(r.status, 0, 'a void run must not exit 0, or a caller checking only the status reads a pass');
    assert.match(r.stderr, /GATE RUN VOID/, 'it must say so where somebody watching would see it');
    assert.match(r.stderr, new RegExp('Suite\\.dll'), 'the message must name the file');
    assert.equal(existsSync(lockFile(dir)), false, 'the lock is still released');
  });

  // The project named by its DIRECTORY, from somewhere else, is the shape every batch brief uses.
  // It used to fall through to the working directory's bin/, which does not exist, so those runs
  // had no guard at all and nothing said so.
  it('is caught when the project is named by its directory from another working directory', () => {
    const dir = freshDir('swap-dir');
    const result = join(scratch, 'result-swap-dir.json');
    const p = project('SwappedByDir');
    const r = spawnSync(
      process.execPath,
      [script, 'run', '--result', result, '--',
        process.execPath, '-e', `setTimeout(() => {}, 4000); require('fs').writeFileSync(${JSON.stringify(p.dll)}, 'build two')`,
        p.root],
      {
        env: envFor(dir, { GATE_LOCK_ASSEMBLY_CHECK_MS: '150' }),
        cwd: scratch,
        encoding: 'utf8',
      },
    );
    assert.equal(JSON.parse(readFileSync(result, 'utf8')).verdict, 'void');
    assert.equal(r.status, 75);
  });

  // The twin: without this, a guard that flagged every run would pass the test above and make the
  // gate useless.
  it('an untouched run is not flagged, and says which tree it described', () => {
    const dir = freshDir('no-swap');
    const result = join(scratch, 'result-no-swap.json');
    const p = project('Untouched');
    const r = spawnSync(
      process.execPath,
      [script, 'run', '--result', result, '--', process.execPath, '-e', 'setTimeout(() => {}, 500)'],
      {
        env: envFor(dir, { GATE_LOCK_ASSEMBLY_CHECK_MS: '100' }),
        cwd: p.root,
        encoding: 'utf8',
      },
    );
    assert.equal(r.status, 0);
    const verdict = JSON.parse(readFileSync(result, 'utf8'));
    // `verdict` already carries red/green/inconclusive from the runner's own summary; `void` joins
    // that vocabulary rather than adding a second field, so the check is that it is NOT void.
    assert.notEqual(verdict.verdict, 'void');
    assert.equal(verdict.assemblySwap, undefined);
    // "Which checkout did this verdict describe" could not be answered about any run of 2026-09-16
    // without reading /proc.
    assert.equal(verdict.cwd, p.root);
  });
});

describe('two targeted fast runs share the machine', () => {
  it('knows a shareable run from one that must run alone', () => {
    const targeted = ['dotnet', 'test', 'tests/SilexGis.Api.Tests', '--filter', 'FullyQualifiedName~X'];
    const sharded = ['node', 'scripts/gate-sharded.mjs', '--affected', 'master'];
    assert.equal(isShareable({ command: targeted, testMode: 'fast' }), true);
    assert.equal(isShareable({ command: sharded, testMode: 'fast' }), true);
    assert.equal(isShareable({ command: targeted, testMode: 'precise' }), false, 'precise runs alone');
    assert.equal(isShareable({ command: targeted, testMode: 'fast', full: true }), false, '--full runs alone');
    assert.equal(isShareable({ command: targeted, testMode: 'fast', exclusive: true }), false, '--exclusive runs alone');
    assert.equal(
      isShareable({ command: ['node', 'scripts/gate-sharded.mjs', '--count', '8'], testMode: 'fast', full: true }),
      false,
      'the whole suite by the sharded door runs alone, fast or not',
    );
    assert.equal(isShareable({ command: ['dotnet', 'test', 'tests/SilexGis.Api.Tests'], testMode: 'fast' }), false);
  });

  /**
   * A `run` whose command says when it has started and holds until the test lets it go, so that
   * what holds which slot is decided by the test and never by a pause guessed long enough.
   */
  const io = (dir) => {
    const at = `${dir}-io`;
    mkdirSync(at, { recursive: true });
    return at;
  };
  const startRun = (dir, name, options = []) => {
    const started = join(io(dir), `${name}.started`);
    const go = join(io(dir), `${name}.go`);
    const hold = `require('fs').writeFileSync(${JSON.stringify(started)}, '');`
      + ` const t = setInterval(() => { if (require('fs').existsSync(${JSON.stringify(go)})) clearInterval(t); }, 20);`;
    const child = spawn(
      process.execPath,
      [script, 'run', '--label', name, '--result', join(io(dir), `${name}.json`), ...options, '--', process.execPath, '-e', hold],
      {
        // A waiter at the head samples its holders' CPU before every turn; at the real window of
        // four seconds a turn, "several turns" would be most of a minute.
        env: envFor(dir, { SILEXGIS_TEST_MODE: '', GATE_LOCK_POLL_MS: '100', GATE_LOCK_PROBE_MS: '100' }),
        stdio: ['ignore', 'ignore', 'pipe'],
      },
    );
    let stderr = '';
    child.stderr.on('data', (d) => { stderr += d; });
    const exited = new Promise((r) => child.on('exit', (code) => r(code)));
    return {
      name,
      child,
      exited,
      stderr: () => stderr,
      started: () => existsSync(started),
      go: () => writeFileSync(go, ''),
    };
  };
  const fast = (dir, name, extra = []) => startRun(dir, name, ['--mode', 'fast', ...extra]);
  const slots = (dir) => [readSlot(dir, 1)?.pid ?? null, readSlot(dir, 2)?.pid ?? null];
  const queued = (dir) => liveTickets(dir).map((t) => t.label);
  /** Long enough for a waiter that probes and polls for 100 ms each to have tried several times. */
  const severalTurns = () => sleep(1_500);
  const finish = async (...runs) => {
    for (const r of runs) r.go();
    for (const r of runs) assert.equal(await r.exited, 0, `${r.name}: ${r.stderr()}`);
  };
  const stopAll = (runs) => {
    for (const r of runs) if (r.child.exitCode === null) r.child.kill('SIGKILL');
  };

  it('two shareable runs proceed together', async () => {
    const dir = freshDir('two-together');
    const runs = [];
    try {
      const a = fast(dir, 'A');
      runs.push(a);
      await until('A to hold gate.lock', () => slots(dir)[0] === a.child.pid && a.started());
      const b = fast(dir, 'B');
      runs.push(b);
      await until('B to hold the second slot', () => slots(dir)[1] === b.child.pid && b.started());
      assert.ok(a.started() && b.started(), 'both commands are running at once');
      assert.equal(readSlot(dir, 1).shareable, true, 'the holder record says it may share');
      assert.equal(readSlot(dir, 2).shareable, true);
      await finish(a, b);
      assert.equal(existsSync(lockFile(dir)), false);
      assert.equal(existsSync(secondSlotFile(dir)), false);
      assert.equal(JSON.parse(readFileSync(join(io(dir), 'B.json'), 'utf8')).shareable, true);
    } finally {
      stopAll(runs);
    }
  });

  it('a third waits until one of the two has finished', async () => {
    const dir = freshDir('third-waits');
    const runs = [];
    try {
      const a = fast(dir, 'A');
      runs.push(a);
      await until('A to start', () => a.started());
      const b = fast(dir, 'B');
      runs.push(b);
      await until('B to start', () => b.started());
      const c = fast(dir, 'C');
      runs.push(c);
      await until('C to queue', () => queued(dir).includes('C'));
      await severalTurns();
      assert.equal(c.started(), false, 'two runs at most');

      await finish(a);
      await until('C to start once A has finished', () => c.started());
      assert.deepEqual(slots(dir).sort(), [b.child.pid, c.child.pid].sort());
      await finish(b, c);
    } finally {
      stopAll(runs);
    }
  });

  it('an exclusive run waits for both slots to empty', async () => {
    const dir = freshDir('exclusive-waits-for-both');
    const runs = [];
    try {
      const a = fast(dir, 'A');
      runs.push(a);
      await until('A to start', () => a.started());
      const b = fast(dir, 'B');
      runs.push(b);
      await until('B to start', () => b.started());
      const x = startRun(dir, 'X'); // precise: runs alone
      runs.push(x);
      await until('X to queue', () => queued(dir).includes('X'));

      await finish(a);
      await severalTurns();
      assert.equal(x.started(), false, 'one slot free is not enough for a run that must be alone');
      assert.equal(slots(dir)[0], b.child.pid, 'B now holds gate.lock');

      await finish(b);
      await until('X to start once both slots are empty', () => x.started());
      assert.deepEqual(slots(dir), [x.child.pid, null]);
      assert.equal(readSlot(dir, 1).shareable, false);
      await finish(x);
    } finally {
      stopAll(runs);
    }
  });

  it('an exclusive run at the head of the queue keeps a later shareable run out of the second slot', async () => {
    const dir = freshDir('exclusive-at-head');
    const runs = [];
    try {
      const a = fast(dir, 'A');
      runs.push(a);
      await until('A to start', () => a.started());
      // Fast, but asked to run alone: --exclusive is the switch.
      const x = fast(dir, 'X', ['--exclusive']);
      runs.push(x);
      await until('X to queue', () => queued(dir).includes('X'));
      const s = fast(dir, 'S');
      runs.push(s);
      await until('S to queue behind X', () => queued(dir).includes('S'));
      assert.deepEqual(queued(dir), ['X', 'S']);

      await severalTurns();
      assert.equal(s.started(), false, 'the second slot is free, but X was here first');
      assert.equal(existsSync(secondSlotFile(dir)), false);

      await finish(a);
      await until('X to start', () => x.started());
      await severalTurns();
      assert.equal(s.started(), false, 'S may not run beside an exclusive run either');

      await finish(x);
      await until('S to start', () => s.started());
      await finish(s);
    } finally {
      stopAll(runs);
    }
  });

  it('hands gate.lock over to the second run when the first ends first', async () => {
    const dir = freshDir('hand-over');
    const runs = [];
    try {
      const a = fast(dir, 'A');
      runs.push(a);
      await until('A to start', () => a.started());
      const b = fast(dir, 'B');
      runs.push(b);
      await until('B to hold the second slot', () => slots(dir)[1] === b.child.pid && b.started());

      await finish(a);
      assert.deepEqual(slots(dir), [b.child.pid, null], 'gate.lock now names B, and the second slot is empty');
      assert.equal(readSlot(dir, 1).label, 'B');
      assert.equal(b.child.exitCode, null, 'B is still running');

      await finish(b);
      assert.equal(existsSync(lockFile(dir)), false, 'released once the last run has finished');
    } finally {
      stopAll(runs);
    }
  });

  it('a copy that knows only gate.lock sees it held by a live run while either slot runs', async () => {
    // What every older copy of the tool, and anything else that reads only gate.lock, does: read
    // the file, read the pid in it, and ask whether that process is alive. It reads as fast as it
    // can, in a process of its own, across the moment the first run finishes.
    const dir = freshDir('legacy-reader');
    const runs = [];
    const stop = join(io(dir), 'reader.stop');
    const out = join(io(dir), 'reader.json');
    const ready = join(io(dir), 'reader.ready');
    const readerCode = `
      const fs = require('fs');
      const [file, stop, out, ready] = process.argv.slice(1);
      let samples = 0, misses = 0;
      fs.writeFileSync(ready, '');
      while (!fs.existsSync(stop)) {
        samples++;
        let alive = false;
        try {
          const pid = JSON.parse(fs.readFileSync(file, 'utf8')).pid;
          try { process.kill(pid, 0); alive = true; } catch (e) { alive = e.code === 'EPERM'; }
        } catch {}
        if (!alive) misses++;
      }
      fs.writeFileSync(out, JSON.stringify({ samples, misses }));`;
    let reader;
    try {
      const a = fast(dir, 'A');
      runs.push(a);
      await until('A to start', () => a.started());
      const b = fast(dir, 'B');
      runs.push(b);
      await until('B to start', () => b.started());

      reader = spawn(process.execPath, ['-e', readerCode, lockFile(dir), stop, out, ready], { stdio: 'ignore' });
      const readerDone = new Promise((r) => reader.on('exit', r));
      await until('the reader to start reading', () => existsSync(ready));
      await finish(a);
      await sleep(500); // B runs on alone; the reader keeps reading
      writeFileSync(stop, '');
      await readerDone;

      const seen = JSON.parse(readFileSync(out, 'utf8'));
      assert.ok(seen.samples > 100, `the reader read gate.lock often enough to mean something (${seen.samples})`);
      assert.equal(seen.misses, 0, `gate.lock was missing or named no live run in ${seen.misses} of ${seen.samples} reads`);
      await finish(b);
    } finally {
      if (reader && reader.exitCode === null) reader.kill('SIGKILL');
      stopAll(runs);
    }
  });

  it('a second slot whose holder is gone is taken over', async () => {
    const dir = freshDir('stale-second');
    const first = await idleProcess();
    try {
      mkdirSync(dir, { recursive: true });
      writeFileSync(lockFile(dir), JSON.stringify({ pid: first.pid, label: 'first', shareable: true }));
      writeFileSync(secondSlotFile(dir), JSON.stringify({ pid: deadPid(), label: 'crashed', shareable: true }));
      assert.equal(tryAcquire(dir, 'successor', { shareable: true }), true);
      assert.equal(readSlot(dir, 2).label, 'successor');
      assert.equal(readSlot(dir, 1).label, 'first', 'the first slot is left as it was');
      assert.equal(release(dir), true);
      assert.equal(existsSync(secondSlotFile(dir)), false);
      assert.equal(readSlot(dir, 1).label, 'first');
    } finally {
      first.kill('SIGKILL');
    }
  });

  it('a gate.lock whose holder died goes to the live second run, not to a newcomer', async () => {
    const dir = freshDir('stale-first');
    const second = await idleProcess();
    try {
      mkdirSync(dir, { recursive: true });
      writeFileSync(lockFile(dir), JSON.stringify({ pid: deadPid(), label: 'killed', shareable: true }));
      writeFileSync(secondSlotFile(dir), JSON.stringify({ pid: second.pid, label: 'second', shareable: true }));
      assert.equal(tryAcquire(dir, 'newcomer'), false, 'a run is still going; an exclusive newcomer waits');
      assert.equal(readSlot(dir, 1).label, 'second', 'gate.lock names the run that is still going');
      assert.equal(existsSync(secondSlotFile(dir)), false);
    } finally {
      second.kill('SIGKILL');
    }
  });

  it('a holder of the second slot that burns no CPU is taken over like one of the first', async () => {
    const dir = freshDir('wedged-second');
    const first = await idleProcess();
    const second = await idleProcess();
    try {
      mkdirSync(dir, { recursive: true });
      writeFileSync(lockFile(dir), JSON.stringify({ pid: first.pid, label: 'wedged first', shareable: true, since: 'then' }));
      writeFileSync(secondSlotFile(dir), JSON.stringify({ pid: second.pid, label: 'wedged second', shareable: true, since: 'then' }));
      const r = spawnSync(process.execPath, [script, 'acquire', '--label', 'late'], {
        env: envFor(dir, { GATE_LOCK_WEDGED_MS: '2000', GATE_LOCK_PROBE_MS: '300', GATE_LOCK_POLL_MS: '100' }),
        encoding: 'utf8',
        timeout: 40_000,
      });
      if (cpuSecondsOfTree(process.pid) === null) return; // no /proc: nothing can be judged wedged
      assert.equal(r.status, 0, r.stderr);
      assert.match(r.stderr, new RegExp(`${second.pid} \\(wedged second\\).*WEDGED`), 'the second slot is judged too');
      assert.equal(readOwner(dir).label, 'late');
      assert.equal(existsSync(secondSlotFile(dir)), false);
      assert.equal(second.killed, false, 'the wedged process is left alone');
    } finally {
      first.kill('SIGKILL');
      second.kill('SIGKILL');
      release(dir, { heldByPid: -1 });
    }
  });

  it('a second run moves itself into gate.lock when the first is killed outright', async () => {
    const dir = freshDir('first-killed');
    const runs = [];
    try {
      const a = fast(dir, 'A');
      runs.push(a);
      await until('A to start', () => a.started());
      const b = fast(dir, 'B');
      runs.push(b);
      await until('B to hold the second slot', () => slots(dir)[1] === b.child.pid && b.started());
      a.child.kill('SIGKILL'); // no release, no hand-over: only B can put gate.lock right
      await a.exited;
      await until('B to name itself in gate.lock', () => slots(dir)[0] === b.child.pid && slots(dir)[1] === null);
      await finish(b);
      assert.equal(existsSync(lockFile(dir)), false);
    } finally {
      stopAll(runs);
    }
  });

  it('status shows both slots', async () => {
    const dir = freshDir('status-two');
    const runs = [];
    try {
      const a = fast(dir, 'A');
      runs.push(a);
      await until('A to start', () => a.started());
      const b = fast(dir, 'B');
      runs.push(b);
      await until('B to start', () => b.started());
      const r = spawnSync(process.execPath, [script, 'status'], { env: envFor(dir), encoding: 'utf8' });
      assert.match(r.stdout, new RegExp(`^held by pid ${a.child.pid} \\(A\\).*\\[shareable\\]`, 'm'));
      assert.match(r.stdout, new RegExp(`^also held, in the second slot, by pid ${b.child.pid} \\(B\\)`, 'm'));
      await finish(a, b);
    } finally {
      stopAll(runs);
    }
  });
});
