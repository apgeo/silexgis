// SPDX-License-Identifier: AGPL-3.0-or-later
//
// The survey compiler is three files that have to agree with each other and with the application:
// the overlay that adds it, its image, and the settings the application reads. Nothing fails loudly
// when they drift — a port named differently on the two sides is every upload ending "compiler not
// available", and a dropped hardening line is a compiler that runs over strangers' files with more
// reach than it was given. Both are silences, so what they depend on is pinned here.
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

const overlay = read('deploy', 'docker-compose.therion.yml');
const image = read('deploy', 'therion', 'Dockerfile');
const envExample = read('deploy', '.env.example');
const appImage = read('server', 'Dockerfile');
const solution = read('server', 'SilexGis.slnx');

/** The block of a top-level compose service, up to the next service or top-level key. */
function service(compose, name) {
  const start = compose.indexOf(`\n  ${name}:\n`);
  assert.notEqual(start, -1, `service ${name} is defined`);
  const rest = compose.slice(start + 1);
  const end = rest.slice(1).search(/\n(?: {2}[a-z][a-z0-9-]*:\n|[a-z])/);
  return end === -1 ? rest : rest.slice(0, end + 1);
}

describe('the compiler overlay', () => {
  const therion = service(overlay, 'therion');
  const api = service(overlay, 'api');

  it('tells the application where the compiler listens, at the port the image listens on', () => {
    assert.match(api, /SILEXGIS__SurveyCompiler__Url: http:\/\/therion:3100/);
    assert.match(image, /ASPNETCORE_HTTP_PORTS=3100/);
  });

  it('refuses to start beside an application that has not been told to use it', () => {
    assert.match(api, /SILEXGIS__SurveyCompiler__Mode: \$\{SILEXGIS__SurveyCompiler__Mode:\?/);
  });

  it('publishes no port, and joins only a network with no way out', () => {
    // The compiler runs over files somebody uploaded; reachable from outside, it is a Therion and a
    // TeX for strangers to run, and with a route out it is a way for a survey to send what it read.
    assert.doesNotMatch(therion, /\n {4}ports:/);
    assert.match(therion, /\n {4}networks:\n {6}- therion\n/);
    assert.match(overlay, /\nnetworks:\n(?: {2}#[^\n]*\n)* {2}therion:\n {4}internal: true\n/);
  });

  it('keeps the application on its own network as well as the compiler’s', () => {
    // Naming any network for a service takes it off the default one unless that is named too, and
    // the default network is where the database is.
    assert.match(api, /\n {4}networks:\n {6}- default\n {6}- therion\n/);
  });

  it('runs read-only, without capabilities or new privileges, and within limits', () => {
    assert.match(therion, /\n {4}read_only: true\n/);
    assert.match(therion, /\n {4}cap_drop:\n {6}- ALL\n/);
    assert.match(therion, /no-new-privileges:true/);
    assert.match(therion, /\n {4}mem_limit: /);
    assert.match(therion, /\n {4}cpus: /);
    assert.match(therion, /\n {4}pids_limit: \d+\n/);
  });

  it('weakens none of Docker’s own confinement to make room for an inner sandbox', () => {
    // Profiles that would let a sandbox run inside (no seccomp filter, no AppArmor, an unmasked
    // /proc) loosen the container's boundary towards the host; the container is the sandbox here.
    assert.doesNotMatch(overlay, /seccomp[:=]unconfined|apparmor[:=]unconfined|systempaths|privileged:/);
  });

  it('confines compiles with Landlock without touching the container’s seccomp or AppArmor profile', () => {
    // Landlock needs no profile change, so none is made — not even one that looks harmless: a
    // custom profile is the one place a later edit could quietly let more through.
    const lines = overlay.split('\n').filter((l) => !l.trimStart().startsWith('#')).join('\n');
    assert.doesNotMatch(lines, /seccomp|apparmor|label[:=]/i);
    const options = /\n {4}security_opt:\n((?: {6}- .*\n)+)/.exec(therion);
    assert.ok(options, 'the compiler has security options');
    assert.deepEqual(options[1].trim().split('\n').map((l) => l.trim()), ['- no-new-privileges:true']);
  });

  it('makes its runs on a volume the image prepared for an account with the application’s uid', () => {
    assert.match(therion, /- silexgis-compile-work:\/work\n/);
    assert.match(overlay, /\nvolumes:\n {2}silexgis-compile-work:/);
    // The old work volume is named only in the comment on removing it, never mounted or declared.
    const yaml = overlay.split('\n').filter((line) => !/^\s*#/.test(line)).join('\n');
    assert.doesNotMatch(yaml, /silexgis-therion-work/);
    assert.match(image, /SILEXGIS__SurveyCompiler__WorkDir=\/work/);
    // Both sides write and remove what the other made in the shared volume: one uid and gid, the
    // one the application's image runs as (the .NET images' app account).
    assert.match(image, /groupadd --gid 1654 therion/);
    assert.match(image, /useradd --uid 1654 --gid 1654 /);
    // The second is where a build worker's container of this image mounts the same volume.
    assert.match(image, /\nRUN mkdir -p \/work \/data\/compile-work && chown 1654:1654 \/work \/data\/compile-work\n/);
    assert.match(image, /\nUSER therion\n/);
    assert.match(appImage, /\/data\/compile-work[^\n]*&& chown -R app:app \/data/);
  });

  it('shares that one volume with the application, which is told where it is', () => {
    assert.match(api, /\n {4}volumes:\n {6}- silexgis-compile-work:\/data\/compile-work\n/);
    assert.match(api, /SILEXGIS__SurveyCompiler__SharedWorkDir: \/data\/compile-work\n/);
    assert.match(
      api,
      /SILEXGIS__SurveyCompiler__MaxConcurrentCompiles: \$\{SILEXGIS__TherionService__MaxConcurrentCompiles:-\d+\}\n/);
  });

  it('asks for path mode in the image, which offers it only where compiles are confined', () => {
    assert.match(image, /SILEXGIS__TherionService__PathMode=true/);
    assert.match(image, /SILEXGIS__TherionService__EndLeftoverProcesses=true/);
  });

  it('builds the image from the server sources, with the Dockerfile kept here', () => {
    assert.match(therion, /context: \.\.\/server\n/);
    assert.match(therion, /dockerfile: \.\.\/deploy\/therion\/Dockerfile\n/);
  });

  it('gives both sides one shared secret from one variable, and refuses to start without it', () => {
    // Two variables would let the two sides drift apart, which looks like no compiler at all; a
    // default would be a secret every installation shares, which is no secret.
    const guarded = /SILEXGIS__SurveyCompiler__ServiceSecret: \$\{SILEXGIS__SurveyCompiler__ServiceSecret:\?[^}\n]+\}\n/;
    assert.match(api, guarded);
    assert.match(therion, guarded);
    assert.doesNotMatch(overlay, /ServiceSecret:-/);
    assert.doesNotMatch(image, /ServiceSecret/);
  });

  it('checks its health on the one route open without the secret', () => {
    assert.match(therion, /\n {4}healthcheck:\n/);
    assert.match(therion, /GET \/health HTTP\/1\.0/);
    assert.match(therion, /\/dev\/tcp\/127\.0\.0\.1\/3100/);
  });
});

describe('the compiler image', () => {
  it('publishes the service project the solution lists', () => {
    assert.match(image, /dotnet publish src\/SilexGis\.TherionService /);
    assert.match(solution, /src\/SilexGis\.TherionService\/SilexGis\.TherionService\.csproj/);
    assert.match(image, /ENTRYPOINT \["dotnet", "SilexGis\.TherionService\.dll"\]/);
  });

  it('carries Therion and the programs it draws with, from a pinned release', () => {
    assert.match(image, /FROM ubuntu:26\.04 AS compiler/);
    for (const pkg of ['therion', 'texlive-base', 'texlive-metapost', 'util-linux', 'coreutils', 'aspnetcore-runtime-10.0']) {
      assert.match(image, new RegExp(`\\b${pkg.replace(/[.]/g, '\\.')}\\b`), `installs ${pkg}`);
    }
    assert.match(image, /--no-install-recommends/);
  });

  it('writes the hash of its installed packages after the last package is installed', () => {
    // The fifth line of the environment's fingerprint: an image rebuilt with other packages is
    // another compiler. Written before a later installation, the hash would miss that one.
    const compiler = image.slice(image.indexOf(' AS compiler'), image.indexOf(' AS runtime'));
    const written = compiler.indexOf('> /etc/silexgis-compiler-packages');
    assert.notEqual(written, -1, 'the compiler stage writes /etc/silexgis-compiler-packages');
    assert.match(compiler, /dpkg-query -W -f='\$\{Package\} \$\{Version\}\\n' \| sha256sum/);
    assert.equal(compiler.slice(written).search(/apt-get install|dpkg -i/), -1, 'no package is installed after the hash is written');
    assert.equal(image.slice(image.indexOf(' AS runtime')).search(/apt-get install|dpkg -i/), -1, 'the runtime stage installs no package');
  });

  it('runs without bubblewrap only because it says so, and installs none to be found', () => {
    // A bubblewrap present but unable to make namespaces under Docker's default profile would be
    // found by the runner and fail every compile; its absence is explicit, and so is the setting
    // that lets the runner start Therion with only the limits around it.
    assert.match(image, /SILEXGIS__SurveyCompiler__AllowUnsandboxed=true/);
    assert.doesNotMatch(image.split('\n').filter((l) => !l.trimStart().startsWith('#')).join('\n'), /bubblewrap/);
  });
});

describe('the compile launcher', () => {
  const stage = (name) => {
    const start = image.indexOf(` AS ${name}\n`);
    assert.notEqual(start, -1, `the image has a ${name} stage`);
    const next = image.indexOf('\nFROM ', start);
    return next === -1 ? image.slice(start) : image.slice(start, next);
  };

  it('is built static in a stage of its own, and the compiler stage receives only the program', () => {
    // A C compiler in the image a survey runs in is a tool handed to whatever the survey manages to
    // run. So the program is built elsewhere, static so it needs nothing from the stage it lands in.
    const launcher = stage('launcher');
    assert.match(launcher, /COPY native\/compile-launch\/compile-launch\.c /);
    assert.match(launcher, /gcc [^\n]*-static\b/);
    assert.match(launcher, /-Werror\b/);
    const compiler = stage('compiler');
    assert.match(compiler, /\nCOPY --from=launcher \/silexgis-compile-launch \/usr\/local\/bin\/\n/);
    for (const name of ['compiler', 'runtime']) {
      assert.doesNotMatch(stage(name), /\b(gcc|cc|clang|build-essential|libc6-dev)\b(?![-.\w])/, `the ${name} stage installs no C compiler`);
    }
    assert.ok(image.indexOf(' AS launcher') < image.indexOf(' AS compiler'), 'the launcher stage comes first');
  });

  it('runs two compiles at once by default, on both sides, with room for both in the container', () => {
    // The application starts no more compiles at once than the service runs, so the two read one
    // variable with one default. Each compile may use MaxMemoryBytes, so the container's own limit
    // holds that many of them.
    const therion = service(overlay, 'therion');
    const api = service(overlay, 'api');
    const both = /MaxConcurrentCompiles: \$\{SILEXGIS__TherionService__MaxConcurrentCompiles:-(\d+)\}/;
    const served = Number(therion.match(both)?.[1]);
    assert.equal(served, 2);
    assert.equal(Number(api.match(both)?.[1]), served);
    const perCompile = Number(therion.match(/MaxMemoryBytes: \$\{SILEXGIS__SurveyCompiler__MaxMemoryBytes:-(\d+)\}/)?.[1]);
    const limit = therion.match(/\n {4}mem_limit: \$\{SILEXGIS_THERION_MEMORY:-(\d+)g\}\n/);
    assert.ok(limit, 'the container has a memory limit in gigabytes');
    assert.ok(Number(limit[1]) * 1024 ** 3 >= served * perCompile, `${limit[1]}g holds ${served} compiles of ${perCompile} bytes`);
    assert.ok(Number(therion.match(/\n {4}pids_limit: (\d+)\n/)?.[1]) >= 512);
  });
});

describe('the application’s settings for it', () => {
  it('are offered in the sample environment file', () => {
    assert.match(envExample, /# SILEXGIS__SurveyCompiler__ServiceSecret=\n/);
    assert.match(envExample, /# SILEXGIS__SurveyCompiler__Mode=none/);
    assert.match(envExample, /# SILEXGIS__SurveyCompiler__Url=http:\/\/therion:3100/);
    assert.match(envExample, /# SILEXGIS__SurveyCompiler__MaxOutputBytes=\d+/);
  });

  it('include the compiler service’s own limits, which the overlay passes through to it', () => {
    // The service reads these from its own environment; set in .env and not passed through, they
    // would do nothing, and nobody would notice.
    const therion = service(overlay, 'therion');
    for (const name of ['MaxConcurrentCompiles', 'MaxProjectBytes']) {
      assert.match(envExample, new RegExp(`# SILEXGIS__TherionService__${name}=\\d+`), `sample offers ${name}`);
      assert.match(
        therion,
        new RegExp(`SILEXGIS__TherionService__${name}: \\$\\{SILEXGIS__TherionService__${name}:-\\d+\\}`),
        `overlay passes ${name}`);
    }
  });
});
