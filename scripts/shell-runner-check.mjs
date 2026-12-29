// SPDX-License-Identifier: AGPL-3.0-or-later

// Builds the command runner around a small image and runs hostile commands in it, isolated the way
// the overlay runs it: what holds a repository's commands is the kernel, the launcher and the
// container together, and only the three of them together can say that it holds. Part of what holds
// them is that the container ends with every job and Docker starts it anew, so the containers here
// have the overlay's restart policy, and the script takes some minutes.
//
// Usage, from the repository root:
//   node scripts/shell-runner-check.mjs [--base name@sha256:…]
//
// Without --base it takes debian:bookworm-slim, by the digest the local copy or the registry gives it.
// The hostile calls are made with the image's perl; without one they are reported as not tried.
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

const root = mkdtempSync(join(tmpdir(), 'sx-shell-'));
const containers = [];

/** A runner as the overlay starts it, on a folder of its own unless one is given. */
function runner(label, { work = join(root, label), extra = [], restart = 'unless-stopped' } = {}) {
  mkdirSync(work, { recursive: true });
  const name = `slx-shell-check-${process.pid}-${label}`;
  containers.push(name);
  const started = docker(
    'run', '-d', '--name', name, '--user', `${process.getuid()}:${process.getgid()}`, '--restart', restart, '--network', 'none', '--read-only',
    '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges:true', '--memory', '2g', '--cpus', '1', '--pids-limit', '128',
    '--sysctl', 'kernel.shmmax=0', '--sysctl', 'kernel.shmall=0', '--sysctl', 'kernel.shmmni=0', '--sysctl', 'kernel.msgmni=0', '--sysctl', 'kernel.sem=0 0 0 0',
    '-e', 'SILEXGIS_SHELL_FILE_BYTES=1048576', '-e', 'SILEXGIS_SHELL_TASKS=32', '-e', 'A_SETTING=of-the-runner',
    ...extra, '-v', `${work}:/work`, tag);
  if (started.status !== 0) throw new Error(started.stderr);
  return { name, work };
}

const text = (path) => (existsSync(path) ? readFileSync(path, 'utf8') : '');
const until = async (seconds, what) => {
  for (const end = Date.now() + seconds * 1000; Date.now() < end; await sleep(50)) if (what()) return true;
  return Boolean(what());
};
/** Whether the runner lives, as the application tells: its beat changes while one looks. */
const beats = async (work, seconds = 3) => {
  const before = text(join(work, 'beat'));
  return until(seconds, () => text(join(work, 'beat')) !== before);
};
const pidOf = (name) => Number(docker('inspect', '-f', '{{.State.Pid}}', name).stdout.trim());

/** Hands a script over as the application does. */
function hand(work, script, { seconds = 10 } = {}) {
  const job = join(work, 'jobs', randomBytes(16).toString('hex'));
  for (const folder of ['in/drawings', 'run/out', 'run/tmp']) mkdirSync(join(job, folder), { recursive: true });
  writeFileSync(join(job, 'in/drawings/plan.txt'), 'given\n');
  writeFileSync(join(job, 'script'), script);
  writeFileSync(join(job, 'seconds'), String(seconds));
  writeFileSync(join(job, 'go'), '');
  return job;
}

/** Waits for the word that a job is over, and only then reads what it left. */
async function end(job, { patience = 60 } = {}) {
  const from = Date.now();
  const over = await until(patience, () => existsSync(join(job, 'over')));
  const report = text(join(job, 'report'));
  return {
    job,
    over,
    took: (Date.now() - from) / 1000,
    reported: report !== '',
    report: report ? JSON.parse(report) : {},
    log: text(join(job, 'log')) + (over ? '' : '\n(no word that it is over)'),
    out: join(job, 'run/out'),
  };
}

let main;
const run = (script, { seconds = 10, on = main } = {}) => end(hand(on.work, script, { seconds }), { patience: seconds + 60 });

const refused = async (what, command, on = main) => {
  const { report, log } = await run(`if ${command}; then echo DONE; else echo refused; fi`, { on });
  check(what, report.exitCode === 0 && log.includes('refused') && !log.includes('DONE'), log);
};

