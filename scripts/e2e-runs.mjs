// SPDX-License-Identifier: AGPL-3.0-or-later
//
// Which browser runs are alive on this machine, and which database containers are only what a dead
// one left behind.
//
// A run names its database container after its database port, so a run that finds a container of
// that name has to know whose it is. It used to take it for debris whenever the API and the
// development server's ports were free — and they are free for minutes while a living run seeds and
// builds, or for good when that run was given other API ports. Its database was removed under it.
//
// So the container says who owns it: labels with the process id of the runner, when that process
// started, the machine it runs on and the three ports it has taken. Only a container whose runner
// is gone is debris. And because every run asks the same Docker daemon, the daemon settles two runs
// that start in the same moment: a container name is given once, debris is removed by its id and
// never by its name (the name may by then be the other run's), and of two runs that share only an
// API or development port the one whose container is younger gives way.
import { spawnSync } from 'node:child_process';
import { hostname } from 'node:os';
import process from 'node:process';

import { processStartTime } from './e2e-env.mjs';
import { PORT_ROLES } from './e2e-ports.mjs';

const PREFIX = 'org.silexgis.e2e.';
const RUNNER = `${PREFIX}runner`;

/** Who this process is, as its container records it and as another run reads it back. */
export function thisRun(ports, checkout) {
  return {
    pid: process.pid,
    start: processStartTime(process.pid) ?? '',
    // With the platform: a Windows shell and a Linux one on the same machine share its name and
    // its Docker daemon, and count their processes separately.
    host: `${hostname()}/${process.platform}`,
    checkout,
    ports: Object.fromEntries(PORT_ROLES.map((role) => [role.key, String(ports[role.key])])),
  };
}

/** The `docker run` arguments that write a run on its container. */
export function labelArgs(run) {
  const labels = {
    [RUNNER]: run.pid,
    [`${PREFIX}runner-start`]: run.start,
    [`${PREFIX}host`]: run.host,
    [`${PREFIX}checkout`]: run.checkout,
    ...Object.fromEntries(PORT_ROLES.map((role) => [`${PREFIX}port.${role.key}`, run.ports[role.key]])),
  };
  return Object.entries(labels).flatMap(([key, value]) => ['--label', `${key}=${value}`]);
}

