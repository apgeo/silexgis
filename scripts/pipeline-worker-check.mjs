// SPDX-License-Identifier: AGPL-3.0-or-later

// The build worker's containers, run for real: the image is built, deploy/docker-compose.worker.yml is
// brought up as its own words say, and invented projects are given to it by a stand-in for the
// server (scripts/pipeline-worker-standin.mjs). One PASS or FAIL line per check, and a non-zero
// exit when any failed.
//
// The unit tests cannot make these checks: they run the worker's program beside a pretended compiler,
// outside any container. Whether the token stays out of the container that compiles, whether a
// compile can reach the network the worker is on, and what is left on the volumes afterwards are only
// seen here. Run by hand after a change to the image, to either compose file, to the worker's
// program or to the protocol; not in hosted CI, which has no image built.
//
// Checks:
//   1  neither container publishes a port; the one that compiles is on an internal network and on no
//      other; both run read-only, without a capability, unable to gain one
//   2  a build is claimed, compiled by Therion in the container for it and in no other, sent back
//      whole and reported; the hashes are the files'; the same build a second time gives the same bytes
//   3  the token is nowhere in the container that compiles: not in a file as root sees them, the shared
//      volume among them, not in the environment or the command line of a process, not in what
//      `docker inspect` says; and in no container's log. The same search finds it in the worker (control)
//   4  nothing reaches out from the container that compiles: not a program started in it, not one
//      under the compile launcher, not a project whose TeX is told to; the stand-in never sees a
//      connection from it. The worker reaches the stand-in the same way (control)
//   5  after a build, after one cancelled while it compiles and after one whose lease ran out, no file
//      of it is left on a volume, no process of it runs, and nothing more is sent about it. While
//      it compiles both are there (control)
//   6  --once ends with 0 after one build, with 0 when none comes within its wait, with 3 when its
//      token is refused; waiting ends with 0 when something waits and 10 when nothing does
//   7  check says "offered" in the shipped set-up; the worker's container compiling by itself says
//      it does not confine, and is not offered anything
//   8  Docker calls the worker healthy, unhealthy once the server has not answered for two minutes,
//      and healthy again after it does
//   9  with the compiler stopped the worker asks for nothing and check says so; once the compiler is
//      back it takes the next build
//  10  a compile whose end nobody can confirm: the build is given up as such, its folder is kept, by a
//      later process too, and removed once it is old enough; the folder of a build that another
//      process is at work on is left alone however old it looks
//
// Those are part a. Part b puts the application itself where part a has the stand-in: its own image
// beside a database, with no compiler, on the worker's outward network; the worker is issued through
// the administrators' route, and an invented repository inside the application's container is built.
//  11  the build succeeds; the compile of each target says it ran at that worker and no other step
//      does; Therion was seen in the worker's compiler container and in neither the worker's nor the
//      application's; the model is among the results and reads back as the bytes the build recorded;
//      nothing of the build is left on the worker's volumes
//
// Usage:
//   node scripts/pipeline-worker-check.mjs [--part a|b] [--no-build] [--image <tag>] [--app-image <tag>]
//                                          [--only <n,...>] [--with <file>] [--prefix <name>] [--keep]
//     --part a|b       which part to run (default a)
//     --no-build       use the image already tagged (default tag silexgis-pipeline-worker-check:local)
//     --image <tag>    the image's tag
//     --app-image <tag>  the application's image, for part b (default silexgis-pipeline-worker-check-app:local)
//     --only <n,...>   run only these checks
//     --with <file>    one more compose file on top, to see that a set-up made worse is noticed
//     --prefix <name>  what the names of the containers, networks and volumes start with
//     --keep           leave the containers, and the image built, in place afterwards
//
// Three set-ups run side by side, each a worker, a compiler and a stand-in of its own: checks 1 to 7
// in one, 8 and 9 in another, and 10 in a third, whose compile service is told not to end what a
// killed compile leaves running, since with the shipped setting it does. A check has a limit of its
// own, and one that passes it ends its set-up: a hang is a failure and not a wait.
//
// The stand-in runs in a container on the worker's outward network, because a firewall may keep
// containers from this machine itself. It speaks plain HTTP, which the worker is told to allow; the
// one thing published is what steers the stand-in, at a free port of 127.0.0.1; in part b it is the
// application, for this script to call as a browser would.
//
// Needs Linux and Docker; elsewhere it says so and exits 0. The image is built behind the shared
// heavy lock; the checks run outside it.

import { spawn } from 'node:child_process';
import { createHash, randomBytes } from 'node:crypto';
import { chmodSync, existsSync, mkdirSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { createServer } from 'node:net';
import { dirname, join, resolve } from 'node:path';
import process from 'node:process';
import { fileURLToPath } from 'node:url';

import { linkDefinition, projectFiles, signIn } from './pipeline-publish-check.mjs';
import { endlessConfig, hardeningProblems, LAUNCHER, launcherArgs, writeTar } from './therion-sandbox-check.mjs';

const repoRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const fixtureDir = join(repoRoot, 'server', 'tests', 'SilexGis.Api.Tests', 'Fixtures', 'therion-inputs', 'basic');
const workersDir = join(repoRoot, 'server', 'tests', 'SilexGis.Domain.Tests', 'Pipelines', 'Workers');
const heavyLock = '/srv/data/silexgis/heavy.lock';
const scratchRoot = '/srv/data/silexgis/scratch/pipeline-worker-check';

/** The image the client is built with, so the one Node this repository names. */
const NODE_IMAGE = 'node:24-alpine';

/** The database an installation runs. */
const DATABASE_IMAGE = 'postgis/postgis:17-3.5';

/** The number of the last check. */
export const LAST_CHECK = 11;

/** Which checks run in which set-up, in their order. */
export const SETUPS = { a: [1, 2, 3, 4, 5, 6, 7], b: [8, 9], c: [10], app: [11] };

/** Which set-ups a part runs. */
export const PARTS = { a: ['a', 'b', 'c'], b: ['app'] };

// The whole run's limit; what is still running then is a failure.
const RUN_MINUTES = 20;

const pause = (ms) => new Promise((done) => setTimeout(done, ms));

// ---------------------------------------------------------------------------------------------
// Pure parts, exported for the test.

/** Parses the command line; throws on a bad call. */
export function parseArgs(argv) {
  const options = {
    part: 'a', build: true, keep: false, image: 'silexgis-pipeline-worker-check:local', appImage: 'silexgis-pipeline-worker-check-app:local', prefix: 'silexgis-worker-check', with: null, only: null,
  };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    const value = () => {
      const next = argv[++i];
      if (!next || next.startsWith('--')) throw new Error(`${arg} needs a value`);
      return next;
    };
    if (arg === '--no-build') options.build = false;
    else if (arg === '--keep') options.keep = true;
    else if (arg === '--image') options.image = value();
    else if (arg === '--app-image') options.appImage = value();
    else if (arg === '--part') {
      options.part = value();
      if (!Object.hasOwn(PARTS, options.part)) throw new Error(`--part takes ${Object.keys(PARTS).join(' or ')}`);
    } else if (arg === '--with') options.with = resolve(value());
    else if (arg === '--prefix') {
      options.prefix = value();
      if (!/^[a-z0-9][a-z0-9-]*$/.test(options.prefix)) throw new Error('--prefix takes lower-case letters, digits and hyphens');
    } else if (arg === '--only') {
      options.only = value().split(',').map(Number);
      if (options.only.some((n) => !Number.isInteger(n) || n < 1 || n > LAST_CHECK)) throw new Error(`--only takes numbers from 1 to ${LAST_CHECK}`);
    } else throw new Error(`unknown argument: ${arg}`);
  }
  const ofPart = PARTS[options.part].flatMap((letter) => SETUPS[letter]);
  const elsewhere = options.only?.filter((n) => !ofPart.includes(n)) ?? [];
  if (elsewhere.length > 0) throw new Error(`part ${options.part} has no check ${elsewhere.join(', ')}`);
  return options;
}

