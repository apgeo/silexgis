// SPDX-License-Identifier: AGPL-3.0-or-later

// One integration run at a time, machine-wide — or two, when both are targeted fast runs.
//
// The API integration suite is the machine's long pole, and two of them running at once do
// not share the box — they poison each other: file-watcher handles run out, load quadruples,
// and a suite that passes alone fails wholesale. Every worktree therefore takes this lock
// before a full or targeted integration run, and queued runs execute in turn instead of
// concurrently.
//
// What the lock IS matters as much as that it exists, because a lock two programs disagree
// about is not a lock: two copies of this tool once locked two different places, each reported
// `free` while the other was held, and two full suites ran side by side for three hours. So:
//
//   * the lock is ONE NAMED FILE, <dir>/gate.lock, created whole and atomically (written beside
//     it, then hard-linked into place, which fails if the name exists) so two processes racing
//     cannot both win and nobody ever reads half a record; it holds the holder's pid, label,
//     worktree and whether its run may share the machine, as JSON;
//   * <dir> is the persistent data directory (/srv/data/silexgis where it exists), deliberately
//     NOT the system temporary directory — on the development machine that is a 16 GB tmpfs,
//     i.e. memory, and a lock that lives in memory is also one that vanishes on reboot while the
//     tool still believes in it; SILEXGIS_GATE_LOCK_DIR overrides it, and must then name the
//     same place for every worktree on the machine — the directory is shared by every copy of
//     this tool, in every worktree and every session, and that sharing is the lock;
//   * a holder whose process is gone is stale and is taken over; a holder whose process is alive
//     but has burned no CPU for a quarter of an hour is wedged — twice this machine sat for eight
//     and twelve hours behind one — and the next waiter takes over from it, loudly, leaving the
//     process itself alone;
//   * waiters queue on numbered tickets in <dir>/queue and may only claim the lock while holding
//     the oldest live ticket, so a run that has waited longest goes next instead of whichever
//     process happened to poll first after a release.
//
// Two at once. A targeted run in fast mode — `run --mode fast` (or SILEXGIS_TEST_MODE=fast), not
// --full, and not the whole suite by any door — is small enough that two of them fit on the
// machine together, once the file-watcher limit was raised so that two test hosts no longer run
// out of watchers. Such a run is SHAREABLE; every other run, `acquire`, and a run given
// --exclusive, is EXCLUSIVE. The rules:
//
//   * the first run always takes gate.lock, exactly as above;
//   * a second, shareable run takes <dir>/gate.lock.2 — the same record, created the same way —
//     and only while gate.lock is held by a live shareable run; at most two runs, then;
//   * an exclusive run takes gate.lock only when gate.lock.2 is empty too, so it runs alone;
//   * the queue still decides who may try: an exclusive waiter at the head of it keeps later
//     shareable waiters off the second slot, and so is not starved by a stream of them;
//   * every stale, wedged and takeover rule above applies to gate.lock.2 as it does to gate.lock.
//
// Older copies of this tool, in older worktrees, know only gate.lock. They stay safe because of
// one invariant this copy keeps: WHILE ANY RUN HOLDS ANY SLOT, gate.lock EXISTS AND NAMES A LIVE
// HOLDER. So when the holder of gate.lock finishes while gate.lock.2 is still running, it does
// not free gate.lock: it HANDS IT OVER, replacing gate.lock with the second run's record in one
// rename and then removing gate.lock.2 — gate.lock never stops existing, and never names a run
// that has ended. A holder of gate.lock that dies without releasing cannot hand anything over, so
// the second run watches for that and moves itself into gate.lock (as does any copy of this tool
// that looks at the lock meanwhile). Two holes remain, both in older copies and both narrow:
// between such a death and that move — a second at most — an older copy could take gate.lock as
// stale; and an older copy that judges the holder of gate.lock wedged removes the file outright,
// with no hand-over, after the same quarter of an hour of no CPU at all.
//
// Every change to the two slots is made under a short-lived guard, <dir>/gate.lock.guard (held
// for milliseconds, its holder taken over when gone or when it has held it for a minute). Without
// it the two slots race: a holder finishing reads "no second run" and frees gate.lock while a
// second run, which has just read "gate.lock held by a live shareable run", creates gate.lock.2 —
// leaving a run in the second slot and the first free for an exclusive run, or for an older copy.
// The guard makes "read both slots, then change one" a single step for every copy that knows of
// the second slot; older copies know of neither the guard nor the second slot, and the hand-over's
// rename is what keeps them out — they only ever take a gate.lock that is absent or stale.
//
// Changeover: older copies of this tool, still present in older worktrees, lock a DIRECTORY
// under the system temporary directory. A suite one of them started is still a suite, so that
// location is read — never written — and honoured while its holder lives. Once the last of those
// copies is gone this paragraph and `legacyBlocker` can go with it.
//
// Usage, from anywhere:
//   node scripts/gate-lock.mjs status [--probe]
//   node scripts/gate-lock.mjs acquire [--no-wait] [--label <text>]
//   node scripts/gate-lock.mjs release
//   node scripts/gate-lock.mjs steal --pid <holder> [--force]
//   node scripts/gate-lock.mjs run [--label <text>] [--result <file>] [--full] [--mode fast|precise]
//                                  [--exclusive] -- <command> [args...]
//
// --exclusive makes a run that would be shareable run alone — for a fast run that is measuring
// something, or that knows it is heavier than its selection looks.
//
// --mode says how much of its surroundings each API integration test has to itself, and is handed
// to the command as SILEXGIS_TEST_MODE: `precise`, the default, builds an application for every
// test; `fast` lets the tests of a class take turns on one, which is several times quicker and
// proves less. A result file always names the mode, and a fast run that passed is written down as
// `green-fast`, never `green` — so that whatever reads a verdict to decide a landing cannot take
// the weaker one for the stronger without saying so.
//
// `run` is the normal form: take the lock (waiting in line by default), run the command with
// inherited stdio, write a small JSON result file when it ends (so a detached caller can
// collect the verdict later), release, and exit with the command's exit code. `acquire` with
// --no-wait exits 3 when the lock is held, so scripts can branch without parsing output.
//
// A `run` also fingerprints the test assemblies it is about to execute and re-checks them while
// it goes. If another worktree's build overwrites them mid-run the run is killed, the result file
// says `verdict: "void"`, and it exits 75 — because a verdict assembled from two builds proves
// nothing in either direction, and the failure is otherwise silent for as long as the suite takes.
//
// A `run` of the whole API integration suite — `dotnet test` naming the Api.Tests project with
// no --filter — is refused unless --full is given. Four consecutive batches started one by
// accident despite a brief forbidding it, three of them at once, which at the suite's length
// would have serialised more than a day of lock behind every other effort on the machine. An
// instruction did not stop that; a flag that has to be typed on purpose does.

