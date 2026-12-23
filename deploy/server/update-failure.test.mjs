// SPDX-License-Identifier: AGPL-3.0-or-later
//
// An update that did not happen must never be reported as one.
//
// update.sh fast-forwards the checkout, builds the images, starts the containers (the API applies
// its database migrations as it starts) and waits for the public health address. Each of those can
// fail, and each failure has to stop the update, put the previous version back, check that it really
// is back, and say which of those things is true. The failure this suite was written for: the build
// and the start were two commands inside one function called as an `if` condition, where bash ignores
// `set -e`, so a failed build fell through to `up -d`, which happily restarted the OLD images; the old
// API answered healthy and the script printed "Updated old -> new" with exit 0.
//
// These tests run the real script with stand-ins first on PATH: a `docker` that keeps a small state
// (which commit's images were last built, which are running) and fails on request at a given commit,
// and a `curl` that answers the health address healthy or not depending on which commit is running.
// So what is checked is what the script does, not what its text says.

import { describe, it } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { chmodSync, existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));

// update.sh is a bash script for the Linux server and the stand-ins are extensionless shell
// scripts found through a `:`-separated PATH; a Windows runner has neither, so this suite is
// skipped there and only there.
const SKIP_ON_WINDOWS =
  process.platform === 'win32' && 'update.sh is a bash script and needs a POSIX shell, which a Windows runner does not provide';

/**
 * The stand-in `docker`. State lives in $STANDIN_STATE: `built` is the commit whose images the
 * tags point at, `running` the commit whose containers run. Failures are chosen through the
 * environment by naming the commit at which a step fails:
 *   STANDIN_DB            running | stopped   (whether `compose ps` lists db)
 *   STANDIN_BUILD_FAIL    space-separated commits at which `compose build` fails
 *   STANDIN_BUILD_KILL    commits at which `compose build` SIGTERMs the updater, as a dropped
 *                         SSH session or a host shutdown would
 *   STANDIN_UP_FAIL       commits at which `compose up -d` fails after starting the new API
 *                         (a migration that throws leaves the API unhealthy and its dependants
 *                         refuse to start, which is how compose reports it)
 * Every call is appended to $STANDIN_STATE/calls so a test can see what the script asked for.
 */
const DOCKER = `#!/usr/bin/env bash
state="$STANDIN_STATE"
echo "$*" >> "$state/calls"
head="$(git -C "$SILEXGIS_APP_DIR" rev-parse HEAD)"
fails_at() { case " $1 " in *" $head "*) return 0 ;; esac; return 1; }
case "$1 $2" in
"compose ps")
	if [ "$STANDIN_DB" = stopped ]; then printf 'api\\nweb\\n'; else printf 'db\\napi\\nweb\\n'; fi
	exit 0 ;;
"compose build")
	# An operator's SSH session dropping mid-build: the updater is signalled and never finishes.
	if fails_at "$STANDIN_BUILD_KILL"; then kill -TERM "$PPID"; sleep 1; exit 143; fi
	if fails_at "$STANDIN_BUILD_FAIL"; then echo "stand-in docker: build failed at $head" >&2; exit 17; fi
	echo "$head" > "$state/built"; exit 0 ;;
"compose up")
	# The containers are recreated from whatever the tags point at -- which, after a failed
	# build, is still the previous version.
	if [ "$3" = "-d" ] && [ "$4" = "--wait" ] && [ "$5" = db ]; then echo db-started >> "$state/events"; exit 0; fi
	cp "$state/built" "$state/running"
	if fails_at "$STANDIN_UP_FAIL"; then echo "stand-in docker: dependency failed to start: container api is unhealthy" >&2; exit 1; fi
	exit 0 ;;
"compose logs") echo "stand-in api log line"; exit 0 ;;
"compose exec")
	# Only the git server's queue flush is asked for here; STANDIN_EXEC_FAIL makes it fail.
	echo "exec $*" >> "$state/events"
	[ -z "$STANDIN_EXEC_FAIL" ] || exit 1
	exit 0 ;;
"image prune"|"builder prune") exit 0 ;;
esac
echo "stand-in docker: unexpected call: $*" >&2
exit 99
`;