/**
 * The check's own compose file on top of the shipped one: the image under test in both of its
 * services, and the stand-in on the network the worker calls out on. `unconfirmed` tells the compile
 * service not to end what a killed compile leaves running.
 */
export function composeOverride({ image, steerPort, standIn, schemas, tokenSha256, stepType, unconfirmed = false }) {
  const services = {
    worker: { image },
    therion: { image, ...(unconfirmed ? { environment: { SILEXGIS__TherionService__EndLeftoverProcesses: 'false' } } : {}) },
    server: {
      image: NODE_IMAGE,
      command: ['node', '/standin/standin.mjs'],
      init: true,
      read_only: true,
      cap_drop: ['ALL'],
      security_opt: ['no-new-privileges:true'],
      mem_limit: '512m',
      networks: ['egress'],
      ports: [`127.0.0.1:${steerPort}:8081`],
      environment: {
        STANDIN_SCHEMAS: '/standin/schemas.json',
        STANDIN_TOKEN_SHA256: tokenSha256,
        STANDIN_STEP_TYPE: stepType,
        STANDIN_LEASE: '30',
        STANDIN_HEARTBEAT: '2',
        STANDIN_HOLD: '5',
      },
      volumes: [`${standIn}:/standin/standin.mjs:ro`, `${schemas}:/standin/schemas.json:ro`],
    },
  };
  // JSON is YAML, and quotes itself.
  return JSON.stringify({ services }, null, 2);
}

/**
 * The compose file on top of the shipped one when the application itself is what the worker calls:
 * its image as an installation without a compiler runs it, and its database on a network the worker
 * is not on.
 */
export function applicationOverride({ image, appImage, port, admin, databasePassword }) {
  return JSON.stringify({
    services: {
      worker: { image },
      therion: { image },
      db: {
        image: DATABASE_IMAGE,
        networks: ['installation'],
        environment: { POSTGRES_DB: 'silexgis', POSTGRES_USER: 'silexgis', POSTGRES_PASSWORD: databasePassword },
        healthcheck: { test: ['CMD-SHELL', 'pg_isready -h 127.0.0.1 -U silexgis -d silexgis'], interval: '2s', timeout: '3s', retries: 60 },
      },
      server: {
        image: appImage,
        cap_drop: ['ALL'],
        security_opt: ['no-new-privileges:true'],
        networks: ['installation', 'egress'],
        ports: [`127.0.0.1:${port}:8080`],
        depends_on: { db: { condition: 'service_healthy' } },
        environment: {
          SILEXGIS__Db__ConnectionString: `Host=db;Port=5432;Database=silexgis;Username=silexgis;Password=${databasePassword}`,
          SILEXGIS__PublicUrl: `http://127.0.0.1:${port}`,
          SILEXGIS__Admin__Email: admin.email,
          SILEXGIS__Admin__Password: admin.password,
          SILEXGIS__Files__Root: '/data/files',
          SILEXGIS__Keys__Path: '/data/keys',
          SILEXGIS__SurveyCompiler__Mode: 'none',
          SILEXGIS__Pipeline__Enabled: 'true',
          SILEXGIS__Pipeline__AllowLocalRepositories: 'true',
          SILEXGIS__Pipeline__PollInterval: '00:00:00',
          SILEXGIS__Pipeline__Workers__Enabled: 'true',
        },
      },
    },
    networks: { installation: {} },
  }, null, 2);
}

/** What is wrong with a build of the application whose every compile was to run at one worker; empty when nothing is. */
export function placementProblems(run, worker) {
  if (run.status !== 'succeeded') {
    const failed = run.steps.filter((s) => s.errorCode).map((s) => `${s.stepId} ${s.errorCode}`);
    return [`the build ended ${run.status}, ${run.errorCode ?? 'with no code'}: ${failed.join(', ') || 'no step says why'}`];
  }
  const compiles = run.steps.filter((s) => s.stepType.startsWith('therion.compile@'));
  const problems = compiles.length > 0 ? [] : ['the build has no compile'];
  for (const step of run.steps) {
    const wanted = compiles.includes(step) ? worker : null;
    if (step.worker !== wanted) problems.push(`${step.stepId} says it ran at ${step.worker ?? 'the server'}, not ${wanted ?? 'the server'}`);
  }
  return problems;
}

/** What is wrong with how a container is reached and what it may do; empty when nothing is. */
export function exposureProblems(name, inspect, networks, { internalOnly }) {
  const problems = [];
  // Asked for, and given: a container that is not running has only the first.
  const bindings = [inspect.HostConfig?.PortBindings, inspect.NetworkSettings?.Ports].flatMap((ports) => Object.entries(ports ?? {}));
  const published = new Set(bindings.filter(([, at]) => at?.length > 0).map(([port]) => port));
  for (const port of published) problems.push(`${name} publishes ${port}`);
  if (inspect.HostConfig?.PublishAllPorts) problems.push(`${name} publishes every port`);
  if (!inspect.HostConfig?.ReadonlyRootfs) problems.push(`${name} can write its own image`);
  const joined = Object.keys(inspect.NetworkSettings?.Networks ?? {});
  if (joined.length === 0) problems.push(`${name} is on no network of its own`);
  for (const network of joined) {
    if (internalOnly && networks.find((n) => n.Name === network)?.Internal !== true) problems.push(`${name} is on ${network}, which leads out`);
  }
  return problems;
}