import {
  existsSync,
  linkSync,
  mkdirSync,
  readdirSync,
  readFileSync,
  renameSync,
  rmSync,
  statSync,
  writeFileSync,
} from 'node:fs';
import { spawn } from 'node:child_process';
import { homedir, hostname, tmpdir } from 'node:os';
import { basename, dirname, join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import process from 'node:process';

/**
 * How often a run re-checks that nobody has rebuilt the assemblies it is executing. Overridable
 * only so the guard's own test can drive it; a minute is right for a suite measured in hours.
 */
const AssemblyCheckMs = Number(process.env.GATE_LOCK_ASSEMBLY_CHECK_MS || 60_000);
/** How long a live holder may burn no CPU at all before the next waiter takes over. */
const WedgedAfterMs = Number(process.env.GATE_LOCK_WEDGED_MS || 15 * 60_000);
/** The window over which a holder's CPU is sampled when a waiter looks at it. */
const ProbeWindowMs = Number(process.env.GATE_LOCK_PROBE_MS || 4_000);
/** How much of a run's output is kept to find the summary in. */
const OutputTailBytes = 64 * 1024;
const LockFileName = 'gate.lock';
const SecondSlotFileName = 'gate.lock.2';
const GuardFileName = 'gate.lock.guard';
/** How often a waiter looks again. Overridable so the tests need not wait five seconds a turn. */
const PollMs = Number(process.env.GATE_LOCK_POLL_MS || 5_000);
/** How often a run in the second slot checks that gate.lock still names a live run. */
const SlotCheckMs = Number(process.env.GATE_LOCK_SLOT_CHECK_MS || 1_000);
/** How long an unreadable gate.lock counts as a write in progress before it is a corpse. */
const UnreadableStaleMs = 30_000;
/** How long the guard may be held by a live process before it is taken over. */
const GuardStaleMs = 60_000;
/** How long a rename is tried again on Windows while another process has the file open. */
const RenameRetryMs = 10_000;

/**
 * What a run actually executed, read off the runner's own summary line.
 *
 * An exit code alone cannot tell a passing run from one that ran nothing. Both of those have
 * happened here and both were collected as verdicts: a targeted run whose thirty-six tests all
 * failed to reach the database wrote `exitCode: 0`, and a filter that matched no class at all
 * wrote the same. A caller reading only the exit code calls both of them green, and the whole
 * point of writing a result file is that somebody reads it later instead of watching the run.
 *
 * So the counts go in beside the exit code, and a `verdict` that is only ever `green` when a
 * summary was actually seen, it reported tests, and none of them failed. Anything else is
 * `inconclusive` with the reason spelled out — which is a thing a reader can act on, unlike a
 * zero.
 *
 * The shape parsed is the .NET test runner's, because that is what the gate runs:
 *   `Passed!  - Failed:     0, Passed:    33, Skipped:     0, Total:    33, Duration: 1 s - X.dll`
 * A run producing several assemblies prints one such line each, and they are summed. Output this
 * does not recognise is reported as unrecognised rather than as zero tests, because "I could not
 * read this" and "nothing ran" are different facts and only one of them is the runner's fault.
 */
export function summarise(output) {
  const line = /^\s*(Passed|Failed|Skipped)!\s*-\s*Failed:\s*(\d+),\s*Passed:\s*(\d+),\s*Skipped:\s*(\d+),\s*Total:\s*(\d+)/gm;
  let failed = 0;
  let passed = 0;
  let skipped = 0;
  let total = 0;
  let seen = 0;

  for (const m of (output || '').matchAll(line)) {
    seen += 1;
    failed += Number(m[2]);
    passed += Number(m[3]);
    skipped += Number(m[4]);
    total += Number(m[5]);
  }

  if (seen === 0) {
    return {
      summarySeen: false,
      verdict: 'inconclusive',
      verdictReason: 'no test-runner summary appeared in the output, so nothing here says any test ran',
    };
  }

  const counts = { summarySeen: true, assemblies: seen, failed, passed, skipped, total };

  if (total === 0) {
    return {
      ...counts,
      verdict: 'inconclusive',
      verdictReason: 'the runner reported a summary of zero tests — a filter that matched nothing',
    };
  }

  if (failed > 0) {
    return { ...counts, verdict: 'red', verdictReason: `${failed} of ${total} failed` };
  }

  return { ...counts, verdict: 'green' };
}

/**
 * The directory the lock file and the ticket queue live in.
 *
 * The persistent data directory where the machine has one, and the user's home otherwise — both
 * survive a reboot, and neither is the temporary directory. The override exists so every copy of
 * this tool can be pointed at one place, and so the tests can point each case at a scratch one.
 */
export function lockDir() {
  if (process.env.SILEXGIS_GATE_LOCK_DIR) return process.env.SILEXGIS_GATE_LOCK_DIR;
  const data = '/srv/data/silexgis';
  return existsSync(data) ? data : join(homedir(), '.silexgis-gate');
}

export function lockFile(dir) {
  return join(dir, LockFileName);
}

function queueDir(dir) {
  return join(dir, 'queue');
}

/** The second slot: a shareable run beside the one holding gate.lock. */
export function secondSlotFile(dir) {
  return join(dir, SecondSlotFileName);
}

function guardFile(dir) {
  return join(dir, GuardFileName);
}

function slotFile(dir, slot) {
  return slot === 2 ? secondSlotFile(dir) : lockFile(dir);
}

/** The record in a slot (1 is gate.lock, 2 is gate.lock.2), or null when there is none to read. */
export function readSlot(dir, slot) {
  try {
    return JSON.parse(readFileSync(slotFile(dir, slot), 'utf8'));
  } catch {
    return null;
  }
}

export function readOwner(dir) {
  return readSlot(dir, 1);
}

function textOf(file) {
  try {
    return readFileSync(file, 'utf8');
  } catch {
    return null;
  }
}

function parsed(text) {
  try {
    const value = JSON.parse(text);
    return value && typeof value === 'object' ? value : null;
  } catch {
    return null;
  }
}

/**
 * What a slot holds: `free`, `live` (a running holder), `stale` (a holder that is gone, or a
 * corpse), or `writing` (unreadable, and young enough to be a write in progress).
 *
 * The second slot is only ever created whole, by this copy of the tool, so an unreadable one is
 * never a write in progress: it is stale at once. gate.lock may still be written by an older copy
 * that creates the file first and fills it after, hence the grace period there.
 */
function inspect(file, { unreadableIsStale = false } = {}) {
  let text;
  try {
    text = readFileSync(file, 'utf8');
  } catch (e) {
    if (e.code === 'ENOENT') return { state: 'free' };
    throw e;
  }
  const owner = parsed(text);
  if (owner) return { state: holderAlive(owner) ? 'live' : 'stale', owner, text };
  if (unreadableIsStale) return { state: 'stale', owner: null, text };
  let ageMs;
  try {
    ageMs = Date.now() - statSync(file).mtimeMs;
  } catch {
    return { state: 'free' }; // vanished between the two reads
  }
  return { state: ageMs > UnreadableStaleMs ? 'stale' : 'writing', owner: null, text };
}

function sameHolder(a, b) {
  return !!a && !!b && a.pid === b.pid && (a.start ?? null) === (b.start ?? null);
}

/**
 * Creates a file with its whole content, or returns false when the name is taken. The content is
 * written beside it first and hard-linked into place, so the file never exists half-written.
 */
function createWhole(file, text) {
  const draft = `${file}.${process.pid}.draft`;
  writeFileSync(draft, text);
  try {
    linkSync(draft, file);
    return true;
  } catch (e) {
    if (e.code === 'EEXIST') return false;
    throw e;
  } finally {
    rmSync(draft, { force: true });
  }
}

/** Removes a file only if it still holds what was read from it. */
function removeIfUnchanged(file, text) {
  if (textOf(file) === text) rmSync(file, { force: true });
}

function sleepSync(ms) {
  Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, ms);
}

