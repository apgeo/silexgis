// SPDX-License-Identifier: AGPL-3.0-or-later

// A repository published into a cave for real: the survey compiler's container started as the
// compiler overlay starts it, the application started on this machine against a database of its
// own, and an invented two-target Therion project in a git repository of this machine linked to a
// cave, built, published, changed, published again and rolled back, and then given a third target
// that exports the survey's database for the reading of its people and sessions — each through the
// routes a person's browser calls. One PASS or FAIL line per step, and a non-zero exit when any failed.
//
// The integration tests cannot make these checks: they publish with stand-in writers and compile
// with stand-ins. Whether a real compile's model and drawings land in the cave's things — the
// model keeping its id from one publication to the next, the drawing's document taking a new
// revision, "latest" answering the bytes the publication wrote — is only seen here. Run by hand
// after a change to publishing or to what a build records; not in hosted CI, which has no compiler.
//
// Steps:
//   1  build: the first commit builds, and its release holds the model and both targets' plans
//   2  publish: release 1 is published; the north model, the north plan and the south plan each
//      get a thing of the cave, and "latest" of each answers the release's bytes
//   3  change: a commit that lengthens both surveys builds release 2; publishing it keeps the
//      model's id, gives each plan's document one more revision, and "latest" answers release 2
//   4  roll back: release 1 published again as a rollback keeps the model's id, gives each plan's
//      document one more revision, and "latest" answers release 1's bytes again
//   5  data: a commit whose pipeline file adds a target exporting the survey's database as UTF-8
//      (`export database -o survey.sql -enc utf-8`, published to `data`) builds a release with that
//      file; published, the reading is asked and not allowed until a person allows it; allowed, the
//      export is read, and the people and sessions read are the survey's team, a name with a
//      Romanian letter among them spelled as the survey spells it
//
// Usage:
//   node scripts/pipeline-publish-check.mjs [--image <tag>] [--build] [--keep]
//     --image <tag>  the compiler image (default silexgis-therion-sandbox-check:local, which the
//                    compiler container check builds)
//     --build        build that image first, behind the shared heavy lock
//     --keep         leave the database, the compiler and the scratch folder behind
//
// The application is the one this checkout built (server/src/SilexGis.Api, Debug): build it first.
// Everything it is started with is invented: the administrator, the cave, the repository and its
// survey. The database is published on 127.0.0.1:5499 and the application on 127.0.0.1:5099;
// the compiler on 127.0.0.1 at a free port. Needs Linux, Docker, git and dotnet; elsewhere it says
// so and exits 0.

import { spawn, spawnSync } from 'node:child_process';
import { createHash, randomBytes } from 'node:crypto';
import { existsSync, mkdirSync, rmSync, writeFileSync } from 'node:fs';
import { createServer } from 'node:net';
import { dirname, join, resolve } from 'node:path';
import process from 'node:process';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { composeOverride } from './therion-sandbox-check.mjs';

const repoRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const apiDir = join(repoRoot, 'server', 'src', 'SilexGis.Api');
const heavyLock = '/srv/data/silexgis/heavy.lock';
const scratchRoot = '/srv/data/silexgis/scratch/pipeline-publish-check';

export const API_PORT = 5099;
export const DB_PORT = 5499;
const DEFAULT_IMAGE = 'silexgis-therion-sandbox-check:local';
const ADMIN_EMAIL = 'publish-check-admin@invented.local';
const ADMIN_PASSWORD = `Invented-${randomBytes(9).toString('hex')}`;
const SECRET = randomBytes(24).toString('hex');
const REDIRECT = `http://localhost:${API_PORT}/auth/callback`;

// ---------------------------------------------------------------------------------------------
// The invented project: two targets, each its own configuration and survey; only the north one
// makes the model, so the cave's current mark is asked by one target alone.

/** The team of the data target's survey: one name with a letter outside ASCII, which the export must keep. */
export const DATA_TEAM = ['Ion A.', 'Ștefan Inventat'];

/**
 * The repository's pipeline file: north makes the model and its plan, south its plan; from version
 * 3, a third target exports its survey's database with the configuration's own export and publishes
 * it to the survey data.
 */