/**
 * What a listing of the two volumes holds beyond what stands there between builds: a directory and
 * its lock for each running process, and the compile service's own folders.
 */
export function leftovers(listing) {
  const standing = [
    /^\/work\/tasks$/, /^\/work\/tasks\/p-[0-9a-f]{32}(\/lock)?$/,
    /^\/data\/compile-work\/(tar|path|\.volume-id)$/,
  ];
  return String(listing).split('\n').map((l) => l.trim()).filter(Boolean).filter((path) => !standing.some((s) => s.test(path)));
}

/** The processes of a compile among a container's: the launcher, Therion and what Therion starts. */
export function compileProcesses(top) {
  return String(top).split('\n').slice(1).map((l) => l.trim().split(/\s+/)).filter(([, comm]) => /^(silexgis-compil|therion|xtherion|pdf|tex|mpost|mf|cavern)/.test(comm ?? ''))
    .map(([pid, comm]) => ({ pid: Number(pid), comm }));
}

/** What is wrong with a build that should have gone well; empty when nothing is. */
export function buildProblems(task, wanted) {
  if (task.fail) return [`it was given up: ${task.fail.reason}, ${task.fail.code ?? ''} ${task.fail.message ?? ''}`];
  if (!task.complete) return ['nothing was reported'];
  const { result } = task.complete;
  const problems = [];
  if (result?.status !== 'ok') {
    const said = String(task.log ?? '').split('\n').filter((l) => /error/i.test(l)).slice(-2).join(' / ');
    return [`its result says ${result?.status}, ${result?.errorCode}: ${said}`];
  }
  const sent = Object.keys(task.outputs);
  for (const ending of wanted) if (!sent.some((path) => path.endsWith(ending))) problems.push(`no ${ending} was sent back`);
  const named = new Set((result?.outputs ?? []).map((o) => o.path));
  for (const path of sent) if (!named.has(path)) problems.push(`${path} was sent and the result does not name it`);
  return problems;
}

/** The files two builds sent that are not the same bytes; a compile's log holds its times, so it is left out. */
export function unlikeOutputs(one, other) {
  const names = [...new Set([...Object.keys(one), ...Object.keys(other)])].filter((path) => !path.endsWith('.log')).sort();
  return names.filter((path) => one[path]?.sha256 !== other[path]?.sha256);
}

// ---------------------------------------------------------------------------------------------
// Commands.

const children = new Set();

/** Runs a command to its end or its limit; never throws. `code` is null for one that was ended. */
function run(command, args, { input, seconds = 60, env = process.env } = {}) {
  return new Promise((done) => {
    const child = spawn(command, args, { env, stdio: ['pipe', 'pipe', 'pipe'] });
    children.add(child);
    const out = [];
    const err = [];
    let late = false;
    const limit = setTimeout(() => {
      late = true;
      child.kill('SIGKILL');
    }, seconds * 1000);
    child.stdout.on('data', (d) => out.push(d));
    child.stderr.on('data', (d) => err.push(d));
    child.stdin.on('error', () => {});
    child.stdin.end(input ?? '');
    const end = (code, more = '') => {
      clearTimeout(limit);
      children.delete(child);
      done({ code, late, stdout: Buffer.concat(out).toString('utf8'), stderr: Buffer.concat(err).toString('utf8') + more });
    };
    child.on('error', (e) => end(null, e.message));
    child.on('close', (code) => end(code));
  });
}

const docker = (args, options) => run('docker', args, options);

/** Runs a command that has to work. */
async function must(what, promise) {
  const ran = await promise;
  if (ran.code !== 0) throw new Error(`${what} ${ran.late ? 'took too long' : `ended with ${ran.code}`}: ${(ran.stderr || ran.stdout).trim().slice(-600)}`);
  return ran.stdout;
}

/** Waits until `look` answers something true, and answers that; throws, naming `what`, after `seconds`. */
async function until(what, seconds, look, every = 300) {
  const end = Date.now() + seconds * 1000;
  for (;;) {
    const seen = await look();
    if (seen) return seen;
    if (Date.now() > end) throw new Error(`not within ${seconds} s: ${what}`);
    await pause(every);
  }
}

function freePort() {
  return new Promise((done, fail) => {
    const server = createServer();
    server.once('error', fail);
    server.listen(0, '127.0.0.1', () => {
      const { port } = server.address();
      server.close(() => done(port));
    });
  });
}

function need(condition, what) {
  if (!condition) throw new Error(what);
}

const none = (problems) => need(problems.length === 0, problems.join('; '));

// ---------------------------------------------------------------------------------------------
// The invented builds.

/** The request the recorded conversation gives a worker, so its form is the one the server's tests hold. */
const recorded = JSON.parse(readFileSync(join(workersDir, 'conversations', 'complete.json'), 'utf8'))
  .exchanges.map((e) => e.answer?.body?.task?.request).find(Boolean);

const EXPORTS = { lox: '.lox', '3d': '.3d', 'plan-pdf': '.pdf', 'plan-svg': '.svg', sql: '.sql' };

/** One build of the invented survey, with a configuration of its own or the fixture's. */
function build(name, more = {}, config = null) {
  const files = readdirSync(fixtureDir).sort().map((file) => ({ name: file, data: readFileSync(join(fixtureDir, file)) }));
  if (config) files.find((f) => f.name === 'spike.thconfig').data = Buffer.from(config);
  // A table and no model for a configuration of its own: what is asked for is written after that one's
  // exports, and a model written last is not always recognised in Therion's log.
  const exports = config ? ['sql'] : Object.keys(EXPORTS);
  return {
    name,
    ...more,
    request: {
      ...recorded,
      attemptId: undefined,
      parameters: {
        ...recorded.parameters,
        thconfig: 'spike.thconfig',
        scale: 200,
        exports,
        outputIds: Object.fromEntries(exports.map((e) => [e, e])),
        ownExports: config !== null,
        take: [],
      },
    },
    inputs: [
      { port: 'source', kind: 'git.snapshot', path: 'source.tar', bytes: writeTar(files).toString('base64') },
      { port: 'inputs', kind: 'therion.inputs', path: 'inputs.json', bytes: Buffer.from('{"invented":true}\n').toString('base64') },
    ],
  };
}