/**
 * Renames a file, trying again while Windows refuses because somebody is reading.
 *
 * Windows does not replace or move a file another process has open, and says so with EPERM, EACCES
 * or EBUSY. Every waiter and every older copy of this tool reads gate.lock, for an instant at a
 * time, so a hand-over can meet one of them — and a run whose tests had all passed then ended as
 * failed. The next try finds the file closed. It gives up after ten seconds, far inside the time
 * the guard may be held. Elsewhere a rename does not mind readers and a refusal is final, so it is
 * passed on at once. The last two parameters are for the tests.
 */
export function renameDespiteReaders(from, to, platform = process.platform, rename = renameSync) {
  const giveUpAt = Date.now() + RenameRetryMs;
  for (;;) {
    try {
      rename(from, to);
      return;
    } catch (e) {
      const beingRead = platform === 'win32' && ['EPERM', 'EACCES', 'EBUSY'].includes(e.code);
      if (!beingRead || Date.now() >= giveUpAt) throw e;
    }
    sleepSync(5);
  }
}

let guardDepth = 0;

/**
 * Runs `work` while holding the guard: the short-lived file that makes "read both slots, then
 * change one" one step for every copy of this tool that knows there are two slots.
 *
 * What it closes, concretely. Without it, the holder of gate.lock finishing reads "no second run"
 * and removes gate.lock, while a newcomer that has just read "gate.lock is held by a live
 * shareable run" creates gate.lock.2 — and the second slot is held with the first free, for an
 * exclusive run to take, or for an older copy of the tool that knows nothing of the second slot.
 * The same shape recurs for every pair of changes (a stale gate.lock being taken over against a
 * second run moving into it, an exclusive run taking gate.lock against a second slot being taken),
 * and one guard closes them all rather than each being argued separately.
 *
 * The guard is held for milliseconds and never across a wait. Its holder is taken over when its
 * process is gone, or when it has held it for a minute — which no step under it takes, so a holder
 * that has is stopped or wedged, and waiting for it would stop every run on the machine. Work under
 * the guard is synchronous, and a nested call runs in the guard already held.
 */
export function withGuard(dir, work) {
  if (guardDepth > 0) return work();
  mkdirSync(dir, { recursive: true });
  const file = guardFile(dir);
  const mine = JSON.stringify({
    pid: process.pid,
    start: processStartTime(process.pid),
    host: hostname(),
    since: new Date().toISOString(),
  });
  for (;;) {
    if (createWhole(file, mine)) break;
    const held = inspect(file, { unreadableIsStale: true });
    if (held.state === 'free') continue;
    let ageMs = 0;
    try {
      ageMs = Date.now() - statSync(file).mtimeMs;
    } catch {
      continue; // released between the two reads
    }
    if (held.state === 'stale' || ageMs > GuardStaleMs) {
      takeOverStale(file, held.text);
      continue;
    }
    sleepSync(5);
  }
  guardDepth += 1;
  try {
    return work();
  } finally {
    guardDepth -= 1;
    removeIfUnchanged(file, mine);
  }
}

/**
 * Puts the two slots back in a lawful shape. Under the guard.
 *
 *   * a second slot whose holder is gone is cleared;
 *   * a second slot naming the same run as gate.lock is a hand-over interrupted between its rename
 *     and its removal, and is cleared;
 *   * a live second run whose gate.lock is free or stale — its first-slot partner died without a
 *     release — moves into gate.lock, so that gate.lock names a live run again.
 */
export function normalise(dir) {
  return withGuard(dir, () => {
    const one = lockFile(dir);
    const two = secondSlotFile(dir);
    const s2 = inspect(two, { unreadableIsStale: true });
    if (s2.state === 'free') return;
    if (s2.state === 'stale') {
      takeOverStale(two, s2.text);
      return;
    }
    const s1 = inspect(one);
    if (s1.state === 'live' && sameHolder(s1.owner, s2.owner)) {
      removeIfUnchanged(two, s2.text);
      return;
    }
    if (s1.state === 'live' || s1.state === 'writing') return;
    if (s1.state === 'stale' && !takeOverStale(one, s1.text)) return;
    if (createWhole(one, s2.text)) {
      removeIfUnchanged(two, s2.text);
    } else {
      // Only something that does not take the guard — an older copy of the tool — can have filled
      // gate.lock in the moment it was free. Nothing here can undo that; it can only be said.
      console.error(
        `gate-lock: pid ${s2.owner.pid} (${s2.owner.label || 'unlabelled'}) runs in the second slot while`
          + ' gate.lock was taken by a copy of this tool that knows of one slot only',
      );
    }
  });
}

/**
 * Empties gate.lock, which held `judged` when it was read — handing it over to a live second run
 * rather than freeing it, so that gate.lock never stops naming a live run while one is running.
 * Under the guard. False when gate.lock no longer holds what was judged.
 *
 * The hand-over is a rename of the second run's record over gate.lock: gate.lock is replaced, never
 * removed, so a reader at any instant finds the run that finished (still alive while it releases)
 * or the one that goes on. Only then is gate.lock.2 removed; an interruption between the two steps
 * leaves both naming the same run, which `normalise` clears.
 */
function vacateFirst(dir, judged) {
  const one = lockFile(dir);
  const two = secondSlotFile(dir);
  if (textOf(one) !== judged) return false;
  const s2 = inspect(two, { unreadableIsStale: true });
  if (s2.state === 'live' && !sameHolder(s2.owner, parsed(judged))) {
    const draft = `${one}.${process.pid}.handover`;
    writeFileSync(draft, s2.text);
    renameDespiteReaders(draft, one);
    removeIfUnchanged(two, s2.text);
    return true;
  }
  rmSync(one, { force: true });
  if (s2.state !== 'free') removeIfUnchanged(two, s2.text);
  return true;
}

/**
 * Takes a holder off whichever slot it is in — the wedged-holder takeover and `steal`. A holder of
 * gate.lock is replaced by the second run where there is one, exactly as at a release.
 */
function clearHolder(dir, judged) {
  return withGuard(dir, () => {
    if (textOf(lockFile(dir)) === judged) return vacateFirst(dir, judged);
    if (textOf(secondSlotFile(dir)) === judged) {
      removeIfUnchanged(secondSlotFile(dir), judged);
      return true;
    }
    return false;
  });
}

function pidAlive(pid) {
  if (!Number.isInteger(pid) || pid <= 0) return false;
  try {
    process.kill(pid, 0);
    return true;
  } catch (e) {
    // EPERM means the process exists but is not ours — still alive.
    return e.code === 'EPERM';
  }
}

/**
 * When a process started, as the kernel counts it (clock ticks since boot), or null where that
 * cannot be read. Recorded with a holder's pid because a pid alone outlives its process: after a
 * reboot or a long enough wait the number is handed to an unrelated process, and a dead holder's
 * lock would then be "alive" for as long as that stranger runs.
 */