export function pipelineFile(version = 1) {
  const lines = [
    'version: 1',
    'kind: therion-project',
    'targets:',
    '  - id: north',
    '    thconfig: north/main.thconfig',
    '    outputs: [lox, plan-pdf]',
    '  - id: south',
    '    thconfig: south/main.thconfig',
    '    outputs: [plan-pdf]',
  ];
  if (version >= 3) {
    lines.push(
      '  - id: data',
      '    thconfig: data/main.thconfig',
      '    ownExports: true',
      '    outputs:',
      '      - id: survey-data',
      '        from-thconfig: data/survey.sql',
      '        publish: { to: data }',
    );
  }
  lines.push('');
  return lines.join('\n');
}

/** One target's survey: a few legs, the last one <paramref name="lastLeg"/> metres long, surveyed by <paramref name="team"/>. */
export function survey(name, lastLeg, team = ['Ion A.']) {
  return [
    'encoding utf-8',
    `# Invented survey for the publishing check. No real cave, place or person.`,
    `survey ${name} -title "Invented ${name} passage"`,
    '  centreline',
    '    date 2026.01.01',
    ...team.map((person) => `    team "${person}"`),
    '    units length meters',
    '    units compass clino degrees',
    '    data normal from to length compass clino',
    '    0 1 5.00  90.0   0.0',
    '    1 2 4.00  45.0 -10.0',
    `    2 3 ${lastLeg.toFixed(2)} 120.0   5.0`,
    '  endcentreline',
    'endsurvey',
    '',
  ].join('\n');
}

/**
 * The files of the project at a version: the second lengthens the last leg of both surveys; the
 * third adds the data target, whose configuration writes the database export itself, as UTF-8.
 */
export function projectFiles(version) {
  const leg = version === 1 ? 6 : 9.5;
  const files = {
    'silexgis.pipeline.yaml': pipelineFile(version),
    'north/main.thconfig': 'encoding utf-8\nsource cave.th\n',
    'north/cave.th': survey('north', leg),
    'south/main.thconfig': 'encoding utf-8\nsource cave.th\n',
    'south/cave.th': survey('south', leg + 1),
  };
  if (version >= 3) {
    files['data/main.thconfig'] = 'encoding utf-8\nsource cave.th\nexport database -o survey.sql -enc utf-8\n';
    files['data/cave.th'] = survey('data', 7, DATA_TEAM);
  }
  return files;
}

/**
 * What the reading of the data target's export left, judged: the reading ready, every name of the
 * team read once and spelled as the survey spells it, and at least one session. Answers the problems
 * found; none is a pass.
 */
export function judgeData({ target, people, sessions, team = DATA_TEAM }) {
  const problems = [];
  if (!target) return ['the data target is not listed'];
  if (target.exportStatus !== 'ready') problems.push(`the reading is ${target.exportStatus}${target.errorCode ? ` (${target.errorCode})` : ''}`);
  const names = people.map((p) => [p.given, p.surname].filter(Boolean).join(' ').trim());
  for (const person of team) {
    const found = names.filter((n) => n === person).length;
    if (found !== 1) problems.push(`"${person}" is read ${found} times`);
  }
  if (names.length !== team.length) problems.push(`${names.length} people are read, not ${team.length}`);
  if (sessions.length < 1) problems.push('no session is read');
  return problems;
}

/** The link's settings, as a new link names its template; the repository's own file wins. */
export function linkDefinition() {
  return { version: 1, kind: 'therion-project', extends: 'silexgis/default@1', inputs: { thconfig: 'north/main.thconfig' } };
}

/**
 * What one publication left, judged: the slots of the outputs expected, the model's thing the one
 * it was before, each plan's document one revision on, and "latest" the release's bytes.
 * Answers the problems found; none is a pass.
 */
