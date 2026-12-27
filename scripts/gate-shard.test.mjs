// SPDX-License-Identifier: AGPL-3.0-or-later

// The shards must add up to the whole suite: every class in exactly one shard, the same deal for
// the same tree, and no test hiding in a file the class convention would never deal out.

import { strict as assert } from 'node:assert';
import { execFileSync } from 'node:child_process';
import { existsSync, readFileSync } from 'node:fs';
import { basename, dirname, join, relative } from 'node:path';
import { describe, it } from 'node:test';

import { filterExpression } from './gate-affected.mjs';
import { listClasses, shard, testDir } from './gate-shard.mjs';

describe('dealing the suite into shards', () => {
  it('every class lands in exactly one shard, whatever the count', () => {
    const all = listClasses();
    assert.ok(all.length > 100, `expected the real suite, saw ${all.length} classes`);
    for (const count of [1, 3, 8, 12, 50]) {
      const dealt = [];
      for (let i = 0; i < count; i++) dealt.push(...shard(all, i, count));
      assert.deepEqual(dealt.sort(), [...all].sort(), `count ${count} loses or doubles a class`);
    }
  });

  it('is deterministic and balanced to within one class', () => {
    const all = listClasses();
    const sizes = Array.from({ length: 8 }, (_, i) => shard(all, i, 8).length);
    assert.ok(Math.max(...sizes) - Math.min(...sizes) <= 1, `uneven: ${sizes}`);
    assert.deepEqual(shard(all, 3, 8), shard(all, 3, 8));
  });

  it('refuses an index outside the count', () => {
    assert.throws(() => shard(['A'], 1, 1));
    assert.throws(() => shard(['A'], -1, 2));
    assert.throws(() => shard(['A'], 0, 0));
  });

  // The convention is "a top-level *Tests.cs file is a class". A [Fact] or [Theory] anywhere else
  // — a subfolder, a file named differently — would be in no shard and run in no CI job, and
  // nothing would say so. Nested test classes inside a *Tests.cs file are fine: the filter pins
  // the outer class name, which selects everything within it. So is another part of such a class,
  // in a top-level file named `<Class>Tests.<Part>.cs` beside `<Class>Tests.cs`: the same filter
  // selects it. The files looked at are the ones git tracks or would add: a file git ignores is in
  // no commit, so in no CI job either, and is the checkout's own business.
  it('no test attribute lives in a file the convention does not deal', () => {
    const listed = execFileSync('git', ['ls-files', '--cached', '--others', '--exclude-standard', '-z', '--', '.'], {
      cwd: testDir,
      encoding: 'utf8',
      maxBuffer: 64 * 1024 * 1024,
    });
    const offenders = [];
    for (const path of listed.split('\0').filter((p) => p.endsWith('.cs'))) {
      const full = join(testDir, path);
      if (!existsSync(full)) continue;
      if (!/\[(Fact|Theory)\b/.test(readFileSync(full, 'utf8'))) continue;
      const entry = basename(full);
      const part = /^([A-Za-z0-9]+Tests)\.[A-Za-z0-9]+\.cs$/.exec(entry);
      const topLevel =
        dirname(full) === testDir &&
        (/^[A-Za-z0-9]+Tests\.cs$/.test(entry) || (part !== null && existsSync(join(testDir, `${part[1]}.cs`))));
      if (!topLevel) offenders.push(relative(testDir, full));
    }
    assert.ok(listed.length > 0, 'git listed no files in the test project');
    assert.deepEqual(offenders, [], `tests outside the class convention would run in no shard: ${offenders.join(', ')}`);
  });

  // A class declared in another's file is dealt with that file: the filter has to name it.
  it('every class with tests of its own is named by the filter of the whole deal', () => {
    const filter = filterExpression(listClasses());
    const missed = [];
    for (const file of listClasses()) {
      const source = readFileSync(join(testDir, `${file}.cs`), 'utf8');
      const declared = [...source.matchAll(/^(?!\s)[a-z ]*class (\w+)/gm)];
      declared.forEach((m, i) => {
        const body = source.slice(m.index, declared[i + 1]?.index);
        if (m[0].includes('abstract ') || !/\[(Fact|Theory)\b/.test(body)) return;
        if (!filter.includes(`.${m[1]}.`)) missed.push(m[1]);
      });
    }
    assert.deepEqual(missed, []);
    for (const name of ['AuthRateLimitTests', 'PublicQrRateLimitTests', 'TokenCertificateStoreTests']) {
      assert.ok(filter.includes(`.${name}.`), `${name} is declared in another class's file and is not named`);
    }
  });
});
