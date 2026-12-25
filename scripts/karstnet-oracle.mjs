// SPDX-License-Identifier: AGPL-3.0-or-later

// Regenerate — or verify — the reference topology metrics the cave topology tests assert against.
//
// The published reference implementation of karst network metrics is a Python library. It is a
// developer and CI tool here and nothing more: it is never a compose service, never a runtime
// dependency, and never on a request path. What ships is its OUTPUT — one JSON golden file per
// reference network, committed next to the network itself — so the .NET suite proves the metrics
// against the reference arithmetic on a machine with no Python at all. A broken install degrades
// the gate, not the test suite, and that split is the whole point of committing the goldens.
//
// Usage, from the repository root:
//   node scripts/karstnet-oracle.mjs            regenerate the goldens in place, then inspect and commit
//   node scripts/karstnet-oracle.mjs --check    regenerate into a scratch directory and fail on any drift
//
//   node scripts/karstnet-oracle.mjs --local <dir>
//                                              build the networks that may not be committed, in <dir>
//
// --check is the form a gate runs. It answers one question: do the committed goldens still say
// what the pinned reference implementation says. It never writes into the repository.
//
// --local is for the three further published networks the reference implementation ships since
// 2.0 (Migovec, Rêve Éveillé, Seefeldhöhle). Their licence, CC BY-NC-SA 4.0, does not fit this
// repository, so they are never committed: the reference implementation's own repository is
// fetched at a pinned commit into <dir>/karstnet, each network is read with its own reader and
// written as a node/link pair beside its golden in <dir>/networks, and the .NET suite compares
// against them when SILEXGIS_KARSTNET_LOCAL_DIR names that folder. Without the variable those
// cases are reported as skipped, never as passed. <dir> belongs outside the working tree.
//
// Everything is pinned — the base image by digest, the interpreter by that image, and every
// Python package including the transitive ones by deploy/karstnet/requirements.txt,
// installed with --no-deps so nothing is re-resolved. A metric that quietly changes when a
// transitive dependency ships a new release is exactly the failure the pinning prevents.
//
// Containerised because the host deliberately carries no usable Python: the system interpreter
// has neither pip nor venv, and installing either needs root. The same reasoning that keeps the
// database and geospatial client tools in containers applies here.

