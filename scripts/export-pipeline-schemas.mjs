#!/usr/bin/env node
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// Writes the public copies of the pipeline file's two JSON Schemas - therion-1.json and
// pipeline-template-1.json - into contract/pipeline-file/v1/, the folder the documentation site
// takes machine-readable contracts from. The schemas are constants of the server's code; this asks
// the command-line checker for them (--print-schema), which writes each byte for byte as the server
// serves it, so the public copy, the checker and the server cannot drift apart unnoticed: a test
// compares the committed copies with the constants, and the checker's output with the server's route.
//
//   node scripts/export-pipeline-schemas.mjs [--out <folder>] [--check] [--checker <dll>]
//
// --check writes nothing and exits 1 when a committed copy differs. --checker runs a built
// silexgis-pipeline-lint.dll instead of building the project with `dotnet run`. Runs on Windows and
// Linux.
import { spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const scriptDir = dirname(fileURLToPath(import.meta.url));
const repoDir = resolve(scriptDir, '..');

/** The schemas published, by the name each is served and copied under. */
export const schemaNames = ['therion-1.json', 'pipeline-template-1.json'];

/** Where the public copies go, unless --out says otherwise. */
export const defaultOut = join(repoDir, 'contract', 'pipeline-file', 'v1');

export function parseArgs(argv) {
  const options = { out: defaultOut, check: false, checker: null };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    if (arg === '--out') options.out = resolve(argv[++i] ?? '');
    else if (arg === '--check') options.check = true;
    else if (arg === '--checker') options.checker = argv[++i];
    else throw new Error(`unknown argument: ${arg}`);
    if (options.checker === undefined) throw new Error(`${arg} needs a value`);
  }
  return options;
}

/** The command that prints one schema: the built checker when given, else the project run through dotnet. */
export function printCommand(name, checker) {
  return checker
    ? ['dotnet', [checker, '--print-schema', name]]
    : [
        'dotnet',
        [
          'run',
          '--project',
          join(repoDir, 'server', 'src', 'SilexGis.PipelineLint', 'SilexGis.PipelineLint.csproj'),
          '--configuration',
          'Release',
          '--',
          '--print-schema',
          name,
        ],
      ];
}

/** The names whose committed copy differs from what the checker printed. */
export function differing(printed, committed) {
  return Object.keys(printed)
    .filter((name) => printed[name] !== committed[name])
    .sort();
}

function main() {
  const options = parseArgs(process.argv.slice(2));
  const printed = {};
  for (const name of schemaNames) {
    const [command, args] = printCommand(name, options.checker);
    const result = spawnSync(command, args, { encoding: 'utf8', maxBuffer: 16 * 1024 * 1024 });
    if (result.error) throw result.error;
    if (result.status !== 0) {
      process.stderr.write(`the checker did not print ${name} (exit ${result.status}):\n${result.stderr}`);
      process.exit(2);
    }
    printed[name] = result.stdout;
  }

  if (options.check) {
    const committed = Object.fromEntries(
      schemaNames.map((name) => {
        const path = join(options.out, name);
        return [name, existsSync(path) ? readFileSync(path, 'utf8') : null];
      }),
    );
    const stale = differing(printed, committed);
    for (const name of stale) process.stdout.write(`differs: ${join(options.out, name)}\n`);
    process.exit(stale.length > 0 ? 1 : 0);
  }

  mkdirSync(options.out, { recursive: true });
  for (const name of schemaNames) {
    writeFileSync(join(options.out, name), printed[name]);
    process.stdout.write(`wrote ${join(options.out, name)}\n`);
  }
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  main();
}
