// SPDX-License-Identifier: AGPL-3.0-or-later
//
// The pipeline checker's image is built by clubs from the public source and run in their own CI over
// their own repositories, so what it may contain is a promise to them: the program, the two
// assemblies it references and what those bring, and the .NET runtime. No configuration, no secret,
// nothing of the application. What the published folder holds is compared with an allow-list by
// scripts/pipeline-lint-check.mjs, which needs Docker; this file holds the Dockerfile itself to the
// shape that makes the promise easy to keep, without Docker.
//
// Run with the rest: `node --test "deploy/**/*.test.mjs"`.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

const deployDir = dirname(fileURLToPath(import.meta.url));
const repoDir = join(deployDir, '..');
const read = (...parts) => readFileSync(join(repoDir, ...parts), 'utf8');

const dockerfile = read('deploy', 'pipeline-lint', 'Dockerfile');
const instructions = dockerfile
  .split('\n')
  .map((l) => l.trim())
  .filter((l) => l.length > 0 && !l.startsWith('#'));
const stages = [];
for (const line of instructions) {
  if (/^FROM\s/i.test(line)) {
    stages.push({ from: line, lines: [] });
  }
  stages.at(-1)?.lines.push(line);
}
const final = stages.at(-1);

describe('the pipeline checker image', () => {
  it('has a build stage and a runtime stage on the .NET runtime image', () => {
    assert.equal(stages.length, 2, 'two stages: build and runtime');
    assert.match(stages[0].from, /^FROM mcr\.microsoft\.com\/dotnet\/sdk:\S+ AS build$/i);
    assert.match(final.from, /^FROM mcr\.microsoft\.com\/dotnet\/runtime:\S+-alpine AS runtime$/i);
  });

  it('copies one thing from the build stage: the published folder', () => {
    const fromBuild = instructions.filter((l) => /^COPY\s+--from=/i.test(l));
    assert.deepEqual(fromBuild, ['COPY --from=build /out/ /app/']);
    const finalCopies = final.lines.filter((l) => /^(COPY|ADD)\s/i.test(l));
    assert.deepEqual(finalCopies, fromBuild, 'the runtime stage copies nothing from the build context');
  });

  it('builds only the checker, the two projects it references and the build files they read', () => {
    const copied = stages[0].lines
      .filter((l) => /^(COPY|ADD)\s/i.test(l))
      .flatMap((l) => l.split(/\s+/).slice(1, -1));
    assert.deepEqual(copied.sort(), [
      'Directory.Build.props',
      'Directory.Packages.props',
      'external/Directory.Packages.props',
      'external/ThIDE/Directory.Build.props',
      'external/ThIDE/src/Directory.Build.props',
      'external/ThIDE/src/Therion.Orientation/',
      'src/SilexGis.Domain/',
      'src/SilexGis.PipelineLint/',
      'src/SilexGis.Pipelines.Files/',
    ]);
    assert.ok(
      stages[0].lines.some((l) => /^RUN dotnet publish src\/SilexGis\.PipelineLint\s/.test(l)),
      'the build publishes the checker',
    );
  });

  it('names no secret in its environment and takes no build argument', () => {
    for (const line of instructions.filter((l) => /^(ENV|ARG)\s/i.test(l))) {
      assert.doesNotMatch(line, /secret|token|password|passwd|key|connection|credential/i, line);
    }
    assert.ok(!instructions.some((l) => /^ARG\s/i.test(l)), 'no build argument: nothing is handed in');
  });

  it('runs as an unprivileged user over a working folder, the checker as its entry point', () => {
    const users = final.lines.filter((l) => /^USER\s/i.test(l));
    assert.equal(users.length, 1, 'one USER in the runtime stage');
    assert.doesNotMatch(users[0], /^USER\s+(root|0)(\s|:|$)/i);
    assert.ok(final.lines.includes('WORKDIR /work'));
    assert.ok(final.lines.includes('ENTRYPOINT ["dotnet", "/app/silexgis-pipeline-lint.dll"]'));
    assert.ok(!final.lines.some((l) => /^(EXPOSE|VOLUME|HEALTHCHECK)\s/i.test(l)), 'it listens on nothing and keeps nothing');
  });
});