import { spawnSync } from 'node:child_process';
import { cpSync, existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const repoRoot = resolve(here, '..');

// Pinned by digest, not by tag: python:3.11-slim is a moving target and the interpreter version
// decides which package versions resolve. 3.11 rather than a newer interpreter because the
// stereonet plotting package the reference library imports at module load is unmaintained and
// resolves cleanly only there — nothing here draws a stereonet, but the import is unconditional.
const IMAGE =
  'python:3.11-slim@sha256:9534e5a8e315485d4061ed659af0fd78a284c015f9b73661b41d6bab25604534';

// Both are published, real, third-party karst networks that ship with the reference
// implementation. Huttes is small enough to reason about by hand and has no looping branch;
// Sakany is large and does have them, so it exercises the paths where a branch has no defined
// tortuosity. See the NOTICE beside the fixtures for provenance and licence.
const NETWORKS = ['Huttes', 'Sakany'];

const ORACLE_DIR = join(here, 'karstnet-oracle');
// The pins and the figures are the karstnet worker's own files, so what is proved here is what runs.
const WORKER_DIR = join(repoRoot, 'deploy', 'karstnet');
const FIXTURE_DIR = join(
  repoRoot,
  'server',
  'tests',
  'SilexGis.Api.Tests',
  'Fixtures',
  'Karstnet',
);

// The reference implementation's repository at the commit that is release 2.0.2 (the release has
// no tag there). The local networks are read from its documentation's data folder.
const KARSTNET_REPOSITORY = 'https://github.com/karstnet/karstnet.git';
const KARSTNET_COMMIT = '8aaa6db135e5bd7119e2fc4f42bb97d657a29ff4';

const check = process.argv.includes('--check');
const localIndex = process.argv.indexOf('--local');
const localDir = localIndex >= 0 ? process.argv[localIndex + 1] : undefined;

const INSTALL = 'pip -q install --no-cache-dir --no-deps --target /tmp/pylib -r /worker/requirements.txt';

function run(workDir, inside = `${INSTALL} && MPLBACKEND=Agg PYTHONPATH=/tmp/pylib:/worker python /oracle/oracle.py /work ${NETWORKS.join(' ')}`, mounts = []) {
  // Written back as the invoking user where the platform has one, so a regeneration does not
  // leave root-owned files in the working tree.
  const asUser =
    typeof process.getuid === 'function' && typeof process.getgid === 'function'
      ? ['--user', `${process.getuid()}:${process.getgid()}`]
      : [];

  // No display and no GPU: the reference library builds a matplotlib figure on import, which is
  // why every command run inside sets MPLBACKEND=Agg.
  const args = [
    'run',
    '--rm',
    ...asUser,
    '-e',
    'HOME=/tmp',
    '-v',
    `${ORACLE_DIR}:/oracle:ro`,
    '-v',
    `${WORKER_DIR}:/worker:ro`,
    '-v',
    `${workDir}:/work`,
    ...mounts.flatMap((mount) => ['-v', mount]),
    IMAGE,
    'sh',
    '-c',
    inside,
  ];

  const started = Date.now();
  const result = spawnSync('docker', args, { stdio: 'inherit' });
  const seconds = ((Date.now() - started) / 1000).toFixed(1);

  if (result.error && result.error.code === 'ENOENT') {
    console.error('docker was not found on PATH; the oracle cannot run without it.');
    process.exit(2);
  }
  if (result.status !== 0) {
    console.error(`\nThe reference implementation did not run (exit ${result.status}).`);
    process.exit(result.status ?? 1);
  }

  console.log(`\nReference run: ${seconds}s wall clock, image ${IMAGE.split('@')[0]}.`);
}

function goldenNames() {
  return readdirSync(FIXTURE_DIR)
    .filter((name) => name.endsWith('.golden.json'))
    .sort();
}

function git(args, cwd) {
  const result = spawnSync('git', args, { cwd, stdio: ['ignore', 'pipe', 'inherit'], encoding: 'utf8' });
  if (result.error && result.error.code === 'ENOENT') {
    console.error('git was not found on PATH; the local networks cannot be fetched without it.');
    process.exit(2);
  }
  if (result.status !== 0) {
    console.error(`git ${args.join(' ')} failed (exit ${result.status}).`);
    process.exit(result.status ?? 1);
  }
  return result.stdout.trim();
}

if (localIndex >= 0) {
  if (!localDir || localDir.startsWith('--')) {
    console.error('--local needs a folder outside the working tree, for example /srv/data/karstnet-local.');
    process.exit(2);
  }
  const root = resolve(localDir);
  if (root === repoRoot || root.startsWith(repoRoot + sep)) {
    console.error('The local networks may not be written inside the working tree: their licence keeps them out of it.');
    process.exit(2);
  }

  const checkout = join(root, 'karstnet');
  if (!existsSync(join(checkout, '.git'))) {
    mkdirSync(checkout, { recursive: true });
    git(['init', '--quiet'], checkout);
    git(['fetch', '--quiet', '--depth', '1', KARSTNET_REPOSITORY, KARSTNET_COMMIT], checkout);
    git(['checkout', '--quiet', 'FETCH_HEAD'], checkout);
  }
  const head = git(['rev-parse', 'HEAD'], checkout);
  if (head !== KARSTNET_COMMIT) {
    console.error(`${checkout} is at ${head}, not the pinned ${KARSTNET_COMMIT}. Remove it and run again.`);
    process.exit(1);
  }

  const networks = join(root, 'networks');
  mkdirSync(networks, { recursive: true });
  run(
    networks,
    `${INSTALL} && MPLBACKEND=Agg PYTHONPATH=/tmp/pylib:/worker python /oracle/local_networks.py /src /work`,
    [`${join(checkout, 'docs', 'source', 'data')}:/src:ro`],
  );

  console.log(`Wrote the local networks and their goldens to ${networks}.`);
  console.log('Compare the .NET figures against them with:');
  console.log(`  SILEXGIS_KARSTNET_LOCAL_DIR=${networks} dotnet test server/tests/SilexGis.Api.Tests/SilexGis.Api.Tests.csproj --filter "FullyQualifiedName~SurveyTopologyTests"`);
} else if (check) {
  const scratch = mkdtempSync(join(tmpdir(), 'karstnet-oracle-'));
  try {
    for (const network of NETWORKS) {
      for (const suffix of ['_nodes.dat', '_links.dat']) {
        cpSync(join(FIXTURE_DIR, network + suffix), join(scratch, network + suffix));
      }
    }

    run(scratch);

    const drifted = [];
    for (const name of goldenNames()) {
      const committed = readFileSync(join(FIXTURE_DIR, name), 'utf8');
      const fresh = readFileSync(join(scratch, name), 'utf8');
      if (committed !== fresh) {
        drifted.push(name);
      }
    }

    if (drifted.length > 0) {
      console.error(
        `\nThe committed reference values no longer match the pinned reference implementation:\n` +
          drifted.map((name) => `  ${name}`).join('\n') +
          `\n\nRerun without --check, read the difference, and commit it deliberately.`,
      );
      process.exit(1);
    }

    console.log(`Committed reference values agree with the reference implementation.`);
  } finally {
    rmSync(scratch, { recursive: true, force: true });
  }
} else {
  run(FIXTURE_DIR);
  console.log(`Wrote: ${goldenNames().join(', ')}`);
  console.log('Read the difference before committing it.');
}
