// SPDX-License-Identifier: AGPL-3.0-or-later

// Builds the command runner around a small image and runs hostile commands in it, isolated the way
// the overlay runs it: what holds a repository's commands is the kernel, the launcher and the
// container together, and only the three of them together can say that it holds.
//
// Usage, from the repository root:
//   node scripts/shell-runner-check.mjs [--base name@sha256:…]
//
// Without --base it takes debian:bookworm-slim, by the digest the local copy or the registry gives it.
// Not part of a gate: it builds an image and needs Docker and a kernel with Landlock.
import { spawnSync } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { existsSync, lstatSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const repoRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const docker = (...args) => spawnSync('docker', args, { encoding: 'utf8', maxBuffer: 64 * 1024 * 1024 });
const sleep = (ms) => new Promise((done) => setTimeout(done, ms));

function baseImage() {
  const at = process.argv.indexOf('--base');
  if (at >= 0) return process.argv[at + 1];
  const tag = 'debian:bookworm-slim';
  if (docker('image', 'inspect', tag).status !== 0) docker('pull', tag);
  const digest = docker('image', 'inspect', tag, '--format', '{{index .RepoDigests 0}}').stdout.trim();
  if (!digest.includes('@sha256:')) throw new Error(`${tag} has no digest here; name an image with --base`);
  return digest;
}

const base = baseImage();
const tag = 'silexgis-shell:check';
const build = (image, ...more) => docker(
  'build', '-t', tag, '-f', join(repoRoot, 'deploy/shell/Dockerfile'), '--build-arg', `SILEXGIS_SHELL_IMAGE=${image}`, ...more, join(repoRoot, 'server'));

const failures = [];
const check = (name, held, seen = '') => {
  console.log(`${held ? 'held   ' : 'FAILED '} ${name}`);
  if (!held) failures.push(`${name}\n    ${String(seen).trim().slice(0, 600)}`);
};

check('an image named by a tag is not built', build(base.split('@')[0] + ':latest').status !== 0);
const built = build(base);
if (built.status !== 0) {
  console.error(built.stderr.slice(-3000));
  process.exit(1);
}

const work = mkdtempSync(join(tmpdir(), 'sx-shell-'));
const name = `slx-shell-check-${process.pid}`;
const started = docker(
  'run', '-d', '--name', name, '--user', `${process.getuid()}:${process.getgid()}`, '--init', '--network', 'none', '--read-only',
  '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges:true', '--memory', '2g', '--cpus', '1', '--pids-limit', '128',
  '--sysctl', 'kernel.shmmax=0', '--sysctl', 'kernel.shmall=0', '--sysctl', 'kernel.shmmni=0', '--sysctl', 'kernel.msgmni=0', '--sysctl', 'kernel.sem=0 0 0 0',
  '-e', 'SILEXGIS_SHELL_FILE_BYTES=1048576', '-e', 'SILEXGIS_SHELL_TASKS=32', '-e', 'A_SETTING=of-the-runner',
  '-v', `${work}:/work`, tag);

/** Runs a script as the application would hand it over; answers its report, what it printed and its output folder. */
async function run(script, { seconds = 10, stopAfter = 0 } = {}) {
  const job = join(work, 'jobs', randomBytes(16).toString('hex'));
  for (const folder of ['in/drawings', 'run/out', 'run/tmp']) mkdirSync(join(job, folder), { recursive: true });
  writeFileSync(join(job, 'in/drawings/plan.txt'), 'given\n');
  writeFileSync(join(job, 'script'), script);
  writeFileSync(join(job, 'seconds'), String(seconds));
  writeFileSync(join(job, 'go'), '');
  const from = Date.now();
  while (!existsSync(join(job, 'report'))) {
    if (Date.now() - from > (seconds + 30) * 1000) return { job, report: {}, log: 'no report', out: join(job, 'run/out') };
    if (stopAfter && Date.now() - from > stopAfter * 1000 && !existsSync(join(job, 'stop'))) writeFileSync(join(job, 'stop'), '');
    await sleep(100);
  }
  return {
    job,
    report: JSON.parse(readFileSync(join(job, 'report'), 'utf8')),
    log: readFileSync(join(job, 'log'), 'utf8'),
    out: join(job, 'run/out'),
  };
}

const refused = async (what, command) => {
  const { report, log } = await run(`if ${command}; then echo DONE; else echo refused; fi`);
  check(what, report.exitCode === 0 && log.includes('refused') && !log.includes('DONE'), log);
};

try {
  if (started.status !== 0) throw new Error(started.stderr);
  for (let i = 0; i < 100 && !existsSync(join(work, 'jobs')); i++) await sleep(100);
  await sleep(300);
  const ready = JSON.parse(readFileSync(join(work, 'ready.json'), 'utf8'));
  check('the runner says which image it was built from', ready.image === base, ready.image);
  check('the kernel confines a command', ready.landlockAbi >= 3, ready.landlockAbi);

  const good = await run('cat "$SILEXGIS_IN/drawings/plan.txt"; mkdir "$SILEXGIS_OUT/a"; echo made > "$SILEXGIS_OUT/a/b.txt"; echo x > "$TMPDIR/t"');
  check('commands read what they are given and write their output',
    good.report.exitCode === 0 && good.report.leftoversRemaining === 0 && good.log.includes('given') && readFileSync(join(good.out, 'a/b.txt'), 'utf8') === 'made\n', good.log);
  check('the first command that fails ends the rest', (await run('false; echo DONE')).log.includes('DONE') === false);

  const env = await run('env');
  check('nothing of the runner is in the environment', !/A_SETTING|SILEXGIS_SHELL/.test(env.log), env.log);
  await refused('the environment of the runner cannot be read', 'cat /proc/1/environ >/dev/null 2>&1');
  await refused('another job cannot be listed', 'ls "$SILEXGIS_IN/../.." >/dev/null 2>&1');
  await refused('another job cannot be read', `cat "$SILEXGIS_IN/../../${good.job.split('/').at(-1)}/script" >/dev/null 2>&1`);
  await refused('what is given cannot be changed', 'echo x 2>/dev/null > "$SILEXGIS_IN/drawings/plan.txt"');
  await refused('what is given cannot be removed', 'rm "$SILEXGIS_IN/drawings/plan.txt" 2>/dev/null');
  await refused('the report cannot be written by the commands', 'echo {} 2>/dev/null > "$SILEXGIS_OUT/../../report"');
  await refused('the word that the runner is ready cannot be changed', 'echo {} 2>/dev/null > /work/ready.json');
  await refused('the image cannot be changed', 'echo x 2>/dev/null > /usr/local/bin/x');
  await refused('nothing can be written to the memory devices', 'echo x 2>/dev/null > /dev/shm/x');
  await refused('no file mode is changed', 'chmod 777 "$SILEXGIS_OUT" 2>/dev/null');
  await refused('there is no way out', 'command -v perl >/dev/null && perl -MIO::Socket::INET -e "exit(IO::Socket::INET->new(PeerAddr=>q(1.1.1.1:443),Timeout=>3)?0:1)" 2>/dev/null');
  check('the container has no interface but its own loop',
    docker('exec', name, 'cat', '/proc/net/dev').stdout.split('\n').slice(2).filter(Boolean).every((l) => l.trim().startsWith('lo:')));

  const long = await run('sleep 60', { seconds: 2 });
  check('the time limit ends the commands', long.report.killedBy === 'timeout' && long.report.leftoversRemaining === 0, JSON.stringify(long.report));
  const stopped = await run('sleep 60', { seconds: 30, stopAfter: 1 });
  check('the application can stop them', stopped.report.killedBy === 'cancelled' && stopped.report.wallMs < 15000, JSON.stringify(stopped.report));
  const big = await run('head -c 5000000 /dev/zero > "$SILEXGIS_OUT/big"');
  check('no file grows past its limit', big.report.exitCode !== 0 && lstatSync(join(big.out, 'big')).size <= 1048576, JSON.stringify(big.report));
  const bomb = await run('f() { f | f & }; f; sleep 20', { seconds: 15 });
  check('a command that starts itself without end is ended', bomb.report.killedBy !== null && bomb.report.leftoversRemaining === 0, JSON.stringify(bomb.report));
  const behind = await run('(setsid sh -c "sleep 3; echo late > $SILEXGIS_OUT/late" >/dev/null 2>&1 &); echo done');
  await sleep(4000);
  check('what is left running is ended with the commands', behind.report.leftoversRemaining === 0 && !existsSync(join(behind.out, 'late')), JSON.stringify(behind.report));
  const link = await run('ln -s /etc/passwd "$SILEXGIS_OUT/x"; ln -s / "$SILEXGIS_OUT/y"');
  check('a link stays a link, for the application to refuse', readdirSync(link.out).every((f) => lstatSync(join(link.out, f)).isSymbolicLink()));

  const last = await run('echo still here');
  check('the runner still serves', last.report.exitCode === 0 && last.log.includes('still here'), last.log);
} catch (e) {
  failures.push(`the check itself: ${e.message}\n${docker('logs', name).stderr}`);
} finally {
  docker('rm', '-f', '-v', name);
  rmSync(work, { recursive: true, force: true });
}

if (failures.length > 0) {
  console.error(`\n${failures.length} did not hold:\n  ${failures.join('\n  ')}`);
  process.exit(1);
}
console.log('\nAll held.');
