// SPDX-License-Identifier: AGPL-3.0-or-later
//
// The karstnet worker is several files that have to agree: the base compose file, the overlay, the
// image, the loop inside it and the application's side of the shared directory. When they drift
// nothing fails loudly: a job waits for an answer nobody writes. What they depend on is pinned here,
// and the loop's own answers are exercised with the system Python and a stand-in for the library.
//
// Run with the rest: `node --test "deploy/**/*.test.mjs"`.
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

const deployDir = dirname(fileURLToPath(import.meta.url));
const read = (...parts) => readFileSync(join(deployDir, ...parts), 'utf8');

const base = read('docker-compose.yml');
const overlay = read('docker-compose.karstnet.yml');
const image = read('karstnet', 'Dockerfile');
const workerPath = join(deployDir, 'karstnet', 'karstnet-worker.py');
const worker = read('karstnet', 'karstnet-worker.py');
const apiImage = read('..', 'server', 'Dockerfile');
const handler = read('..', 'server', 'src', 'SilexGis.Infrastructure', 'Karstnet', 'KarstReferenceHandlers.cs');

describe('the handover between the application and the karstnet worker', () => {
  it('names one directory and one volume on both sides of it', () => {
    assert.match(base, /SILEXGIS__Karstnet__HandoffRoot: \/data\/karstnet$/m);
    assert.match(base, /- silexgis-karstnet:\/data\/karstnet$/m);
    assert.match(overlay, /SILEXGIS_KARSTNET_ROOT: \/data\/karstnet$/m);
    assert.match(overlay, /- silexgis-karstnet:\/data\/karstnet$/m);
    assert.match(worker, /os\.environ\.get\("SILEXGIS_KARSTNET_ROOT", "\/data\/karstnet"\)/);
  });

  it('is owned by one user id in both images', () => {
    assert.match(apiImage, /\/data\/karstnet\/jobs/);
    assert.match(image, /1654/);
    assert.match(image, /mkdir -p [^\n]*\/data\/karstnet/);
  });

  it('names the step as the application asks for it', () => {
    const asked = /public const string Step = "([^"]+)"/.exec(handler)[1];
    assert.ok(worker.includes(`STEP_REFERENCE = "${asked}"`));
  });

  it('gives the container no network, no writable image and no capabilities', () => {
    for (const line of [/network_mode: none/, /read_only: true/, /cap_drop:\n\s+- ALL/, /no-new-privileges:true/, /pids_limit: \d+/, /mem_limit: /]) {
      assert.match(overlay, line);
    }
    assert.doesNotMatch(overlay, /^\s+ports:/m);
  });
});

const python = process.platform === 'win32' ? null
  : ['python3'].find((name) => spawnSync(name, ['--version']).status === 0);