/** The stand-in `curl`: healthy unless the running commit is listed in STANDIN_UNHEALTHY. */
const CURL = `#!/usr/bin/env bash
running="$(cat "$STANDIN_STATE/running")"
case " $STANDIN_UNHEALTHY " in *" $running "*) exit 22 ;; esac
echo Healthy
`;

/** Stands in for the real backup script, which has its own suite: it records that it ran. */
const BACKUP = `#!/bin/sh
set -eu
mkdir -p "$1"
echo dump > "$1/db.sql.gz"
`;

function git(cwd, ...args) {
  const r = spawnSync('git', ['-c', 'user.name=t', '-c', 'user.email=t@t', ...args], { cwd, encoding: 'utf8' });
  assert.equal(r.status, 0, r.stderr);
  return r.stdout.trim();
}

/** A checkout one commit behind its origin, a deploy folder, the stand-ins, and their state. */
function sandbox() {
  const root = mkdtempSync(join(tmpdir(), 'silexgis-update-'));
  const origin = join(root, 'origin');
  const app = join(root, 'app');
  const bin = join(root, 'bin');
  const state = join(root, 'state');
  for (const d of [origin, bin, state]) mkdirSync(d);
  git(origin, 'init', '-q', '-b', 'master');
  writeFileSync(join(origin, 'a'), '1');
  git(origin, 'add', 'a');
  git(origin, 'commit', '-q', '-m', 'one');
  git(root, 'clone', '-q', origin, app);
  writeFileSync(join(origin, 'a'), '2');
  git(origin, 'commit', '-q', '-am', 'two');
  const old = git(app, 'rev-parse', 'HEAD');
  const next = git(origin, 'rev-parse', 'HEAD');
  mkdirSync(join(app, 'deploy', 'scripts'), { recursive: true });
  writeFileSync(join(app, 'deploy', '.env'), 'SILEXGIS_PUBLIC_URL=http://127.0.0.1:9\n');
  writeFileSync(join(app, 'deploy', 'scripts', 'backup.sh'), BACKUP);
  writeFileSync(join(bin, 'docker'), DOCKER);
  writeFileSync(join(bin, 'curl'), CURL);
  chmodSync(join(bin, 'docker'), 0o755);
  chmodSync(join(bin, 'curl'), 0o755);
  // Before the update the old version is built and running.
  writeFileSync(join(state, 'built'), `${old}\n`);
  writeFileSync(join(state, 'running'), `${old}\n`);
  return { root, app, bin, state, old, next };
}

function run(box, env = {}, { script = join(here, 'update.sh'), args = [] } = {}) {
  const result = spawnSync('bash', [script, ...args], {
    encoding: 'utf8',
    env: {
      ...process.env,
      PATH: `${box.bin}:${process.env.PATH}`,
      SILEXGIS_APP_DIR: box.app,
      SILEXGIS_BACKUP_DIR: join(box.root, 'backups'),
      SILEXGIS_UPDATE_LOCK: join(box.root, 'update.lock'),
      // One health probe per wait: the stand-in answers at once, so there is nothing to wait for.
      SILEXGIS_HEALTH_TIMEOUT: '0',
      STANDIN_STATE: box.state,
      STANDIN_DB: 'running',
      STANDIN_BUILD_FAIL: '',
      STANDIN_BUILD_KILL: '',
      STANDIN_UP_FAIL: '',
      STANDIN_UNHEALTHY: '',
      STANDIN_EXEC_FAIL: '',
      ...env,
    },
  });
  const read = (f) => (existsSync(join(box.state, f)) ? readFileSync(join(box.state, f), 'utf8') : '');
  return {
    ...result,
    out: result.stdout + result.stderr,
    head: git(box.app, 'rev-parse', 'HEAD'),
    running: read('running').trim(),
    calls: read('calls'),
    events: read('events'),
  };
}

