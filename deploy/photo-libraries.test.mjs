// SPDX-License-Identifier: AGPL-3.0-or-later
//
// The photo-library overlays and the release each is written for move together.
//
// An overlay's mounts, cache and database image are the shapes of one release line, and its notes
// say what was measured on one named build; the build an operator installs is the one named in
// .env.example. Moved apart, nothing complains until somebody starts the overlay: a pin of the
// line before was once left beside mounts of the line after, and that stack does not start.
//
// Run with the rest: `node --test "deploy/**/*.test.mjs"`.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

const deployDir = dirname(fileURLToPath(import.meta.url));
const read = (name) => readFileSync(join(deployDir, name), 'utf8');
const envExample = read('.env.example');

/** Every value .env.example gives a setting, commented out or not. */
const pinsOf = (name) =>
  [...envExample.matchAll(new RegExp(`^#?\\s*${name}=(\\S+)\\s*$`, 'gm'))].map((m) => m[1]);

/** What a file says of a build, line by line, so a failure names the line to look at. */
const mentions = (text, pattern) =>
  text.split('\n').flatMap((line, i) => [...line.matchAll(pattern)].map((m) => ({ line: i + 1, build: m[1] })));

const overlays = [
  {
    file: 'docker-compose.immich.yml',
    setting: 'SILEXGIS_IMMICH_VERSION',
    image: 'ghcr.io/immich-app/immich-server',
    build: /\b(v\d+\.\d+\.\d+)\b/g,
    isBuild: /^v\d+\.\d+\.\d+$/,
  },
  {
    file: 'docker-compose.photoprism.yml',
    setting: 'SILEXGIS_PHOTOPRISM_VERSION',
    image: 'photoprism/photoprism',
    // Its builds are dates: year, month, day.
    build: /\b(2\d[01]\d[0-3]\d)\b/g,
    isBuild: /^2\d[01]\d[0-3]\d$/,
  },
];

for (const { file, setting, image, build, isBuild } of overlays) {
  describe(file, () => {
    const overlay = read(file);
    const pins = pinsOf(setting);

    it('is offered with one exact build, the same wherever .env.example names it', () => {
      assert.ok(pins.length > 0, `.env.example no longer names ${setting}`);
      assert.deepEqual([...new Set(pins)], [pins[0]], `.env.example names several builds for ${setting}`);
      assert.match(pins[0], isBuild, 'a named build, never a tag that moves');
    });

    it('takes the build from that setting and will not start without it', () => {
      const line = overlay.split('\n').find((l) => l.trim().startsWith(`image: ${image}:`));
      assert.ok(line, `no service runs ${image}`);
      assert.ok(line.includes(`${image}:\${${setting}:?`), `the image does not insist on ${setting}: ${line.trim()}`);
    });

    it('says of no other build that it was measured or is to be pinned', () => {
      const named = mentions(overlay, build);
      assert.ok(named.length > 0, 'the overlay no longer says which build it was tried with');
      const others = named.filter((m) => m.build !== pins[0]);
      assert.deepEqual(
        others, [],
        `these lines of ${file} speak of a build other than ${pins[0]}, which .env.example pins: `
          + 'try the overlay with the new build, and correct what the lines say of it',
      );
    });
  });
}

describe('the Immich release line', () => {
  it('is the one its overlay and .env.example are both written for', () => {
    const major = pinsOf('SILEXGIS_IMMICH_VERSION')[0].match(/^v\d+/)[0];
    for (const name of ['docker-compose.immich.yml', '.env.example']) {
      const lines = mentions(read(name), /\b(v\d+) (?:line|shapes)\b/g);
      assert.ok(lines.length > 0, `${name} no longer says which release line it is written for`);
      assert.deepEqual(lines.filter((m) => m.build !== major), [], `${name} is written for another line than ${major}`);
    }
  });
});
