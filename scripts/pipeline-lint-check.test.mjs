// SPDX-License-Identifier: AGPL-3.0-or-later
//
// The image check's own logic, without Docker: how the allow-list is matched, what counts as added
// to the base image, and the allow-list itself. The check is the proof of what the checker's image
// contains, so a matcher that let everything through would turn it into a check that passes either
// way.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';
import { added, finalBase, matches, missing, notAllowed, parseArgs } from './pipeline-lint-check.mjs';

const scriptDir = dirname(fileURLToPath(import.meta.url));
const allowList = JSON.parse(readFileSync(join(scriptDir, 'pipeline-lint-allow-list.json'), 'utf8')).added;

describe('the allow-list matcher', () => {
  it('matches a name exactly, and nothing longer or shorter', () => {
    assert.ok(matches('/app/YamlDotNet.dll', '/app/YamlDotNet.dll'));
    assert.ok(!matches('/app/YamlDotNet.dll', '/app/YamlDotNet.dll.bak'));
    assert.ok(!matches('/app/YamlDotNet.dll', '/app/YamlDotNetXdll'), 'a dot is a dot, not any character');
    assert.ok(!matches('/app', '/app/secrets.json'));
  });

  it('reads * as one segment and ** as any depth', () => {
    assert.ok(matches('/app/*.dll', '/app/a.dll'));
    assert.ok(!matches('/app/*.dll', '/app/runtimes/a.dll'));
    assert.ok(matches('/app/**', '/app/runtimes/linux/a.so'));
  });

  it('names every path that is not on the list, and every exact name that is not present', () => {
    const list = ['/app', '/app/a.dll', '/app/*.json', '/work'];
    assert.deepEqual(notAllowed(['/app', '/app/a.dll', '/app/x.json', '/app/appsettings.ini', '/etc/token'], list), [
      '/app/appsettings.ini',
      '/etc/token',
    ]);
    assert.deepEqual(missing(['/app', '/work'], list), ['/app/a.dll']);
  });

  it('counts as added only what the base image does not have', () => {
    assert.deepEqual(added(['/', '/etc', '/app', '/app/a.dll', '/work'], ['/', '/etc']), ['/app', '/app/a.dll', '/work']);
  });
});

describe('the allow-list', () => {
  it('holds the program and the two assemblies it references, and only paths under the two folders it uses', () => {
    for (const name of ['/app/silexgis-pipeline-lint.dll', '/app/SilexGis.Domain.dll', '/app/SilexGis.Pipelines.Files.dll']) {
      assert.ok(allowList.includes(name), name);
    }
    for (const entry of allowList) {
      assert.match(entry, /^\/(app|work)(\/|$)/, entry);
    }
  });

  it('names no configuration file and no assembly of the application', () => {
    for (const entry of allowList) {
      assert.doesNotMatch(entry, /appsettings|\.env|secret|token|key|Infrastructure|SilexGis\.Api|Npgsql|EntityFramework/i, entry);
      assert.ok(!entry.includes('**'), `${entry}: a whole subtree is never allowed`);
    }
  });
});

describe('the command line and the Dockerfile', () => {
  it('reads its options and refuses an unknown one', () => {
    assert.deepEqual(parseArgs(['--image', 'x:y', '--no-build', '--remove']), {
      image: 'x:y',
      build: false,
      remove: true,
      work: null,
    });
    assert.throws(() => parseArgs(['--network']));
    assert.throws(() => parseArgs(['--image']));
  });

  it('takes the base of the last stage', () => {
    assert.equal(finalBase('FROM a AS build\nRUN x\nFROM b:1-alpine AS runtime\n'), 'b:1-alpine');
    const dockerfile = readFileSync(join(scriptDir, '..', 'deploy', 'pipeline-lint', 'Dockerfile'), 'utf8');
    assert.match(finalBase(dockerfile), /^mcr\.microsoft\.com\/dotnet\/runtime:/);
  });
});
