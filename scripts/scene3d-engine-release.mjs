#!/usr/bin/env node
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// Writes one numbered release of the 3D engine: the files other applications build into their own
// pages, exactly as they are in a commit on master, with their checksums, a note of what changed,
// the licence and a notice covering CesiumJS.
//
//   node scripts/scene3d-engine-release.mjs --version 1.1.0 --to <releases folder>
//        --tested "1.146.0, 1.148.1" --changes <markdown file>
//
// `--tested` names the CesiumJS versions the files were type-checked and run against; the script
// takes the word of whoever ran them. The version follows the contract in scene3dEngine.ts: a member
// removed or changed raises the first number, one added the second, anything else the third.
//
// Which files belong is decided by client/scene3d-engine.files.json, the list `npm run lint:deps`
// holds to importing only each other and CesiumJS.

import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync, readdirSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { parseArgs } from 'node:util';

const LIST = 'client/scene3d-engine.files.json';
const SCENE = 'scene3d/scene3dContext.ts';

const NOTICE = `SilexGIS 3D engine
Copyright (c) 2014-2026 Silex Brașov speleo club and SilexGIS contributors

The files under src/ are part of SilexGIS (https://github.com/apgeo/silexgis) and are licensed under
the GNU Affero General Public License v3.0 or later (AGPL-3.0-or-later). See LICENSE.

CesiumJS
--------
The files import CesiumJS and contain none of it. Whoever builds them into a page redistributes
CesiumJS with that page, and owes its licence and notices there.

  Source:    https://github.com/CesiumGS/cesium
  License:   Apache-2.0, Copyright 2011-2026 CesiumJS Contributors. The LICENSE.md of the cesium npm
             package holds the text and lists the third-party works CesiumJS itself contains.
`;

function git(root, ...args) {
  const run = spawnSync('git', args, { cwd: root, maxBuffer: 1 << 28 });
  if (run.error) throw run.error;
  return run;
}

function gitText(root, ...args) {
  const run = git(root, ...args);
  if (run.status !== 0) throw new Error(`git ${args[0]}: ${run.stderr}`);
  return run.stdout.toString('utf8').trim();
}

/** How the scene class declares the private field hosts have been known to reach into. */
export function widgetField(source) {
  return /class CesiumScene3D\b[\s\S]*?\n {2}((?:private |readonly )*widget\b[^\n]*)/.exec(source)?.[1] ?? 'none';
}

const numbers = (version) => version.split('.').map(Number);
const byVersion = (a, b) => {
  const [x, y] = [numbers(a), numbers(b)];
  return x[0] - y[0] || x[1] - y[1] || x[2] - y[2];
};

/** Writes `<to>/<version>/` from the commit checked out at `root`; returns what it wrote. */
export function writeRelease({ root, to, version, tested, changes, master = 'master' }) {
  if (!/^\d+\.\d+\.\d+$/.test(version ?? '')) throw new Error(`not a version: ${version}`);
  const folder = join(to, version);
  if (existsSync(folder)) throw new Error(`${folder} is published already, and a published folder is never edited`);
  const previous = (existsSync(to) ? readdirSync(to) : []).filter((name) => /^\d+\.\d+\.\d+$/.test(name)).sort(byVersion).at(-1);
  if (previous && byVersion(version, previous) < 0) throw new Error(`${version} is older than ${previous}`);
  if (gitText(root, 'status', '--porcelain') !== '') throw new Error('the working tree has changes that are in no commit');
  const commit = gitText(root, 'rev-parse', 'HEAD');
  if (git(root, 'merge-base', '--is-ancestor', commit, master).status !== 0) {
    throw new Error(`${commit} is not on ${master}`);
  }

  // Read out of the commit and not off the disk, so what is released is what the commit holds.
  const show = (path) => {
    const run = git(root, 'show', `${commit}:${path}`);
    if (run.status !== 0) throw new Error(`${commit} has no ${path}`);
    return run.stdout;
  };
  const files = JSON.parse(show(LIST).toString('utf8')).map((file) => ({ file, bytes: show(`client/src/${file}`) }));
  const licence = show('LICENSE');

  const widget = widgetField(files.find(({ file }) => file === SCENE).bytes.toString('utf8'));
  const widgetBefore = previous && widgetField(readFileSync(join(to, previous, 'src', SCENE), 'utf8'));
  const widgetNote = !previous ? 'First release.'
    : widget === widgetBefore ? `Unchanged since ${previous}.`
      : `**Changed since ${previous}**, where it was \`${widgetBefore}\`.`;

  for (const { file, bytes } of files) {
    const target = join(folder, 'src', ...file.split('/'));
    mkdirSync(dirname(target), { recursive: true });
    writeFileSync(target, bytes);
  }
  writeFileSync(join(folder, 'SHA256SUMS'), files
    .map(({ file, bytes }) => `${createHash('sha256').update(bytes).digest('hex')}  src/${file}\n`).join(''));
  writeFileSync(join(folder, 'LICENSE'), licence);
  writeFileSync(join(folder, 'NOTICE'), NOTICE);
  writeFileSync(join(folder, 'RELEASE.md'), `# SilexGIS 3D engine ${version}

- **Source commit:** \`${commit}\` (SilexGIS, \`client/src/\`)
- **Tested with CesiumJS:** ${tested}
- **Files:** ${files.length}, under \`src/\`, unchanged from that commit. Check them with \`sha256sum -c SHA256SUMS\`.
- **Private field \`widget\` of the scene:** \`${widget}\`. ${widgetNote}

## Changes since ${previous ?? 'the last release'}

${changes.trim()}
`);
  return { folder, commit, files: files.map(({ file }) => file) };
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const { values } = parseArgs({
    options: { version: { type: 'string' }, to: { type: 'string' }, tested: { type: 'string' }, changes: { type: 'string' } },
  });
  try {
    for (const name of ['version', 'to', 'tested', 'changes']) {
      if (!values[name]) throw new Error(`--${name} is missing`);
    }
    const root = join(dirname(fileURLToPath(import.meta.url)), '..');
    const { folder, commit, files } = writeRelease({ ...values, root, changes: readFileSync(values.changes, 'utf8') });
    console.log(`${folder}: ${files.length} files of ${commit}`);
  } catch (error) {
    console.error(`No release written: ${error.message}`);
    process.exitCode = 1;
  }
}
