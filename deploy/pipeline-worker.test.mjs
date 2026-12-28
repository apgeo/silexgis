// SPDX-License-Identifier: AGPL-3.0-or-later
//
// A build worker is a machine of somebody's that holds a token of the installation and compiles
// other people's survey repositories. What its compose file has to keep true is held here:
//
//   - the token is given to the container that talks to the server and never to the one a survey is
//     compiled in, which must be taken as able to read whatever it holds;
//   - the container that compiles has no way out, and is the server's own compiler key by key;
//   - neither publishes a port, and both are fenced;
//   - the files of the build in hand are not on the volume the compiler sees.
//
// And, of the web server in front of the application, the three things a worker needs of it: a body
// as large as one output may be, passed on as it arrives, and a request for work held open while
// there is none.
//
// The groups that run `docker compose config` are skipped on a machine that has no compose.
//
// Run with the rest: `node --test "deploy/**/*.test.mjs"`.
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { after, describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

const deployDir = dirname(fileURLToPath(import.meta.url));
const repoRoot = join(deployDir, '..');
const read = (...parts) => readFileSync(join(repoRoot, ...parts), 'utf8');
const worker = read('deploy', 'docker-compose.worker.yml');
const withoutComments = (text) => text.split('\n').filter((line) => !line.trimStart().startsWith('#')).join('\n');

/** What the file asks for and nothing more: a machine that sets only this must be able to start. */
const required = {
  SILEXGIS__Worker__Server: 'https://caves.example.org',
  SILEXGIS__SurveyCompiler__Mode: 'service',
  SILEXGIS__SurveyCompiler__ServiceSecret: 'invented-secret-of-this-machine',
};

/**
 * An empty file of variables, so that compose does not read a machine's own `deploy/.env`. A file
 * of ours and not `/dev/null`, which compose on Windows looks for on the drive and does not find.
 */
const scratch = mkdtempSync(join(tmpdir(), 'silexgis-worker-compose-'));
const noVariables = join(scratch, 'empty.env');
writeFileSync(noVariables, '');
after(() => rmSync(scratch, { recursive: true, force: true }));

/** `docker compose config` of files of this folder and one given as text, with these variables and no others of ours. */
function config(files, variables, text) {
  const environment = Object.fromEntries(Object.entries(process.env).filter(([name]) => !/^(SILEXGIS|COMPOSE)_/.test(name)));
  return spawnSync('docker', [
    'compose', ...files.flatMap((f) => ['-f', join(deployDir, f)]), ...(text ? ['-f', '-'] : []), '--env-file', noVariables, 'config', '--format', 'json',
  ], {
    encoding: 'utf8',
    input: text,
    env: { ...environment, ...variables },
    maxBuffer: 16 * 1024 * 1024,
  });
}

function resolved(files, variables = required, text = undefined) {
  const result = config(files, variables, text);
  assert.equal(result.status, 0, result.stderr);
  return JSON.parse(result.stdout);
}

const composeThere = { skip: spawnSync('docker', ['compose', 'version']).status === 0 ? false : 'docker compose is not installed' };

describe("the build worker's compose file, as written", () => {
  const text = withoutComments(worker);

  it('stands alone, under a name of its own', () => {
    assert.match(text, /^name: silexgis-worker$/m);
    assert.notEqual(/^name: (\S+)$/m.exec(read('deploy', 'docker-compose.yml'))[1], 'silexgis-worker');
  });

  it('publishes no port', () => {
    assert.doesNotMatch(text, /^\s*(ports|expose|network_mode):/m);
  });

  it("takes the compiler from the server's own overlay and adds nothing to it", () => {
    assert.match(
      text,
      /^ {2}therion:\n {4}extends:\n {6}file: docker-compose\.therion\.yml\n {6}service: therion\n\s*\n/m,
      'the therion service is more than the overlay\'s',
    );
  });

  it('names the token once as a secret, to the worker alone, and in no variable', () => {
    assert.deepEqual([...text.matchAll(/^.*silexgis_worker_token.*$/gm)].map((m) => m[0].trim()), [
      'SILEXGIS__Worker__TokenFile: /run/secrets/silexgis_worker_token',
      '- silexgis_worker_token',
      'silexgis_worker_token:',
    ]);
    assert.doesNotMatch(text, /SILEXGIS__Worker__Token\b/, 'the token must not be a variable of a container');
  });

  it('keeps the token and the settings that go with it out of the repository', () => {
    const ignored = read('.gitignore').split('\n');
    assert.ok(ignored.includes('deploy/worker-token'), 'deploy/worker-token is not ignored');
    assert.ok(ignored.includes('.env.worker'), '.env.worker is not ignored');
  });
});

describe("the build worker's compose file, as compose reads it", composeThere, () => {
  it('needs three variables, and says which when one is missing', () => {
    for (const name of ['SILEXGIS__Worker__Server', 'SILEXGIS__SurveyCompiler__ServiceSecret', 'SILEXGIS__SurveyCompiler__Mode']) {
      const { [name]: _, ...others } = required;
      const result = config(['docker-compose.worker.yml'], others);
      assert.notEqual(result.status, 0, `it starts without ${name}`);
      assert.match(result.stderr, new RegExp(name));
    }
    resolved(['docker-compose.worker.yml']);
  });

  it("runs the server's own compiler, key by key", () => {
    const here = resolved(['docker-compose.worker.yml']);
    // The overlay names the application without saying what it runs, which the base file does.
    const overlay = resolved(['docker-compose.therion.yml'], required, 'services: { api: { image: invented } }');
    assert.deepEqual(here.services.therion, overlay.services.therion);
    assert.equal(here.networks.therion.internal, true);
    assert.equal(overlay.networks.therion.internal, true);
  });

  it('compiles on a network with no way out, which the worker shares, and reaches the server by another', () => {
    const { services, networks } = resolved(['docker-compose.worker.yml']);
    assert.deepEqual(Object.keys(services).sort(), ['therion', 'worker']);
    assert.deepEqual(Object.keys(services.therion.networks), ['therion']);
    assert.deepEqual(Object.keys(services.worker.networks).sort(), ['egress', 'therion']);
    assert.deepEqual(Object.keys(networks).filter((n) => networks[n].internal !== true), ['egress']);
  });

  it('publishes no port and fences both containers', () => {
    const { services } = resolved(['docker-compose.worker.yml']);
    for (const [name, service] of Object.entries(services)) {
      assert.equal(service.ports, undefined, `${name} publishes a port`);
      assert.equal(service.network_mode, undefined, `${name} uses another's network`);
      assert.equal(service.privileged, undefined, `${name} is privileged`);
      assert.equal(service.cap_add, undefined, `${name} is given capabilities`);
      assert.equal(service.read_only, true, `${name} can write its file system`);
      assert.deepEqual(service.cap_drop, ['ALL'], `${name} keeps capabilities`);
      assert.deepEqual(service.security_opt, ['no-new-privileges:true'], name);
      assert.equal(service.init, true, name);
      assert.ok(service.pids_limit > 0, `${name} has no process limit`);
      assert.ok(Number(service.mem_limit) > 0, `${name} has no memory limit`);
      assert.ok(service.healthcheck?.test, `${name} has no health check`);
      assert.equal(service.user, undefined, `${name} runs as another account than the image's`);
    }
    assert.equal(Number(services.worker.mem_limit), 512 * 1024 * 1024);
  });

  it('gives the token to the worker alone', () => {
    const { services, secrets } = resolved(['docker-compose.worker.yml']);
    assert.deepEqual(services.worker.secrets.map((s) => s.target), ['/run/secrets/silexgis_worker_token']);
    assert.equal(services.worker.environment.SILEXGIS__Worker__TokenFile, '/run/secrets/silexgis_worker_token');
    assert.equal(services.therion.secrets, undefined, 'the compiler is given a secret file');
    assert.deepEqual(Object.keys(services.therion.environment).filter((n) => /worker/i.test(n)), [], 'the compiler is told of the worker');
    assert.deepEqual(services.therion.volumes.map((v) => v.type), ['volume'], 'the compiler is given a file of the machine');
    assert.equal(secrets.silexgis_worker_token.file, join(deployDir, 'worker-token'));
  });

  it("keeps the files of the build in hand off the volume the compiler sees", () => {
    const { services } = resolved(['docker-compose.worker.yml']);
    const { environment, volumes } = services.worker;
    const mounted = Object.fromEntries(volumes.map((v) => [v.target, v.source]));
    const [compilers] = services.therion.volumes.map((v) => v.source);
    assert.equal(mounted[environment.SILEXGIS__SurveyCompiler__SharedWorkDir], compilers, 'the two do not share the compile volume');
    const under = Object.keys(mounted).filter((t) => `${environment.SILEXGIS__Worker__WorkDir}/`.startsWith(`${t}/`));
    assert.deepEqual(under.map((t) => mounted[t]), ['silexgis-worker-tasks']);
    assert.notEqual(compilers, 'silexgis-worker-tasks');
  });

  it('hands the worker the limits the compiler is given', () => {
    const { services } = resolved(['docker-compose.worker.yml'], {
      ...required,
      SILEXGIS__SurveyCompiler__TimeoutSeconds: '1234',
      SILEXGIS__TherionService__MaxConcurrentCompiles: '1',
    });
    for (const service of Object.values(services)) assert.equal(service.environment.SILEXGIS__SurveyCompiler__TimeoutSeconds, '1234');
    assert.equal(services.worker.environment.SILEXGIS__SurveyCompiler__MaxConcurrentCompiles, '1');
  });
});

/** One block of an nginx configuration without comments, from its opening line to the brace that closes it. */
function blockOf(text, opening) {
  const start = text.indexOf(opening);
  assert.notEqual(start, -1, `no block opens with ${opening}`);
  let depth = 0;
  for (let at = start; at < text.length; at++) {
    if (text[at] === '{') depth++;
    if (text[at] === '}' && --depth === 0) return text.slice(start, at + 1);
  }
  throw new assert.AssertionError({ message: `${opening} is never closed` });
}

/** A block's own directives: what is in it, with the blocks nested in it taken out. */
function own(block) {
  let text = block.slice(block.indexOf('{') + 1, block.lastIndexOf('}'));
  for (let previous = ''; previous !== text;) {
    previous = text;
    text = text.replace(/[^\n;{}]*\{[^{}]*\}/g, '');
  }
  return text;
}

/** An nginx size (`1024m`) or time (`90s`, `1m`, `60`) in bytes or seconds. */
function quantity(value, units) {
  const match = /^(\d+)([a-z]*)$/i.exec(value);
  assert.ok(match && match[2].toLowerCase() in units, `not understood: ${value}`);
  return Number(match[1]) * units[match[2].toLowerCase()];
}
const bytes = (value) => quantity(value, { '': 1, k: 1024, m: 1024 ** 2, g: 1024 ** 3 });
const seconds = (value) => quantity(value, { '': 1, s: 1, m: 60, h: 3600 });

describe('the web server in front of the application lets a build worker through', () => {
  // The two configurations that are shipped: the web container's, and the native installation's.
  const configurations = {
    'client/nginx.conf': read('client', 'nginx.conf').replace(/\$\{(SILEXGIS__Web__\w+)\}/g, (_, name) => {
      const declared = new RegExp(`^ENV\\s+${name}="([^"]*)"\\s*$`, 'm').exec(read('client', 'Dockerfile'));
      assert.ok(declared, `client/Dockerfile declares no default for ${name}`);
      return declared[1];
    }),
    'deploy/nginx/silexgis.conf': read('deploy', 'nginx', 'silexgis.conf'),
  };
  // The default of the most one output file may hold, and the bound of how long a claim is held open.
  const largestOutput = Number(/^#\s*SILEXGIS__SurveyCompiler__MaxOutputBytes=(\d+)/m.exec(read('deploy', '.env.example'))?.[1]);
  const longestHold = Number(/o\.ClaimHoldSeconds, 0, (\d+)\)/.exec(
    read('server', 'src', 'SilexGis.Infrastructure', 'Pipelines', 'Workers', 'PipelineWorkerOptions.cs'))?.[1]);

  it('reads the two figures it holds the configurations to', () => {
    assert.equal(largestOutput, 512 * 1024 * 1024);
    assert.equal(longestHold, 50);
  });

  for (const [name, text] of Object.entries(configurations)) {
    describe(name, () => {
      const plain = withoutComments(text);
      const server = own(blockOf(plain, 'server {'));
      const api = own(blockOf(plain, 'location ~ ^/(api|connect|health|openapi)(/|$) {'));
      /** The API location's own value of a directive, else the server's, else the file's. */
      const value = (directive) => {
        for (const scope of [api, server, plain.slice(0, plain.indexOf('server {'))]) {
          const found = new RegExp(`^\\s*${directive}\\s+([^;]+);`, 'm').exec(scope);
          if (found) return found[1].trim();
        }
        return null;
      };

      it('takes the largest output a compile may hand back, sent as one body', () => {
        assert.ok(value('client_max_body_size'), 'no limit is set, and nginx then refuses anything over 1 MB');
        assert.ok(bytes(value('client_max_body_size')) >= largestOutput, `${value('client_max_body_size')} is less than ${largestOutput} bytes`);
      });

      it('passes a body on as it arrives', () => {
        assert.equal(value('proxy_request_buffering'), 'off');
      });

      it('waits longer for an answer than the longest a request for work may be held', () => {
        // Unset, nginx waits sixty seconds.
        assert.ok(seconds(value('proxy_read_timeout') ?? '60s') > longestHold, `${value('proxy_read_timeout')} cuts a held request off`);
      });
    });
  }
});