describe('the loop, with a stand-in for the library', { skip: python ? false : 'needs python3 on a POSIX system' }, () => {
  const ANALYSES = ['fractal-dimension', 'random-walk-dimension', 'conductance-exponent', 'equivalent-conductance',
  'flow', 'sectors', 'passage-size', 'passage-size-estimate', 'clean-up'];
  const ANALYSES_STAND_IN = `class NotPossible(Exception):
    pass
def run(stations, legs, parameters):
    if parameters.get("seed") == 0:
        raise NotPossible("too_few_points")
    return {"value": parameters["seed"], "legs": len(legs)}
ANALYSES = {name: run for name in ${JSON.stringify(ANALYSES)}}
`;

  /** Runs one pass over one job; answers its result, or null when the job was left alone. */
  function pass(request, network, { figures = 'return {"g": {"n": len(graph)}}', before } = {}) {
    const root = mkdtempSync(join(tmpdir(), 'silexgis-karstnet-'));
    try {
      const library = join(root, 'library');
      const job = join(root, 'data', 'jobs', 'one');
      mkdirSync(join(library, 'karstnet-2.0.test.dist-info'), { recursive: true });
      mkdirSync(job, { recursive: true });
      writeFileSync(join(library, 'karstnet-2.0.test.dist-info', 'METADATA'), 'Metadata-Version: 2.1\nName: karstnet\nVersion: 2.0.test\n');
      writeFileSync(join(library, 'karst_figures.py'),
        `import os, time\ndef build(stations, legs):\n    return legs\ndef figures(graph, raised):\n    ${figures}\n`);
      writeFileSync(join(library, 'karst_analyses.py'), ANALYSES_STAND_IN);
      if (network !== undefined) writeFileSync(join(job, 'network.json'), typeof network === 'string' ? network : JSON.stringify(network));
      writeFileSync(join(job, 'request.json'), typeof request === 'string' ? request : JSON.stringify(request));
      before?.(job);
      const run = spawnSync(python, [workerPath, '--once'], {
        encoding: 'utf8',
        timeout: 60_000,
        env: { ...process.env, SILEXGIS_KARSTNET_ROOT: join(root, 'data'), SILEXGIS_KARSTNET_LIBRARY: library, PYTHONDONTWRITEBYTECODE: '1' },
      });
      assert.equal(run.status, 0, run.stdout + run.stderr);
      const result = join(job, 'result.json');
      return {
        result: existsSync(result) ? JSON.parse(readFileSync(result, 'utf8')) : null,
        capabilities: JSON.parse(readFileSync(join(root, 'data', 'capabilities.json'), 'utf8')),
        alive: existsSync(join(root, 'data', 'alive')),
        output: run.stdout + run.stderr,
      };
    } finally {
      rmSync(root, { recursive: true, force: true });
    }
  }

  const step = { step: 'reference-figures', parameters: {}, timeoutSeconds: 30 };
  const network = { stations: [[0, 0, 0], [1234.5, 0, 0]], legs: [[0, 1]] };

  it('announces itself and answers a job with the library\'s figures and version', () => {
    const { result, capabilities, alive } = pass(step, network);
    assert.equal(result.status, 'ok');
    assert.equal(result.toolVersion, '2.0.test');
    assert.deepEqual(result.data.figures, { g: { n: 1 } });
    assert.deepEqual(capabilities.steps.map((s) => [s.id, s.version]), ['reference-figures', ...ANALYSES].map((id) => [id, '2.0.test']));
    assert.ok(alive);
  });

  it('refuses what is not a network, and a step it does not know', () => {
    for (const bad of [
      'nonsense',
      { stations: [], legs: [] },
      { stations: [[0, 0, 0]], legs: [[0, 0]] },
      { stations: [[0, 0, 0], [1, 1, 1]], legs: [[0, 2]] },
      { stations: [[0, 0], [1, 1, 1]], legs: [[0, 1]] },
      { stations: [[0, 0, true], [1, 1, 1]], legs: [[0, 1]] },
      '{"stations": [[0, 0, NaN], [1, 1, 1]], "legs": [[0, 1]]}',
    ]) {
      assert.equal(pass(step, bad).result.status, 'refused', JSON.stringify(bad));
    }
    assert.equal(pass({ ...step, step: 'something-else' }, network).result.status, 'refused');
    assert.equal(pass({ ...step, timeoutSeconds: -1 }, network).result.status, 'refused');
    assert.equal(pass('[]', network).result.status, 'refused');
  });

  it('runs every analysis with the parameters it was given', () => {
    for (const name of ANALYSES) {
      assert.deepEqual(pass({ step: name, parameters: { seed: 7 }, timeoutSeconds: 30 }, network).result.data, { value: 7, legs: 1 });
    }
  });

  it('tells a network that has no answer from a failure, by a fixed code', () => {
    const { result } = pass({ step: ANALYSES[0], parameters: { seed: 0 }, timeoutSeconds: 30 }, network);
    assert.equal(result.status, 'impossible');
    assert.equal(result.reason, 'too_few_points');
  });

  it('answers a failure with where it happened and never with what the error said', () => {
    const { result, output } = pass(step, network, { figures: 'raise ValueError("station at 1234.5")' });
    assert.equal(result.status, 'failed');
    assert.match(result.reason, /^ValueError in karst_figures\.py:\d+/);
    assert.ok(!(result.reason + output).includes('1234.5'));
  });

  it('does not pass on a number JSON cannot say', () => {
    assert.equal(pass(step, network, { figures: 'return {"g": {"n": float("nan")}}' }).result.status, 'failed');
  });

  it('stops a job at its time limit', () => {
    const { result } = pass({ ...step, timeoutSeconds: 1 }, network, { figures: 'time.sleep(60)' });
    assert.equal(result.status, 'failed');
    // The application tells this failure from the others by these words.
    assert.match(result.reason, /time limit/);
  });

  it('answers a job whose process died without a word', () => {
    assert.equal(pass(step, network, { figures: 'os._exit(3)' }).result.status, 'failed');
  });

  it('answers a job left started by a worker that stopped, and one called off before it ran', () => {
    assert.equal(pass(step, network, { before: (job) => writeFileSync(join(job, 'started'), '') }).result.status, 'interrupted');
    assert.equal(pass(step, network, { before: (job) => writeFileSync(join(job, 'cancel'), '') }).result.status, 'cancelled');
  });
});