export function processStartTime(pid) {
  try {
    const stat = readFileSync(`/proc/${pid}/stat`, 'utf8');
    // The command name is in parentheses and may itself hold spaces and parentheses, so the
    // fields are counted from the last closing one: the start time is the 22nd field overall.
    const fields = stat.slice(stat.lastIndexOf(')') + 2).split(' ');
    return fields[19] ?? null;
  } catch {
    return null;
  }
}

/**
 * Whether the process a lock or ticket names is still the one that wrote it: its pid is running
 * and, where a start time was recorded on this host, it is the same start time. A record from
 * another host, or one without a start time (written by an older copy of this script), is judged
 * by its pid alone, as before.
 */
export function holderAlive(owner) {
  if (!owner || !pidAlive(owner.pid)) return false;
  if (!owner.start || (owner.host && owner.host !== hostname())) return true;
  const live = processStartTime(owner.pid);
  return live === null || live === owner.start;
}

/**
 * CPU seconds burned by a process and everything under it, or null where that cannot be read.
 *
 * Reads /proc directly rather than shelling out, and answers null on any platform without it —
 * the caller treats null as "cannot tell" and never as "not progressing", because a wrong
 * accusation here costs somebody their run.
 */
export function cpuSecondsOfTree(pid) {
  if (!existsSync('/proc')) return null;
  let total = 0;
  let found = false;
  const children = new Map();
  let entries;
  try {
    entries = readdirSync('/proc').filter((n) => /^\d+$/.test(n));
  } catch {
    return null;
  }
  const stats = new Map();
  for (const entry of entries) {
    let raw;
    try {
      raw = readFileSync(`/proc/${entry}/stat`, 'utf8');
    } catch {
      continue; // the process ended between listing and reading; nothing to account for
    }
    // The command field can itself contain spaces and brackets, so fields are counted from the
    // closing bracket rather than from the start of the line.
    const close = raw.lastIndexOf(')');
    if (close === -1) continue;
    const fields = raw.slice(close + 2).split(' ');
    const ppid = Number(fields[1]);
    const utime = Number(fields[11]);
    const stime = Number(fields[12]);
    if (!Number.isFinite(ppid) || !Number.isFinite(utime) || !Number.isFinite(stime)) continue;
    stats.set(Number(entry), { ppid, cpu: (utime + stime) / 100 });
    if (!children.has(ppid)) children.set(ppid, []);
    children.get(ppid).push(Number(entry));
  }
  const walk = (p) => {
    const self = stats.get(p);
    if (self) {
      total += self.cpu;
      found = true;
    }
    for (const child of children.get(p) || []) walk(child);
  };
  walk(pid);
  return found ? total : null;
}

/**
 * Whether the holder is doing anything, sampled over a window.
 *
 * A holder that is merely old is not a problem — a full suite legitimately runs for hours. A
 * holder burning no CPU at all is a different thing, and it is what wedges this machine: twice
 * observed sitting on the lock for eight and twelve hours at around two per cent of a core with a
 * hundred megabytes resident, while several other sessions queued behind it and the box idled.
 * Neither age nor the process still existing distinguishes the two, which is why this samples.
 */
export async function holderProgress(pid, { windowMs = ProbeWindowMs } = {}) {
  const before = cpuSecondsOfTree(pid);
  if (before === null) return { known: false };
  await new Promise((r) => setTimeout(r, windowMs));
  const after = cpuSecondsOfTree(pid);
  if (after === null) return { known: false };
  return { known: true, cpuSeconds: after - before, windowMs, total: after };
}

/**
 * The directory an older copy of this tool locks, read for the changeover and never written.
 * Overridable so the tests can stand a legacy lock up without touching the machine's real one.
 */
function legacyDir() {
  return process.env.SILEXGIS_GATE_LEGACY_DIR || join(tmpdir(), 'silexgis-gate-lock');
}

/**
 * A run started by an older copy of this tool, or null. A legacy holder whose process is gone is
 * cleared here, because nothing else will ever clear it.
 */
export function legacyBlocker() {
  const dir = legacyDir();
  if (!existsSync(dir)) return null;
  let owner = null;
  try {
    owner = JSON.parse(readFileSync(join(dir, 'owner.json'), 'utf8'));
  } catch {
    owner = null;
  }
  if (!owner || !pidAlive(owner.pid)) {
    rmSync(dir, { recursive: true, force: true });
    return null;
  }
  return {
    kind: 'legacy',
    pid: owner.pid,
    label: owner.label || 'unlabelled',
    since: owner.since,
    clear: () => rmSync(dir, { recursive: true, force: true }),
  };
}

/**
 * Whoever currently stands between a caller and the lock: the live holders of the two slots,
 * else a legacy holder, else nobody. An empty list means the lock can be taken.
 */
export function blockers(dir) {
  const found = [];
  for (const slot of [1, 2]) {
    const s = inspect(slotFile(dir, slot), { unreadableIsStale: slot === 2 });
    if (s.state !== 'live') continue;
    found.push({
      kind: 'persistent',
      slot,
      pid: s.owner.pid,
      label: s.owner.label || 'unlabelled',
      since: s.owner.since,
      shareable: s.owner.shareable === true,
      clear: () => clearHolder(dir, s.text),
    });
  }
  if (found.length > 0) return found;
  const legacy = legacyBlocker();
  return legacy ? [legacy] : [];
}

/**
 * Whether a run may share the machine with one other such run: a fast run (however its mode was
 * said) that is not --full, not the whole API suite by any door, and not asked to be --exclusive.
 * Anything else — precise, full, unknown — runs alone.
 */
export function isShareable({ command, testMode, full = false, exclusive = false }) {
  return testMode === 'fast' && !full && !exclusive && !isUnfilteredApiSuite(command);
}

/**
 * Try once to take the lock. Returns true when taken, false when genuinely held.
 *
 * An exclusive caller takes gate.lock only when both slots are empty. A shareable caller takes
 * gate.lock when it is free, and gate.lock.2 when gate.lock is held by a live shareable run and the
 * second slot is empty. A file whose recorded holder is no longer running is stale and is taken
 * over; a gate.lock with no readable owner is a holder mid-write and counts as held — unless it has
 * sat unreadable for longer than any write takes, in which case it is a corpse from an interrupted
 * write. All of it happens under the guard, so no other copy of this tool that knows of two slots
 * can change either slot between what is read here and what is created.
 */
export function tryAcquire(dir, label, { cwd = process.cwd(), shareable = false } = {}) {
  mkdirSync(dir, { recursive: true });
  if (legacyBlocker()) return false;
  const me = {
    pid: process.pid,
    start: processStartTime(process.pid),
    host: hostname(),
    label: label || '',
    since: new Date().toISOString(),
    cwd,
    shareable: !!shareable,
  };
  const record = JSON.stringify(me, null, 2);
  return withGuard(dir, () => {
    normalise(dir);
    const one = lockFile(dir);
    const two = secondSlotFile(dir);
    let s1 = inspect(one);
    if (s1.state === 'stale') {
      if (!takeOverStale(one, s1.text)) return false;
      s1 = { state: 'free' };
    }
    if (s1.state === 'free') {
      // After `normalise` the second slot is empty here, unless an older copy took gate.lock in
      // the instant a second run was moving into it; then nobody may start a third.
      if (inspect(two, { unreadableIsStale: true }).state !== 'free') return false;
      return createWhole(one, record);
    }
    if (s1.state !== 'live') return false;
    if (!shareable || s1.owner.shareable !== true || sameHolder(s1.owner, me)) return false;
    if (inspect(two, { unreadableIsStale: true }).state !== 'free') return false;
    return createWhole(two, record);
  });
}