const endless = (name, more) => build(name, more, endlessConfig(false));

/** A project whose map tells TeX to run a program that opens a connection. */
function reaching(name, address) {
  const config = [
    'encoding utf-8', 'source spike.th', 'layout reaching', '  code tex-map',
    `    \\immediate\\write18{bash -c "exec 3<>/dev/tcp/${address}/8080"}`,
    '  endcode', 'endlayout', 'export map -projection plan -fmt pdf -layout reaching -o reaching.pdf', '',
  ].join('\n');
  return build(name, { for: 'service' }, config);
}

// ---------------------------------------------------------------------------------------------
// One set-up: a worker, a compiler and a stand-in.

class SetUp {
  constructor(options, letter, runId) {
    this.options = options;
    this.letter = letter;
    this.project = `${options.prefix}-${runId}-${letter}`;
    this.folder = join(scratchRoot, `${runId}-${letter}`);
    this.token = `sgw_${randomBytes(32).toString('base64url')}`;
    this.stepType = recorded.type;
  }

  compose(args, options = {}) {
    // Only the file made here says how it is set up: a variable of the caller's would win over it.
    const env = Object.fromEntries(Object.entries(process.env).filter(([name]) => !/^SILEXGIS/i.test(name)));
    const files = [join(repoRoot, 'deploy', 'docker-compose.worker.yml'), join(this.folder, 'compose.json')];
    if (this.options.with) files.push(this.options.with);
    return docker(['compose', '-p', this.project, '--env-file', join(this.folder, 'env'), ...files.flatMap((f) => ['-f', f]), ...args], { ...options, env });
  }

  /** The files the containers are started from; `override` is the compose file on top of the shipped one. */
  prepare(override) {
    // The folder is this account's alone; the token's file in it must be readable by the container's.
    mkdirSync(this.folder, { recursive: true, mode: 0o700 });
    chmodSync(this.folder, 0o700);
    this.tokenFile = join(this.folder, 'token');
    writeFileSync(join(this.folder, 'env'), [
      'SILEXGIS__Worker__Server=http://server:8080',
      'SILEXGIS__Worker__AllowInsecureServer=true',
      'SILEXGIS__SurveyCompiler__Mode=service',
      `SILEXGIS__SurveyCompiler__ServiceSecret=${randomBytes(24).toString('hex')}`,
      `SILEXGIS_WORKER_TOKEN_FILE=${this.tokenFile}`,
      '',
    ].join('\n'), { mode: 0o600 });
    writeFileSync(join(this.folder, 'compose.json'), override, { mode: 0o600 });
  }

  giveToken() {
    writeFileSync(this.tokenFile, `${this.token}\n`, { mode: 0o444 });
  }

  /** Learns which containers run the services named. */
  async find(services) {
    this.containers ??= {};
    for (const service of services) {
      const [id] = (await must(`finding ${service}`, this.compose(['ps', '-a', '-q', service]))).trim().split('\n');
      need(id, `there is no container of ${service}`);
      this.containers[service] = id;
    }
  }

  async start() {
    this.steerPort = await freePort();
    this.prepare(composeOverride({
      image: this.options.image,
      steerPort: this.steerPort,
      standIn: join(repoRoot, 'scripts', 'pipeline-worker-standin.mjs'),
      schemas: join(workersDir, 'worker-protocol-v1.schemas.json'),
      tokenSha256: createHash('sha256').update(this.token).digest('hex'),
      stepType: this.stepType,
      unconfirmed: this.letter === 'c',
    }));
    this.giveToken();
    await must('starting the containers', this.compose(['up', '-d', '--no-build'], { seconds: 150 }));
    await this.find(['worker', 'therion', 'server']);
    await until('the stand-in answers', 30, () => this.state().catch(() => null));
    await this.untilHealth('healthy', 60);
  }

  async stop() {
    await this.compose(['down', '-v', '--remove-orphans', '-t', '5'], { seconds: 90 });
    rmSync(this.folder, { recursive: true, force: true });
  }

  async steer(method, path, body) {
    const answer = await fetch(`http://127.0.0.1:${this.steerPort}${path}`, {
      method, body: body === undefined ? undefined : JSON.stringify(body), signal: AbortSignal.timeout(10_000),
    });
    const said = await answer.json();
    need(answer.ok, `the stand-in answered ${answer.status} to ${path}: ${said.error ?? ''}`);
    return said;
  }

  state() {
    return this.steer('GET', '/state');
  }

  async offer(task) {
    return (await this.steer('POST', '/tasks', task)).id;
  }

  async task(id) {
    return (await this.state()).tasks.find((t) => t.id === id);
  }

  heartbeats(id, heartbeats) {
    return this.steer('POST', `/tasks/${id}`, { heartbeats });
  }

  untilReported(id, seconds) {
    return until(`the build ${id} is reported`, seconds, async () => {
      const task = await this.task(id);
      return task.state === 'reported' && task;
    });
  }

  /** What the stand-in found wrong so far; each is told once. */
  async problems() {
    const { problems } = await this.state();
    const fresh = problems.slice(this.told ?? 0);
    this.told = problems.length;
    return fresh;
  }

  inside(service, command, options = {}) {
    const { as = [], ...rest } = options;
    return docker(['exec', '-i', ...as, this.containers[service], ...command], rest);
  }

  /** The worker's program, a second process of it beside the one that runs. */
  worker(args, options) {
    return this.inside('worker', ['silexgis-worker', ...args], options);
  }

  async inspect(service) {
    return JSON.parse(await must(`inspecting ${service}`, docker(['inspect', this.containers[service]])))[0];
  }

  async compiling(service = 'therion') {
    return compileProcesses(await must('listing processes', docker(['top', this.containers[service], '-eo', 'pid,comm'])));
  }

  /** Everything on the two volumes, as the worker's container sees them. */
  async volumes() {
    return must('listing the volumes', this.inside('worker', ['find', '/work', '/data/compile-work', '-mindepth', '1']));
  }

  untilTexRuns(id) {
    return until('TeX runs', 60, async () => {
      const task = await this.task(id);
      need(task.state !== 'reported', `the build ended before it was to: ${JSON.stringify(task.fail ?? task.complete?.result?.error ?? null)}`);
      return (await this.compiling()).some((p) => /tex|mpost/.test(p.comm));
    });
  }

