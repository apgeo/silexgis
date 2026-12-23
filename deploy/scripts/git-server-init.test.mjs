// SPDX-License-Identifier: AGPL-3.0-or-later
//
// The git server's set-up script writes the one password the application administers its git
// server with. It must reach the git server and .env and nowhere else: not a command line (every
// process list on the machine shows those), not the script's output, not a file left behind.
//
// These tests run the real script under `sh` with a stand-in `docker` first on PATH, which records
// every command line it is given and what curl is fed on its standard input, and answers as the
// git server would. What they assert is what the script does with .env and with the password. The
// script against a real git server -- run twice, then a backup, a rehearsal and a restore of it -- needs
// Docker and the images, and is not part of this suite.

import { describe, it } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { chmodSync, cpSync, existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const deploy = dirname(here);

const SKIP_ON_WINDOWS =
  process.platform === 'win32' && 'git-server-init.sh is a POSIX sh script and needs a POSIX shell, which a Windows runner does not provide';

const TOKEN = '0123456789abcdef0123456789abcdef01234567';

/**
 * A stand-in `docker`. Every call's arguments go to argv.log, one call a line; what curl reads goes
 * to curl.log. STANDIN_ACCOUNT = admin | plain | (empty) says whether the service account exists.
 */
const DOCKER = `#!/usr/bin/env bash
printf '%s\\n' "$*" >> "$STANDIN_LOG/argv.log"
# docker compose exec and run forward their standard input to the container, as the real ones do:
# a script that reads answers from its own must ask before it runs one.
case "$*" in
"compose exec -T git curl -K -") ;;
compose\\ exec\\ *|compose\\ run\\ *) cat > /dev/null ;;
esac
case "$*" in
"compose config --quiet") exit 0 ;;
"compose stop git") exit 0 ;;
compose\\ run\\ *) echo made; exit 0 ;;
"compose up -d --wait git") exit 0 ;;
"compose exec -T git forgejo admin user list --admin")
	echo "ID   Username   Email   IsActive   IsAdmin   2FA"
	[ "$STANDIN_ACCOUNT" = admin ] && echo "1    silexgis-service    silexgis-service@users.git.invalid    true    true    false"
	exit 0 ;;
"compose exec -T git forgejo admin user list")
	echo "ID   Username   Email   IsActive   IsAdmin   2FA"
	[ -n "$STANDIN_ACCOUNT" ] && echo "1    silexgis-service    silexgis-service@users.git.invalid    true    false    false"
	exit 0 ;;
compose\\ exec\\ -T\\ git\\ forgejo\\ admin\\ user\\ create\\ *) echo "generated random password is 'standinrandom'"; exit 0 ;;
compose\\ exec\\ -T\\ git\\ forgejo\\ admin\\ user\\ generate-access-token\\ *) echo "${TOKEN}"; exit 0 ;;
"compose exec -T git curl -K -")
	config=$(cat); printf '%s\\n----\\n' "$config" >> "$STANDIN_LOG/curl.log"
	case "$config" in
	*'"PATCH"'*) printf 200 ;;
	*'"DELETE"'*) printf 204 ;;
	*) printf 200 ;;
	esac
	exit 0 ;;
"compose ps --status running --services") [ -n "$STANDIN_API_RUNNING" ] && echo api; exit 0 ;;
"compose up -d") exit 0 ;;
compose\\ exec\\ -T\\ db\\ psql\\ *) exit 0 ;;
esac
echo "stand-in docker: unexpected call: $*" >&2
exit 99
`;

function sandbox(env = 'COMPOSE_FILE=docker-compose.yml\nSILEXGIS_DB_PASSWORD=x\n') {
  const root = mkdtempSync(join(tmpdir(), 'silexgis-git-init-'));
  const bin = join(root, 'bin');
  const log = join(root, 'log');
  const dir = join(root, 'deploy');
  mkdirSync(bin);
  mkdirSync(log);
  mkdirSync(join(dir, 'scripts'), { recursive: true });
  writeFileSync(join(bin, 'docker'), DOCKER);
  chmodSync(join(bin, 'docker'), 0o755);
  cpSync(join(deploy, 'docker-compose.git.yml'), join(dir, 'docker-compose.git.yml'));
  cpSync(join(here, 'git-server-init.sh'), join(dir, 'scripts', 'git-server-init.sh'));
  writeFileSync(join(dir, '.env'), env, { mode: 0o644 });
  chmodSync(join(dir, '.env'), 0o644);
  return { root, bin, log, dir };
}

function init(box, args = [], { input = '', env = {} } = {}) {
  return spawnSync('sh', ['scripts/git-server-init.sh', ...args], {
    encoding: 'utf8',
    cwd: box.dir,
    input,
    env: { ...process.env, PATH: `${box.bin}:${process.env.PATH}`, STANDIN_LOG: box.log, STANDIN_ACCOUNT: '', STANDIN_API_RUNNING: '', ...env },
  });
}

const envFile = (box) => readFileSync(join(box.dir, '.env'), 'utf8');
const envValue = (box, name) => (envFile(box).match(new RegExp(`^${name}=(.*)$`, 'm')) ?? [])[1];
const argv = (box) => (existsSync(join(box.log, 'argv.log')) ? readFileSync(join(box.log, 'argv.log'), 'utf8') : '');
const curlFed = (box) => (existsSync(join(box.log, 'curl.log')) ? readFileSync(join(box.log, 'curl.log'), 'utf8') : '');
const cleanUp = (box) => rmSync(box.root, { recursive: true, force: true });

describe('git-server-init.sh', { skip: SKIP_ON_WINDOWS }, () => {
  it('switches the overlay on, makes the account and writes its password into .env at mode 600', () => {
    const box = sandbox();
    try {
      const result = init(box, ['--public-url', 'https://git.caves.example.org']);
      assert.equal(result.status, 0, result.stderr + result.stdout);
      assert.equal(envValue(box, 'COMPOSE_FILE'), 'docker-compose.yml:docker-compose.git.yml');
      assert.equal(envValue(box, 'SILEXGIS_GIT_PUBLIC_URL'), 'https://git.caves.example.org');
      assert.match(envValue(box, 'SILEXGIS_GIT_SERVICE_PASSWORD'), /^[0-9a-f]{64}$/);
      assert.equal(statSync(join(box.dir, '.env')).mode & 0o777, 0o600, '.env is readable by its owner only');
      assert.match(argv(box), /forgejo admin user create --admin --username silexgis-service --email silexgis-service@users\.git\.invalid --random-password/);
      assert.match(result.stdout, /Start the stack: docker compose up -d/, 'a stack that is not running is not started');
      assert.equal(envValue(box, 'SILEXGIS_DB_PASSWORD'), 'x', 'the rest of .env is kept');
    } finally {
      cleanUp(box);
    }
  });

  it('puts the password on no command line and in no output, only into the request curl reads and .env', () => {
    const box = sandbox();
    try {
      const result = init(box, ['--public-url', 'https://git.caves.example.org']);
      assert.equal(result.status, 0, result.stderr);
      const password = envValue(box, 'SILEXGIS_GIT_SERVICE_PASSWORD');
      assert.ok(!argv(box).includes(password), 'the password is on a command line');
      assert.ok(!argv(box).includes(TOKEN), 'the set-up token is on a command line');
      assert.ok(!(result.stdout + result.stderr).includes(password), 'the password is printed');
      assert.ok(!(result.stdout + result.stderr).includes(TOKEN), 'the set-up token is printed');
      const fed = curlFed(box);
      assert.match(fed, new RegExp(`"PATCH"[\\s\\S]*Authorization: token ${TOKEN}[\\s\\S]*\\\\"password\\\\":\\\\"${password}\\\\"`));
      assert.match(fed, new RegExp(`"DELETE"[\\s\\S]*user = "silexgis-service:${password}"`), 'the set-up token is deleted with the new password');
      assert.deepEqual(readdirSync(box.dir).filter((name) => name.startsWith('.env')), ['.env'], 'no copy of .env is left behind');
    } finally {
      cleanUp(box);
    }
  });

  it('run again, changes the password and nothing else', () => {
    const box = sandbox();
    try {
      assert.equal(init(box, ['--public-url', 'https://git.caves.example.org']).status, 0);
      const first = envValue(box, 'SILEXGIS_GIT_SERVICE_PASSWORD');
      const again = init(box, [], { env: { STANDIN_ACCOUNT: 'admin', STANDIN_API_RUNNING: '1' } });
      assert.equal(again.status, 0, again.stderr);
      const second = envValue(box, 'SILEXGIS_GIT_SERVICE_PASSWORD');
      assert.match(second, /^[0-9a-f]{64}$/);
      assert.notEqual(second, first);
      assert.equal(envValue(box, 'COMPOSE_FILE'), 'docker-compose.yml:docker-compose.git.yml', 'the overlay is named once');
      assert.equal(envFile(box).match(/^SILEXGIS_GIT_SERVICE_PASSWORD=/gm).length, 1, 'one password line');
      assert.match(again.stdout, /The account silexgis-service is there/);
      assert.match(argv(box), /^compose up -d$/m, 'the running stack is restarted to read it');
    } finally {
      cleanUp(box);
    }
  });

  it('refuses a public address that is not https, but takes this machine over http', () => {
    const box = sandbox();
    try {
      const refused = init(box, ['--public-url', 'http://git.caves.example.org']);
      assert.notEqual(refused.status, 0);
      assert.match(refused.stderr, /must be https/);
      assert.equal(envValue(box, 'SILEXGIS_GIT_SERVICE_PASSWORD'), undefined);
      assert.equal(init(box, ['--public-url', 'http://127.0.0.1:3080']).status, 0);
    } finally {
      cleanUp(box);
    }
  });

  it('adds the TLS site only beside the TLS overlay, with the name and the address it serves', () => {
    const box = sandbox();
    try {
      const refused = init(box, ['--tls', 'git.caves.example.org']);
      assert.notEqual(refused.status, 0);
      assert.match(refused.stderr, /TLS overlay/);
    } finally {
      cleanUp(box);
    }
    const tls = sandbox('COMPOSE_FILE=docker-compose.yml:docker-compose.tls.yml\n');
    try {
      assert.equal(init(tls, ['--tls', 'git.caves.example.org']).status, 0);
      assert.equal(envValue(tls, 'COMPOSE_FILE'), 'docker-compose.yml:docker-compose.tls.yml:docker-compose.git.yml:docker-compose.git-tls.yml');
      assert.equal(envValue(tls, 'SILEXGIS_GIT_DOMAIN'), 'git.caves.example.org');
      assert.equal(envValue(tls, 'SILEXGIS_GIT_PUBLIC_URL'), 'https://git.caves.example.org');
    } finally {
      cleanUp(tls);
    }
  });

  it('does not take over an ordinary account that has the service account\'s name', () => {
    const box = sandbox();
    try {
      const result = init(box, ['--public-url', 'https://git.caves.example.org'], { env: { STANDIN_ACCOUNT: 'plain' } });
      assert.notEqual(result.status, 0);
      assert.match(result.stderr, /not an administrator/);
      assert.equal(envValue(box, 'SILEXGIS_GIT_SERVICE_PASSWORD'), undefined);
      assert.doesNotMatch(curlFed(box), /PATCH/);
    } finally {
      cleanUp(box);
    }
  });

  it('asks both questions before it does anything, and records the adoption only when both are answered', () => {
    const box = sandbox('COMPOSE_FILE=docker-compose.yml\nSILEXGIS_GIT_PUBLIC_URL=https://git.caves.example.org\n');
    try {
      const wrong = init(box, ['--adopt'], { input: 'yes\nno\n' });
      assert.notEqual(wrong.status, 0);
      assert.match(wrong.stderr, /not adopted/);
      assert.equal(argv(box), '', 'nothing at all is done before both answers are given');
      assert.equal(envValue(box, 'SILEXGIS_GIT_SERVICE_PASSWORD'), undefined);
      const right = init(box, ['--adopt'], { input: 'yes\nadopt\n', env: { STANDIN_ACCOUNT: 'admin' } });
      assert.equal(right.status, 0, right.stderr);
      assert.match(argv(box), /compose exec -T db psql -U silexgis -d silexgis -v ON_ERROR_STOP=1 -q -c[\s\S]*adopted_at = now\(\)/);
      assert.match(right.stdout, /Recorded: this git server is the installation's own/);
    } finally {
      cleanUp(box);
    }
  });
});