/**
 * Removes a lock file judged stale — but only the very file that was judged. "Check, then
 * remove" lets two waiters that both saw the same corpse both remove it, the second one removing
 * the first one's fresh lock, and both then hold the lock: two whole suites at once, the thing
 * this lock exists to prevent. So the file is moved aside first, which only one process can do,
 * and read again; if what was moved is not what was judged, somebody took the lock over in
 * between, and it is put back. True when the stale file is gone and taking the lock may be tried.
 */
export function takeOverStale(file, judged) {
  const aside = `${file}.${process.pid}.stale`;
  try {
    renameDespiteReaders(file, aside);
  } catch (e) {
    if (e.code === 'ENOENT') return true; // somebody else removed it first: try to take it
    throw e;
  }
  let moved;
  try {
    moved = readFileSync(aside, 'utf8');
  } catch {
    moved = null;
  }
  if (moved !== judged) {
    try {
      linkSync(aside, file);
    } catch (back) {
      if (back.code !== 'EEXIST') throw back;
    }
    rmSync(aside, { force: true });
    return false;
  }
  rmSync(aside, { force: true });
  return true;
}

/**
 * Give up the lock — but only when it is ours to give up.
 *
 * Deleting it unconditionally looks harmless and is not. A caller that releases a lock it does
 * not hold destroys a running suite's claim, and the next waiter immediately starts a second
 * suite against the same machine: the exact collision this file exists to prevent. It also
 * cascades, because the dispossessed run releases again when it finishes and carries off the
 * new holder's claim in turn. Observed 2026-09-04, from a single hand-typed release.
 *
 * A holder that is gone, or a gate.lock with no readable owner, is not a claim anybody is relying
 * on, so both are still removed — otherwise a crashed run would wedge the machine. Whatever is
 * removed from gate.lock is handed over to a live second run rather than freed.
 * Returns false only when the caller held neither slot and somebody else live holds one.
 */
export function release(dir, { heldByPid = process.pid } = {}) {
  if (!existsSync(dir)) return true;
  return withGuard(dir, () => {
    const one = lockFile(dir);
    const two = secondSlotFile(dir);
    const s1 = inspect(one);
    const s2 = inspect(two, { unreadableIsStale: true });
    const mine = (s) => s.owner?.pid === heldByPid;
    if (s2.state !== 'free' && (mine(s2) || s2.state === 'stale')) removeIfUnchanged(two, s2.text);
    if (s1.state !== 'free' && (mine(s1) || s1.state !== 'live')) vacateFirst(dir, s1.text);
    const othersHold = [s1, s2].some((s) => s.state === 'live' && !mine(s));
    return !othersHold || mine(s1) || mine(s2);
  });
}

/** Joins the queue: a ticket whose name sorts by arrival, holding the waiter's pid. */
function takeTicket(dir, label, shareable) {
  const q = queueDir(dir);
  mkdirSync(q, { recursive: true });
  const name = `${String(Date.now()).padStart(15, '0')}-${String(process.pid).padStart(8, '0')}.json`;
  const file = join(q, name);
  writeFileSync(
    file,
    JSON.stringify({ pid: process.pid, label: label || '', since: new Date().toISOString(), shareable: !!shareable }),
  );
  return file;
}

/** Live tickets, oldest first. A ticket whose process is gone is pruned on the way past. */
export function liveTickets(dir) {
  const q = queueDir(dir);
  if (!existsSync(q)) return [];
  const live = [];
  for (const name of readdirSync(q).filter((f) => f.endsWith('.json')).sort()) {
    const file = join(q, name);
    let ticket;
    try {
      ticket = JSON.parse(readFileSync(file, 'utf8'));
    } catch {
      continue; // being written by its owner right now
    }
    if (pidAlive(ticket.pid)) live.push({ ...ticket, file });
    else rmSync(file, { force: true });
  }
  return live;
}

function describeBlocker(b) {
  const where = b.kind === 'legacy'
    ? ' [under the temporary directory, by an older copy of this tool]'
    : b.slot === 2 ? ' [second slot]' : '';
  return `pid ${b.pid} (${b.label}) since ${b.since}${where}`;
}

/**
 * Wait for the lock, in turn. Returns once it is held.
 *
 * Only the oldest live ticket may try, shareable or not. That is the whole of the fairness rule,
 * and it is what keeps an exclusive run from starving: while it waits at the head for both slots
 * to empty, the shareable runs queued behind it do not get to try for the second slot.
 *
 * Two things decide whether waiting is worth anything, and both are said out loud once a minute
 * rather than repeating one line for hours: the holders' CPU, and the caller's place in the
 * queue. A holder — in either slot — that burns nothing for `WedgedAfterMs` is taken over here, on
 * the spot — the machine has sat idle behind one for twelve hours while four sessions waited
 * politely.
 */
async function acquireWaiting(dir, label, { cwd = process.cwd(), shareable = false } = {}) {
  const ticket = takeTicket(dir, label, shareable);
  const dropTicket = () => rmSync(ticket, { force: true });
  process.on('exit', dropTicket);
  let lastReport = 0;
  /** When each holder was first seen burning no CPU, by pid. */
  const idleSince = new Map();
  try {
    for (;;) {
      const queue = liveTickets(dir);
      const myTurn = queue.length === 0 || queue[0].pid === process.pid;
      if (myTurn && tryAcquire(dir, label, { cwd, shareable })) return;

      const held = blockers(dir);
      const now = Date.now();
      const how = new Map();
      let cleared = false;
      if (held.length > 0 && myTurn) {
        const progress = await Promise.all(held.map((b) => holderProgress(b.pid)));
        for (const [i, b] of held.entries()) {
          const p = progress[i];
          if (!p.known) continue;
          if (p.cpuSeconds >= 0.05) {
            idleSince.delete(b.pid);
            how.set(b.pid, ` — holder is working (${p.cpuSeconds.toFixed(1)}s CPU in ${p.windowMs / 1000}s)`);
            continue;
          }
          if (!idleSince.has(b.pid)) idleSince.set(b.pid, now);
          const idleFor = Date.now() - idleSince.get(b.pid);
          how.set(
            b.pid,
            ` — holder is burning no CPU (${Math.round(idleFor / 1000)}s so far; taken over at ${Math.round(WedgedAfterMs / 1000)}s)`,
          );
          if (idleFor >= WedgedAfterMs) {
            console.error(
              `gate-lock: holder ${describeBlocker(b)} has burned no CPU for ${Math.round(idleFor / 60000)} min`
                + ' — WEDGED; taking the lock over and leaving its process alone',
            );
            b.clear();
            idleSince.delete(b.pid);
            cleared = true;
          }
        }
        for (const pid of [...idleSince.keys()]) {
          if (!held.some((b) => b.pid === pid)) idleSince.delete(pid);
        }
      }
      if (cleared) continue;

      if (now - lastReport > 60_000) {
        const position = queue.findIndex((t) => t.pid === process.pid);
        const place = position > 0 ? `; ${position} ahead in the queue` : '';
        console.error(
          held.length > 0
            ? `waiting for the gate lock, held by ${held.map((b) => `${describeBlocker(b)}${how.get(b.pid) ?? ''}`).join('; and by ')}${place}`
            : `waiting for the gate lock${place}`,
        );
        lastReport = now;
      }
      await new Promise((r) => setTimeout(r, PollMs));
    }
  } finally {
    dropTicket();
    process.off('exit', dropTicket);
  }
}

