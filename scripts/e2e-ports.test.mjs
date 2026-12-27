// SPDX-License-Identifier: AGPL-3.0-or-later
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import net from 'node:net';
import { delimiter, dirname, join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

import { REFUSED_EXIT_CODE, isListening, portRefusal } from './e2e-ports.mjs';
import { labelArgs, thisRun } from './e2e-runs.mjs';

const repoRoot = join(dirname(fileURLToPath(import.meta.url)), '..');

/** A listener on a port the system chose; `close` frees it. */
function listen(host = '127.0.0.1') {
  return new Promise((resolve, reject) => {
    const server = net.createServer((socket) => socket.destroy());
    server.once('error', reject);
    server.listen(0, host, () => resolve({
      port: server.address().port,
      close: () => new Promise((done) => server.close(done)),
    }));
  });
}

/** A port nothing listens on: bound, read, and released again. */
async function freePort() {
  const holder = await listen();
  await holder.close();
  return holder.port;
}

test('a port with a listener is listening, whatever the listener speaks, and a port without one is not', async () => {
  const held = await listen();
  try {
    assert.equal(await isListening(held.port), true);
  } finally {
    await held.close();
  }
  assert.equal(await isListening(await freePort()), false);
});

test('three free distinct ports are not refused', async () => {
  const ports = { db: await freePort(), api: await freePort(), dev: await freePort() };
  assert.equal(await portRefusal(ports), null);
});

test('a listening port is refused with a code, the port, its role and the variable that moves it', async () => {
  const held = await listen();
  try {
    const free = { db: await freePort(), api: await freePort(), dev: await freePort() };
    for (const [key, variable, label] of [
      ['db', 'SILEXGIS_E2E_DB_PORT', 'database'],
      ['api', 'SILEXGIS_E2E_API_PORT', 'API'],
      ['dev', 'SILEXGIS_E2E_DEV_PORT', 'development server'],
    ]) {
      const refusal = await portRefusal({ ...free, [key]: String(held.port) });
      assert.equal(refusal.code, 'E2E_PORT_IN_USE', key);
      assert.ok(refusal.message.startsWith('E2E_PORT_IN_USE:'), key);
      assert.ok(refusal.message.includes(`port ${held.port} (the ${label})`), key);
      assert.ok(refusal.message.includes(variable), key);
      assert.ok(refusal.message.includes('SILEXGIS_E2E_REUSE=1'), key);
    }
  } finally {
    await held.close();
  }
});

test('every port that is taken is named, not only the first', async () => {
  const a = await listen();
  const b = await listen();
  try {
    const refusal = await portRefusal({ db: a.port, api: b.port, dev: await freePort() });
    assert.equal(refusal.message.split('\n').length, 2);
    assert.ok(refusal.message.includes(String(a.port)) && refusal.message.includes(String(b.port)));
  } finally {
    await a.close();
    await b.close();
  }
});

test('a port number that is not one, and two roles on one port, are refused before any probe', async () => {
  const never = () => assert.fail('nothing should be probed');
  const bad = await portRefusal({ db: 'abc', api: '5081', dev: '5174' }, never);
  assert.equal(bad.code, 'E2E_PORT_INVALID');
  assert.ok(bad.message.includes('SILEXGIS_E2E_DB_PORT'));
  assert.equal((await portRefusal({ db: '70000', api: '5081', dev: '5174' }, never)).code, 'E2E_PORT_INVALID');

  const same = await portRefusal({ db: '5000', api: '5000', dev: '5174' }, never);
  assert.equal(same.code, 'E2E_PORTS_NOT_DISTINCT');
});

test('the runner exits with the refusal code, and starts nothing, when a port is taken', async (t) => {
  if (!existsSync(join(repoRoot, 'client', 'node_modules'))) {
    t.skip('client/node_modules is not installed, so the runner stops earlier for another reason');
    return;
  }
  const held = await listen();
  try {
    const result = spawnSync(process.execPath, [join(repoRoot, 'scripts', 'e2e.mjs')], {
      encoding: 'utf8',
      env: {
        ...process.env,
        SILEXGIS_E2E_REUSE: '',
        SILEXGIS_E2E_DB_PORT: String(await freePort()),
        SILEXGIS_E2E_API_PORT: String(held.port),
        SILEXGIS_E2E_DEV_PORT: String(await freePort()),
      },
    });
    assert.equal(result.status, REFUSED_EXIT_CODE, result.stderr);
    assert.match(result.stderr, /E2E_PORT_IN_USE: port \d+ \(the API\)/);
    // The refusal comes before the database step.
    assert.doesNotMatch(result.stdout, /=== Database on/);
  } finally {
    await held.close();
  }
});

test('a refusal leaves a database container of the same name untouched', async (t) => {
  if (process.platform === 'win32' || !existsSync(join(repoRoot, 'client', 'node_modules'))) {
    t.skip('needs a POSIX shell for the stand-in docker, and an installed client');
    return;
  }
  const dir = mkdtempSync(join(tmpdir(), 'e2e-docker-stub-'));
  const record = join(dir, 'calls.txt');
  writeFileSync(join(dir, 'docker'), `#!/bin/sh\necho "$@" >> "${record}"\n`, { mode: 0o755 });
  const held = await listen();
  try {
    const result = spawnSync(process.execPath, [join(repoRoot, 'scripts', 'e2e.mjs')], {
      encoding: 'utf8',
      env: {
        ...process.env,
        PATH: `${dir}${delimiter}${process.env.PATH}`,
        SILEXGIS_E2E_REUSE: '',
        SILEXGIS_E2E_DB_PORT: String(await freePort()),
        SILEXGIS_E2E_API_PORT: String(held.port),
        SILEXGIS_E2E_DEV_PORT: String(await freePort()),
      },
    });
    assert.equal(result.status, REFUSED_EXIT_CODE, result.stderr);
    assert.equal(existsSync(record), false, 'docker was called before the refusal');
  } finally {
    await held.close();
    rmSync(dir, { recursive: true, force: true });
  }
});

/**
 * Runs the runner with a `docker` that records what it is asked and shows one database container
 * under the run's name, labelled with this test process as its owner. `labels` overrides the owner.
 */
async function runBesideAContainer(labels) {
  const dir = mkdtempSync(join(tmpdir(), 'e2e-docker-stub-'));
  const record = join(dir, 'calls.txt');
  const ports = { db: String(await freePort()), api: String(await freePort()), dev: String(await freePort()) };
  const owner = thisRun({ ...ports, api: '1', dev: '2' }, '/another/checkout');
  const args = labelArgs({ ...owner, ...labels }).filter((_, at) => at % 2 === 1);
  writeFileSync(join(dir, 'containers.json'), JSON.stringify([{
    Id: 'the-other-container',
    Name: `/silexgis-e2e-db-${ports.db}`,
    Created: '2026-01-01T00:00:00Z',
    State: { Status: 'running' },
    Config: { Labels: Object.fromEntries(args.map((label) => [label.slice(0, label.indexOf('=')), label.slice(label.indexOf('=') + 1)])) },
  }]));
  writeFileSync(join(dir, 'docker'), [
    '#!/bin/sh',
    `echo "$@" >> "${record}"`,
    'case "$1" in',
    '  ps) echo the-other-container ;;',
    `  inspect) cat "${join(dir, 'containers.json')}" ;;`,
    '  run) exit 1 ;;',
    'esac',
    '',
  ].join('\n'), { mode: 0o755 });
  try {
    const result = spawnSync(process.execPath, [join(repoRoot, 'scripts', 'e2e.mjs')], {
      encoding: 'utf8',
      env: {
        ...process.env,
        PATH: `${dir}${delimiter}${process.env.PATH}`,
        SILEXGIS_E2E_REUSE: '',
        SILEXGIS_E2E_DB_PORT: ports.db,
        SILEXGIS_E2E_API_PORT: ports.api,
        SILEXGIS_E2E_DEV_PORT: ports.dev,
      },
    });
    return { result, calls: readFileSync(record, 'utf8') };
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

const stubbed = {
  skip: process.platform === 'win32' || !existsSync(join(repoRoot, 'client', 'node_modules'))
    ? 'needs a POSIX shell for the stand-in docker, and an installed client' : false,
};

test('a living run that shares only the database port keeps its database', stubbed, async () => {
  // None of its ports is listening yet, and its API and development ports are not this run's.
  const { result, calls } = await runBesideAContainer({});
  assert.equal(result.status, REFUSED_EXIT_CODE, result.stderr);
  assert.match(result.stderr, /E2E_RUN_IN_PROGRESS: .*SILEXGIS_E2E_DB_PORT/);
  assert.doesNotMatch(calls, /^(rm|run) /m);
});

test('a dead run\'s container is removed, by its id, before the database is started', stubbed, async () => {
  const { calls } = await runBesideAContainer({ start: 'another start' });
  const acts = calls.split('\n').filter((line) => /^(rm|run) /.test(line));
  assert.equal(acts[0], 'rm -f -v the-other-container');
  assert.match(acts[1], /^run -d --name silexgis-e2e-db-/);
  // The start failed, and what holds the name is not this run's: it is not removed by name.
  assert.equal(acts.length, 2, calls);
});
