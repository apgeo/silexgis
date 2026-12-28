// SPDX-License-Identifier: AGPL-3.0-or-later
import assert from 'node:assert/strict';
import { test } from 'node:test';

import { claim, clearTheWay, labelArgs, mayBeAlive, sameProcess } from './e2e-runs.mjs';

const NAME = 'silexgis-e2e-db-5447';
const PORTS = { db: '5447', api: '5081', dev: '5174' };

/** A run as its container records it; each has a process of its own. */
const runOf = (pid, ports = PORTS) => ({ pid, start: `start-${pid}`, host: 'here', checkout: `/checkout/${pid}`, ports });

/** A Docker daemon in memory: names are given once, and a container is removed by id or by name. */
function daemon() {
  const containers = [];
  let clock = 0;
  const answer = (stdout = '', status = 0) => ({ status, stdout, stderr: '' });
  const docker = (argv) => {
    if (argv[0] === 'ps') {
      const filter = argv[argv.indexOf('--filter') + 1];
      const wanted = filter.startsWith('label=')
        ? (c) => filter.slice(6) in c.Config.Labels
        : (c) => new RegExp(filter.slice(5)).test(c.Name);
      return answer(containers.filter(wanted).map((c) => c.Id).join('\n'));
    }
    if (argv[0] === 'inspect') return answer(JSON.stringify(containers.filter((c) => argv.includes(c.Id))));
    if (argv[0] === 'rm') {
      const at = containers.findIndex((c) => argv.includes(c.Id) || argv.includes(c.Name.slice(1)));
      if (at !== -1) containers.splice(at, 1);
      return answer('', at === -1 ? 1 : 0);
    }
    throw new Error(`not a command this daemon knows: ${argv.join(' ')}`);
  };
  const create = (name, labels = [], state = 'running') => {
    if (containers.some((c) => c.Name === `/${name}`)) return 125;
    clock += 1;
    containers.push({
      Id: `id-${clock}`,
      Name: `/${name}`,
      Created: `2026-01-01T00:00:00.${clock}Z`,
      State: { Status: state },
      Config: { Labels: Object.fromEntries(labels.filter((l) => l !== '--label').map((l) => [l.slice(0, l.indexOf('=')), l.slice(l.indexOf('=') + 1)])) },
    });
    return 0;
  };
  return { docker, create, ids: () => containers.map((c) => c.Id) };
}

/** Judges by process number alone: the ones listed are alive. */
const living = (...pids) => (container) => (container.run === null ? !container.ended : pids.includes(container.run.pid));

test('a living run keeps its database, and the refusal names the variable to change', () => {
  const d = daemon();
  d.create(NAME, labelArgs(runOf(1, { ...PORTS, api: '6001', dev: '6002' })));
  const refusal = clearTheWay(NAME, PORTS, { docker: d.docker, alive: living(1) });
  assert.equal(refusal.code, 'E2E_RUN_IN_PROGRESS');
  assert.match(refusal.message, /process 1, from \/checkout\/1/);
  assert.match(refusal.message, /port 5447 \(the database\)\. Set SILEXGIS_E2E_DB_PORT to a free port/);
  assert.doesNotMatch(refusal.message, /SILEXGIS_E2E_API_PORT/);
  assert.deepEqual(d.ids(), ['id-1']);
});

test('a living run that shares only another port is in the way as well', () => {
  const d = daemon();
  d.create('silexgis-e2e-db-6000', labelArgs(runOf(1, { ...PORTS, db: '6000' })));
  const refusal = clearTheWay(NAME, PORTS, { docker: d.docker, alive: living(1) });
  assert.match(refusal.message, /Set SILEXGIS_E2E_API_PORT and SILEXGIS_E2E_DEV_PORT to free ports/);
  // One with no port in common is nobody's business.
  assert.equal(clearTheWay(NAME, { db: '1', api: '2', dev: '3' }, { docker: d.docker, alive: living(1) }), null);
  assert.deepEqual(d.ids(), ['id-1']);
});

test('what a dead run left under this name is removed, and nothing else is', () => {
  const d = daemon();
  d.create(NAME, labelArgs(runOf(1)));
  // Left standing on purpose under another port: its runner is gone too, and it is not in the way.
  d.create('silexgis-e2e-db-6000', labelArgs(runOf(2, { ...PORTS, db: '6000' })));
  assert.equal(clearTheWay(NAME, PORTS, { docker: d.docker, alive: living() }), null);
  assert.deepEqual(d.ids(), ['id-2']);
});