  /** No file of a build on a volume and no process of one, soon. */
  async untilClean(after) {
    let left = [];
    let running = [];
    await until('', 30, async () => {
      left = leftovers(await this.volumes());
      running = await this.compiling();
      return left.length === 0 && running.length === 0;
    }).catch(() => {
      throw new Error(`${after}, still there: ${[...left.slice(0, 5), ...running.map((p) => `process ${p.comm}`)].join(', ')}`);
    });
  }

  untilHealth(wanted, seconds) {
    return until(`the worker is ${wanted}`, seconds, async () => {
      const { stdout } = await docker(['inspect', '-f', '{{.State.Health.Status}}', this.containers.worker]);
      return stdout.trim() === wanted;
    }, 1000);
  }
}

/** The same worker and compiler with the application in the stand-in's place, and an administrator signed in to it. */
class ApplicationSetUp extends SetUp {
  async start() {
    const port = await freePort();
    const base = `http://127.0.0.1:${port}`;
    const admin = { email: 'worker-check-admin@invented.local', password: `Invented-${randomBytes(12).toString('hex')}` };
    this.prepare(applicationOverride({
      image: this.options.image, appImage: this.options.appImage, port, admin, databasePassword: randomBytes(24).toString('hex'),
    }));
    // The token's file has to be there for the compose file to be read at all; what is in it comes later.
    writeFileSync(this.tokenFile, '', { mode: 0o644 });
    await must('starting the application', this.compose(['up', '-d', '--no-build', 'server'], { seconds: 200 }));
    await this.find(['server']);
    await until('the application answers', 180, async () => {
      if ((await this.inspect('server')).State.Running) return fetch(`${base}/health/ready`).then((r) => r.ok, () => false);
      const { stdout, stderr } = await docker(['logs', '--tail', '20', this.containers.server]);
      throw new Error(`the application ended: ${`${stdout}${stderr}`.trim().slice(-600)}`);
    }, 1000);
    this.client = await signIn(base, { ...admin, redirect: `${base}/auth/callback` });

    this.name = `Invented machine #${randomBytes(2).toString('hex')}`;
    const issued = await this.client.json('POST', '/api/v1/admin/pipeline-workers', {
      name: this.name, capabilities: ['therion'], operatorUserId: null, exactLocations: false, sandboxAttested: true, onDemand: false,
    }, [201]);
    this.token = issued.token;
    this.giveToken();
    await must('starting the worker', this.compose(['up', '-d', '--no-build'], { seconds: 150 }));
    await this.find(['worker', 'therion']);
    await this.untilHealth('healthy', 60);
  }

  /** An invented project committed inside the application's container, by the account that will read it. */
  async repository() {
    const at = '/tmp/invented-repository';
    const files = Object.entries(projectFiles(1)).map(([name, text]) => ({ name, data: Buffer.from(text) }));
    await must('making the repository', this.inside('server', ['sh', '-ec',
      `mkdir ${at} && cd ${at} && tar -x && git init -q -b main && git add -A `
        + '&& git -c user.name="Invented Author" -c user.email=author@invented.local commit -q -m "invented survey"'],
    { as: ['-e', 'HOME=/tmp'], input: writeTar(files) }));
    return `file://${at}`;
  }
}

// ---------------------------------------------------------------------------------------------
// The checks. Each answers a line about what it saw, or throws what is wrong.

/** The files, and the environments and command lines, of a container that hold `text`, read as root with every capability. */
async function placesOf(setUp, service, text) {
  const root = ['-u', '0', '--privileged'];
  // The text goes in on the standard input: on a command line it would be found there.
  const files = await setUp.inside(service, ['sh', '-c',
    'grep -rlaF --devices=skip -f - $(find / -mindepth 1 -maxdepth 1 ! -type l ! -name proc ! -name sys)'], { as: root, input: `${text}\n`, seconds: 120 });
  const processes = await setUp.inside(service, ['sh', '-c',
    'grep -laF -f - /proc/[0-9]*/environ /proc/[0-9]*/cmdline'], { as: root, input: `${text}\n` });
  for (const [what, ran] of [['files', files], ['processes', processes]]) {
    // 1 is "nowhere"; 2 is a file that could not be read, which is all right only for one that went meanwhile.
    const unread = ran.stderr.split('\n').filter((l) => l && !/No such (file|process)/.test(l));
    need(!ran.late && unread.length === 0 && (ran.code === 0 || ran.code === 1 || ran.stderr !== ''),
      `the ${what} of ${service} could not be searched: ${unread[0] ?? `exit ${ran.code}`}`);
  }
  return [...files.stdout.split('\n'), ...processes.stdout.split('\n')].filter(Boolean);
}

