#!/usr/bin/env node
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// Builds the pipeline checker's image and proves what it contains and how it behaves:
//   - every file the image adds to its base is compared with the allow-list kept beside this
//     script (pipeline-lint-allow-list.json): the program, the two assemblies it references, the
//     packages' assemblies by name, and the two folders it runs in. A file not on the list fails the
//     check and names itself;
//   - it is run with no network and a read-only mount over invented files: a valid file (exit 0), an
//     invalid one (exit 1, its line named), and a folder with no file (exit 2);
//   - --print-schema gives the committed public copies byte for byte.
// It prints the image's size, and keeps the image unless --remove is given.
//
//   node scripts/pipeline-lint-check.mjs [--image <tag>] [--no-build] [--remove] [--work <folder>]
//
// Needs Docker. Runs on Windows and Linux.
import { spawnSync } from 'node:child_process';
import { chmodSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const scriptDir = dirname(fileURLToPath(import.meta.url));
const repoDir = resolve(scriptDir, '..');

/** Reads the command line. */
export function parseArgs(argv) {
  const options = { image: 'silexgis-pipeline-lint:check', build: true, remove: false, work: null };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    if (arg === '--image') options.image = argv[++i];
    else if (arg === '--no-build') options.build = false;
    else if (arg === '--remove') options.remove = true;
    else if (arg === '--work') options.work = argv[++i];
    else throw new Error(`unknown argument: ${arg}`);
    if (options.image === undefined || options.work === undefined) throw new Error(`${arg} needs a value`);
  }
  return options;
}

/** Whether a path matches an allow-list pattern: `*` is any text but `/`, `**` any text at all. */
export function matches(pattern, path) {
  const source = pattern
    .split(/(\*\*|\*)/)
    .map((part) => (part === '**' ? '.*' : part === '*' ? '[^/]*' : part.replace(/[.+?^${}()|[\]\\]/g, '\\$&')))
    .join('');
  return new RegExp(`^${source}$`).test(path);
}

/** The paths not on the allow-list, in order. */
export function notAllowed(paths, allowList) {
  return [...paths].filter((p) => !allowList.some((pattern) => matches(pattern, p))).sort();
}

/** The allow-list's exact names (no wildcard) that are missing: the check is only worth something if the program is there. */
export function missing(paths, allowList) {
  const present = new Set(paths);
  return allowList.filter((p) => !p.includes('*') && !present.has(p)).sort();
}

/** What the image adds to its base: paths in one listing and not the other. */
export function added(ours, base) {
  const before = new Set(base);
  return ours.filter((p) => !before.has(p)).sort();
}

/** The base image of a Dockerfile's last stage. */
export function finalBase(dockerfile) {
  const froms = dockerfile
    .split('\n')
    .map((l) => l.trim())
    .filter((l) => /^FROM\s/i.test(l));
  if (froms.length === 0) throw new Error('the Dockerfile has no FROM');
  return froms.at(-1).split(/\s+/)[1];
}

function run(command, args, { input, allowFailure = false } = {}) {
  const result = spawnSync(command, args, { encoding: 'utf8', input, maxBuffer: 64 * 1024 * 1024 });
  if (result.error) throw result.error;
  if (!allowFailure && result.status !== 0) {
    throw new Error(`${command} ${args.join(' ')} exited ${result.status}:\n${result.stderr}`);
  }
  return result;
}

/** Every file and folder of an image, by absolute path, read without its network. */
function listing(image) {
  const out = run('docker', ['run', '--rm', '--network', 'none', '--user', '0', '--entrypoint', 'find', image, '/', '-xdev']).stdout;
  return out
    .split('\n')
    .map((l) => l.trim())
    .filter((l) => l.length > 0);
}

const validFile = `# An invented pipeline file.
version: 1
kind: therion-project
extends: silexgis/default@1
inputs:
  thconfig: thconfig
  scale: 500
`;

const invalidFile = `version: 1
kind: therion-project
targets:
  - id: main
    thconfig: ../outside/thconfig
`;