function withBox(fn) {
  const box = sandbox();
  try {
    fn(box);
  } finally {
    rmSync(box.root, { recursive: true, force: true });
  }
}

describe('update.sh', { skip: SKIP_ON_WINDOWS }, () => {
  it('updates, and says so, when the build, the start and the health check all succeed', () => {
    withBox((box) => {
      const r = run(box);
      assert.equal(r.status, 0, r.out);
      assert.equal(r.head, box.next);
      assert.equal(r.running, box.next);
      assert.match(r.stdout, /Updated [0-9a-f]+ -> [0-9a-f]+/);
      assert.ok(existsSync(join(box.root, 'backups')), 'a backup was taken first');
    });
  });

  it('stops, rolls back and says the build failed when the new images do not build', () => {
    withBox((box) => {
      const r = run(box, { STANDIN_BUILD_FAIL: box.next });
      assert.notEqual(r.status, 0, r.out);
      assert.doesNotMatch(r.out, /Updated /);
      assert.doesNotMatch(r.out, /Healthy at/);
      assert.match(r.stderr, /build failed at/, 'the build’s own error stays visible');
      assert.match(r.stderr, /FAILED: the new version did not build/);
      assert.match(r.stderr, /previous version \([0-9a-f]+\) is running again/);
      assert.equal(r.head, box.old, 'the checkout is back on the previous commit');
      assert.equal(r.running, box.old);
      // The rollback rebuilds from the local cache: an unreachable registry may be why it failed.
      assert.match(r.calls, /^compose build$/m);
    });
  });

  it('says a migration may have run, and where the backup is, when the new version does not start', () => {
    withBox((box) => {
      const r = run(box, { STANDIN_UP_FAIL: box.next, STANDIN_UNHEALTHY: box.next });
      assert.notEqual(r.status, 0, r.out);
      assert.doesNotMatch(r.out, /Updated /);
      assert.match(r.stderr, /FAILED: the new version did not start/);
      assert.match(r.stderr, /previous version \([0-9a-f]+\) is running again/);
      assert.match(r.stderr, /database migration/);
      assert.match(r.stderr, new RegExp(`restore the backup at ${join(box.root, 'backups')}/\\d{8}T\\d{6}Z`));
      assert.equal(r.head, box.old);
      assert.equal(r.running, box.old);
    });
  });

  it('rolls back and says so when the new version starts but never answers healthy', () => {
    withBox((box) => {
      const r = run(box, { STANDIN_UNHEALTHY: box.next });
      assert.notEqual(r.status, 0, r.out);
      assert.doesNotMatch(r.out, /Updated /);
      assert.match(r.stderr, /FAILED: the new version did not become healthy/);
      assert.match(r.stderr, /previous version \([0-9a-f]+\) is running again/);
      assert.match(r.out, /stand-in api log line/, 'the API’s log is shown');
      assert.equal(r.head, box.old);
      assert.equal(r.running, box.old);
    });
  });

  it('never claims the previous version is back when rebuilding it fails too', () => {
    withBox((box) => {
      const r = run(box, { STANDIN_BUILD_FAIL: `${box.old} ${box.next}` });
      assert.notEqual(r.status, 0, r.out);
      assert.doesNotMatch(r.out, /Updated /);
      assert.doesNotMatch(r.out, /is running again|previous version restored/);
      assert.match(r.stderr, /the previous version could not be put back/);
    });
  });

  it('never claims the previous version is back when it does not answer healthy', () => {
    withBox((box) => {
      const r = run(box, { STANDIN_UNHEALTHY: `${box.old} ${box.next}` });
      assert.notEqual(r.status, 0, r.out);
      assert.doesNotMatch(r.out, /Updated /);
      assert.doesNotMatch(r.out, /is running again|previous version restored/);
      assert.match(r.stderr, /the previous version did not come back up/);
      assert.match(r.stderr, /restore\.sh/);
    });
  });

  it('starts a stopped database and backs it up before updating, rather than skipping the backup', () => {
    withBox((box) => {
      const r = run(box, { STANDIN_DB: 'stopped' });
      assert.equal(r.status, 0, r.out);
      assert.doesNotMatch(r.out, /nothing to back up/);
      assert.match(r.events, /db-started/);
      const backups = join(box.root, 'backups');
      const taken = spawnSync('find', [backups, '-name', 'db.sql.gz'], { encoding: 'utf8' }).stdout.trim();
      assert.ok(taken, 'a backup was taken');
    });
  });

  it('finishes an update an interrupted run left half done, rather than calling it up to date', () => {
    withBox((box) => {
      const first = run(box, { STANDIN_BUILD_KILL: box.next });
      assert.notEqual(first.status, 0, first.out);
      assert.doesNotMatch(first.out, /Updated /);
      assert.equal(first.running, box.old, 'the interrupted run never started the new version');

      const check = run(box, {}, { args: ['--check'] });
      assert.equal(check.status, 0, check.out);
      assert.doesNotMatch(check.stdout, /^up to date$/m, 'the old version is what is running');

      const second = run(box);
      assert.equal(second.status, 0, second.out);
      assert.doesNotMatch(second.out, /already up to date/);
      assert.equal(second.running, box.next);
      assert.match(second.stdout, new RegExp(`Updated ${box.old.slice(0, 7)}[0-9a-f]* -> ${box.next.slice(0, 7)}`));

      const third = run(box);
      assert.equal(third.status, 0, third.out);
      assert.match(third.out, /already up to date/, 'once deployed, it is up to date');
    });
  });

  // The update runs from a copy installed outside the checkout, which nothing else refreshes: a fix
  // to this script would otherwise reach a host only when someone re-ran the installer.
  const withNewerScript = (fn) =>
    withBox((box) => {
      const origin = join(box.root, 'origin');
      const newer = `${readFileSync(join(here, 'update.sh'), 'utf8')}\n# a newer revision of this script\n`;
      mkdirSync(join(origin, 'deploy', 'server'), { recursive: true });
      writeFileSync(join(origin, 'deploy', 'server', 'update.sh'), newer);
      git(origin, 'add', 'deploy/server/update.sh');
      git(origin, 'commit', '-q', '-m', 'three');
      const installed = join(box.root, 'ops', 'update.sh');
      mkdirSync(dirname(installed));
      writeFileSync(installed, readFileSync(join(here, 'update.sh')));
      chmodSync(installed, 0o755);
      fn({ ...box, next: git(origin, 'rev-parse', 'HEAD') }, installed, newer);
    });

  it('refreshes its installed copy from the checkout after a successful update', () => {
    withNewerScript((box, installed, newer) => {
      const r = run(box, {}, { script: installed });
      assert.equal(r.status, 0, r.out);
      assert.equal(readFileSync(installed, 'utf8'), newer);
      assert.match(r.stdout, /refreshed/);
    });
  });

  it('leaves its installed copy alone when the update fails', () => {
    withNewerScript((box, installed, newer) => {
      const before = readFileSync(installed, 'utf8');
      const r = run(box, { STANDIN_BUILD_FAIL: box.next }, { script: installed });
      assert.notEqual(r.status, 0, r.out);
      assert.equal(readFileSync(installed, 'utf8'), before);
      assert.notEqual(before, newer);
    });
  });
});