/**
 * Keeps gate.lock naming a live run while this one runs in the second slot.
 *
 * A first-slot run that dies without releasing — killed outright — cannot hand gate.lock over, and
 * an older copy of this tool would read the dead record as stale and start an exclusive run beside
 * this one. So a second-slot run looks every `SlotCheckMs` and, when gate.lock is free or stale,
 * moves itself into it. Any look that finds nothing wrong costs two small reads.
 */
function keepFirstSlotNamed(dir) {
  try {
    if (readSlot(dir, 2)?.pid !== process.pid) return;
    if (inspect(lockFile(dir)).state === 'live') return;
    normalise(dir);
  } catch (e) {
    console.error(`gate-lock: could not check the first slot: ${e.message}`);
  }
}

/**
 * The sharded runner in a command, if that is what the command runs: the script and what follows it.
 *
 * scripts/gate-sharded.mjs is the same suite by another door — several `dotnet test` processes
 * with a share of the classes each — so what holds for the suite has to hold for it.
 */
function shardedRunnerIn(command) {
  const at = command.findIndex((a) => /(^|\/)gate-sharded\.mjs$/.test(a.replaceAll('\\', '/')));
  return at === -1 ? null : { script: command[at], rest: command.slice(at + 1) };
}

/**
 * Whether a command is the whole API integration suite: `dotnet test` naming the Api.Tests
 * project or its directory, with nothing narrowing it — or the sharded runner asked for every
 * shard of every class. Purely lexical, on purpose — the point is to refuse before anything runs.
 */
export function isUnfilteredApiSuite(command) {
  if (command.length < 2) return false;
  const sharded = shardedRunnerIn(command);
  // Asked for the classes a change selects, the runner refuses the whole suite itself.
  if (sharded) return !['--only', '--classes', '--affected'].some((part) => sharded.rest.includes(part));
  const tool = basename(command[0].replaceAll('\\', '/')).replace(/\.exe$/i, '');
  if (tool !== 'dotnet' || command[1] !== 'test') return false;
  const namesSuite = command.some((a) => /Api\.Tests(\.csproj)?$/.test(a.replaceAll('\\', '/').replace(/\/+$/, '')));
  if (!namesSuite) return false;
  // A filter with nothing in it narrows nothing: it is what a change that selects every class
  // leaves in a command built from the printed filter.
  const narrowed = command.some((a, i) => (a === '--filter' && Boolean(command[i + 1]?.trim()))
    || (a.startsWith('--filter=') && a.slice('--filter='.length).trim() !== '')
    || a === '--list-tests' || a === '-t');
  return !narrowed;
}

/**
 * The test mode a wrapped run is in: what `run --mode` asked for, what the sharded runner's own
 * `--mode` names, what SILEXGIS_TEST_MODE says — whichever of them says anything — else precise.
 *
 * Written down because nothing else in a result distinguishes the two. A fast run lets the tests
 * of a class share one running application and so proves less than a precise one; a green
 * verdict that does not say which it was would be read as the stronger of the two.
 *
 * Throws when two of the three disagree, or one names a mode there is not: a run labelled one way
 * and executed the other is the one mistake here that nothing downstream could notice.
 */
export function testModeOf(command, environment = process.env, asked = undefined) {
  // Only the sharded runner's own option is read out of a command; `--mode` means something
  // else to plenty of other tools.
  const rest = shardedRunnerIn(command)?.rest ?? [];
  const at = rest.indexOf('--mode');
  const named = at !== -1
    ? rest[at + 1]
    : rest.find((a) => a.startsWith('--mode='))?.slice('--mode='.length);
  const said = [
    ['--mode', asked],
    ["the command's own --mode", named],
    ['SILEXGIS_TEST_MODE', environment.SILEXGIS_TEST_MODE],
  ]
    .map(([where, value]) => [where, (value ?? '').trim().toLowerCase()])
    .filter(([, value]) => value !== '');
  for (const [where, value] of said) {
    if (value !== 'fast' && value !== 'precise') {
      throw new Error(`${where} is fast or precise, not "${value}"`);
    }
  }
  if (new Set(said.map(([, value]) => value)).size > 1) {
    throw new Error(
      `the test mode is said two ways — ${said.map(([where, value]) => `${where} says ${value}`).join(', ')} — say one`);
  }
  return said[0]?.[1] ?? 'precise';
}

/**
 * A run's verdict as its mode allows it to be read.
 *
 * A fast run that passed is `green-fast`, not `green`: every test passed while the tests of a
 * class took turns on one application, which is less than each passing with an application of
 * its own. The different word is the protection — a reader that knows only `green` does not
 * take it for one, where a second field beside `green` would have to be remembered.
 */
export function inMode(counts, mode) {
  if (mode !== 'fast') return counts;
  if (counts.verdict === 'green') {
    return {
      ...counts,
      verdict: 'green-fast',
      verdictReason:
        'every test passed while the tests of a class took turns on one running application; '
          + 'only a precise run says each passes with an application of its own',
    };
  }
  if (counts.verdict === 'red') {
    return {
      ...counts,
      verdictReason:
        `${counts.verdictReason}, in fast mode — a failure the same tests do not show in precise mode `
          + 'is one test leaving something in the application for the next',
    };
  }
  return counts;
}

/**
 * A verdict that also answers to the command's exit code.
 *
 * The summary lines alone can read green for a run that failed: the sharded runner prints the
 * summaries of the shards that finished and exits non-zero for one that died without printing any
 * (an out-of-memory kill at the suite's peak), for a shard that exited non-zero, or for a run that
 * did not execute in the mode it was asked for. Each of those is a run whose passing lines describe
 * only part of what was asked, so a non-zero exit is red whatever the lines said. The counts stay
 * the runner's own; only the verdict and its reason change. A zero exit changes nothing — a zero
 * exit with failing counts is already red, and one with no summary is already inconclusive.
 */
export function withExit(counts, exitCode) {
  if (exitCode === 0) return counts;
  if (counts.verdict === 'red') return counts;
  const said = counts.verdict === 'inconclusive'
    ? counts.verdictReason
    : 'the summary lines it printed show no failure';
  return {
    ...counts,
    verdict: 'red',
    verdictReason: `the command exited ${exitCode}; ${said}`,
  };
}

/**
 * The assemblies a run is about to test, fingerprinted so nobody can swap them out from under it.
 *
 * Two full runs were destroyed this way before this existed, and neither reported anything wrong:
 * a run takes the lock, starts executing, and hours later another worktree's build rewrites the
 * very `.dll` files being executed. The run continues and produces a verdict that describes a
 * mixture of two builds — a red that proves no defect and a green that proves no absence. The tell
 * was only ever visible afterwards, by comparing the test *total* against neighbouring runs.
 *
 * So the fingerprint is taken at acquire time and re-checked while the run is in flight. What
 * matters is that it fails LOUDLY and EARLY: the failure mode this replaces was silent for
 * fifteen and twenty-four hours respectively, while every health probe reported a healthy,
 * hard-working suite.
 */