export function judgePublication({ expected, slots, before, revisions, latest, releaseHashes }) {
  const problems = [];
  for (const [target, output] of expected) {
    const slot = slots.find((s) => s.targetId === target && s.outputId === output);
    if (!slot || !slot.entityId) {
      problems.push(`${target}/${output} has no thing of the cave`);
      continue;
    }
    const key = `${target}/${output}`;
    const was = before?.[key];
    if (slot.role === 'model' && was && was.entityId !== slot.entityId) {
      problems.push(`the model's thing changed id (${was.entityId} → ${slot.entityId})`);
    }
    if (slot.role === 'document' && was && revisions[key] !== was.revision + 1) {
      problems.push(`${key}'s document is at revision ${revisions[key]}, not ${was.revision + 1}`);
    }
    if (latest[key] !== releaseHashes[key]) {
      problems.push(`"latest" of ${key} answers ${latest[key] ?? 'nothing'}, not the release's ${releaseHashes[key]}`);
    }
  }
  return problems;
}

export function parseArgs(argv) {
  const options = { image: DEFAULT_IMAGE, build: false, keep: false };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    if (arg === '--image') {
      options.image = argv[++i];
      if (!options.image) throw new Error('--image needs a tag');
    } else if (arg === '--build') {
      options.build = true;
    } else if (arg === '--keep') {
      options.keep = true;
    } else {
      throw new Error(`unknown argument ${arg}`);
    }
  }
  return options;
}

// ---------------------------------------------------------------------------------------------
// The run.

function run(command, args, options = {}) {
  return spawnSync(command, args, { encoding: 'utf8', maxBuffer: 64 * 1024 * 1024, ...options });
}

function freePort() {
  return new Promise((resolvePort, reject) => {
    const server = createServer();
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const { port } = server.address();
      server.close(() => resolvePort(port));
    });
  });
}

async function waitFor(label, check, seconds) {
  const until = Date.now() + seconds * 1000;
  while (Date.now() < until) {
    try {
      if (await check()) return;
    } catch {
      // Not yet.
    }
    await new Promise((r) => setTimeout(r, 1000));
  }
  throw new Error(`${label} was not ready within ${seconds} s`);
}