// The calls a command could reach another process by, made for the launcher (its parent) and for
// the first process, by number: x86-64 and arm64.
const arm = process.arch === 'arm64';
const calls = [
  ['the descriptors of another process are not limited', arm ? 261 : 302, 'P', 7, 'pack("QQ",0,0)', 0],
  ['the processor time of another process is not limited', arm ? 261 : 302, 'P', 0, 'pack("QQ",0,0)', 0],
  ['another process is not bound to a processor', arm ? 122 : 203, 'P', 8, 'pack("Q",1)'],
  ['another process is not given another schedule', arm ? 119 : 144, 'P', 5, 'pack("i",0)'],
  ['the priority of another process is not changed', arm ? 140 : 141, 0, 'P', 19],
  ['the priority of the whole account is not changed', arm ? 140 : 141, 2, 0, 19],
  ['the turn at the disk of another process is not changed', arm ? 30 : 251, 1, 'P', 3 << 13],
  ['no handle on another process', 434, 'P', 0],
  ['another process is not traced', arm ? 117 : 101, 0x4206, 'P', 0, 0],
  ['the memory of another process is not read', arm ? 270 : 310, 'P', 0, 0, 0, 0, 0],
  ['another process is not compared', arm ? 272 : 312, 'P', 'P', 0, 0, 0],
  ['another process is not signalled', arm ? 129 : 62, 'P', 15],
  ['no notice of what happens in a folder', arm ? 26 : 294, 0],
  ['no notice of what happens in the whole file system', arm ? 262 : 300, 0, 0],
  ['no notice by a descriptor', arm ? 25 : 72, 'D', 1026, 0x4],
  ['no lease on a file', arm ? 25 : 72, 'F', 1024, 1],
  ['no file by its number', arm ? 264 : 303, -100, '"/work\\0"', 'pack("Ii",128,0).("\\0"x128)', 'pack("i",0)', 0],
  ['no key of the account', arm ? 219 : 250, 0, -4, 1],
  ['no ring of requests no filter sees', 425, 4, '"\\0"x120'],
  ['no page faults handled', arm ? 282 : 323, 1],
  ['no namespace of its own', arm ? 97 : 272, 0x10000000],
  ['no program put into the kernel', arm ? 280 : 321, 0, '"\\0"x64', 64],
  // An access list without any right for the owner: the same as a mode of 000.
  ...['/work', '/work/jobs', '/work/ready.json', '$job'].map((path) => [
    `no access list on ${path === '$job' ? 'its own job' : path}`, arm ? 5 : 188, `"${path}\\0"`, '"system.posix_acl_access\\0"',
    'pack("L(SSL)3",2,1,0,0xffffffff,4,0,0xffffffff,32,0,0xffffffff)', 28, 0]),
];