export function outputDirsFor(command, cwd) {
  // `dotnet test <project file>` and `dotnet test <project directory>` are the two shapes every
  // caller uses; the assemblies live under that project's bin/. The directory shape used to fall
  // through to the working directory, which has no bin/ of its own, so a run started that way had
  // no guard at all. Anything else still falls back to the working directory, which over-collects
  // rather than under-collects — a false alarm costs a re-run, a miss costs a day.
  for (const a of command) {
    if (/\.(csproj|slnx|sln)$/i.test(a)) {
      const bin = join(dirname(resolve(cwd, a)), 'bin');
      if (existsSync(bin)) return [bin];
    }
  }
  for (const a of command.slice(2)) {
    const p = resolve(cwd, a);
    try {
      if (statSync(p).isDirectory() && readdirSync(p).some((f) => f.endsWith('.csproj'))) {
        const bin = join(p, 'bin');
        if (existsSync(bin)) return [bin];
      }
    } catch {
      /* not a path at all: a flag or a filter */
    }
  }
  // The sharded runner tests the project beside itself unless told another, and that default is
  // named nowhere on its command line.
  const sharded = shardedRunnerIn(command);
  if (sharded) {
    const beside = join(
      dirname(resolve(cwd, sharded.script)), '..', 'server', 'tests', 'SilexGis.Api.Tests', 'bin');
    if (existsSync(beside)) return [beside];
  }
  const bin = join(cwd, 'bin');
  return existsSync(bin) ? [bin] : [];
}

function fingerprint(dirs) {
  const seen = [];
  const walk = (d) => {
    let entries;
    try {
      entries = readdirSync(d, { withFileTypes: true });
    } catch {
      return;
    }
    for (const e of entries) {
      const full = join(d, e.name);
      if (e.isDirectory()) walk(full);
      else if (e.name.endsWith('.dll')) {
        try {
          const st = statSync(full);
          seen.push({ file: full, mtimeMs: st.mtimeMs, size: st.size });
        } catch {
          /* vanished between readdir and stat: treated as a change on the next pass */
        }
      }
    }
  };
  for (const d of dirs) walk(d);
  seen.sort((a, b) => (a.file < b.file ? -1 : 1));
  return seen;
}

/** The first assembly that differs, described so the message can name it and both times. */
function firstChange(before, after) {
  const now = new Map(after.map((f) => [f.file, f]));
  for (const was of before) {
    const is = now.get(was.file);
    if (!is) return { file: was.file, was, is: null };
    if (is.mtimeMs !== was.mtimeMs || is.size !== was.size) return { file: was.file, was, is };
  }
  return null;
}

function reportSwap(change, startedAt) {
  const when = (ms) => new Date(ms).toISOString();
  console.error('');
  console.error('!! GATE RUN VOID — the assemblies changed while this run was executing them.');
  console.error(`!!   file:            ${change.file}`);
  console.error(`!!   run started:     ${startedAt.toISOString()}`);
  console.error(`!!   assembly was:    ${when(change.was.mtimeMs)} (${change.was.size} bytes)`);
  console.error(
    change.is
      ? `!!   assembly now:    ${when(change.is.mtimeMs)} (${change.is.size} bytes)`
      : '!!   assembly now:    deleted',
  );
  console.error('!! Whatever this run reports describes a mixture of builds and proves nothing in');
  console.error('!! either direction. Re-run it from a tree nobody else builds in.');
  console.error('');
}