describe('update.sh and the survey compiler secret', { skip: SKIP_ON_WINDOWS }, () => {
  const SECRET_LINE = /^SILEXGIS__SurveyCompiler__ServiceSecret=([0-9a-f]{64})$/m;
  const envOf = (box) => readFileSync(join(box.app, 'deploy', '.env'), 'utf8');
  const setEnv = (box, text) => writeFileSync(join(box.app, 'deploy', '.env'), text);

  it('adds a secret, unprinted and once, where the overlay is in use and .env has none', () => {
    withBox((box) => {
      setEnv(box, 'SILEXGIS_PUBLIC_URL=http://127.0.0.1:9\nCOMPOSE_FILE=docker-compose.yml:docker-compose.therion.yml');
      const r = run(box);
      assert.equal(r.status, 0, r.out);
      const env = envOf(box);
      const secret = env.match(SECRET_LINE)?.[1];
      assert.ok(secret, `a 64-digit secret was appended:\n${env.replace(/[0-9a-f]{64}/g, '<secret>')}`);
      assert.match(env, /docker-compose\.therion\.yml\n/, 'the line before it is not joined to it');
      assert.ok(!r.out.includes(secret), 'the secret is never printed');
      assert.match(r.stdout, /Added a shared secret for the survey compiler/);

      // The next update finds it and leaves it as it is.
      writeFileSync(join(box.state, 'built'), `${box.next}\n`);
      const again = run(box, {}, { args: ['--force'] });
      assert.equal(again.status, 0, again.out);
      assert.equal(envOf(box), env);
      assert.doesNotMatch(again.stdout, /Added a shared secret/);
    });
  });

  it('adds one where the compiler is asked for by its mode alone', () => {
    withBox((box) => {
      setEnv(box, 'SILEXGIS_PUBLIC_URL=http://127.0.0.1:9\nSILEXGIS__SurveyCompiler__Mode=service\n');
      const r = run(box);
      assert.equal(r.status, 0, r.out);
      assert.match(envOf(box), SECRET_LINE);
    });
  });

  it('adds it before anything else is done, so an update that then fails keeps it', () => {
    withBox((box) => {
      setEnv(box, 'SILEXGIS_PUBLIC_URL=http://127.0.0.1:9\nCOMPOSE_FILE=docker-compose.yml:docker-compose.therion.yml\n');
      const r = run(box, { STANDIN_BUILD_FAIL: box.next });
      assert.notEqual(r.status, 0, r.out);
      assert.match(envOf(box), SECRET_LINE);
      assert.ok(r.stdout.indexOf('Added a shared secret') < r.stdout.indexOf('Backup ->'), r.out);
    });
  });

  it('touches nothing without the overlay, with a secret already set, or when only asked to check', () => {
    withBox((box) => {
      const plain = 'SILEXGIS_PUBLIC_URL=http://127.0.0.1:9\nSILEXGIS__SurveyCompiler__Mode=none\n';
      setEnv(box, plain);
      assert.equal(run(box).status, 0);
      assert.equal(envOf(box), plain);
    });
    withBox((box) => {
      const set = 'SILEXGIS_PUBLIC_URL=http://127.0.0.1:9\nCOMPOSE_FILE=docker-compose.yml:docker-compose.therion.yml\nSILEXGIS__SurveyCompiler__ServiceSecret=invented0secret\n';
      setEnv(box, set);
      assert.equal(run(box).status, 0);
      assert.equal(envOf(box), set);
    });
    withBox((box) => {
      const missing = 'SILEXGIS_PUBLIC_URL=http://127.0.0.1:9\nCOMPOSE_FILE=docker-compose.yml:docker-compose.therion.yml\n';
      setEnv(box, missing);
      const r = run(box, {}, { args: ['--check'] });
      assert.equal(r.status, 0, r.out);
      assert.equal(envOf(box), missing);
      assert.match(r.stdout, /the next update adds one/);
    });
  });
});

