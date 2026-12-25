// SPDX-License-Identifier: AGPL-3.0-or-later

// Runs the built karstnet worker image, isolated the way the overlay runs it, over a hand-off
// directory with invented jobs and the committed reference network, and reads its answers back.
//
// This is what the unit tests cannot do: deploy/karstnet-worker.test.mjs pins the files to each
// other, and only the image can say that the library loads with no network, on a read-only
// filesystem, as the application's user, and that its figures are the committed reference values.
//
// Usage, from the repository root:
//   node scripts/karstnet-worker-check.mjs [--image silexgis-karstnet:dev] [--build]
import { spawnSync } from 'node:child_process';
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { isDeepStrictEqual } from 'node:util';
import { fileURLToPath } from 'node:url';

const repoRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const at = process.argv.indexOf('--image');
const image = at >= 0 ? process.argv[at + 1] : 'silexgis-karstnet:dev';
const fixtures = join(repoRoot, 'server', 'tests', 'SilexGis.Api.Tests', 'Fixtures', 'Karstnet');

if (process.argv.includes('--build')) {
  const built = spawnSync('docker', ['build', '-t', image, join(repoRoot, 'deploy', 'karstnet')], { stdio: 'inherit' });
  if (built.status !== 0) process.exit(built.status ?? 1);
}

/** A committed node/link pair as the network the application would hand over. */
function network(name) {
  const rows = (suffix) => readFileSync(join(fixtures, name + suffix), 'utf8').trim().split('\n').map((l) => l.trim().split(/\s+/).map(Number));
  return { stations: rows('_nodes.dat').map((r) => r.slice(0, 3)), legs: rows('_links.dat').map(([a, b]) => [a - 1, b - 1]) };
}

const line = { stations: [[0, 0, 0], [3, 4, 0]], legs: [[0, 1]] };
const jobs = {
  huttes: { request: { step: 'reference-figures' }, network: network('Huttes') },
  'one-leg': { request: { step: 'reference-figures' }, network: line },
  'bad-leg': { request: { step: 'reference-figures' }, network: { ...line, legs: [[0, 7]] } },
  'bad-step': { request: { step: 'anything-else' }, network: line },
  'too-slow': { request: { step: 'reference-figures', timeoutSeconds: 0.001 }, network: network('Huttes') },
  'called-off': { request: { step: 'reference-figures' }, network: line, cancel: true },
};

const root = mkdtempSync(join(tmpdir(), 'silexgis-karstnet-check-'));
const failures = [];
const expect = (ok, what) => {
  console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`);
  if (!ok) failures.push(what);
};
try {
  for (const [name, job] of Object.entries(jobs)) {
    const dir = join(root, 'jobs', name);
    mkdirSync(dir, { recursive: true });
    writeFileSync(join(dir, 'network.json'), JSON.stringify(job.network));
    if (job.cancel) writeFileSync(join(dir, 'cancel'), 'now');
    writeFileSync(join(dir, 'request.json'), JSON.stringify(job.request));
  }
  const user = typeof process.getuid === 'function' ? ['--user', `${process.getuid()}:${process.getgid()}`] : [];
  const run = spawnSync('docker', ['run', '--rm', ...user, '--network', 'none', '--read-only', '--cap-drop', 'ALL',
    '--security-opt', 'no-new-privileges:true', '--pids-limit', '64', '--memory', '2g', '--tmpfs', '/tmp:size=64m',
    '-v', `${root}:/data/karstnet`, image, '--once'], { encoding: 'utf8' });
  expect(run.status === 0, `the worker ends well${run.status === 0 ? '' : `: ${run.stdout}${run.stderr}`}`);

  const answer = (name) => JSON.parse(readFileSync(join(root, 'jobs', name, 'result.json'), 'utf8'));
  const capabilities = JSON.parse(readFileSync(join(root, 'capabilities.json'), 'utf8'));
  expect(capabilities.steps.some((s) => s.id === 'reference-figures' && s.version === '2.0.2'), 'it announces karstnet 2.0.2 and its step');

  const golden = JSON.parse(readFileSync(join(fixtures, 'huttes.golden.json'), 'utf8'));
  delete golden.network;
  const huttes = answer('huttes');
  expect(huttes.status === 'ok' && isDeepStrictEqual(huttes.data.figures, golden), 'the reference network gives the committed reference values, digit for digit');

  const single = answer('one-leg');
  expect(single.status === 'ok' && single.data.figures.completeGraph.edgeCount === 1 && single.data.figures.branches.maxLengthM === 5, 'a survey of one leg is measured');
  expect(answer('bad-leg').status === 'refused', 'a leg to a station that is not there is refused');
  expect(answer('bad-step').status === 'refused', 'a step the worker does not have is refused');
  expect(answer('too-slow').status === 'failed' && /time limit/.test(answer('too-slow').reason), 'a job past its time limit is stopped');
  expect(answer('called-off').status === 'cancelled', 'a job called off beforehand is not run');
  if (process.argv.includes('--verbose')) console.log(run.stdout, JSON.stringify(single, null, 1));
} finally {
  rmSync(root, { recursive: true, force: true });
}
console.log(failures.length === 0 ? '\nThe karstnet worker image works.' : `\n${failures.length} check(s) failed.`);
process.exit(failures.length === 0 ? 0 : 1);