test('a container without labels is debris only once it has stopped', () => {
  const running = daemon();
  running.create(NAME);
  const refusal = clearTheWay(NAME, PORTS, { docker: running.docker });
  assert.match(refusal.message, /does not say what started it.*docker rm -f -v silexgis-e2e-db-5447/);
  assert.deepEqual(running.ids(), ['id-1']);

  const stopped = daemon();
  stopped.create(NAME, [], 'exited');
  assert.equal(clearTheWay(NAME, PORTS, { docker: stopped.docker }), null);
  assert.deepEqual(stopped.ids(), []);
});

test('of two runs that start in the same moment on the same ports, one proceeds', () => {
  const d = daemon();
  d.create(NAME, labelArgs(runOf(9)));
  const alive = living(1, 2);
  // Both look while only the debris of a dead run is there, and both clear it.
  assert.equal(clearTheWay(NAME, PORTS, { docker: d.docker, alive }), null);
  assert.equal(clearTheWay(NAME, PORTS, { docker: d.docker, alive }), null);
  const first = claim(NAME, runOf(1), (labels) => d.create(NAME, labels), { docker: d.docker, alive });
  const second = claim(NAME, runOf(2), (labels) => d.create(NAME, labels), { docker: d.docker, alive });
  assert.equal(first.id, 'id-2');
  assert.match(second.refusal.message, /process 1, /);
  assert.deepEqual(d.ids(), ['id-2'], 'the loser removes nothing of the winner');
});

test('a run that lost the name before Docker lists who took it looks again, and names that run', () => {
  const alive = living(1, 2);
  const d = daemon();
  const pauses = [];
  // The name is refused already, and the winner's container is listed only a little later.
  const second = claim(NAME, runOf(2), () => 125, {
    docker: d.docker,
    alive,
    pause: (milliseconds) => {
      pauses.push(milliseconds);
      if (pauses.length === 3) d.create(NAME, labelArgs(runOf(1)));
    },
  });
  assert.match(second.refusal.message, /process 1, .*Set SILEXGIS_E2E_DB_PORT/);
  assert.equal(pauses.length, 3);
  assert.deepEqual(d.ids(), ['id-1']);

  // Nobody ever shows: the database failed to start for a reason of its own, after a bounded wait.
  const nobody = claim(NAME, runOf(2), () => 125, { docker: daemon().docker, alive, pause: () => {} });
  assert.deepEqual(nobody, {});
});

test('two runs that share only the API port settle it the same way, whichever looks first', () => {
  const other = 'silexgis-e2e-db-6000';
  const otherPorts = { db: '6000', api: PORTS.api, dev: '6002' };
  const alive = living(1, 2);
  const d = daemon();
  // The younger container is there before the older run looks: the worst order.
  const older = claim(NAME, runOf(1), (labels) => {
    const status = d.create(NAME, labels);
    d.create(other, labelArgs(runOf(2, otherPorts)));
    return status;
  }, { docker: d.docker, alive });
  assert.equal(older.id, 'id-1');
  const younger = claim(other, runOf(2, otherPorts), () => 0, { docker: d.docker, alive });
  assert.match(younger.refusal.message, /port 5081 \(the API\)\. Set SILEXGIS_E2E_API_PORT/);
  assert.deepEqual(d.ids(), ['id-1'], 'the one that gives way takes its own container with it');
});

test('a database that did not start for another reason is no refusal, and leaves nothing', () => {
  const d = daemon();
  // Docker creates the container and then cannot publish its port.
  const outcome = claim(NAME, runOf(1), (labels) => {
    d.create(NAME, labels, 'created');
    return 125;
  }, { docker: d.docker, alive: living(1) });
  assert.deepEqual(outcome, {});
  assert.deepEqual(d.ids(), []);
});

test('a runner is judged by its pid and its start time, and by its container where that cannot tell', () => {
  const probes = { alive: (pid) => pid === 7, startTimeOf: () => '100' };
  assert.equal(sameProcess(7, '100', probes), true);
  assert.equal(sameProcess(7, '99', probes), false, 'the number was given to another process');
  assert.equal(sameProcess(8, '100', probes), false);
  const unreadable = { ...probes, startTimeOf: () => null };
  assert.equal(sameProcess(7, '100', unreadable), null);
  assert.equal(sameProcess(7, '', probes), null);

  const container = (run, ended = false) => ({ ended, run: { ...runOf(7), start: '100', ...run } });
  assert.equal(mayBeAlive(container({}, true), 'here', probes), true);
  assert.equal(mayBeAlive(container({ pid: 8 }), 'here', probes), false);
  assert.equal(mayBeAlive(container({}), 'here', unreadable), true);
  assert.equal(mayBeAlive(container({}, true), 'here', unreadable), false);
  // A process of another machine cannot be looked up here.
  assert.equal(mayBeAlive(container({ pid: 8, host: 'elsewhere' }), 'here', probes), true);
});
