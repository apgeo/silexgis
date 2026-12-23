// SPDX-License-Identifier: AGPL-3.0-or-later
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

import { dockerRunArgs, overlayOf } from './e2e-git-server.mjs';

const repoRoot = join(dirname(fileURLToPath(import.meta.url)), '..');
const shipped = () => readFileSync(join(repoRoot, 'deploy', 'docker-compose.git.yml'), 'utf8');

test('the server is started at the image the deployment overlay pins, with its settings', () => {
  const overlay = overlayOf(shipped());

  assert.match(overlay.image, /^codeberg\.org\/forgejo\/forgejo:\d+\.\d+\.\d+-rootless$/);
  assert.equal(overlay.environment.FORGEJO__service__DISABLE_REGISTRATION, 'true');
  assert.equal(overlay.environment.FORGEJO__service__REQUIRE_SIGNIN_VIEW, 'true');
  // A setting the operator must give is left for the run to set, never read as its message.
  assert.equal('FORGEJO__server__ROOT_URL' in overlay.environment, false);
});

test('a default is read as its value, quotes are taken off, and a dotted key is kept whole', () => {
  const text = [
    'services:',
    '  git:',
    '    image: example/forgejo:${TAG:-1.2.3}',
    '    environment:',
    '      FORGEJO__server__ROOT_URL: ${URL:?set URL}',
    '      FORGEJO__quota.default__TOTAL: ${MAX:-42}',
    '      FORGEJO__server__DISABLE_SSH: "true"',
    '',
  ].join('\n');

  assert.deepEqual(overlayOf(text), {
    image: 'example/forgejo:1.2.3',
    environment: { 'FORGEJO__quota.default__TOTAL': '42', FORGEJO__server__DISABLE_SSH: 'true' },
  });
  assert.throws(() => overlayOf('services:\n  web:\n    image: x\n'), /names no image/);
});

test('the server is published on loopback only, with the overlay hardening and its own address', () => {
  const argv = dockerRunArgs({
    name: 'n', volume: 'n-data', port: '3093', overlay: { image: 'img:1', environment: { FORGEJO__a__B: 'c' } },
  });

  assert.equal(argv[argv.indexOf('-p') + 1], '127.0.0.1:3093:3000');
  assert.equal(argv[argv.indexOf('--cap-drop') + 1], 'ALL');
  assert.equal(argv[argv.indexOf('--security-opt') + 1], 'no-new-privileges:true');
  assert.equal(argv[argv.indexOf('-v') + 1], 'n-data:/var/lib/gitea');
  assert.ok(argv.includes('FORGEJO__a__B=c'));
  assert.ok(argv.includes('FORGEJO__server__ROOT_URL=http://127.0.0.1:3093/'));
  assert.equal(argv.at(-1), 'img:1');
});
