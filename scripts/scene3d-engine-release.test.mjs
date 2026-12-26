// SPDX-License-Identifier: AGPL-3.0-or-later
//
// Run from the repository root with `node --test "scripts/**/*.test.mjs"`.
import { strict as assert } from 'node:assert';
import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { after, describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';
import { widgetField, writeRelease } from './scene3d-engine-release.mjs';

const repoRoot = join(dirname(fileURLToPath(import.meta.url)), '..');
const engineFiles = JSON.parse(readFileSync(join(repoRoot, 'client/scene3d-engine.files.json'), 'utf8'));

const made = [];
after(() => made.forEach((folder) => rmSync(folder, { recursive: true, force: true })));

const scene = (field) => `class CesiumScene3D implements Scene3DCore {\n  ${field}\n}\n`;

/** A small repository with two engine files and a folder to release into. */
function sandbox() {
  const base = mkdtempSync(join(tmpdir(), 'scene3d-engine-'));
  made.push(base);
  const root = join(base, 'repo');
  const git = (...args) => {
    const run = spawnSync('git', ['-c', 'user.name=t', '-c', 'user.email=t@example.invalid', '-c', 'commit.gpgsign=false', ...args], { cwd: root, encoding: 'utf8' });
    assert.equal(run.status, 0, run.stderr);
  };
  const write = (path, text) => {
    mkdirSync(dirname(join(root, path)), { recursive: true });
    writeFileSync(join(root, path), text);
  };
  write('LICENSE', 'the licence\n');
  write('client/scene3d-engine.files.json', '["map/pointer.ts", "scene3d/scene3dContext.ts"]');
  write('client/src/map/pointer.ts', 'export const pointer = 1;\n');
  write('client/src/scene3d/scene3dContext.ts', scene('private readonly widget: CesiumWidget;'));
  git('init', '-q', '-b', 'master');
  git('add', '-A');
  git('commit', '-q', '-m', 'first');
  const to = join(base, 'releases');
  const release = (version) => writeRelease({ root, to, version, tested: '1.0.0', changes: 'Something.' });
  return { git, write, to, release };
}

describe('a release of the 3D engine', () => {
  it('holds the files of the commit, checksums that match them, and what a consumer needs beside them', () => {
    const { to, release } = sandbox();
    const { commit } = release('1.0.0');

    const sums = readFileSync(join(to, '1.0.0', 'SHA256SUMS'), 'utf8').trim().split('\n').map((line) => line.split('  '));
    assert.deepEqual(sums.map(([, file]) => file), ['src/map/pointer.ts', 'src/scene3d/scene3dContext.ts']);
    for (const [sum, file] of sums) {
      assert.equal(createHash('sha256').update(readFileSync(join(to, '1.0.0', file))).digest('hex'), sum);
    }
    assert.equal(readFileSync(join(to, '1.0.0', 'src/map/pointer.ts'), 'utf8'), 'export const pointer = 1;\n');
    assert.ok(readFileSync(join(to, '1.0.0', 'RELEASE.md'), 'utf8').includes(commit));
    assert.match(readFileSync(join(to, '1.0.0', 'NOTICE'), 'utf8'), /CesiumJS[\s\S]*Apache-2\.0/);
    assert.equal(readFileSync(join(to, '1.0.0', 'LICENSE'), 'utf8'), 'the licence\n');
  });

  it('refuses a tree with changes in no commit, and a commit that is not on master', () => {
    const { git, write, to, release } = sandbox();
    write('client/src/map/pointer.ts', 'export const pointer = 2;\n');
    assert.throws(() => release('1.0.0'), /in no commit/);

    git('switch', '-q', '-c', 'elsewhere');
    git('commit', '-q', '-am', 'second');
    assert.throws(() => release('1.0.0'), /not on master/);
    assert.ok(!existsSync(join(to, '1.0.0')));
  });

  it('never writes over a published release, nor numbers one below the last', () => {
    const { release } = sandbox();
    release('1.10.0');
    assert.throws(() => release('1.10.0'), /never edited/);
    assert.throws(() => release('1.9.0'), /older than 1\.10\.0/);
    assert.throws(() => release('next'), /not a version/);
  });

  it('says when the private field a host may reach into has changed', () => {
    const { git, write, to, release } = sandbox();
    const note = (version) => readFileSync(join(to, version, 'RELEASE.md'), 'utf8');
    release('1.0.0');
    release('1.0.1');
    assert.match(note('1.0.1'), /Unchanged since 1\.0\.0/);

    write('client/src/scene3d/scene3dContext.ts', scene('private readonly viewer: Viewer;'));
    git('commit', '-q', '-am', 'renamed');
    release('1.0.2');
    assert.match(note('1.0.2'), /Changed since 1\.0\.1/);
  });
});

describe('the list of engine files', () => {
  it('names files that exist, among them the scene with the field the release reports on', () => {
    // A name that matches nothing would drop out of the import check without a word.
    for (const file of engineFiles) {
      assert.ok(existsSync(join(repoRoot, 'client/src', file)), file);
    }
    const source = readFileSync(join(repoRoot, 'client/src/scene3d/scene3dContext.ts'), 'utf8');
    assert.equal(widgetField(source), 'private readonly widget: CesiumWidget;');
  });
});
