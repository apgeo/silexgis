// SPDX-License-Identifier: AGPL-3.0-or-later

// The parts of the build worker's container check that need no container: how its set-up is put
// together, what it takes for wrong, and the stand-in for the server. The stand-in is held to the
// protocol by the same files the worker's program and the server are: every recorded conversation
// is played against it, and has to be answered as recorded.
//
// Run from the repository root with `node --test "scripts/**/*.test.mjs"`.

import { strict as assert } from 'node:assert';
import { createHash } from 'node:crypto';
import { readdirSync, readFileSync } from 'node:fs';
import { createServer } from 'node:http';
import { dirname, join, resolve } from 'node:path';
import { describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

import {
  applicationOverride, buildProblems, compileProcesses, composeOverride, exposureProblems, LAST_CHECK, leftovers, parseArgs,
  PARTS, placementProblems, SETUPS, unlikeOutputs,
} from './pipeline-worker-check.mjs';
import { BASE_PATH, createStandIn, isOutputPath, protocolServer, refusalOf, steering, violations } from './pipeline-worker-standin.mjs';

const repoRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const workersDir = join(repoRoot, 'server', 'tests', 'SilexGis.Domain.Tests', 'Pipelines', 'Workers');
const { schemas } = JSON.parse(readFileSync(join(workersDir, 'worker-protocol-v1.schemas.json'), 'utf8'));
const conversations = readdirSync(join(workersDir, 'conversations')).sort()
  .map((file) => JSON.parse(readFileSync(join(workersDir, 'conversations', file), 'utf8')));
const TOKEN = 'sgw_an-invented-token';
const sha256 = (text) => createHash('sha256').update(text).digest('hex');

async function listening(server, use) {
  await new Promise((done) => server.listen(0, '127.0.0.1', done));
  try {
    return await use(`http://127.0.0.1:${server.address().port}`);
  } finally {
    server.closeAllConnections();
    await new Promise((done) => server.close(done));
  }
}

describe('the command line', () => {
  it('has a default for everything', () => {
    assert.deepEqual(parseArgs([]), {
      part: 'a', build: true, keep: false, image: 'silexgis-pipeline-worker-check:local',
      appImage: 'silexgis-pipeline-worker-check-app:local', prefix: 'silexgis-worker-check', with: null, only: null,
    });
  });
  it('takes its options', () => {
    const options = parseArgs(['--no-build', '--keep', '--image', 'x:y', '--prefix', 'mine', '--only', '2,5', '--with', '/tmp/more.yml']);
    assert.deepEqual(options, {
      part: 'a', build: false, keep: true, image: 'x:y', appImage: 'silexgis-pipeline-worker-check-app:local', prefix: 'mine', with: resolve('/tmp/more.yml'), only: [2, 5],
    });
    const other = parseArgs(['--part', 'b', '--app-image', 'y:z', '--only', '11']);
    assert.deepEqual([other.part, other.appImage, other.only], ['b', 'y:z', [11]]);
  });
  for (const bad of [['--only', '0'], ['--only', String(LAST_CHECK + 1)], ['--only'], ['--image', '--keep'], ['--prefix', 'A b'], ['--part', 'c'], ['--only', '11'], ['--part', 'b', '--only', '2'], ['what']]) {
    it(`refuses ${bad.join(' ')}`, () => assert.throws(() => parseArgs(bad)));
  }
  it('runs every set-up in one part', () => assert.deepEqual(Object.values(PARTS).flat().sort(), Object.keys(SETUPS).sort()));
  it('runs every check in one set-up', () => {
    assert.deepEqual(Object.values(SETUPS).flat().sort((a, b) => a - b), Array.from({ length: LAST_CHECK }, (_, i) => i + 1));
  });
});

describe('the check\'s own compose file', () => {
  const made = (more) => JSON.parse(composeOverride({
    image: 'the:image', steerPort: 4711, standIn: '/s.mjs', schemas: '/s.json', tokenSha256: sha256(TOKEN), stepType: 'therion.compile@9', ...more,
  })).services;
  it('publishes one port, on the loopback address', () => {
    assert.deepEqual(Object.values(made()).flatMap((s) => s.ports ?? []), ['127.0.0.1:4711:8081']);
  });
  it('changes nothing of the two services but their image', () => {
    assert.deepEqual(made().worker, { image: 'the:image' });
    assert.deepEqual(made().therion, { image: 'the:image' });
  });
  it('tells one set-up\'s compile service not to end what a compile leaves', () => {
    assert.deepEqual(made({ unconfirmed: true }).therion.environment, { SILEXGIS__TherionService__EndLeftoverProcesses: 'false' });
  });
  it('gives the stand-in the token\'s hash and not the token', () => {
    assert.equal(made().server.environment.STANDIN_TOKEN_SHA256, sha256(TOKEN));
    assert.ok(!JSON.stringify(made()).includes(TOKEN));
  });
});

describe('the compose file with the application', () => {
  const { services } = JSON.parse(applicationOverride({
    image: 'the:image', appImage: 'app:image', port: 4711, admin: { email: 'a@invented.local', password: 'p' }, databasePassword: 'd',
  }));
  it('publishes the application alone, on the loopback address', () => {
    assert.deepEqual(Object.values(services).flatMap((s) => s.ports ?? []), ['127.0.0.1:4711:8080']);
  });
  it('changes nothing of the worker\'s two services but their image', () => {
    assert.deepEqual([services.worker, services.therion], [{ image: 'the:image' }, { image: 'the:image' }]);
  });
  it('gives the application no compiler, and its database no network of the worker\'s', () => {
    assert.equal(services.server.environment.SILEXGIS__SurveyCompiler__Mode, 'none');
    assert.deepEqual(services.db.networks, ['installation']);
  });
});

describe('where a build of the application is taken to have run', () => {
  const build = (compileAt, fetchAt = null, more = {}) => ({
    status: 'succeeded', errorCode: null, ...more,
    steps: [
      { stepId: 'fetch', stepType: 'git.fetch@1', worker: fetchAt, errorCode: null },
      { stepId: 'compile', stepType: 'therion.compile@1', worker: compileAt, errorCode: null },
    ],
  });
  it('is satisfied with a compile at the worker and the rest at the server', () => assert.deepEqual(placementProblems(build('box'), 'box'), []));
  it('finds a compile at the server, or at another worker', () => {
    assert.match(placementProblems(build(null), 'box')[0], /compile says it ran at the server/);
    assert.match(placementProblems(build('other'), 'box')[0], /at other/);
  });
  it('finds another step at the worker', () => assert.match(placementProblems(build('box', 'box'), 'box')[0], /^fetch/));
  it('finds a build that failed, and one that compiled nothing', () => {
    assert.match(placementProblems(build('box', null, { status: 'failed', errorCode: 'x' }), 'box')[0], /failed, x/);
    assert.match(placementProblems({ status: 'succeeded', steps: [] }, 'box')[0], /no compile/);
  });
});

describe('what is taken for exposed', () => {
  const closed = () => ({
    HostConfig: { PortBindings: {}, ReadonlyRootfs: true },
    NetworkSettings: { Ports: { '3100/tcp': null }, Networks: { inner: {} } },
  });
  const networks = [{ Name: 'inner', Internal: true }, { Name: 'outer', Internal: false }];
  const found = (inspect, internalOnly = true) => exposureProblems('it', inspect, networks, { internalOnly });
  it('finds nothing in a closed container', () => assert.deepEqual(found(closed()), []));
  it('finds a published port', () => {
    const open = closed();
    open.HostConfig.PortBindings['3100/tcp'] = [{ HostIp: '127.0.0.1', HostPort: '3100' }];
    assert.deepEqual(found(open), ['it publishes 3100/tcp']);
  });
  it('finds a network that leads out, for the compiler only', () => {
    const open = closed();
    open.NetworkSettings.Networks.outer = {};
    assert.deepEqual(found(open), ['it is on outer, which leads out']);
    assert.deepEqual(found(open, false), []);
  });
  it('finds a writable image and a container on no network', () => {
    const open = closed();
    open.HostConfig.ReadonlyRootfs = false;
    open.NetworkSettings.Networks = {};
    assert.equal(found(open).length, 2);
  });
});

describe('what is taken for left over', () => {
  const process_ = `/work/tasks/p-${'a'.repeat(32)}`;
  const standing = ['/work/tasks', process_, `${process_}/lock`, '/data/compile-work/tar', '/data/compile-work/path', '/data/compile-work/.volume-id'];
  it('leaves out what stands there between builds', () => assert.deepEqual(leftovers(standing.join('\n')), []));
  for (const left of [`${process_}/0193f0a25c1e7a109b3a6d1f0c2e4a01`, '/data/compile-work/path/abc', '/data/compile-work/tar/abc', '/work/other', '/work/tasks/p-short']) {
    it(`finds ${left}`, () => assert.deepEqual(leftovers([...standing, left].join('\n')), [left]));
  }
});

describe('what a build is judged by', () => {
  const task = (more) => ({
    outputs: { 'outputs/a.lox': { sha256: '1' }, 'therion.log': { sha256: '2' } },
    complete: { result: { status: 'ok', outputs: [{ path: 'outputs/a.lox' }, { path: 'therion.log' }] } },
    fail: null, ...more,
  });
  it('is satisfied with a whole one', () => assert.deepEqual(buildProblems(task(), ['.lox']), []));
  it('misses a file', () => assert.deepEqual(buildProblems(task(), ['.3d']), ['no .3d was sent back']));
  it('says why one was given up', () => assert.match(buildProblems(task({ complete: null, fail: { reason: 'refused' } }), [])[0], /refused/));
  it('finds a file the result does not name', () => {
    assert.match(buildProblems(task({ outputs: { ...task().outputs, 'outputs/b.lox': {} } }), [])[0], /b\.lox/);
  });
  it('finds a failed one', () => assert.match(buildProblems(task({ complete: { result: { status: 'failed' } } }), [])[0], /failed/));
  it('compares two by their bytes, the log apart', () => {
    const one = { 'a.lox': { sha256: '1' }, 'therion.log': { sha256: '2' } };
    assert.deepEqual(unlikeOutputs(one, { 'a.lox': { sha256: '1' }, 'therion.log': { sha256: '3' } }), []);
    assert.deepEqual(unlikeOutputs(one, { 'a.lox': { sha256: '9' }, 'b.3d': { sha256: '4' } }), ['a.lox', 'b.3d']);
  });
  it('tells a compile\'s processes from the services\'', () => {
    const top = 'PID COMMAND\n 11 docker-init\n 12 dotnet\n 13 silexgis-compil\n 14 therion\n 15 pdfetex\n';
    assert.deepEqual(compileProcesses(top).map((p) => p.pid), [13, 14, 15]);
  });
});

describe('the stand-in\'s reading of a schema', () => {
  const schema = {
    type: 'object', required: ['a'], additionalProperties: false,
    properties: { a: { type: 'integer', minimum: 1 }, b: { $ref: '#/$defs/word' }, c: { type: 'array', maxItems: 1, items: { enum: ['x', null] } } },
    $defs: { word: { type: ['string', 'null'], pattern: '^[a-z]+$', maxLength: 3 } },
  };
  it('lets a good message pass', () => assert.deepEqual(violations(schema, { a: 1, b: 'abc', c: [null] }), []));
  for (const bad of [{}, { a: 0 }, { a: 1.5 }, { a: 1, b: 'abcd' }, { a: 1, b: 'A' }, { a: 1, c: ['y'] }, { a: 1, c: ['x', 'x'] }, { a: 1, d: 1 }, []]) {
    it(`finds what is wrong with ${JSON.stringify(bad)}`, () => assert.notEqual(violations(schema, bad).length, 0));
  }
  it('does not pass over a rule it does not know', () => assert.throws(() => violations({ multipleOf: 2 }, 3), /multipleOf/));
  it('knows every rule the protocol\'s schemas use', () => {
    // Every rule is walked over only when a value brings the reader to it, so they are listed instead.
    const known = new Set(['$schema', '$id', '$defs', 'title', 'description', '$ref', 'type', 'const', 'enum', 'anyOf', 'required', 'properties',
      'additionalProperties', 'items', 'minItems', 'maxItems', 'uniqueItems', 'minLength', 'maxLength', 'pattern', 'minimum', 'maximum', 'format']);
    const walk = (one) => {
      for (const [keyword, rule] of Object.entries(one)) {
        assert.ok(known.has(keyword), keyword);
        if (keyword === 'properties' || keyword === '$defs') Object.values(rule).forEach(walk);
        else if (keyword === 'items') walk(rule);
        else if (keyword === 'anyOf') rule.forEach(walk);
      }
    };
    Object.values(schemas).forEach(walk);
  });
});

describe('the stand-in\'s rules', () => {
  it('takes a path in its one form only', () => {
    for (const good of ['therion.log', 'outputs/a b.lox', 'config/result.json']) assert.ok(isOutputPath(good), good);
    for (const bad of [null, '', '/a', 'a//b', './a', '../a', 'a/..', 'a\\b', 'result.json', 'progress.json.part', 'x'.repeat(261)]) assert.ok(!isOutputPath(bad), String(bad));
  });
  it('offers nothing to a machine that does not confine', () => {
    const said = { capabilities: ['therion'], steps: [{ type: 't@1' }], runner: { confined: true, networkIsolation: true } };
    assert.equal(refusalOf(said, 't@1'), null);
    assert.equal(refusalOf({ ...said, runner: { confined: false, networkIsolation: true } }, 't@1'), 'sandbox_unmet');
    assert.equal(refusalOf(said, 't@2'), 'step_type_not_announced');
    assert.equal(refusalOf({ ...said, capabilities: [] }, 't@1'), 'capability_not_allowed');
  });
});

describe('the stand-in in the recorded conversations', () => {
  // One of them refuses a download and so does not hold the file; the invented inputs are the same in all.
  const contents = conversations.flatMap((c) => c.exchanges).map((e) => e.answer?.content).filter((text) => text !== undefined);
  const contentOf = (hash) => contents.find((text) => sha256(text) === hash);
  for (const conversation of conversations) {
    it(`answers as in "${conversation.name}"`, async () => {
      const claimed = conversation.exchanges.map((e) => e.answer?.body?.task).find(Boolean);
      const standIn = createStandIn({ schemas, tokenSha256: sha256(TOKEN), stepType: claimed.stepType, mint: (kind) => (kind === 'lease' ? claimed.lease : claimed.id) });
      const offer = () => {
        const { inputs, ...request } = claimed.request;
        return standIn.offer({ name: conversation.name, request, inputs: inputs.map((i) => ({ ...i, bytes: Buffer.from(contentOf(i.sha256)) })) });
      };
      const waits = conversation.exchanges.some((e) => e.meanwhile === 'a_task_it_may_have');
      let task = waits ? null : offer();
      const meanwhile = {
        cancel_requested: () => { task.heartbeats = 'cancel'; },
        lease_expired: () => { task.leaseUntil = 0; },
        right_withdrawn: () => { task.state = 'closed'; },
        only_tasks_it_may_not_have: () => {},
        a_task_it_may_have: () => { task = offer(); },
      };

      await listening(protocolServer(standIn), async (address) => {
        for (const { what, meanwhile: event, request, answer } of conversation.exchanges) {
          if (event) meanwhile[event]();
          if (answer === null) task.heartbeats = 'silent';
          const body = request.body ? JSON.stringify({ ...request.body, ...(event === 'only_tasks_it_may_not_have' ? { waitSeconds: 0 } : {}) }) : request.content;
          const asked = fetch(`${address}${BASE_PATH}${request.path}`, {
            method: request.method,
            body,
            headers: {
              authorization: `Bearer ${TOKEN}`,
              ...(request.lease ? { 'x-silexgis-lease': request.lease } : {}),
              ...(request.contentSha256 ? { 'x-content-sha256': request.contentSha256 } : {}),
            },
            signal: AbortSignal.timeout(answer === null ? 200 : 5000),
          });
          if (answer === null) {
            await assert.rejects(asked, what);
            continue;
          }
          const got = await asked;
          const text = await got.text();
          assert.equal(got.status, answer.status, `${what} ${text}`);
          if (answer.content) assert.equal(text, answer.content, what);
          if (answer.schema === 'hello-answer') {
            // Who it says it is, and what it calls the worker, are its own.
            const { server, worker, ...said } = JSON.parse(text);
            const { server: s, worker: w, ...recorded } = answer.body;
            assert.deepEqual(said, recorded, what);
          } else if (answer.body) {
            const said = JSON.parse(text);
            for (const [name, value] of Object.entries(answer.body)) assert.deepEqual(said[name], value, `${what} ${name}`);
          }
        }
      });
      assert.deepEqual(standIn.state.problems, []);
    });
  }
});

describe('the stand-in\'s suspicions', () => {
  const claimed = conversations.map((c) => c.exchanges.map((e) => e.answer?.body?.task).find(Boolean)).find(Boolean);
  const [hello] = conversations[0].exchanges;
  const claim = conversations[0].exchanges.find((e) => e.request.path === '/claim').request.body;

  async function held(use, more = {}) {
    const standIn = createStandIn({ schemas, tokenSha256: sha256(TOKEN), stepType: claimed.stepType, claimHoldSeconds: 0 });
    await listening(protocolServer(standIn), async (address) => {
      const call = (method, path, body, headers = {}) => fetch(`${address}${BASE_PATH}${path}`, {
        method, headers: { authorization: `Bearer ${TOKEN}`, ...headers }, body: body && !Buffer.isBuffer(body) ? JSON.stringify(body) : body, signal: AbortSignal.timeout(5000),
      });
      standIn.offer({ name: 'one', request: claimed.request, inputs: [], ...more });
      const { task } = await (await call('POST', '/claim', claim)).json();
      await use({ standIn, call, id: task.id, lease: { 'x-silexgis-lease': task.lease } });
    });
  }
  const upload = (text) => ({ 'x-content-sha256': sha256(text) });
  const problem = (standIn, pattern) => assert.ok(standIn.state.problems.some((p) => pattern.test(p)), JSON.stringify(standIn.state.problems));

  it('fall on a message that breaks its schema', () => held(async ({ standIn, call }) => {
    assert.equal((await call('POST', '/hello', { ...hello.request.body, protocol: 'one' })).status, 400);
    problem(standIn, /hello/);
  }));
  it('fall on an upload that is not what its header says', () => held(async ({ standIn, call, id, lease }) => {
    assert.equal((await call('PUT', `/tasks/${id}/outputs?path=a.txt`, Buffer.from('one'), { ...lease, ...upload('two') })).status, 422);
    problem(standIn, /a\.txt/);
  }));
  it('fall on an upload outside the outputs', () => held(async ({ standIn, call, id, lease }) => {
    assert.equal((await call('PUT', `/tasks/${id}/outputs?path=..%2Fa.txt`, Buffer.from('one'), { ...lease, ...upload('one') })).status, 400);
    problem(standIn, /a\.txt/);
  }));
  it('fall on a result naming a file that never came', () => held(async ({ standIn, call, id, lease }) => {
    const complete = conversations.flatMap((c) => c.exchanges).find((e) => e.request.schema === 'complete').request.body;
    await call('POST', `/tasks/${id}/complete`, complete, lease);
    problem(standIn, /never uploaded/);
  }));
  it('fall on another lease', () => held(async ({ standIn, call, id }) => {
    assert.equal((await call('PUT', `/tasks/${id}/outputs?path=a.txt`, Buffer.from('one'), { 'x-silexgis-lease': 'x', ...upload('one') })).status, 409);
    problem(standIn, /another lease/);
  }));
  it('fall on a word about a build whose cancel was told', () => held(async ({ standIn, call, id, lease }) => {
    const beat = { protocol: 1, phase: 'running' };
    assert.equal((await (await call('POST', `/tasks/${id}/heartbeat`, beat, lease)).json()).action, 'cancel');
    assert.equal((await call('POST', `/tasks/${id}/heartbeat`, beat, lease)).status, 409);
    assert.equal(standIn.report().tasks[0].afterTheEnd.length, 1);
  }, { heartbeats: 'cancel' }));
  it('do not fall on a refused token, which is told as one', () => held(async ({ standIn, call }) => {
    assert.equal((await call('POST', '/claim', claim, { authorization: 'Bearer sgw_other' })).status, 401);
    assert.deepEqual(standIn.state.problems, []);
  }));
  it('gives a build kept for a single run to no other', async () => {
    const standIn = createStandIn({ schemas, tokenSha256: sha256(TOKEN), stepType: claimed.stepType, claimHoldSeconds: 0 });
    standIn.offer({ name: 'one', for: 'once', request: claimed.request, inputs: [] });
    await listening(protocolServer(standIn), async (address) => {
      const ask = (once) => fetch(`${address}${BASE_PATH}/claim`, { method: 'POST', headers: { authorization: `Bearer ${TOKEN}` }, body: JSON.stringify({ ...claim, once }) });
      assert.equal((await ask(false)).status, 204);
      assert.equal((await ask(true)).status, 200);
    });
  });
});

describe('what steers the stand-in', () => {
  it('offers a build, tells what became of it and stops the answers', async () => {
    const claimed = conversations[0].exchanges.map((e) => e.answer?.body?.task).find(Boolean);
    const standIn = createStandIn({ schemas, tokenSha256: sha256(TOKEN), stepType: claimed.stepType });
    await listening(createServer(steering(standIn)), async (address) => {
      const post = async (path, body) => (await fetch(`${address}${path}`, { method: 'POST', body: JSON.stringify(body) })).json();
      const { id } = await post('/tasks', { name: 'one', request: claimed.request, inputs: [{ port: 'source', kind: 'git.snapshot', path: 'source.tar', bytes: Buffer.from('abc').toString('base64') }] });
      await post(`/tasks/${id}`, { heartbeats: 'cancel' });
      await post('/answering', { answering: false });
      const state = await (await fetch(`${address}/state`)).json();
      assert.equal(state.answering, false);
      assert.equal(state.tasks[0].id, id);
      assert.equal(state.tasks[0].heartbeats, 'cancel');
      assert.ok(!JSON.stringify(state).includes(TOKEN));
    });
  });
});