async function main() {
  const args = process.argv.slice(2);
  const cmd = args.shift();
  const take = (flag) => {
    const i = args.indexOf(flag);
    if (i === -1) return undefined;
    const v = args[i + 1];
    args.splice(i, 2);
    return v;
  };
  const has = (flag) => {
    const i = args.indexOf(flag);
    if (i === -1) return false;
    args.splice(i, 1);
    return true;
  };

  const dir = lockDir();

  if (cmd === 'status') {
    const probe = has('--probe');
    const owners = [1, 2].map((slot) => ({ slot, owner: readSlot(dir, slot) })).filter((o) => o.owner);
    const legacy = legacyBlocker();
    if (owners.length === 0 && !legacy) {
      console.log(`free (${lockFile(dir)})`);
    }
    for (const { slot, owner } of owners) {
      const gone = !holderAlive(owner);
      let note = gone ? '  [STALE — holder is gone]' : '';
      if (!gone && probe) {
        const p = await holderProgress(owner.pid);
        if (p.known) {
          note = p.cpuSeconds < 0.05
            ? `  [WEDGED? — no CPU in ${p.windowMs / 1000}s; ${p.total.toFixed(0)}s used in total]`
            : `  [working — ${p.cpuSeconds.toFixed(1)}s CPU in ${p.windowMs / 1000}s]`;
        }
      }
      const kind = owner.shareable === true ? 'shareable' : 'exclusive';
      console.log(
        `${slot === 1 ? 'held' : 'also held, in the second slot,'} by pid ${owner.pid} (${owner.label || 'unlabelled'})`
          + ` on ${owner.host} since ${owner.since}${owner.cwd ? ` in ${owner.cwd}` : ''} [${kind}]${note}`,
      );
    }
    if (owners.length === 1 && owners[0].slot === 1 && owners[0].owner.shareable === true) {
      console.log(`  the second slot (${secondSlotFile(dir)}) is free for one more targeted fast run`);
    }
    if (legacy) {
      console.log(`held ${describeBlocker(legacy)}`);
    }
    const queue = liveTickets(dir);
    for (const [i, t] of queue.entries()) {
      const kind = t.shareable === true ? 'shareable' : 'exclusive';
      console.log(`  waiting ${i + 1}: pid ${t.pid} (${t.label || 'unlabelled'}) since ${t.since} [${kind}]`);
    }
    return;
  }

  if (cmd === 'acquire') {
    const label = take('--label');
    if (has('--no-wait')) {
      if (!tryAcquire(dir, label)) {
        const held = blockers(dir);
        console.error(held.length > 0 ? `held by ${held.map(describeBlocker).join('; and by ')}` : 'held');
        process.exit(3);
      }
    } else {
      await acquireWaiting(dir, label);
    }
    console.log('acquired');
    return;
  }

  if (cmd === 'steal') {
    const pid = Number(take('--pid'));
    const held = [1, 2]
      .map((slot) => ({ slot, text: textOf(slotFile(dir, slot)) }))
      .map((h) => ({ ...h, owner: parsed(h.text) }))
      .filter((h) => h.owner);
    if (held.length === 0) {
      console.log('free');
      return;
    }
    const o = held.find((h) => h.owner.pid === pid);
    if (!Number.isFinite(pid) || !o) {
      console.error(
        `refusing: name the holder you checked. The lock is held by `
          + held.map((h) => `pid ${h.owner.pid} (${h.owner.label || 'unlabelled'}) since ${h.owner.since}`
            + (h.slot === 2 ? ' in the second slot' : '')).join(', and by ')
          + '.',
      );
      process.exit(3);
    }
    const p = await holderProgress(o.owner.pid, { windowMs: Math.max(ProbeWindowMs, 10_000) });
    if (p.known && p.cpuSeconds >= 0.05 && !has('--force')) {
      console.error(
        `refusing: pid ${o.owner.pid} is working (${p.cpuSeconds.toFixed(1)}s CPU in`
          + ` ${p.windowMs / 1000}s). Use --force only if you mean to discard its run.`,
      );
      process.exit(3);
    }
    clearHolder(dir, o.text);
    console.log(
      `stolen from pid ${o.owner.pid} (${o.owner.label || 'unlabelled'}); its process is left alone`,
    );
    return;
  }

  if (cmd === 'release') {
    if (release(dir)) {
      console.log('released');
      return;
    }
    console.error(
      `refusing: the lock is held by ${blockers(dir).map(describeBlocker).join('; and by ')}, `
        + 'which is still running. Wait for it, or stop that run deliberately.',
    );
    process.exit(3);
  }

  if (cmd === 'run') {
    // Before anything else is taken out: the wrapped command may carry a --mode of its own, and
    // this one is only ever what stands in front of the separator.
    const before = args.indexOf('--');
    const modeAt = args.slice(0, before === -1 ? args.length : before).indexOf('--mode');
    let askedMode;
    if (modeAt !== -1) {
      askedMode = args[modeAt + 1];
      if (askedMode === undefined || askedMode === '--') {
        console.error('gate-lock: --mode is fast or precise');
        process.exit(1);
      }
      args.splice(modeAt, 2);
    }
    const head = args.indexOf('--');
    const exclusiveAt = args.slice(0, head === -1 ? args.length : head).indexOf('--exclusive');
    if (exclusiveAt !== -1) args.splice(exclusiveAt, 1);
    const label = take('--label');
    const resultFile = take('--result');
    const full = has('--full');
    const sep = args.indexOf('--');
    if (sep === -1 || sep === args.length - 1) {
      console.error('run needs a command after --');
      process.exit(1);
    }
    const command = args.slice(sep + 1);

    let testMode;
    try {
      testMode = testModeOf(command, process.env, askedMode);
    } catch (error) {
      console.error(`gate-lock: ${error.message}`);
      process.exit(1);
    }

    if (isUnfilteredApiSuite(command) && !full) {
      console.error(
        'gate-lock: refusing to start the whole API integration suite without --full.\n'
          + '  This command names the Api.Tests project and carries no --filter, so it is the full\n'
          + '  suite — hours of the machine-wide lock. If that is what you mean, say so:\n'
          + '    gate-lock.mjs run --full ... -- ' + command.join(' ') + '\n'
          + '  For a targeted tier, add the --filter that scripts/gate-affected.mjs printed.',
      );
      process.exit(3);
    }

    const shareable = isShareable({ command, testMode, full, exclusive: exclusiveAt !== -1 });
    await acquireWaiting(dir, label, { shareable });
    const startedAt = new Date();
    // Only a shareable run can ever be in the second slot, so only one looks after the first.
    const slotWatch = shareable ? setInterval(() => keepFirstSlotNamed(dir), SlotCheckMs) : null;
    if (shareable) {
      console.error(
        `gate-lock: a targeted fast run — it may run beside one other such run (holding the ${
          readSlot(dir, 2)?.pid === process.pid ? 'second slot' : 'first slot'})`,
      );
    }

    // Fingerprint after the lock, before the first test: anything built while we queued is fine,
    // anything built after this line is somebody overwriting the run in progress.
    const watchedDirs = outputDirsFor(command, process.cwd());
    const baseline = fingerprint(watchedDirs);
    let swap = null;

    // The child's output is teed rather than inherited, so this can read the runner's own summary
    // line on the way past. Nothing about what the caller sees changes.
    if (testMode === 'fast') {
      console.error(
        'gate-lock: test mode fast — the tests of a class take turns on one application; '
          + 'a pass will be recorded as green-fast, not green',
      );
    }
    const child = spawn(command[0], command.slice(1), {
      stdio: ['inherit', 'pipe', 'pipe'],
      env: { ...process.env, SILEXGIS_TEST_MODE: testMode },
    });
    let tail = '';
    const watch = (stream, out) =>
      stream?.on('data', (chunk) => {
        out.write(chunk);
        // Only the tail is kept: a full API suite prints tens of megabytes and the summary is at
        // the end, so buffering all of it would cost memory for nothing.
        tail = (tail + chunk.toString()).slice(-OutputTailBytes);
      });
    watch(child.stdout, process.stdout);
    watch(child.stderr, process.stderr);

    const forward = (sig) => child.kill(sig);
    process.on('SIGINT', forward);
    process.on('SIGTERM', forward);

    // Checked while the run is in flight rather than only at the end, because the point is to stop
    // burning the machine's long pole on an answer that cannot be used.
    const sentry =
      baseline.length > 0
        ? setInterval(() => {
            const change = firstChange(baseline, fingerprint(watchedDirs));
            if (!change) return;
            swap = change;
            reportSwap(change, startedAt);
            clearInterval(sentry);
            child.kill('SIGTERM');
          }, AssemblyCheckMs)
        : null;

    const exitCode = await new Promise((resolve) => {
      child.on('close', (code, signal) => resolve(code ?? (signal ? 128 : 1)));
      child.on('error', (e) => {
        console.error(e.message);
        resolve(127);
      });
    });

    if (sentry) clearInterval(sentry);
    if (slotWatch) clearInterval(slotWatch);
    const endedAt = new Date();
    // A swap in the last few seconds would otherwise slip past the interval and be reported green.
    if (!swap && baseline.length > 0) {
      const change = firstChange(baseline, fingerprint(watchedDirs));
      if (change) {
        swap = change;
        reportSwap(change, startedAt);
      }
    }
    if (resultFile) {
      const counts = withExit(inMode(summarise(tail), testMode), exitCode);
      writeFileSync(
        resultFile,
        JSON.stringify(
          {
            label: label || '',
            command: command.join(' '),
            cwd: process.cwd(),
            full,
            testMode,
            shareable,
            lock: lockFile(dir),
            exitCode,
            ...counts,
            startedAt: startedAt.toISOString(),
            endedAt: endedAt.toISOString(),
            durationSeconds: Math.round((endedAt - startedAt) / 1000),
            host: hostname(),
            // Present and true only when the assemblies changed under the run. A reader who sees
            // this must discard every other field: they describe a mixture of builds.
            ...(swap
              ? {
                  verdict: 'void',
                  verdictReason: `assemblies changed under the run (${swap.file})`,
                  assemblySwap: swap,
                }
              : {}),
          },
          null,
          2,
        ),
      );
    }
    release(dir);
    // A void run must not exit 0: a caller that only checks the status code would otherwise read a
    // mixture of builds as a pass.
    process.exit(swap ? 75 : exitCode);
  }

  console.error('usage: gate-lock.mjs status [--probe] | acquire [--no-wait] [--label X] | release | steal --pid N [--force] | run [--label X] [--result F] [--full] [--mode fast|precise] [--exclusive] -- cmd...');
  process.exit(1);
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? '').href) {
  main().catch((e) => {
    console.error(e.message);
    process.exit(1);
  });
}