const checks = {
  1: { seconds: 60, about: 'the containers are closed', async run(s) {
    const networks = JSON.parse(await must('inspecting the networks', docker(['network', 'inspect', ...new Set(
      (await Promise.all(['worker', 'therion'].map((n) => s.inspect(n)))).flatMap((i) => Object.keys(i.NetworkSettings.Networks)))])));
    const problems = [];
    for (const service of ['worker', 'therion']) {
      const inspect = await s.inspect(service);
      const status = await must('reading a status', s.inside(service, ['cat', '/proc/1/status']));
      problems.push(...exposureProblems(service, inspect, networks, { internalOnly: service === 'therion' }));
      problems.push(...hardeningProblems(inspect, status).map((p) => `${service}: ${p}`));
    }
    none(problems);
    return 'no port, no way out for the compiler, read-only, no capability';
  } },

  2: { seconds: 240, about: 'a build goes round', async run(s) {
    const ids = [await s.offer(build('first', { for: 'service' })), await s.offer(build('second', { for: 'service' }))];
    let inTherion = false;
    let inWorker = false;
    await until('both builds are reported', 200, async () => {
      inTherion ||= (await s.compiling()).some((p) => p.comm === 'therion');
      inWorker ||= (await s.compiling('worker')).length > 0;
      const { tasks } = await s.state();
      return ids.every((id) => tasks.find((t) => t.id === id).state === 'reported');
    }, 50);
    const [first, second] = await Promise.all(ids.map((id) => s.task(id)));
    none([first, second].flatMap((t) => buildProblems(t, [...Object.values(EXPORTS), 'therion.log', '.thconfig']).map((p) => `the ${t.name} build: ${p}`)));
    none(await s.problems());
    need(inTherion, 'Therion was never seen in the container for it');
    need(!inWorker, 'a compile ran in the worker\'s container');
    need(/therion/i.test(first.outputs['therion.log']?.text ?? first.log), 'the log is not Therion\'s');
    need(first.log.length > 0, 'nothing of the log came while the build ran');
    const unlike = unlikeOutputs(first.outputs, second.outputs);
    need(unlike.length === 0, `not the same the second time: ${unlike.join(', ')}`);
    return `${Object.keys(first.outputs).length} files sent back, the same twice`;
  } },

  3: { seconds: 240, about: 'the token is with the worker only', async run(s) {
    const [inTherion, inWorker, readable] = await Promise.all([
      placesOf(s, 'therion', s.token), placesOf(s, 'worker', s.token), placesOf(s, 'therion', 'SILEXGIS__TherionService__')]);
    need(inTherion.length === 0, `the compiler's container holds it: ${inTherion.join(', ')}`);
    need(!JSON.stringify(await s.inspect('therion')).includes(s.token), 'docker inspect shows it for the compiler\'s container');
    need(!JSON.stringify(await s.inspect('worker')).includes(s.token), 'docker inspect shows it for the worker\'s container');
    for (const service of ['worker', 'therion', 'server']) {
      const logs = await docker(['logs', s.containers[service]]);
      need(!`${logs.stdout}${logs.stderr}`.includes(s.token), `the log of ${service} holds it`);
    }
    need(inWorker.some((p) => p.startsWith('/run/secrets/')), 'the control failed: the search does not find it in the worker either');
    need(inWorker.every((p) => p.startsWith('/run/secrets/')), `the worker holds it elsewhere than in its file: ${inWorker.join(', ')}`);
    need(readable.some((p) => p.endsWith('/environ')), 'the control failed: the environments of the compiler\'s container were not read');
    return 'found in the worker\'s own file and nowhere else';
  } },

  4: { seconds: 180, about: 'a compile reaches nothing', async run(s) {
    const address = Object.values((await s.inspect('server')).NetworkSettings.Networks)[0].IPAddress;
    const own = Object.values((await s.inspect('therion')).NetworkSettings.Networks).map((n) => n.IPAddress);
    const connect = ['timeout', '5', 'bash', '-c', `exec 3<>/dev/tcp/${address}/8080`];
    const fromWorker = await s.inside('worker', connect);
    need(fromWorker.code === 0, `the control failed: the worker does not reach the stand-in: ${fromWorker.stderr.trim()}`);
    need((await s.inside('therion', connect)).code !== 0, 'a program in the compiler\'s container reaches the stand-in');
    const routes = await must('reading the routes', s.inside('therion', ['cat', '/proc/net/route']));
    need(!routes.split('\n').some((l) => l.split(/\s+/)[1] === '00000000'), 'the compiler\'s container has a way out to every address');

    const rw = '/tmp/worker-check';
    await must('making a folder', s.inside('therion', ['mkdir', '-p', rw]));
    const { args } = launcherArgs({ name: 'reach', rw, timeout: 10 });
    const still = await s.inside('therion', [LAUNCHER, ...args, '--', '/bin/true']);
    need(still.code === 0, `the control failed: the launcher runs nothing: ${still.stderr.trim()}`);
    need((await s.inside('therion', [LAUNCHER, ...args, '--', ...connect])).code !== 0, 'a program under the launcher reaches the stand-in');

    const task = await s.untilReported(await s.offer(reaching('reaching', address)), 90);
    none(buildProblems(task, ['.sql', 'therion.log']).map((p) => `the build whose TeX is told to reach out: ${p}`));
    need(/runsystem\(bash/.test(task.outputs['therion.log'].text), 'the control failed: TeX was never told to run a program');
    none(await s.problems());
    const { addresses } = await s.state();
    need(addresses.length > 0 && !addresses.some((a) => own.includes(a)), `the stand-in was called from the compiler's container: ${addresses.join(', ')}`);
    return 'neither a program in its container, nor one under the launcher, nor TeX';
  } },

  5: { seconds: 400, about: 'nothing is left of a build', async run(s) {
    await s.untilReported(await s.offer(build('plain', { for: 'service' })), 90);
    await s.untilClean('after a build');

    const cancelled = await s.offer(endless('cancelled', { for: 'service', leaseSeconds: 30, heartbeatSeconds: 2 }));
    await s.untilTexRuns(cancelled);
    need(leftovers(await s.volumes()).length > 0, 'the control failed: no file of a build is seen while it compiles');
    await s.heartbeats(cancelled, 'cancel');
    await until('the worker asks and is told of the cancel', 30, async () => (await s.task(cancelled)).closedAs === 'cancelled');
    await s.untilClean('after a cancelled build');

    const quiet = await s.offer(endless('unanswered', { for: 'service', leaseSeconds: 20, heartbeatSeconds: 4 }));
    await s.untilTexRuns(quiet);
    await s.heartbeats(quiet, 'silent');
    await until('the lease runs out', 60, async () => (await s.task(quiet)).closedAs === 'expired');
    await s.untilClean('after a lease that ran out');

    // Time for a late word, had one been coming; then none may have been said.
    await pause(5000);
    const { tasks, calls } = await s.state();
    const [told, expired] = [cancelled, quiet].map((id) => tasks.find((t) => t.id === id));
    need(told.afterTheEnd.length === 0, `sent after the cancel: ${told.afterTheEnd.join(', ')}`);
    const late = calls.filter((c) => c.path.includes(quiet) && c.at > expired.leaseUntil + 1000);
    need(late.length === 0, `sent after the lease ran out: ${late.map((c) => `${c.method} ${c.path.split('/').pop()}`).join(', ')}`);
    none(await s.problems());
    return 'after an end, a cancel and a lease that ran out';
  } },

  6: { seconds: 200, about: 'one build at a time, and what waits', async run(s) {
    const wanted = async (what, ran, code) => {
      const { code: got, late, stderr } = await ran;
      need(got === code, `${what} ${late ? 'did not end' : `ended with ${got}`}, not ${code}: ${stderr.trim().split('\n').pop()}`);
    };
    const id = await s.offer(build('on demand', { for: 'once' }));
    await wanted('waiting, with a build there', s.worker(['waiting']), 0);
    await wanted('--once, with a build there', s.worker(['--once'], { seconds: 90 }), 0);
    none(buildProblems(await s.task(id), ['.lox']));
    await wanted('waiting, with nothing there', s.worker(['waiting']), 10);
    const started = Date.now();
    await wanted('--once, with nothing there', s.worker(['--once', '--wait', '3']), 0);
    need(Date.now() - started < 30_000, '--once stayed long after the wait it was given');

    const other = '/tmp/another-token';
    await must('writing another token', s.inside('worker', ['sh', '-c', `cat > ${other}`], { input: `sgw_${randomBytes(32).toString('base64url')}\n` }));
    await wanted('--once, with a token the server refuses', s.worker(['--once', '--wait', '0'], { as: ['-e', `SILEXGIS__Worker__TokenFile=${other}`] }), 3);
    none(await s.problems());
    return '--once ended with 0, 0 and 3; waiting with 0 and 10';
  } },

  7: { seconds: 120, about: 'what check says', async run(s) {
    const shipped = await s.worker(['check']);
    need(shipped.code === 0 && /^\s*therion:\s+offered$/m.test(shipped.stdout), `in the shipped set-up it ended with ${shipped.code} and said: ${shipped.stdout}${shipped.stderr}`);
    const alone = await s.worker(['check'], { as: ['-e', 'SILEXGIS__SurveyCompiler__Mode=local'] });
    need(alone.code === 1 && /^\s*therion:\s+not offered: it does not confine/m.test(alone.stdout), `compiling by itself it ended with ${alone.code} and said: ${alone.stdout}${alone.stderr}`);
    const { announcements } = await s.state();
    need(announcements.at(-1).runner.confined === false, 'compiling by itself it announced that it confines');
    none(await s.problems());
    return 'offered as shipped; compiling by itself "does not confine"';
  } },

  8: { seconds: 360, about: 'its health follows the server', async run(s) {
    await s.untilHealth('healthy', 60);
    await s.steer('POST', '/answering', { answering: false });
    const since = Date.now();
    await s.untilHealth('unhealthy', 200);
    const after = Math.round((Date.now() - since) / 1000);
    need(after >= 90, `it was called unhealthy after ${after} s without an answer`);
    await s.steer('POST', '/answering', { answering: true });
    await s.untilHealth('healthy', 120);
    none(await s.problems());
    return `unhealthy ${after} s after the last answer, healthy again after the next`;
  } },

  9: { seconds: 240, about: 'without its compiler it asks for nothing', async run(s) {
    await must('stopping the compiler', docker(['stop', '-t', '10', s.containers.therion]));
    const away = 'The compiler does not answer';
    await until('the worker notices', 60, async () => (await docker(['logs', s.containers.worker])).stderr.includes(away));
    const noticed = (await s.state()).now;
    const id = await s.offer(build('waits for the compiler', { for: 'service' }));
    const said = await s.worker(['check']);
    need(said.code === 1 && /does not answer/.test(said.stdout), `check ended with ${said.code} and said: ${said.stdout}${said.stderr}`);
    await pause(15_000);
    const { calls } = await s.state();
    need(!calls.some((c) => c.path.endsWith('/claim') && c.at > noticed), 'it asked for work without a compiler');
    need((await s.task(id)).state === 'offered', 'it took a build without a compiler');
    await must('starting the compiler', docker(['start', s.containers.therion]));
    none(buildProblems(await s.untilReported(id, 120), ['.lox']));
    none(await s.problems());
    return 'no claim while it was away; the build taken once it was back';
  } },

  10: { seconds: 400, about: 'a build whose end nobody can confirm', async run(s) {
    const folderOf = async (id) => (await s.volumes()).split('\n').find((l) => new RegExp(`^/work/tasks/p-[0-9a-f]{32}/${id.replace(/-/g, '-?')}$`).test(l));
    const has = async (path) => (await s.volumes()).split('\n').includes(path);
    const id = await s.offer(endless('killed', { for: 'service' }));
    await s.untilTexRuns(id);
    const folder = await folderOf(id);
    need(folder, 'the folder of a build at work was not found');
    // The launcher is what ends a compile's processes and tells that they are gone.
    await must('killing the launcher', s.inside('therion', ['sh', '-c',
      'n=0; for p in /proc/[0-9]*; do case "$(cat $p/comm 2>/dev/null)" in silexgis-compil*) kill -9 "${p#/proc/}" && n=1;; esac; done; [ $n = 1 ]']));
    const task = await s.untilReported(id, 90);
    need(task.fail?.reason === 'unsettled', `it was reported as ${JSON.stringify(task.fail ?? task.complete?.result?.error)}`);
    need((await s.compiling()).length > 0, 'the control failed: nothing of the compile was left running');
    // Beside the folder, not in it: what still runs in there could put a link in its place.
    const marked = async () => (await has(folder)) && (await has(`${folder}.unsettled`));
    need(await marked(), 'its folder was not kept, marked');
    need((await s.volumes()).split('\n').some((l) => /^\/data\/compile-work\/(tar|path)\/[^/]+\/./.test(l)), 'where it compiled was cleared under it');

    await must('restarting the worker', docker(['restart', '-t', '30', s.containers.worker]));
    await s.untilHealth('healthy', 60);
    const sweep = () => must('a second process', s.worker(['--once', '--wait', '0']));
    await sweep();
    need(await marked(), 'a later process removed its folder while it was young');
    await must('making it look old', s.inside('worker', ['touch', '-d', '30 days ago', `${folder}.unsettled`]));
    await sweep();
    need(!(await has(folder)) && !(await has(`${folder}.unsettled`)), 'its folder or its mark was still there once it was old');

    const running = await s.offer(endless('a sibling\'s', { for: 'service' }));
    // What the killed compile left still runs, so that TeX runs says nothing of this build: its folder does.
    const held = await until('the other build is at work', 60, async () => {
      const at = await folderOf(running);
      return at && (await has(`${at}/in/source/source.tar`)) && at;
    });
    await must('making it look old', s.inside('worker', ['find', dirname(held), '-exec', 'touch', '-d', '30 days ago', '{}', '+']));
    await sweep();
    need(await has(`${held}/in/source/source.tar`), 'the folder of a build another process works on was cleared');
    need((await s.task(running)).state === 'claimed', 'the build another process works on was ended');
    await s.heartbeats(running, 'cancel');
    await until('its folder goes with it', 40, async () => !(await has(held)));
    none(await s.problems());
    return 'given up as unsettled, kept while young, removed when old; a sibling\'s left alone';
  } },

  11: { seconds: 400, about: 'a build of the application', async run(s) {
    const { client } = s;
    const [type] = await client.json('GET', '/api/v1/cave-types');
    const cave = await client.json('POST', '/api/v1/caves', {
      name: 'Invented worker cave', caveTypeId: type.id, visibility: 'authenticated', locationProtected: false,
      explorationStatus: 'Unknown', isShowCave: false,
    }, [201]);
    const link = await client.json('POST', `/api/v1/caves/${cave.id}/pipeline-projects`, {
      name: 'Invented repository', repositoryUrl: await s.repository(), branch: 'main', username: null, token: null,
      clearToken: false, watching: false, definition: linkDefinition(),
    }, [201]);
    const { id } = await client.json('POST', `/api/v1/pipeline-projects/${link.id}/builds`, {}, [202]);
    const at = `/api/v1/pipeline-runs/${id}`;

    const seen = new Set();
    const run = await until('the build ends', 300, async () => {
      for (const service of ['therion', 'worker', 'server']) if ((await s.compiling(service)).length > 0) seen.add(service);
      const now = await client.json('GET', at);
      return now.finishedAt && now;
    }, 50);
    none(placementProblems(run, s.name));
    need(seen.has('therion'), 'Therion was never seen in the worker\'s compiler container');
    need(seen.size === 1, `a compile ran in the container of ${[...seen].filter((n) => n !== 'therion').join(' and ')} too`);

    const compiles = run.steps.filter((step) => step.worker);
    const log = await client.text(`${at}/steps/${encodeURIComponent(compiles[0].stepId)}/log`);
    need(/therion/i.test(log), 'the log the application keeps of the compile is not Therion\'s');
    const models = (await client.json('GET', `${at}/artefacts`)).filter((a) => a.path.endsWith('.lox') && a.available);
    need(models.length > 0, 'the model is not among the results');
    for (const model of models) {
      need(model.sizeBytes > 0 && (await client.sha(`${at}/artefacts/${model.id}`)) === model.sha256, `${model.path} does not read back as the build recorded it`);
    }
    await s.untilClean('after the build');
    return `${compiles.length} compiles at "${s.name}", ${models.length} model read back`;
  } },
};

// ---------------------------------------------------------------------------------------------

/** The end of a check: its answer, or the failure of one that is still at it when its time is up. */
function within(seconds, work) {
  let limit;
  const late = new Promise((_, fail) => {
    limit = setTimeout(() => fail(Object.assign(new Error(`not done within ${seconds} s`), { late: true })), seconds * 1000);
  });
  return Promise.race([work, late]).finally(() => clearTimeout(limit));
}

async function main() {
  const options = parseArgs(process.argv.slice(2));
  if (process.platform !== 'linux') {
    console.log('pipeline-worker-check: needs Linux and Docker; nothing was checked.');
    return 0;
  }

  const runId = randomBytes(3).toString('hex');
  const images = [[options.image, join('deploy', 'therion', 'Dockerfile')]];
  if (options.part === 'b') images.push([options.appImage, join('server', 'Dockerfile')]);
  for (const [image, dockerfile] of images) {
    if (!options.build) {
      await must(`finding the image ${image}`, docker(['image', 'inspect', '-f', '{{.Id}}', image]));
      continue;
    }
    const args = ['docker', 'build', '-f', join(repoRoot, dockerfile), '-t', image, join(repoRoot, 'server')];
    const locked = existsSync(dirname(heavyLock));
    console.log(`building ${image}${locked ? ', once the heavy lock is free' : ''}`);
    await must('building the image', locked ? run('flock', ['-o', heavyLock, 'nice', '-n', '19', ...args], { seconds: 7200 }) : run(args[0], args.slice(1), { seconds: 7200 }));
  }
  const beside = options.part === 'b' ? DATABASE_IMAGE : NODE_IMAGE;
  await must(`finding ${beside}`, docker(['image', 'inspect', '-f', '{{.Id}}', beside]).then((r) => (r.code === 0 ? r : docker(['pull', '-q', beside], { seconds: 600 }))));

  let failed = 0;
  const report = (number, passed, what) => {
    failed += passed ? 0 : 1;
    console.log(`${passed ? 'PASS' : 'FAIL'} ${String(number).padStart(2)}  ${checks[number].about}: ${what}`);
  };
  const setUps = [];
  async function runSetUp(letter, wanted) {
    const setUp = new (letter === 'app' ? ApplicationSetUp : SetUp)(options, letter, runId);
    setUps.push(setUp);
    const left = [...wanted];
    try {
      await within(letter === 'app' ? 500 : 240, setUp.start());
      while (left.length > 0) {
        const number = left[0];
        const started = Date.now();
        try {
          const saw = await within(checks[number].seconds, checks[number].run(setUp));
          report(number, true, `${saw} (${Math.round((Date.now() - started) / 1000)} s)`);
        } catch (e) {
          report(number, false, e.message);
          if (e.late) {
            left.shift();
            throw new Error(`check ${number} never ended`);
          }
        }
        left.shift();
      }
    } catch (e) {
      for (const number of left) report(number, false, `not reached: ${e.message}`);
    }
  }

  const clean = async () => {
    for (const child of children) child.kill('SIGKILL');
    if (!options.keep) await Promise.all(setUps.map((s) => s.stop()));
  };
  let ending = false;
  const giveUp = async (why) => {
    if (ending) return;
    ending = true;
    console.log(`pipeline-worker-check: ${why}`);
    await clean();
    process.exit(1);
  };
  for (const signal of ['SIGINT', 'SIGTERM']) process.on(signal, () => giveUp('stopped'));
  const limit = setTimeout(() => giveUp(`not done within ${RUN_MINUTES} minutes`), RUN_MINUTES * 60_000);

  await Promise.all(PARTS[options.part].map((letter) => {
    const wanted = SETUPS[letter].filter((n) => !options.only || options.only.includes(n));
    return wanted.length > 0 ? runSetUp(letter, wanted) : null;
  }));
  clearTimeout(limit);
  if (ending) return 1;
  ending = true;
  await clean();
  if (options.keep) console.log(`kept: ${setUps.map((s) => `${s.project} (${s.folder})`).join(', ')}`);
  else if (options.build) await docker(['image', 'rm', ...images.map(([image]) => image)]);
  console.log(failed === 0 ? 'pipeline-worker-check: every check passed' : `pipeline-worker-check: ${failed} failed`);
  return failed === 0 ? 0 : 1;
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  // Ended outright: a check past its limit may still have a wait of its own open.
  main().then((code) => process.exit(code), (e) => {
    console.error(`pipeline-worker-check: ${e.message}`);
    process.exit(1);
  });
}