describe('update.sh and the git server\'s version', { skip: SKIP_ON_WINDOWS }, () => {
  const overlay = (tag) => `services:\n  git:\n    image: codeberg.org/forgejo/forgejo:\${SILEXGIS_GIT_IMAGE_TAG:-${tag}}\n`;

  /** The ordinary sandbox, with the git overlay pinning `from` at the deployed commit and `to` at the next. */
  function withGitBox(from, to, env, fn) {
    withBox((box) => {
      const origin = join(box.root, 'origin');
      mkdirSync(join(origin, 'deploy'), { recursive: true });
      writeFileSync(join(origin, 'deploy', 'docker-compose.git.yml'), overlay(from));
      git(origin, 'add', 'deploy');
      git(origin, 'commit', '-q', '-m', 'pinned');
      git(box.app, 'pull', '-q', '--ff-only');
      box.old = git(box.app, 'rev-parse', 'HEAD');
      writeFileSync(join(origin, 'deploy', 'docker-compose.git.yml'), overlay(to));
      git(origin, 'commit', '-q', '--allow-empty', '-am', 'raised');
      box.next = git(origin, 'rev-parse', 'HEAD');
      writeFileSync(join(box.state, 'built'), `${box.old}\n`);
      writeFileSync(join(box.state, 'running'), `${box.old}\n`);
      writeFileSync(join(box.app, 'deploy', '.env'), `SILEXGIS_PUBLIC_URL=http://127.0.0.1:9\n${env}`);
      fn(box);
    });
  }
  const IN_USE = 'COMPOSE_FILE=docker-compose.yml:docker-compose.git.yml\n';

  it('says, before anything is done, that a new patch version cannot be rolled back but by the backup', () => {
    withGitBox('15.0.14-rootless', '15.0.15-rootless', IN_USE, (box) => {
      const check = run(box, {}, { args: ['--check'] });
      assert.equal(check.status, 0, check.out);
      assert.match(check.stdout, /git server: 15\.0\.14-rootless -> 15\.0\.15-rootless\n/);
      assert.match(check.stdout, /cannot go back to 15\.0\.14-rootless/);
      const r = run(box);
      assert.equal(r.status, 0, r.out);
      assert.ok(r.stdout.indexOf('git server: 15.0.14') < r.stdout.indexOf('Backup ->'), r.out);
      assert.doesNotMatch(r.events, /flush-queues/, 'nothing to flush between patch versions');
    });
  });

  it('empties the queues after the backup across a major version, and names the git server in a failure', () => {
    withGitBox('15.0.14-rootless', '16.0.1-rootless', IN_USE, (box) => {
      const r = run(box, { STANDIN_UP_FAIL: box.next });
      assert.notEqual(r.status, 0, r.out);
      assert.match(r.stdout, /\(a new major version\)/);
      assert.match(r.events, /^exec compose exec -T git forgejo manager flush-queues$/m);
      assert.ok(r.stdout.indexOf('Backup ->') < r.stdout.indexOf('Emptying the git server'), r.out);
      assert.match(r.stderr, /the git server too: if 16\.0\.1-rootless has started, 15\.0\.14-rootless will not start/);
    });
    withGitBox('15.0.14-rootless', '16.0.1-rootless', IN_USE, (box) => {
      const r = run(box, { STANDIN_EXEC_FAIL: '1' });
      assert.equal(r.status, 0, r.out);
      assert.match(r.stdout, /queues could not be emptied/);
    });
  });

  it('says nothing without the overlay, with a tag pinned in .env, or when the pin does not move', () => {
    for (const [from, to, env] of [
      ['15.0.14-rootless', '16.0.1-rootless', ''],
      ['15.0.14-rootless', '16.0.1-rootless', `${IN_USE}SILEXGIS_GIT_IMAGE_TAG=15.0.14-rootless\n`],
      ['15.0.14-rootless', '15.0.14-rootless', IN_USE],
    ]) {
      withGitBox(from, to, env, (box) => {
        const r = run(box, {}, { args: ['--force'] });
        assert.equal(r.status, 0, r.out);
        assert.doesNotMatch(r.out, /git server/);
        assert.doesNotMatch(r.events, /flush-queues/);
      });
    }
  });
});