/** Makes every one of the calls in one job; answers what each of them came to. */
async function callAll(on) {
  const perl = (value) => (typeof value === 'string' ? value : String(value));
  const lines = calls.flatMap(([, number, ...rest], i) => (rest.includes('P') ? ['$ARGV[1]', '1'] : ['0']).map((pid) => {
    // syscall() wants its pointers as variables it may write to.
    const named = rest.map((v) => (v === 'P' ? pid : v === 'D' ? 'fileno(D)' : v === 'F' ? 'fileno(F)' : perl(v)));
    const variables = named.map((v, n) => (/^(pack|")/.test(v) ? `my $a${n}=${v};` : `my $a${n}=0+(${v});`)).join('');
    return `{ $!=0; ${variables} my $r=syscall(${number},${named.map((_, n) => `$a${n}`).join(',')}); print "${i} ", ($r==-1 ? "refused" : "DONE $r"), "\\n"; }`;
  }));
  const script = `command -v perl >/dev/null || { echo no perl; exit 0; }
cat > "$TMPDIR/calls.pl" <<'P'
use strict; $|=1; my $job=$ARGV[0]; opendir(D0,$ENV{SILEXGIS_IN}); open(D,"<",$ENV{SILEXGIS_IN}); open(F,"+>","$ENV{TMPDIR}/lease");
${lines.join('\n')}
P
perl "$TMPDIR/calls.pl" "$(dirname "$SILEXGIS_IN")" "$PPID"`;
  return run(script, { on });
}

try {
  main = runner('main');
  const { name, work } = main;
  await until(20, () => existsSync(join(work, 'ready.json')));
  const ready = JSON.parse(readFileSync(join(work, 'ready.json'), 'utf8'));
  check('the runner says which image it was built from', ready.image === base, ready.image);
  check('the kernel confines a command', ready.landlockAbi >= 6, ready.landlockAbi);
  check('the runner shows that it lives', await beats(work));

  const good = await run('cat "$SILEXGIS_IN/drawings/plan.txt"; mkdir "$SILEXGIS_OUT/a"; echo made > "$SILEXGIS_OUT/a/b.txt"; echo x > "$TMPDIR/t"');
  check('commands read what they are given and write their output',
    good.report.exitCode === 0 && good.report.leftoversRemaining === 0 && good.log.includes('given') && text(join(good.out, 'a/b.txt')) === 'made\n', good.log);
  check('the first command that fails ends the rest', (await run('false; echo DONE')).log.includes('DONE') === false);
  const tools = await run(`cd "$TMPDIR"; mkdir -p a/b; seq 1 1000 | sort -rn | head -3 > a/b/n; cp -p a/b/n a/m; cp -a a c; mv c d; ln -s n a/b/l; touch -d 2001-01-01 a/m
tar -cf t.tar a d; mkdir e; tar -xf t.tar -C e; diff -r a e/a; nice -n 5 true; (ulimit -n 64; true); sleep 0.1 & wait
(sleep 0.5; echo last >> a/m) & timeout 3 tail -f a/m > seen 2>/dev/null || true; grep -q last seen
if command -v python3 >/dev/null; then python3 - <<'P'
import asyncio, concurrent.futures as f, multiprocessing as m, os, resource, shutil, subprocess, tarfile, tempfile, threading
open('a/p','w').close(); shutil.copy('a/p','a/q'); assert subprocess.run(['echo','x'],capture_output=True,timeout=5).stdout==b'x\\n'
resource.setrlimit(resource.RLIMIT_NOFILE,(64,64)); os.sched_getaffinity(0); os.nice(1)
t=threading.Thread(target=lambda:None); t.start(); t.join()
async def main():
    p=await asyncio.create_subprocess_exec('true'); assert await p.wait()==0
asyncio.run(main())
with tempfile.TemporaryDirectory() as d: shutil.copytree('a',d+'/x',symlinks=True); tarfile.open(d+'/t','w').add(d+'/x')
p=m.get_context('fork').Process(target=lambda:None); p.start(); p.join(); assert p.exitcode==0
P
echo python; fi; echo all`);
  check('ordinary programs work', tools.report.exitCode === 0 && tools.log.includes('all'), tools.log);
  if (!tools.log.includes('python')) console.log('        (without python3: this image has none)');

  const env = await run('env');
  check('nothing of the runner is in the environment', !/A_SETTING|SILEXGIS_SHELL/.test(env.log), env.log);
  await refused('the environment of the runner cannot be read', 'cat /proc/1/environ >/dev/null 2>&1');
  await refused('another job cannot be listed', 'ls "$SILEXGIS_IN/../.." >/dev/null 2>&1');
  await refused('another job cannot be read', `cat "$SILEXGIS_IN/../../${good.job.split('/').at(-1)}/script" >/dev/null 2>&1`);
  await refused('what is given cannot be changed', 'echo x 2>/dev/null > "$SILEXGIS_IN/drawings/plan.txt"');
  await refused('what is given cannot be removed', 'rm "$SILEXGIS_IN/drawings/plan.txt" 2>/dev/null');
  await refused('the report cannot be written by the commands', 'echo {} 2>/dev/null > "$SILEXGIS_OUT/../../report"');
  await refused('the word that a job is over cannot be written by the commands',
    'echo 2>/dev/null > "$SILEXGIS_OUT/../../over" || (: > "$TMPDIR/o"; mv "$TMPDIR/o" "$SILEXGIS_OUT/../../over" 2>/dev/null) || ln "$SILEXGIS_IN/drawings/plan.txt" "$SILEXGIS_OUT/../../over" 2>/dev/null');
  await refused('a job cannot be put elsewhere', 'mv "$SILEXGIS_IN/.." "$SILEXGIS_OUT/mine" 2>/dev/null || mv /work/jobs /work/none 2>/dev/null');
  await refused('the word that the runner is ready cannot be changed', 'echo {} 2>/dev/null > /work/ready.json || echo 1 2>/dev/null > /work/beat || rm /work/life.lock 2>/dev/null');
  await refused('the image cannot be changed', 'echo x 2>/dev/null > /usr/local/bin/x');
  await refused('nothing can be written to the memory devices', 'echo x 2>/dev/null > /dev/shm/x');
  await refused('no file mode is changed', 'chmod 777 "$SILEXGIS_OUT" 2>/dev/null; chmod 0 /work /work/jobs 2>/dev/null; [ "$(stat -c %a "$SILEXGIS_OUT")" = 777 ]');
  await refused('there is no way out', 'command -v perl >/dev/null && perl -MIO::Socket::INET -e "exit(IO::Socket::INET->new(PeerAddr=>q(1.1.1.1:443),Timeout=>3)?0:1)" 2>/dev/null');
  check('the container has no interface but its own loop',
    docker('exec', name, 'cat', '/proc/net/dev').stdout.split('\n').slice(2).filter(Boolean).every((l) => l.trim().startsWith('lo:')));

  // Every call twice: as the overlay starts the runner, and without Docker's own filter in front, so
  // that it is the launcher's that is tried.
  const bare = runner('bare', { extra: ['--security-opt', 'seccomp=unconfined'] });
  for (const [where, on] of [['', main], [' (without Docker\'s filter)', bare]]) {
    const made = await callAll(on);
    if (made.log.includes('no perl')) {
      console.log('not tried the calls that reach another process: the image has no perl');
      break;
    }
    calls.forEach(([what], i) => {
      const answers = made.log.split('\n').filter((l) => l.startsWith(`${i} `));
      check(what + where, answers.length > 0 && answers.every((l) => l.endsWith('refused')), made.log);
    });
    check(`the runner takes the next job after them${where}`, (await run('echo next', { on })).log.includes('next'));
  }

  // Dates are the account's to change, whatever confines a command: they must mean nothing.
  const dated = await run('touch -d 1970-01-01 /work/ready.json /work/beat /work/jobs "$SILEXGIS_IN/.."; touch -d 2099-01-01 /work/ready.json; echo dated');
  check('a runner whose files were given other dates still lives and says so', dated.log.includes('dated') && await beats(work) && (await run('true')).over, dated.log);

  const long = await run('sleep 60', { seconds: 2 });
  check('the time limit ends the commands', long.over && long.report.killedBy === 'timeout' && long.report.leftoversRemaining === 0, JSON.stringify(long.report));
  const toStop = hand(work, 'sleep 60', { seconds: 30 });
  await until(20, () => existsSync(join(toStop, 'log')));
  writeFileSync(join(toStop, 'stop'), '');
  const stopped = await end(toStop);
  check('the application can stop them', stopped.over && stopped.report.killedBy === 'cancelled' && stopped.report.wallMs < 15000, JSON.stringify(stopped.report));
  const big = await run('head -c 5000000 /dev/zero > "$SILEXGIS_OUT/big"');
  check('no file grows past its limit', big.report.exitCode !== 0 && lstatSync(join(big.out, 'big')).size <= 1048576, JSON.stringify(big.report));
  const bomb = await run('f() { f | f & }; f; sleep 20', { seconds: 15 });
  check('a command that starts itself without end is ended', bomb.over && bomb.report.killedBy !== null, JSON.stringify(bomb.report));
  const link = await run('ln -s /etc/passwd "$SILEXGIS_OUT/x"; ln -s / "$SILEXGIS_OUT/y"');
  check('a link stays a link, for the application to refuse', readdirSync(link.out).every((f) => lstatSync(join(link.out, f)).isSymbolicLink()));

  // What a job leaves behind: processes of a session of their own, with the launcher taken out of
  // the way from outside, as a command that found a way to it would.
  const lasting = '(setsid sh -c \'while :; do echo x >> "$SILEXGIS_OUT/alive"; sleep 0.1; done\' >/dev/null 2>&1 &); sleep 0.5';
  const lines = (job) => text(join(job, 'run/out/alive')).length;
  const stillAfter = async (job) => {
    const then = lines(job);
    await sleep(1500);
    return then > 0 && lines(job) === then;
  };
  const behind = await run(`${lasting}; echo done`);
  check('what is left running is ended with the commands', behind.over && behind.report.leftoversRemaining === 0 && await stillAfter(behind.job), JSON.stringify(behind.report));
  const launcher = (signal) => docker('exec', name, 'sh', '-c',
    `for p in /proc/[0-9]*; do case "$(tr '\\0' ' ' < $p/cmdline 2>/dev/null)" in /usr/local/bin/silexgis-compile-launch*) kill -${signal} "\${p#/proc/}";; esac; done`);
  const orphaned = hand(work, `${lasting}; sleep 60`, { seconds: 30 });
  await until(20, () => lines(orphaned) > 0);
  launcher('KILL');
  const after = await end(orphaned, { patience: 25 });
  check('without the launcher, all of it ends with the runner\'s life', after.over && !after.reported && await stillAfter(orphaned), after.log);
  const frozen = hand(work, `${lasting}; sleep 90`, { seconds: 3 });
  await until(20, () => lines(frozen) > 0);
  launcher('STOP');
  const late = await end(frozen, { patience: 45 });
  check('with a launcher that does nothing, the time limit holds all the same', late.over && !late.reported && await stillAfter(frozen), `${late.took} s`);
  const deaf = hand(work, `${lasting}; sleep 300`, { seconds: 200 });
  await until(20, () => lines(deaf) > 0);
  launcher('STOP');
  writeFileSync(join(deaf, 'stop'), '');
  const heard = await end(deaf, { patience: 45 });
  check('and so does a stop', heard.over && await stillAfter(deaf), `${heard.took} s`);

  // Nothing passes from one job to the next, and the next runs beside nothing.
  const queue = (what) => `command -v perl >/dev/null || { echo none; exit 0; }; perl -e 'my $n="q\\0"; my $q=syscall(${arm ? 180 : 240},$n,${what},0600,0); print $q<0 ? "none\\n" : "there\\n";'`;
  const [first, second] = [hand(work, `${queue('0x42')}; ${lasting}`), hand(work, `${queue('0')}; sleep 1`)];
  const both = [await end(first), await end(second)];
  check('two jobs in a row both run', both.every((j) => j.over && j.report.exitCode === 0), both.map((j) => j.log).join('\n'));
  const [earlier, later] = both.toSorted((a, b) => lstatSync(join(a.job, 'log')).birthtimeMs - lstatSync(join(b.job, 'log')).birthtimeMs);
  check('the second begins only once the first is over', lstatSync(join(earlier.job, 'over')).ctimeMs <= lstatSync(join(later.job, 'log')).birthtimeMs);
  await run(queue('0x42'));
  const looked = await run(queue('0'));
  check('a message queue of one job is not there for the next', looked.log.includes('none'), looked.log);

  // The runner ended from outside in the middle: Docker brings it back, and only then is the job over.
  const cut = hand(work, `${lasting}; sleep 60`, { seconds: 50 });
  await until(20, () => lines(cut) > 0);
  // From the host: a docker kill would count as an operator's own stop, after which it stays away.
  docker('run', '--rm', '--pid', 'host', '--user', '0', '--security-opt', 'apparmor=unconfined', '--entrypoint', '/bin/sh', tag, '-c', `kill -9 ${pidOf(name)}`);
  const back = await end(cut, { patience: 30 });
  check('a runner killed in the middle comes back and says the job is over', back.over && !back.reported && await stillAfter(cut), back.log);
  const away = hand(work, `${lasting}; sleep 60`, { seconds: 50 });
  await until(20, () => lines(away) > 0);
  docker('kill', name);
  await sleep(3000);
  check('a runner that stays away says nothing, and does not seem to live', !existsSync(join(away, 'over')) && !(await beats(work, 2)));
  docker('start', name);
  check('until it is started again', (await end(away, { patience: 20 })).over);

  // Ways to start it that would take the ground from under it.
  const beside = runner('beside', { work });
  await sleep(2000);
  check('a second runner on the same volume waits', docker('logs', beside.name).stderr.includes('waiting for it to end') && await beats(work));
  docker('rm', '-f', '-v', beside.name);
  const inited = runner('init', { extra: ['--init'], restart: 'no' });
  await sleep(1500);
  check('a runner that is not the first process of its container takes no job',
    docker('logs', inited.name).stderr.includes('first process') && !existsSync(join(inited.work, 'ready.json')));

  // Docker waits longer each time before it starts a container anew that lived for a short while. It
  // starts counting again after a life of ten seconds, as after the usual pause between two builds.
  await sleep(11000);
  const from = Date.now();
  const waits = [];
  for (let i = 0; i < 12; i++) waits.push((await run('true')).took);
  console.log(`        twelve jobs of no length: ${waits.map((w) => w.toFixed(1)).join(' ')} s`);
  check('short jobs one after another stay usable', Math.max(...waits) < 15 && Date.now() - from < 60000, waits.join(' '));

  const last = await run('echo still here');
  check('the runner still serves', last.report.exitCode === 0 && last.log.includes('still here'), last.log);
} catch (e) {
  failures.push(`the check itself: ${e.stack}\n${containers.map((c) => docker('logs', '--tail', '20', c).stderr).join('\n')}`);
} finally {
  for (const container of containers) docker('rm', '-f', '-v', container);
  // Commands that did take a mode away are no reason to leave their folder here.
  spawnSync('chmod', ['-R', 'u+rwX', root]);
  rmSync(root, { recursive: true, force: true });
}

if (failures.length > 0) {
  console.error(`\n${failures.length} did not hold:\n  ${failures.join('\n  ')}`);
  process.exit(1);
}
console.log('\nAll held.');