/** One element of `docker inspect`'s answer, as far as this file needs it. `run` is null without labels. */
export function readContainer(inspected) {
  const labels = inspected.Config?.Labels ?? {};
  return {
    id: inspected.Id,
    name: String(inspected.Name ?? '').replace(/^\//, ''),
    created: String(inspected.Created ?? ''),
    ended: ['exited', 'dead'].includes(inspected.State?.Status),
    run: labels[RUNNER] === undefined ? null : {
      pid: Number(labels[RUNNER]),
      start: labels[`${PREFIX}runner-start`] ?? '',
      host: labels[`${PREFIX}host`] ?? '',
      checkout: labels[`${PREFIX}checkout`] ?? '',
      ports: Object.fromEntries(PORT_ROLES.map((role) => [role.key, labels[`${PREFIX}port.${role.key}`] ?? ''])),
    },
  };
}

function pidAlive(pid) {
  if (!Number.isInteger(pid) || pid <= 0) return false;
  try {
    process.kill(pid, 0);
    return true;
  } catch (error) {
    // The process exists and belongs to somebody else.
    return error.code === 'EPERM';
  }
}

/**
 * Whether the process with this pid is still the one that started at `start`. Null where that cannot
 * be told: the pid is taken, but no start time was recorded or none can be read (Windows).
 */
export function sameProcess(pid, start, { alive = pidAlive, startTimeOf = processStartTime } = {}) {
  if (!alive(pid)) return false;
  const now = start ? startTimeOf(pid) : null;
  return now === null ? null : now === start;
}

/**
 * Whether a container may belong to a run that is still going. A container without labels was made by
 * an older copy of the runner, and one from another host names a process that cannot be looked up
 * here; neither can be judged by its runner, and nor can a pid without a start time. Those count as
 * alive for as long as the container itself runs — after a reboot, or once it stopped, it is debris.
 */
export function mayBeAlive(container, host = `${hostname()}/${process.platform}`, probes = {}) {
  const { run } = container;
  if (run === null || run.host !== host) return !container.ended;
  return sameProcess(run.pid, run.start, probes) ?? !container.ended;
}

/** Orders two containers by when the daemon made them; the id settles a tie. */
function isOlder(a, b) {
  // The daemon drops trailing zeros of the fraction, so the text alone does not sort.
  const key = ({ created, id }) => {
    const [whole, fraction = ''] = created.replace(/Z$/, '').split('.');
    return `${whole}.${fraction.padEnd(9, '0')} ${id}`;
  };
  return key(a) < key(b);
}

function defaultDocker(argv) {
  const result = spawnSync('docker', argv, { encoding: 'utf8', maxBuffer: 32 * 1024 * 1024 });
  if (result.error) throw new Error(`docker could not be started: ${result.error.message}`);
  return { status: result.status ?? 1, stdout: result.stdout ?? '', stderr: result.stderr ?? '' };
}

/** Every container that a run has labelled, and whatever holds `name`, labelled or not. */
export function listRuns(name, docker = defaultDocker) {
  const ids = new Set();
  for (const filter of [`label=${RUNNER}`, `name=^/?${name}$`]) {
    const listed = docker(['ps', '-a', '-q', '--no-trunc', '--filter', filter]);
    if (listed.status !== 0) throw new Error(`docker did not list its containers: ${listed.stderr.trim()}`);
    for (const id of listed.stdout.split(/\s+/).filter(Boolean)) ids.add(id);
  }
  if (ids.size === 0) return [];
  // Non-zero when one of them has gone since; the answer still holds the others.
  const inspected = docker(['inspect', '--type', 'container', ...ids]);
  return JSON.parse(inspected.stdout.trim() || '[]').map(readContainer);
}

function refusalFor(container, name, ports) {
  const { run } = container;
  const shared = PORT_ROLES.filter((role) => (run === null
    ? role.key === 'db'
    : run.ports[role.key] === String(ports[role.key])));
  const taken = shared.length > 0 ? shared : PORT_ROLES.filter((role) => role.key === 'db');
  const who = run === null
    ? `the running container ${container.name}, which does not say what started it,`
    : `another browser run (process ${run.pid}${run.checkout ? `, from ${run.checkout}` : ''})`;
  const what = taken.map((role) => `port ${ports[role.key]} (the ${role.label})`).join(' and ');
  const remedy = taken.map((role) => role.variable).join(' and ');
  const cannotTell = run === null || !run.start
    ? ` If no run is using it, remove it with: docker rm -f -v ${container.name}.`
    : '';
  return {
    code: 'E2E_RUN_IN_PROGRESS',
    message: `E2E_RUN_IN_PROGRESS: ${who} has taken ${what}. `
      + `Set ${remedy} to ${taken.length > 1 ? 'free ports' : 'a free port'}, or wait for it to end.${cannotTell}`,
  };
}

/** The first of `others` that shares a port or the container name with this run, and may be alive. */
function inTheWay(others, name, ports, alive) {
  return others.find((other) => (other.name === name
    || (other.run !== null && PORT_ROLES.some((role) => other.run.ports[role.key] === String(ports[role.key]))))
    && alive(other));
}

/**
 * Asks before anything is started: the refusal when a living run holds one of this run's ports, or
 * null — after which whatever a dead run left under this run's container name is gone.
 */
export function clearTheWay(name, ports, { docker = defaultDocker, alive = mayBeAlive } = {}) {
  const others = listRuns(name, docker);
  const blocking = inTheWay(others, name, ports, alive);
  if (blocking) return refusalFor(blocking, name, ports);
  for (const debris of others.filter((other) => other.name === name)) {
    // `-v` because the PostGIS image keeps its cluster in an anonymous volume, which a plain `rm`
    // leaves behind: about 130 MB a run, and 250 GB of them had piled up before this was noticed.
    docker(['rm', '-f', '-v', debris.id]);
  }
  return null;
}

/** Stands still for `milliseconds`; everything here is called one step after another. */
function sleep(milliseconds) {
  Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, milliseconds);
}

/**
 * Starts the run's database container and settles it with any run that started in the same moment.
 * `start` is given the label arguments, runs `docker run -d` and answers its exit status. Returns
 * `{ id }`, or `{ refusal }` when another run was first, or `{}` when the container did not start
 * for a reason that is no other run's; in the last two nothing of this run's is left.
 */
export function claim(name, run, start, { docker = defaultDocker, alive = mayBeAlive, pause = sleep } = {}) {
  const status = start(labelArgs(run));
  let all = listRuns(name, docker);
  // Docker takes the name for a container a moment before it lists the container. The run that lost
  // the name by that moment would find nobody to blame and report a database that did not start, so
  // it looks again for a few seconds.
  for (let tries = 0; status !== 0 && tries < 20 && !all.some((other) => other.name === name); tries += 1) {
    pause(250);
    all = listRuns(name, docker);
  }
  const isMine = (other) => other.run !== null
    && other.run.pid === run.pid && other.run.start === run.start && other.run.host === run.host;
  const mine = all.find((other) => other.name === name && isMine(other));
  const others = all.filter((other) => other !== mine);
  const giveUp = (outcome) => {
    if (mine) docker(['rm', '-f', '-v', mine.id]);
    return outcome;
  };
  if (status !== 0 || !mine) {
    const first = inTheWay(others, name, run.ports, alive);
    return giveUp(first ? { refusal: refusalFor(first, name, run.ports) } : {});
  }
  // The other run looks at the same two containers, so exactly one of the two gives way.
  const older = inTheWay(others.filter((other) => isOlder(other, mine)), name, run.ports, alive);
  return older ? giveUp({ refusal: refusalFor(older, name, run.ports) }) : { id: mine.id };
}