/** A signed-in client of the application: the bearer token the browser's code exchange gives. */
export async function signIn(base, { email = ADMIN_EMAIL, password = ADMIN_PASSWORD, redirect = REDIRECT } = {}) {
  const login = await fetch(`${base}/api/v1/auth/login`, {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ email, password }),
  });
  if (!login.ok) throw new Error(`sign-in answered ${login.status}: ${await login.text()}`);
  const cookie = login.headers.getSetCookie().map((c) => c.split(';')[0]).join('; ');
  const verifier = randomBytes(48).toString('base64url');
  const challenge = createHash('sha256').update(verifier).digest('base64url');
  const authorize = await fetch(
    `${base}/connect/authorize?client_id=silexgis-spa&redirect_uri=${encodeURIComponent(redirect)}`
      + `&response_type=code&scope=${encodeURIComponent('openid profile email roles offline_access')}`
      + `&code_challenge=${challenge}&code_challenge_method=S256&state=s`,
    { headers: { cookie }, redirect: 'manual' },
  );
  const location = authorize.headers.get('location');
  const code = location ? new URL(location, base).searchParams.get('code') : null;
  if (!code) throw new Error(`the authorization answered ${authorize.status} without a code`);
  const token = await fetch(`${base}/connect/token`, {
    method: 'POST',
    headers: { 'content-type': 'application/x-www-form-urlencoded' },
    body: new URLSearchParams({ grant_type: 'authorization_code', code, redirect_uri: redirect, client_id: 'silexgis-spa', code_verifier: verifier }),
  });
  const answer = await token.json();
  if (!token.ok) throw new Error(`the token exchange answered ${token.status}`);
  const bearer = `Bearer ${answer.access_token}`;
  const call = async (method, path, body, expect = [200]) => {
    const response = await fetch(`${base}${path}`, {
      method,
      headers: { authorization: bearer, ...(body === undefined ? {} : { 'content-type': 'application/json' }) },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    if (!expect.includes(response.status)) {
      throw new Error(`${method} ${path} answered ${response.status}: ${(await response.text()).slice(0, 400)}`);
    }
    return response;
  };
  return {
    json: async (method, path, body, expect) => {
      const response = await call(method, path, body, expect);
      return response.status === 204 ? null : response.json();
    },
    text: async (path) => (await call('GET', path)).text(),
    sha: async (path) => createHash('sha256').update(Buffer.from(await (await call('GET', path)).arrayBuffer())).digest('hex'),
  };
}

function git(directory, ...args) {
  const result = run('git', ['-c', 'user.name=Invented Author', '-c', 'user.email=author@invented.local', '-c', 'commit.gpgsign=false', ...args], {
    cwd: directory,
    env: { ...process.env, GIT_CONFIG_NOSYSTEM: '1' },
  });
  if (result.status !== 0) throw new Error(`git ${args[0]} failed: ${result.stderr}`);
}

function writeProject(directory, version) {
  for (const [name, text] of Object.entries(projectFiles(version))) {
    const file = join(directory, name);
    mkdirSync(dirname(file), { recursive: true });
    writeFileSync(file, text);
  }
}

/** Builds the link, waits for the build to end, and answers the release it recorded. */
async function buildAsync(client, linkId) {
  const listed = await client.json('GET', `/api/v1/pipeline-projects/${linkId}/runs`);
  const runsBefore = listed.items ?? listed;
  await client.json('POST', `/api/v1/pipeline-projects/${linkId}/builds`, {}, [200, 201, 202]);
  let ended = null;
  await waitFor('the build', async () => {
    const page = await client.json('GET', `/api/v1/pipeline-projects/${linkId}/runs`);
    const runs = page.items ?? page;
    const fresh = runs.filter((r) => !runsBefore.some((b) => b.id === r.id));
    const last = fresh[0];
    if (last && ['succeeded', 'failed', 'cancelled', 'skipped'].includes(String(last.status).toLowerCase())) {
      ended = last;
      return true;
    }
    return false;
  }, 900);
  if (String(ended.status).toLowerCase() !== 'succeeded' || ended.releaseNumber == null) {
    throw new Error(`the build ended ${ended.status} with release ${ended.releaseNumber ?? 'none'}`);
  }
  return ended.releaseNumber;
}

/** Publishes a release, every power the preview asks agreed to, and waits for it to apply. */
async function publishAsync(client, linkId, release, rollback = false) {
  const preview = await client.json(
    'GET', `/api/v1/pipeline-projects/${linkId}/releases/${release}/publish-preview${rollback ? '?rollback=true' : ''}`);
  if (preview.refusal) throw new Error(`the preview refuses: ${preview.refusal}`);
  const acknowledge = [...new Set(preview.powersAsked.map((p) => p.name))];
  const asked = await client.json('POST', `/api/v1/pipeline-projects/${linkId}/publications`, { release, rollback, acknowledge }, [202]);
  let publication = null;
  await waitFor(`publication ${asked.number}`, async () => {
    publication = await client.json('GET', `/api/v1/pipeline-projects/${linkId}/publications/${asked.number}`);
    return publication.status !== 'applying';
  }, 600);
  if (publication.status !== 'applied') throw new Error(`publication ${asked.number} ended ${publication.status} (${publication.errorCode})`);
  return publication;
}

/** What the link's things are now: slots, each plan's revision, and "latest" of each output. */
async function readCave(client, linkId, expected) {
  const slots = await client.json('GET', `/api/v1/pipeline-projects/${linkId}/slots`);
  const revisions = {};
  const latest = {};
  const state = {};
  for (const [target, output] of expected) {
    const key = `${target}/${output}`;
    const slot = slots.find((s) => s.targetId === target && s.outputId === output);
    if (slot?.role === 'document' && slot.entityId) {
      revisions[key] = (await client.json('GET', `/api/v1/documents/${slot.entityId}`)).currentVersionNumber;
    }
    latest[key] = await client.sha(`/api/v1/pipeline-projects/${linkId}/latest/${output}?target=${target}`).catch(() => null);
    state[key] = { entityId: slot?.entityId ?? null, revision: revisions[key] };
  }
  return { slots, revisions, latest, state };
}

async function releaseHashes(client, linkId, number) {
  const release = await client.json('GET', `/api/v1/pipeline-projects/${linkId}/releases/${number}`);
  return Object.fromEntries(release.outputs.map((o) => [`${o.targetId}/${o.outputId}`, o.sha256]));
}

async function main() {
  let options;
  try {
    options = parseArgs(process.argv.slice(2));
  } catch (e) {
    console.error(e.message);
    process.exit(2);
  }

  if (process.platform !== 'linux' || run('docker', ['version', '--format', '{{.Server.Version}}']).status !== 0) {
    console.log('SKIP the publishing check needs Linux and a Docker engine; neither is here.');
    process.exit(0);
  }
  if (!existsSync(join(apiDir, 'bin', 'Debug'))) {
    console.log('FAIL setup: the application is not built; build server/SilexGis.slnx first');
    process.exit(1);
  }
  if (options.build) {
    const built = run('flock', ['-o', heavyLock, 'nice', '-n', '19', 'docker', 'build', '-f', join('deploy', 'therion', 'Dockerfile'), '-t', options.image, 'server'], { cwd: repoRoot });
    if (built.status !== 0) {
      console.log(`FAIL setup: the compiler image did not build\n${(built.stderr || built.stdout).split('\n').slice(-20).join('\n')}`);
      process.exit(1);
    }
  } else if (run('docker', ['image', 'inspect', options.image]).status !== 0) {
    console.log(`FAIL setup: there is no image ${options.image}; run with --build, or the compiler container check first`);
    process.exit(1);
  }

  const scratch = join(scratchRoot, String(process.pid));
  const repository = join(scratch, 'repository');
  mkdirSync(repository, { recursive: true });
  const dbName = `silexgis-publish-check-db-${process.pid}`;
  const composeProject = `silexgis-publish-check-${process.pid}`;
  const compilerPort = await freePort();
  const override = join(scratch, 'override.yml');
  writeFileSync(override, composeOverride(options.image, compilerPort));
  const compose = ['compose', '-p', composeProject, '-f', join(repoRoot, 'deploy', 'docker-compose.therion.yml'), '-f', override];
  const composeEnv = { ...process.env, SILEXGIS__SurveyCompiler__Mode: 'service', SILEXGIS__SurveyCompiler__ServiceSecret: SECRET };
  const base = `http://127.0.0.1:${API_PORT}`;
  let api = null;
  const failures = [];

  try {
    // The database, the compiler, and the application between them.
    const db = run('docker', ['run', '-d', '--name', dbName, '-p', `127.0.0.1:${DB_PORT}:5432`,
      '-e', 'POSTGRES_DB=silexgis', '-e', 'POSTGRES_USER=silexgis', '-e', 'POSTGRES_PASSWORD=silexgis', 'postgis/postgis:17-3.5']);
    if (db.status !== 0) throw new Error(`the database did not start: ${db.stderr}`);
    // Over TCP: the temporary server of a database's first start answers on the socket alone.
    await waitFor('the database', () => run('docker', ['exec', dbName, 'pg_isready', '-h', '127.0.0.1', '-U', 'silexgis']).status === 0, 90);

    const up = run('docker', [...compose, 'up', '-d', '--no-build', 'therion'], { env: composeEnv });
    if (up.status !== 0) throw new Error(`the compiler did not start: ${up.stderr.split('\n').slice(-10).join('\n')}`);
    await waitFor('the compiler', async () => (await fetch(`http://127.0.0.1:${compilerPort}/health`)).ok, 120);

    const apiEnv = {
      ...process.env,
      ASPNETCORE_ENVIRONMENT: 'Development',
      ASPNETCORE_URLS: base,
      SILEXGIS__Db__ConnectionString: `Host=127.0.0.1;Port=${DB_PORT};Database=silexgis;Username=silexgis;Password=silexgis`,
      SILEXGIS__Admin__Email: ADMIN_EMAIL,
      SILEXGIS__Admin__Password: ADMIN_PASSWORD,
      SILEXGIS__Auth__AdditionalRedirectUris__0: REDIRECT,
      SILEXGIS__Files__Root: join(scratch, 'files'),
      SILEXGIS__Keys__Path: join(scratch, 'keys'),
      SILEXGIS__SurveyCompiler__Mode: 'service',
      SILEXGIS__SurveyCompiler__Url: `http://127.0.0.1:${compilerPort}`,
      SILEXGIS__SurveyCompiler__ServiceSecret: SECRET,
      SILEXGIS__Pipeline__Enabled: 'true',
      SILEXGIS__Pipeline__AllowLocalRepositories: 'true',
      SILEXGIS__Pipeline__PollInterval: '00:00:00',
    };
    api = spawn('dotnet', ['run', '--no-build', '--no-launch-profile'], { cwd: apiDir, env: apiEnv, stdio: ['ignore', 'pipe', 'pipe'] });
    const apiLog = [];
    api.stdout.on('data', (d) => apiLog.push(String(d)));
    api.stderr.on('data', (d) => apiLog.push(String(d)));
    try {
      await waitFor('the application', async () => (await fetch(`${base}/openapi/v1.json`)).ok, 240);
    } catch (e) {
      throw new Error(`${e.message}\n${apiLog.join('').split('\n').slice(-30).join('\n')}`);
    }
    const client = await signIn(base);
    const status = await client.json('GET', '/api/v1/pipelines/status').catch(() => null);
    console.log(`application up; compiler ${status === null ? 'not said' : status.compilerAvailable ? 'available' : 'NOT available'}`);

    // The cave, the repository at its first commit, and the link, which the administrator publishes.
    const caveType = (await client.json('GET', '/api/v1/cave-types'))[0].id;
    const cave = await client.json('POST', '/api/v1/caves', {
      name: `Invented publish cave ${process.pid}`.slice(0, 30), caveTypeId: caveType, visibility: 'authenticated',
      locationProtected: false, explorationStatus: 'Unknown', isShowCave: false,
    }, [201]);
    writeProject(repository, 1);
    git(repository, 'init', '--quiet', '--initial-branch', 'main');
    git(repository, 'add', '--all');
    git(repository, 'commit', '--quiet', '-m', 'invented survey');
    const link = await client.json('POST', `/api/v1/caves/${cave.id}/pipeline-projects`, {
      name: 'Invented repository', repositoryUrl: pathToFileURL(repository).href, branch: 'main',
      username: null, token: null, clearToken: false, watching: false, definition: linkDefinition(),
    }, [201]);
    const me = await client.json('GET', '/api/v1/me');
    await client.json('PUT', `/api/v1/objects/pipelineProject/${link.id}/access`, {
      entries: [{ subjectKind: 'user', subjectId: me.id, effect: 'allow', actions: 'read, share', scopeKind: 'object' }],
    }, [200, 204]);

    const expected = [['north', 'lox'], ['north', 'plan-pdf'], ['south', 'plan-pdf']];
    const step = async (n, name, work) => {
      try {
        const said = await work();
        console.log(`PASS ${n} ${name}: ${said}`);
        return true;
      } catch (e) {
        failures.push(n);
        console.log(`FAIL ${n} ${name}: ${e.message}`);
        return false;
      }
    };

    let first = null;
    let firstHashes = null;
    let after = null;
    const built = await step(1, 'build', async () => {
      first = await buildAsync(client, link.id);
      firstHashes = await releaseHashes(client, link.id, first);
      const missing = expected.map(([t, o]) => `${t}/${o}`).filter((k) => !firstHashes[k]);
      if (missing.length > 0) throw new Error(`release ${first} lacks ${missing.join(', ')}`);
      return `release ${first} holds ${expected.length} outputs`;
    });

    const published = built && await step(2, 'publish', async () => {
      await publishAsync(client, link.id, first);
      after = await readCave(client, link.id, expected);
      const problems = judgePublication({ expected, slots: after.slots, before: null, revisions: after.revisions, latest: after.latest, releaseHashes: firstHashes });
      if (problems.length > 0) throw new Error(problems.join('; '));
      return `release ${first} wrote a model and two documents; "latest" answers its bytes`;
    });

    let second = null;
    const changed = published && await step(3, 'change', async () => {
      writeProject(repository, 2);
      git(repository, 'add', '--all');
      git(repository, 'commit', '--quiet', '-m', 'invented survey, longer');
      second = await buildAsync(client, link.id);
      const hashes = await releaseHashes(client, link.id, second);
      const changedOutputs = expected.filter(([t, o]) => hashes[`${t}/${o}`] !== firstHashes[`${t}/${o}`]);
      if (changedOutputs.length !== expected.length) throw new Error(`release ${second} changed ${changedOutputs.length} of ${expected.length} outputs`);
      await publishAsync(client, link.id, second);
      const now = await readCave(client, link.id, expected);
      const problems = judgePublication({ expected, slots: now.slots, before: after.state, revisions: now.revisions, latest: now.latest, releaseHashes: hashes });
      if (problems.length > 0) throw new Error(problems.join('; '));
      after = now;
      return `release ${second}: the model kept its id, each plan took a revision, "latest" answers release ${second}`;
    });

    const rolledBack = changed && await step(4, 'roll back', async () => {
        await publishAsync(client, link.id, first, true);
        const now = await readCave(client, link.id, expected);
        const problems = judgePublication({ expected, slots: now.slots, before: after.state, revisions: now.revisions, latest: now.latest, releaseHashes: firstHashes });
        if (problems.length > 0) throw new Error(problems.join('; '));
        return `release ${first} again: the model kept its id, each plan took a revision, "latest" answers release ${first}`;
    });

    if (rolledBack) {
      await step(5, 'data', async () => {
        writeProject(repository, 3);
        git(repository, 'add', '--all');
        git(repository, 'commit', '--quiet', '-m', 'invented survey, with its database export');
        const third = await buildAsync(client, link.id);
        const hashes = await releaseHashes(client, link.id, third);
        if (!hashes['data/survey-data']) throw new Error(`release ${third} lacks data/survey-data`);
        // Published, the export is asked for by the repository's own file and read only once a
        // person allows it; the allowing queues the reading of the live publication.
        await publishAsync(client, link.id, third);
        const data = `/api/v1/pipeline-projects/${link.id}/data`;
        const target = async () => (await client.json('GET', data)).targets.find((t) => t.targetId === 'data');
        const asked = await target();
        if (!asked?.asked || asked.allowed) {
          throw new Error(`a reading the repository's own file asks for is ${asked ? `asked ${asked.asked}, allowed ${asked.allowed}` : 'not listed'}`);
        }
        await client.json('POST', `${data}/allow`, { target: 'data' }, [200, 202, 204]);
        let read = null;
        await waitFor('the reading', async () => {
          read = await target();
          return ['ready', 'failed'].includes(read?.exportStatus);
        }, 300);
        const people = (await client.json('GET', `${data}/people`)).items;
        const sessions = (await client.json('GET', `${data}/sessions`)).items;
        const problems = judgeData({ target: read, people, sessions });
        if (problems.length > 0) throw new Error(problems.join('; '));
        return `release ${third}: the export was asked, allowed and read: ${people.length} people, ${sessions.length} sessions, "${DATA_TEAM[1]}" spelled as surveyed`;
      });
    }
  } catch (e) {
    failures.push('setup');
    console.log(`FAIL setup: ${e.message}`);
  } finally {
    if (api && api.exitCode === null) {
      api.kill('SIGTERM');
      await new Promise((r) => setTimeout(r, 3000));
      if (api.exitCode === null) api.kill('SIGKILL');
    }
    if (options.keep) {
      console.log(`left behind: docker rm -fv ${dbName}; docker ${compose.join(' ')} down -v; ${scratch}`);
    } else {
      run('docker', ['rm', '-fv', dbName]);
      run('docker', [...compose, 'down', '-v', '--remove-orphans'], { env: composeEnv });
      rmSync(scratch, { recursive: true, force: true });
    }
  }

  console.log(failures.length === 0 ? 'VERDICT pass' : `VERDICT fail (${failures.join(', ')})`);
  process.exit(failures.length === 0 ? 0 : 1);
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  await main();
}