function main() {
  const options = parseArgs(process.argv.slice(2));
  const dockerfilePath = join(repoDir, 'deploy', 'pipeline-lint', 'Dockerfile');
  const allowList = JSON.parse(readFileSync(join(scriptDir, 'pipeline-lint-allow-list.json'), 'utf8'));
  const failures = [];
  const say = (line) => process.stdout.write(`${line}\n`);

  if (options.build) {
    say(`building ${options.image}`);
    const build = spawnSync('docker', ['build', '-f', dockerfilePath, '-t', options.image, join(repoDir, 'server')], {
      stdio: 'inherit',
    });
    if (build.status !== 0) {
      say('FAIL the image did not build');
      process.exit(1);
    }
  }

  // What the image contains: everything it adds to its base, against the allow-list.
  const base = finalBase(readFileSync(dockerfilePath, 'utf8'));
  run('docker', ['pull', '--quiet', base]);
  const ours = listing(options.image);
  const extra = added(ours, listing(base));
  const outside = notAllowed(extra, allowList.added);
  const absent = missing(extra, allowList.added);
  for (const path of outside) failures.push(`not on the allow-list: ${path}`);
  for (const path of absent) failures.push(`on the allow-list and not in the image: ${path}`);
  say(`the image adds ${extra.length} paths to ${base}; ${outside.length} not on the allow-list, ${absent.length} missing`);

  // How it behaves: with no network, over a read-only mount of invented files.
  const work = options.work ? resolve(options.work) : mkdtempSync(join(tmpdir(), 'pipeline-lint-'));
  const folders = { valid: join(work, 'valid'), invalid: join(work, 'invalid'), empty: join(work, 'empty') };
  try {
    for (const folder of [work, ...Object.values(folders)]) {
      mkdirSync(folder, { recursive: true });
      chmodSync(folder, 0o755);
    }
    writeFileSync(join(folders.valid, 'silexgis.pipeline.yaml'), validFile, { mode: 0o644 });
    writeFileSync(join(folders.valid, 'thconfig'), '# an invented configuration\n', { mode: 0o644 });
    writeFileSync(join(folders.invalid, 'silexgis.pipeline.yaml'), invalidFile, { mode: 0o644 });

    const lint = (folder, ...args) =>
      run('docker', ['run', '--rm', '--network', 'none', '-v', `${folder}:/work:ro`, options.image, ...args], {
        allowFailure: true,
      });
    const expect = (what, result, code, check) => {
      const ok = result.status === code && (check ? check(result) : true);
      say(`${ok ? 'ok  ' : 'FAIL'} ${what}: exit ${result.status}`);
      if (!ok) failures.push(`${what}: exit ${result.status}, wanted ${code}\n${result.stdout}${result.stderr}`);
    };
    expect('a valid file', lint(folders.valid, '--strict'), 0, (r) => r.stdout.includes('silexgis.pipeline.yaml: ok'));
    expect('an invalid file', lint(folders.invalid, '--format', 'github'), 1, (r) =>
      /^::error file=silexgis\.pipeline\.yaml,line=5,col=\d+,title=pipeline\.file_path::/m.test(r.stdout),
    );
    expect('no file', lint(folders.empty), 2);
    for (const name of ['therion-1.json', 'pipeline-template-1.json']) {
      const printed = lint(folders.empty, '--print-schema', name);
      const committed = readFileSync(join(repoDir, 'contract', 'pipeline-file', 'v1', name), 'utf8');
      expect(`--print-schema ${name}`, printed, 0, (r) => r.stdout === committed);
    }
  } finally {
    if (!options.work) rmSync(work, { recursive: true, force: true });
  }

  const size = Number(run('docker', ['image', 'inspect', '-f', '{{.Size}}', options.image]).stdout.trim());
  say(`image ${options.image}: ${(size / 1e6).toFixed(1)} MB`);
  if (options.remove) {
    run('docker', ['image', 'rm', options.image]);
    say(`removed ${options.image}`);
  }

  if (failures.length > 0) {
    say(`\n${failures.length} failure(s):`);
    for (const failure of failures) say(`  ${failure}`);
    process.exit(1);
  }
  say('the pipeline checker image is what it should be');
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  main();
}
