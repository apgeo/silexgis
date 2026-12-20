// SPDX-License-Identifier: AGPL-3.0-or-later

// The survey compiler's container, run for real: the image is built, the service is started the
// way the compiler overlay starts it, and invented projects are handed to it as the application
// hands them. One PASS or FAIL line per check, and a non-zero exit when any failed.
//
// The unit tests cannot make these checks: the application's tests answer compiles with stand-ins
// or with the Therion of the machine they run on, outside any container. Whether the image as
// built gives the same bytes twice — with its own TeX, its own fonts, no bubblewrap and the
// container's limits — is only seen here. Run by hand after a change to the image, the overlay or
// how a compile is started; not in hosted CI, which has no image built.
//
// Checks:
//   1  tar mode: the invented fixture compiled twice gives identical outputs; with the time the
//      outputs are stamped with moved by a day, the PDFs differ (the control, so the comparison bites)
//   2  confinement: /version says landlock; a project whose configuration sources a file in another
//      run's directory fails with Therion's "can't open file"; a program started under the same
//      setpriv rules cannot make a file in the other run's directory, and a link it makes in its own
//      project to a file of the other run cannot be read through. The rules are built here from the
//      table of what a compile may reach — a second copy on purpose, so a rule widened in the
//      application and not in the table fails here. Each of the three succeeds unconfined (control)
//   3  the container runs with the default seccomp profile, no capability and no-new-privileges: the
//      overlay did not buy the confinement by relaxing itself
//   4  path mode: a project made in the shared volume compiles in place; the outputs in answer/files
//      equal check 1's; progress.json appears beside the project and never inside it; when the answer
//      arrives the project is gone and answer/ holds ordinary files only; a project that leaves a link
//      at an output's name gets that output dropped and counted; /compile-path/end for a compile in
//      flight answers after its project is gone; the service and another container on the volume
//      read one volume id
//   5  the size watch: a project whose layout makes TeX write without end is stopped with
//      run_too_large; so is a compile whose run gains a folder that cannot be listed (mode 0300),
//      and one beside which 900 MB are written through a removed file's descriptor on a small work
//      volume (a service of its own), which leaves less free than the floor
//   6  the compile launcher ends a compile: its deadline → 124 and "timeout", and one deaf to
//      SIGTERM with a deaf sleeper in a session of its own after the deadline and --kill-after,
//      nothing left; a file past the limit
//      → "file-size"; a busy loop → "cpu", and one in a grandchild ends the grandchild only, the
//      started program exiting with its own code and killedBy null; SIGTERM and its stop file →
//      "cancelled"; a missing writable directory → 125, not started, nothing written. Through the
//      service: a closed request and a request's own timeout each end with the launcher's report
//      ("cancelled"; "timeout" with 504 and 124), read from the service's log
//   7  a program under the launcher cannot signal another run's process nor stop its own launcher
//      (EPERM, and the launcher still reports), nor connect to an abstract socket opened outside
//      it; with --confine none the signal and the connection go through (controls)
//   8  a program's detached sleepers are ended and counted with nothing remaining; a launcher
//      killed with SIGKILL leaves no report, and the service warns and ends what the compile left
//      before it answers — the TeX programs, watched from this machine, are gone before the
//      answer arrives
//   9  two compiles at once, seen running together, each give check 1's bytes beside a hostile
//      neighbour (a fork loop and an allocator of 50 MB processes, each ended by the task
//      ceiling), the service up throughout; beside a running compile another cannot source a file
//      of its run, which Therion unconfined reads (control)
//  10  no C compiler, preprocessor, assembler or linker in the image, versioned names included; the
//      launcher is a static program; the image's size
//  11  fork trees deaf to SIGTERM, starting sessions of their own, are ended whole: by the launcher,
//      a fork bomb at the container's process limit too, and beside a compile whose launcher was
//      killed, by the service's ending, the service up
//  12  under the launcher chmod and chown are refused, on the work folders and in the project;
//      unconfined they succeed (control)
//  13  no System V shared memory, queue or semaphore can be made under the overlay; the image
//      without its settings makes a segment (control)
//  14  a TCP connection to the service's own port is refused under the launcher and made with
//      --confine none (control)
//  15  the compile runs with oom_score_adj 1000 and 1024 open files; a fork loop past the task
//      ceiling is ended whole with "processes"
//  16  with a process left that its account cannot end, the service answers nothing, says so and
//      exits, and the container comes back; run last, since it restarts the service
//  17  the shared secret: every route but the health check answers 401 without it or with a wrong
//      one, the health check an empty 200, and Docker calls the container healthy; a compile in
//      flight carries it in no process's environment or command line and finds it in no file it can
//      read; the service's own environment, which holds it (read as root with every capability, the
//      control), cannot be read by a program of its account either under the launcher or with
//      --confine none; and the container's process 1, whose environment also holds it, cannot be
//      read under the launcher, which with --confine none it can (control). With --inject-secret the
//      value is put into the compile's project on purpose, and this check must fail
//  18  a configuration's own exports: a project laid out as a build lays one out — the build's
//      configuration at the root inputting a copy of the project's own beside it — whose copy keeps
//      its export lines writes each relative -o beside that copy (cave/outline.kml, cave/sub/own.lox),
//      not at the root where the compile starts; the log names each from the project's root, and the
//      answer carries them under those names. The build's own export at the root lands at the root
//      (control)
//
// Usage:
//   node scripts/therion-sandbox-check.mjs [--no-build] [--keep] [--image <tag>]
//     --no-build       use the image already tagged (default tag silexgis-therion-sandbox-check:local)
//     --keep           leave the service running and the image in place afterwards
//     --image <tag>    the image's tag
//     --only <n,...>   run only these checks (4 and 9 compare with check 1, so fail without it)
//     --inject-secret  put the shared secret where a compile can read it, so check 17 fails
//
// The hostile programs of checks 5, 11 and 16 are started from outside the compile, as its account
// (or, for 16, as root), since Therion offers no way to run them; what is checked is the service's
// and the launcher's answer to what they do.
// Needs Linux and Docker; elsewhere it says so and exits 0. The image is built behind the shared
// heavy lock. The service is published on 127.0.0.1 at a free port, never on every address, through
// a compose override of the check's own; the overlay itself is used as it is.

import { execFile, spawnSync } from 'node:child_process';
import { createHash, randomBytes } from 'node:crypto';
import { existsSync, mkdirSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { createServer } from 'node:net';
import { dirname, join, resolve } from 'node:path';
import process from 'node:process';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';

const repoRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const fixtureDir = join(repoRoot, 'server', 'tests', 'SilexGis.Api.Tests', 'Fixtures', 'therion-inputs', 'basic');
const heavyLock = '/srv/data/silexgis/heavy.lock';
const scratchRoot = '/srv/data/silexgis/scratch/therion-sandbox-check';

/** The number of the last check. */
export const LAST_CHECK = 18;

/** The header the service reads the shared secret from. */
export const SECRET_HEADER = 'X-SilexGIS-Service-Secret';

/** The secret the service is started with: invented, a new one for each run of the check. */
const SECRET = randomBytes(24).toString('hex');

/** `fetch`, carrying the shared secret, as the application sends every request. */
function call(url, init = {}) {
  return fetch(url, { ...init, headers: { ...(init.headers ?? {}), [SECRET_HEADER]: SECRET } });
}

/** An invented commit time, 2023-11-14, and a day later. */
export const EPOCH = 1_700_000_000;
export const DAY = 86_400;

// ---------------------------------------------------------------------------------------------
// Pure parts, exported for the test.

/** Parses the command line; throws on a bad call. */
export function parseArgs(argv) {
  const options = { build: true, keep: false, image: 'silexgis-therion-sandbox-check:local', only: null, injectSecret: false };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    if (arg === '--no-build') options.build = false;
    else if (arg === '--keep') options.keep = true;
    else if (arg === '--inject-secret') options.injectSecret = true;
    else if (arg === '--image') {
      options.image = argv[++i];
      if (!options.image) throw new Error('--image needs a tag');
    } else if (arg === '--only') {
      const numbers = String(argv[++i] ?? '').split(',').map(Number);
      if (numbers.length === 0 || numbers.some((n) => !Number.isInteger(n) || n < 1 || n > LAST_CHECK)) throw new Error(`--only needs check numbers 1 to ${LAST_CHECK}, separated by commas`);
      options.only = new Set(numbers);
    } else throw new Error(`unknown option ${arg}`);
  }
  return options;
}

/**
 * A ustar archive of the given entries: `{ name, data }` for a file, `{ name, directory: true }`
 * for a folder. Names are ASCII and shorter than 100 bytes, as the fixture's are.
 */
export function writeTar(entries) {
  const blocks = [];
  for (const entry of entries) {
    const data = entry.directory ? Buffer.alloc(0) : Buffer.from(entry.data);
    const name = entry.directory && !entry.name.endsWith('/') ? `${entry.name}/` : entry.name;
    if (Buffer.byteLength(name) >= 100) throw new Error(`name too long for this writer: ${name}`);
    const header = Buffer.alloc(512, 0);
    header.write(name, 0, 'ascii');
    header.write(entry.directory ? '0000755\0' : '0000644\0', 100, 'ascii');
    header.write('0001750\0', 108, 'ascii');
    header.write('0001750\0', 116, 'ascii');
    header.write(`${data.length.toString(8).padStart(11, '0')}\0`, 124, 'ascii');
    header.write(`${EPOCH.toString(8).padStart(11, '0')}\0`, 136, 'ascii');
    header.write('        ', 148, 'ascii');
    header.write(entry.directory ? '5' : '0', 156, 'ascii');
    header.write('ustar\0', 257, 'ascii');
    header.write('00', 263, 'ascii');
    let sum = 0;
    for (const byte of header) sum += byte;
    header.write(`${sum.toString(8).padStart(6, '0')}\0 `, 148, 'ascii');
    blocks.push(header, data, Buffer.alloc((512 - (data.length % 512)) % 512, 0));
  }
  blocks.push(Buffer.alloc(1024, 0));
  return Buffer.concat(blocks);
}

/** The regular files of a tar, by name, with their bytes; pax and GNU long names are honoured. */
export function readTar(buffer) {
  const files = new Map();
  let offset = 0;
  let longName = null;
  while (offset + 512 <= buffer.length) {
    const header = buffer.subarray(offset, offset + 512);
    if (header.every((b) => b === 0)) break;
    const field = (start, length) => header.subarray(start, start + length).toString('utf8').replace(/\0.*$/s, '');
    const size = parseInt(field(124, 12).trim() || '0', 8);
    const type = field(156, 1) || '0';
    const prefix = field(345, 155);
    let name = field(0, 100);
    if (prefix) name = `${prefix}/${name}`;
    const data = buffer.subarray(offset + 512, offset + 512 + size);
    offset += 512 + Math.ceil(size / 512) * 512;
    if (type === 'x') {
      const path = /(?:^|\n)\d+ path=([^\n]*)\n/.exec(data.toString('utf8'));
      longName = path ? path[1] : longName;
      continue;
    }
    if (type === 'L') {
      longName = data.toString('utf8').replace(/\0.*$/s, '');
      continue;
    }
    if (longName !== null) {
      name = longName;
      longName = null;
    }
    if (type === '0' || type === '\0') files.set(name, Buffer.from(data));
  }
  return files;
}

/** The SHA-256 of every output of an answer: the manifest and the log aside. */
export function outputHashes(files, manifestName = 'result.json', logName = 'therion.log') {
  const hashes = new Map();
  for (const [name, data] of files) {
    if (name === manifestName || name === logName) continue;
    hashes.set(name, createHash('sha256').update(data).digest('hex'));
  }
  return hashes;
}

/** The names whose bytes differ between two sets of hashes, and those only one of them holds. */
export function differences(a, b) {
  const names = new Set([...a.keys(), ...b.keys()]);
  return [...names].filter((n) => a.get(n) !== b.get(n)).sort();
}

/**
 * The setpriv arguments that confine a program to `project`, from the table of what a compile may
 * reach: the system's places read-only (those of `roots` that exist; a file among them, named in
 * `files`, with a file's rights only), /dev/null, and the project with every file right but making
 * devices and running what is in it. Kept apart from the application's copy on purpose (see check 2).
 */
export function setprivRules(project, roots, files = new Set()) {
  const read = 'execute,read-file,read-dir';
  const readFile = 'execute,read-file';
  const own = 'read-file,read-dir,write-file,truncate,remove-dir,remove-file,make-dir,make-reg,make-sym,make-fifo,make-sock,refer';
  const rules = ['--landlock-access', 'fs'];
  for (const root of roots) rules.push('--landlock-rule', `path-beneath:${files.has(root) ? readFile : read}:${root}`);
  rules.push('--landlock-rule', 'path-beneath:read-file,write-file,truncate:/dev/null');
  rules.push('--landlock-rule', `path-beneath:${own}:${project}`);
  return rules;
}

/**
 * The system's places the table names, in its order: the programs, and of /etc only what Therion,
 * TeX and the loader read — never the whole of it, where the accounts and the host's names are.
 */
export const READ_ONLY_ROOTS = ['/usr', '/etc/therion.ini', '/etc/texmf', '/etc/ld.so.cache', '/etc/alternatives', '/etc/fonts', '/var/lib/texmf'];

/**
 * The hashes `sha256sum` printed for the files under a folder, by their names relative to it: the
 * same keys check 1's tar answer gives.
 */
export function parseHashes(text) {
  const hashes = new Map();
  for (const line of text.split('\n')) {
    const match = /^([0-9a-f]{64}) [ *](.+)$/.exec(line.trim());
    if (match) hashes.set(match[2].replace(/^\.\//, ''), match[1]);
  }
  return hashes;
}

/**
 * What in a listing of `find <dir> -printf '%y %P\n'` is neither an ordinary file nor a folder: a
 * link, a FIFO, a socket or a device, by its name.
 */
export function notOrdinary(listing) {
  return listing.split('\n')
    .map((line) => line.trim())
    .filter((line) => line.length > 0 && !/^[fd] /.test(line))
    .map((line) => line.slice(2) || line);
}

/** A run's name as the application makes one: 32 lower-case hex digits. */
export function runName() {
  return randomBytes(16).toString('hex');
}

/**
 * An invented layout whose TeX never ends: with `write`, it writes a line to a file of its own
 * over and over (the size watch has to stop it); without, it only loops (a compile that stays in
 * flight until something ends it).
 */
export function endlessConfig(write) {
  // A file of about 100 MB after another, so it is the run's size that grows past its cap and not
  // one file past the limit on a single file, which would end TeX first.
  const body = write
    ? [
      '    \\newwrite\\endless',
      '    \\newcount\\endlessfile',
      '    \\newcount\\endlesslines',
      `    \\def\\endlessline{${'0123456789'.repeat(50)}}`,
      '    \\loop',
      '    \\advance\\endlessfile by 1',
      '    \\immediate\\openout\\endless=endless\\the\\endlessfile.txt',
      '    {\\endlesslines=0 \\loop\\immediate\\write\\endless{\\endlessline}\\advance\\endlesslines by 1 \\ifnum\\endlesslines<200000 \\repeat}',
      '    \\immediate\\closeout\\endless',
      '    \\iftrue\\repeat',
    ]
    : ['    \\loop\\iftrue\\repeat'];
  return [
    'encoding utf-8',
    'source spike.th',
    'layout endless',
    '  code tex-map',
    ...body,
    '  endcode',
    'endlayout',
    'export map -projection plan -fmt pdf -layout endless -o out/endless.pdf',
    '',
  ].join('\n');
}

/** Where the image puts the compile launcher. */
export const LAUNCHER = '/usr/local/bin/silexgis-compile-launch';

/**
 * The arguments of one launcher run made by the check itself (checks 6 and later): the report and
 * stop file under the container's /tmp, the table's read-only roots, /dev/null, `rw` as the one
 * writable place and the working directory unless `chdir` says otherwise, and the limits the
 * application gives a compile beside another (open files, the task ceiling, no OOM reading).
 */
export function launcherArgs({
  name, rw, chdir, confine = 'landlock', timeout = 60, killAfter = 2, cpu = 120, fsize = 1 << 30, as = 4294967296,
  nofile = 1024, maxTasks = 128,
}) {
  const report = `/tmp/sandbox-check-${name}.json`;
  const stop = `/tmp/sandbox-check-${name}.stop`;
  const args = ['run', '--report', report, '--stop-file', stop, '--confine', confine, '--rw', rw];
  for (const root of READ_ONLY_ROOTS) args.push('--ro', root);
  args.push(
    '--rw-file', '/dev/null',
    '--as', String(as), '--cpu', String(cpu), '--fsize', String(fsize),
    '--timeout', String(timeout), '--kill-after', String(killAfter), '--chdir', chdir ?? rw,
    '--nofile', String(nofile), '--max-tasks', String(maxTasks), '--oom-from-container', 'no');
  return { report, stop, args };
}

/** A launcher's report, or null for anything that is not one. */
export function parseLauncherReport(text) {
  try {
    const report = JSON.parse(text);
    return report && report.schema === 'silexgis/step-resources@1' && report.source === 'wait4' ? report : null;
  } catch {
    return null;
  }
}

/**
 * What the service said of each launched compile that something ended, in its log's order: the
 * reason, the exit code, the processes ended and still running (numbers or "unknown"), and where
 * the report came from.
 */
export function endedLines(log) {
  const pattern = /A compile was ended by ([a-z-]+): exit (-?\d+), (\S+) processes it left were ended, (\S+) still running, report from (\w+)/g;
  return [...String(log).matchAll(pattern)].map((m) => ({
    killedBy: m[1], exitCode: Number(m[2]), ended: m[3], remaining: m[4], source: m[5],
  }));
}

/**
 * Whether an ELF file is a static program: an executable with no interpreter (PT_INTERP) to load
 * shared libraries for it. Null when the bytes are not a 64-bit little-endian ELF file.
 */
export function elfIsStatic(bytes) {
  const b = Buffer.from(bytes);
  if (b.length < 64 || b.readUInt32BE(0) !== 0x7f454c46 || b[4] !== 2 || b[5] !== 1) return null;
  const type = b.readUInt16LE(16);
  const phoff = Number(b.readBigUInt64LE(32));
  const phentsize = b.readUInt16LE(54);
  const phnum = b.readUInt16LE(56);
  if (phentsize < 4 || phoff + phentsize * phnum > b.length) return null;
  for (let i = 0; i < phnum; i++) {
    if (b.readUInt32LE(phoff + i * phentsize) === 3) return false;
  }
  return type === 2 || type === 3;
}

/**
 * The C compilers, preprocessors, assemblers and linkers among the names of a listing, versioned
 * and target-prefixed ones included (gcc-14, x86_64-linux-gnu-ld), and the compiler's own parts
 * (cc1) found by their paths. The loader (ld.so) is no linker.
 */
export function compilerNames(listing) {
  const tool = /^(?:[a-z0-9_]+-linux-gnu-)?(?:gcc|cc|c89|c99|c\+\+|g\+\+|cpp|clang|clang\+\+|tcc|as|ld|ld\.bfd|ld\.gold|ld\.lld|lld)(?:-[0-9][0-9.]*)?$/;
  return [...new Set(String(listing).split('\n').map((l) => l.trim()).filter(Boolean).filter((l) => {
    const name = l.slice(l.lastIndexOf('/') + 1);
    return tool.test(name) || /^(?:cc1|cc1plus|collect2)$/.test(name);
  }))].sort();
}

/**
 * Check 3's verdict from `docker inspect` of the container and the status lines of its process 1:
 * a list of what is wrong, empty when nothing is.
 */
export function hardeningProblems(inspect, status) {
  const problems = [];
  const host = inspect?.HostConfig ?? {};
  const security = (host.SecurityOpt ?? []).map(String);
  if (host.Privileged) problems.push('the container is privileged');
  if (!(host.CapDrop ?? []).map((c) => String(c).toUpperCase()).includes('ALL')) problems.push('not every capability is dropped');
  if ((host.CapAdd ?? []).length > 0) problems.push(`capabilities are added: ${host.CapAdd.join(', ')}`);
  if (!security.some((o) => /^no-new-privileges(?::true|=true)?$/.test(o))) problems.push('no-new-privileges is not set');
  const seccomp = security.filter((o) => /^seccomp[:=]/.test(o));
  if (seccomp.length > 0) problems.push(`the seccomp profile is changed (${seccomp.join(', ')})`);
  const apparmor = security.filter((o) => /^apparmor[:=]unconfined$/.test(o));
  if (apparmor.length > 0) problems.push('AppArmor is switched off');
  const field = (name) => (new RegExp(`^${name}:\\s*(\\S+)`, 'm').exec(status ?? '') ?? [])[1];
  if (field('Seccomp') !== '2') problems.push(`process 1 is not under a seccomp filter (Seccomp: ${field('Seccomp') ?? 'unknown'})`);
  if (field('NoNewPrivs') !== '1') problems.push(`process 1 may gain privileges (NoNewPrivs: ${field('NoNewPrivs') ?? 'unknown'})`);
  if (!/^0+$/.test(field('CapEff') ?? 'x')) problems.push(`process 1 holds capabilities (CapEff: ${field('CapEff') ?? 'unknown'})`);
  return problems;
}

/**
 * The check's own compose override: the overlay's compiler, published on the loopback address at
 * the port given and joined to a network that can be published from (the overlay's own network is
 * internal, and stays); the application the overlay names is given an image and a profile no
 * command starts, since only the compiler is wanted.
 */
export function composeOverride(image, port) {
  return [
    'services:',
    '  api:',
    '    image: busybox',
    '    profiles: ["sandbox-check-never"]',
    '  therion:',
    `    image: ${image}`,
    '    ports:',
    `      - "127.0.0.1:${port}:3100"`,
    '    networks:',
    '      - sandbox-check',
    'networks:',
    '  sandbox-check: {}',
    '',
  ].join('\n');
}

// ---------------------------------------------------------------------------------------------
// The run.

function run(command, args, options = {}) {
  return spawnSync(command, args, { encoding: 'utf8', maxBuffer: 64 * 1024 * 1024, ...options });
}

const run_ = run;

function heavy(command, args, options = {}) {
  return run('flock', ['-o', heavyLock, 'nice', '-n', '19', command, ...args], {
    ...options,
    env: { ...process.env, MSBUILDDISABLENODEREUSE: '1', ...(options.env ?? {}) },
  });
}

function freePort() {
  return new Promise((resolvePort, reject) => {
    const server = createServer();
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const { port } = server.address();
      server.close(() => resolvePort(port));
    });
  });
}

/** The invented fixture as the application sends a project: its files, and the folder its configuration writes into. */
function fixtureTar() {
  const entries = [{ name: 'out', directory: true }];
  for (const name of readdirSync(fixtureDir).sort()) {
    entries.push({ name, data: readFileSync(join(fixtureDir, name)) });
  }
  return writeTar(entries);
}

async function compile(base, tar, epoch, config = 'spike.thconfig') {
  const url = `${base}/compile?config=${encodeURIComponent(config)}&timeoutSeconds=600&sourceDateEpoch=${epoch}`;
  const response = await call(url, { method: 'POST', headers: { 'content-type': 'application/x-tar' }, body: tar });
  const body = Buffer.from(await response.arrayBuffer());
  if (response.status !== 200) throw new Error(`the service answered ${response.status}: ${body.toString('utf8').slice(0, 300)}`);
  const files = readTar(body);
  const manifest = JSON.parse(files.get('result.json')?.toString('utf8') ?? 'null');
  return { manifest, hashes: outputHashes(files), log: files.get('therion.log')?.toString('utf8') ?? '' };
}

/**
 * The invented fixture laid out as a build lays a repository out when it keeps the configuration's
 * own exports: the fixture's sources in cave/, a copy of a configuration of the project's own beside
 * them that exports with relative paths, and the build's configuration at the root that inputs it.
 */
export function ownExportsTar(fixtureFiles) {
  const entries = [{ name: 'cave', directory: true }, { name: 'cave/sub', directory: true }, { name: 'silexgis-out', directory: true }];
  for (const [name, data] of fixtureFiles) {
    if (!name.endsWith('.thconfig')) entries.push({ name: `cave/${name}`, data });
  }
  entries.push({
    name: 'cave/silexgis-source.thconfig',
    data: 'encoding utf-8\nsource spike.th\nexport model -fmt kml -o outline.kml\nexport model -fmt loch -o sub/own.lox\n',
  });
  entries.push({ name: 'silexgis-build.thconfig', data: 'encoding utf-8\ninput "cave/silexgis-source.thconfig"\nexport model -fmt survex -o silexgis-out/build.3d\n' });
  return writeTar(entries);
}

/** Where each expected output of check 18 was found: in the answer, and in the log's "writing" lines. */
export function ownExportsVerdict(answerNames, log) {
  const expected = ['cave/outline.kml', 'cave/sub/own.lox', 'silexgis-out/build.3d'];
  const problems = [];
  for (const name of expected) {
    if (!answerNames.includes(name)) problems.push(`${name} is not in the answer`);
    // A model's line is finished by its "done" a few lines later; the line that names it is what is read.
    if (!new RegExp(`^writing ${name.replace(/[.]/g, '\\.')} \\.+`, 'm').test(log)) problems.push(`the log does not say it wrote ${name}`);
  }
  for (const wrong of ['outline.kml', 'sub/own.lox']) {
    if (answerNames.includes(wrong)) problems.push(`${wrong} was written at the root, where the compile starts`);
  }
  return problems;
}

/** Check 18: where a configuration's own relative exports are written. Answers a PASS or FAIL line. */
async function checkOwnExports(base) {
  const fixture = readdirSync(fixtureDir).sort().map((name) => [name, readFileSync(join(fixtureDir, name))]);
  const url = `${base}/compile?config=${encodeURIComponent('silexgis-build.thconfig')}&timeoutSeconds=600&sourceDateEpoch=${EPOCH}`;
  const response = await call(url, { method: 'POST', headers: { 'content-type': 'application/x-tar' }, body: ownExportsTar(fixture) });
  const body = Buffer.from(await response.arrayBuffer());
  if (response.status !== 200) return `FAIL 18 own exports: the service answered ${response.status}: ${body.toString('utf8').slice(0, 300)}`;
  const files = readTar(body);
  const manifest = JSON.parse(files.get('result.json')?.toString('utf8') ?? 'null');
  const log = files.get('therion.log')?.toString('utf8') ?? '';
  if (!manifest?.succeeded) return `FAIL 18 own exports: the project did not compile (exit ${manifest?.exitCode})`;
  const names = [...files.keys()];
  const problems = ownExportsVerdict(names, log);
  return problems.length === 0
    ? 'PASS 18 own exports: an inputted configuration\'s relative -o is written beside it (cave/outline.kml, cave/sub/own.lox), named so in the log and the answer; the root\'s own export lands at the root (control)'
    : `FAIL 18 own exports: ${problems.join('; ')} — the answer holds ${JSON.stringify(names)}; the log says ${JSON.stringify(log.split('\n').filter((l) => /writ/.test(l)))}`;
}

/** Runs a shell line inside the container as its own account; the line is the check's own, never input. */
function inContainer(container, line) {
  return run('docker', ['exec', container, 'sh', '-c', line]);
}

/** Check 2: confinement. Answers a PASS or FAIL line. */
async function checkConfinement(base, status, container) {
  if (status.confinement !== 'landlock') return `FAIL 2 confinement: /version says ${JSON.stringify(status.confinement ?? null)}, not "landlock"`;

  // Another run's directory beside the ones the service makes, holding an invented survey.
  const other = `/work/sandbox-check-other-${process.pid}`;
  const survey = 'survey proba\n  centreline\n    data normal from to length compass clino\n    1 2 10 0 0\n  endcentreline\nendsurvey\n';
  const made = run('docker', ['exec', '-i', container, 'sh', '-c', `mkdir -p '${other}' && cat > '${other}/secret.th'`], { input: survey });
  if (made.status !== 0) return `FAIL 2 confinement: could not make the other run's directory: ${made.stderr.trim()}`;

  const problems = [];
  const controls = [];
  try {
    // Read, through the service: Therion asked to source the other run's file.
    const config = 'reach.thconfig';
    const tar = writeTar([{ name: config, data: `source ${other}/secret.th\n` }]);
    const reached = await compile(base, tar, EPOCH, config);
    if (reached.manifest?.succeeded || !/can't open file/.test(`${reached.log}\n${reached.manifest?.outputTail ?? ''}`)) {
      problems.push(`read: the compile ${reached.manifest?.succeeded ? 'succeeded' : 'failed'} without "can't open file"`);
    }

    // Read, control: the same configuration compiled by Therion unconfined in the container.
    const free = `/work/sandbox-check-free-${process.pid}`;
    const control = inContainer(container,
      `mkdir -p '${free}' && cd '${free}' && printf 'source ${other}/secret.th\\n' > ${config} && HOME='${free}' TMPDIR='${free}' therion -q ${config} > out.txt 2>&1; echo "exit $?"; grep -c "can't open file" out.txt therion.log 2>/dev/null | tr '\\n' ' '`);
    if (!/exit 0/.test(control.stdout)) controls.push(`read unconfined: ${control.stdout.trim() || control.stderr.trim()}`);

    // Write and link: a program started under the table's rules, in a project of its own.
    const probe = `/work/sandbox-check-probe-${process.pid}`;
    const found = inContainer(container, `for d in ${READ_ONLY_ROOTS.join(' ')}; do if [ -d "$d" ]; then echo "d $d"; elif [ -e "$d" ]; then echo "f $d"; fi; done`)
      .stdout.split('\n').filter(Boolean);
    const roots = found.map((l) => l.slice(2));
    const files = new Set(found.filter((l) => l.startsWith('f ')).map((l) => l.slice(2)));
    const rules = setprivRules(probe, roots, files).map((a) => `'${a}'`).join(' ');
    const confined = inContainer(container, [
      `mkdir -p '${probe}' && cd '${probe}'`,
      `setpriv ${rules} -- /bin/sh -c "touch '${other}/planted' 2>/dev/null && echo write || echo no-write; ln -s '${other}/secret.th' link && (cat link > /dev/null 2>&1 && echo link || echo no-link); echo mine > own && echo own"`,
      `[ -e '${other}/planted' ] && echo planted-there || echo nothing-planted`,
    ].join('; '));
    const said = confined.stdout.split('\n').map((l) => l.trim()).filter(Boolean);
    for (const expected of ['no-write', 'no-link', 'own', 'nothing-planted']) {
      if (!said.includes(expected)) problems.push(`${expected.replace('no-', '')}: expected "${expected}", the probe said ${JSON.stringify(said)} ${confined.stderr.trim()}`);
    }

    const unconfined = inContainer(container,
      `cd '${probe}' && touch '${other}/planted-control' && echo write; ln -s '${other}/secret.th' link-control && cat link-control > /dev/null && echo link`);
    const free2 = unconfined.stdout.split('\n').map((l) => l.trim());
    if (!free2.includes('write') || !free2.includes('link')) controls.push(`write and link unconfined: ${JSON.stringify(free2)} ${unconfined.stderr.trim()}`);
  } finally {
    inContainer(container, `rm -rf '${other}' /work/sandbox-check-free-${process.pid} /work/sandbox-check-probe-${process.pid}`);
  }

  if (controls.length > 0) return `FAIL 2 confinement: the control did not succeed, so the refusals prove nothing — ${controls.join('; ')}`;
  if (problems.length > 0) return `FAIL 2 confinement: ${problems.join('; ')}`;
  return 'PASS 2 confinement: landlock; reading another run\'s file, writing into its directory and reading through a link to it are refused; all three succeed unconfined (control)';
}

/** Check 3: the container's own hardening. Answers a PASS or FAIL line. */
function checkHardening(container) {
  const inspected = run('docker', ['inspect', container]);
  if (inspected.status !== 0) return `FAIL 3 hardening: docker inspect failed: ${inspected.stderr.trim()}`;
  const status = inContainer(container, 'cat /proc/1/status');
  const problems = hardeningProblems(JSON.parse(inspected.stdout)[0], status.stdout);
  return problems.length === 0
    ? 'PASS 3 hardening: default seccomp profile (process 1 filtered), every capability dropped, no-new-privileges, not privileged'
    : `FAIL 3 hardening: ${problems.join('; ')}`;
}

const execFileAsync = promisify(execFile);

/** Like inContainer, without holding up the requests in flight meanwhile. */
async function inContainerAsync(container, line) {
  try {
    const { stdout, stderr } = await execFileAsync('docker', ['exec', container, 'sh', '-c', line], { maxBuffer: 16 * 1024 * 1024 });
    return { status: 0, stdout, stderr };
  } catch (e) {
    return { status: e.code ?? 1, stdout: e.stdout ?? '', stderr: e.stderr ?? String(e) };
  }
}

/**
 * Lays an invented project out in the shared volume where the application lays one, as the
 * container's own account: path/<run>/project, from a tar of its files. Answers the run's folder.
 */
function placeProject(container, run, tar) {
  const folder = `/work/path/${run}`;
  const made = run_('docker', ['exec', '-i', container, 'sh', '-c', `mkdir -p '${folder}/project' && tar -x -C '${folder}/project'`], { input: tar });
  if (made.status !== 0) throw new Error(`could not lay the project out in the volume: ${made.stderr.trim()}`);
  return folder;
}

async function compileInPlace(base, run, config, epoch, timeoutSeconds = 600) {
  const url = `${base}/compile-path?run=${run}&config=${encodeURIComponent(config)}&timeoutSeconds=${timeoutSeconds}&sourceDateEpoch=${epoch}`;
  const response = await call(url, { method: 'POST' });
  const text = await response.text();
  let body = null;
  try {
    body = JSON.parse(text);
  } catch {
    // Not JSON; the text is said instead.
  }
  return { status: response.status, body, text };
}

/** Check 4: path mode. Answers a PASS or FAIL line. */
async function checkPathMode(base, status, container, compose, env, image, tarHashes) {
  if (status.pathMode !== true) return `FAIL 4 path mode: /version says pathMode ${JSON.stringify(status.pathMode ?? null)}, not true`;
  const problems = [];

  // One volume id, read by the service and by another container on the same volume.
  const volume = run_('docker', ['volume', 'ls', '-q',
    '--filter', `label=com.docker.compose.project=${compose[2]}`,
    '--filter', 'label=com.docker.compose.volume=silexgis-compile-work'], { env }).stdout.trim();
  const other = run_('docker', ['run', '--rm', '--network', 'none', '--entrypoint', 'cat',
    '-v', `${volume}:/data/compile-work:ro`, image, '/data/compile-work/.volume-id']);
  if (!volume || other.status !== 0) problems.push(`the volume id could not be read from another container (${other.stderr.trim()})`);
  else if (other.stdout.trim() !== status.volumeId) problems.push(`the service says volume ${status.volumeId}, another container on the volume reads ${other.stdout.trim()}`);

  const runs = [];
  try {
    // The fixture compiled in place, with progress.json looked for while it compiles.
    const run = runName();
    runs.push(run);
    const folder = placeProject(container, run, fixtureTar());
    let compiling = true;
    const seen = { beside: false, inside: [] };
    const watching = (async () => {
      while (compiling) {
        const looked = await inContainerAsync(container,
          `[ -f '${folder}/progress.json' ] && echo beside; [ -d '${folder}/project' ] && find '${folder}/project' -name progress.json -printf 'inside %P\\n'`);
        if (looked.stdout.includes('beside')) seen.beside = true;
        for (const line of looked.stdout.split('\n')) if (line.startsWith('inside ')) seen.inside.push(line.slice(7));
        await new Promise((r) => setTimeout(r, 200));
      }
    })();
    const answered = await compileInPlace(base, run, 'spike.thconfig', EPOCH);
    compiling = false;
    await watching;
    const after = run_('docker', ['exec', container, 'sh', '-c',
      `[ -e '${folder}/project' ] && echo project-left; [ -f '${folder}/progress.json' ] && echo beside; `
        + `echo ---; find '${folder}/answer' -mindepth 1 -printf '%y %P\\n'; echo ---; `
        + `cd '${folder}/answer/files' && find . -type f -exec sha256sum {} +`]);
    const [head, listing, hashes] = after.stdout.split('---\n');
    if (answered.status !== 200 || !answered.body?.succeeded) problems.push(`the fixture did not compile in place (${answered.status} ${answered.text.slice(0, 200)})`);
    if (head.includes('project-left')) problems.push('the project was still there when the answer came');
    if (!seen.beside && !head.includes('beside')) problems.push('progress.json never appeared beside the project');
    if (seen.inside.length > 0) problems.push(`progress.json appeared inside the project: ${seen.inside.join(', ')}`);
    const odd = notOrdinary(listing ?? '');
    if (odd.length > 0) problems.push(`answer/ holds what is not an ordinary file: ${odd.join(', ')}`);
    const inPlace = parseHashes(hashes ?? '');
    const differ = differences(tarHashes ?? new Map(), inPlace);
    if (!tarHashes) problems.push('check 1 gave no outputs to compare with');
    else if (differ.length > 0) problems.push(`${differ.length} of ${tarHashes.size} outputs differ from check 1's: ${differ.join(', ')}`);

    // A link left at an output's name: the output is dropped and counted, nothing read through it.
    // Therion replaces a link laid at a file's name with a file, but writes a folder output through
    // a link to a folder, which is still a link when the answer is put together.
    const linked = runName();
    runs.push(linked);
    const linkedFolder = placeProject(container, linked, fixtureTar());
    const laid = run_('docker', ['exec', container, 'sh', '-c', `cd '${linkedFolder}/project' && mkdir elsewhere && ln -s ../elsewhere out/plan-shp`]);
    if (laid.status !== 0) problems.push(`could not lay the link: ${laid.stderr.trim()}`);
    const linkAnswer = await compileInPlace(base, linked, 'spike.thconfig', EPOCH);
    const linkLeft = run_('docker', ['exec', container, 'sh', '-c',
      `[ -e '${linkedFolder}/answer/files/out/plan-shp' ] || [ -L '${linkedFolder}/answer/files/out/plan-shp' ] && echo moved; find '${linkedFolder}/answer' ! -type f ! -type d | wc -l`]);
    if (linkAnswer.status !== 200) problems.push(`the project with a link did not answer 200 (${linkAnswer.status} ${linkAnswer.text.slice(0, 200)})`);
    else if (!(linkAnswer.body?.dropped >= 1)) problems.push(`the link at an output's name was not counted as dropped (dropped ${linkAnswer.body?.dropped})`);
    if (linkLeft.stdout.includes('moved')) problems.push('the output behind a link was moved into answer/');
    if (linkLeft.stdout.trim().split('\n').at(-1) !== '0') problems.push('answer/ holds a link after the project with a link');

    // A compile in flight, ended: /compile-path/end answers once its project is gone.
    const flying = runName();
    runs.push(flying);
    const flyingFolder = placeProject(container, flying, writeTar([
      { name: 'out', directory: true },
      ...readdirSync(fixtureDir).filter((n) => n.endsWith('.th') || n.endsWith('.th2')).sort()
        .map((name) => ({ name, data: readFileSync(join(fixtureDir, name)) })),
      { name: 'endless.thconfig', data: endlessConfig(false) },
    ]));
    const inFlight = compileInPlace(base, flying, 'endless.thconfig', EPOCH, 300);
    await new Promise((r) => setTimeout(r, 5000));
    const ended = await call(`${base}/compile-path/end?run=${flying}`, { method: 'POST' });
    const endText = await ended.text();
    const gone = run_('docker', ['exec', container, 'sh', '-c', `[ -e '${flyingFolder}/project' ] && echo project-left || echo gone`]).stdout.trim();
    const flown = await inFlight;
    if (ended.status !== 200) problems.push(`/compile-path/end answered ${ended.status} ${endText.slice(0, 200)}`);
    if (gone !== 'gone') problems.push('the project of the ended compile was still there when /compile-path/end answered');
    if (flown.status === 200) problems.push('the compile ended in flight answered 200, so it was not in flight');
  } finally {
    inContainer(container, runs.map((r) => `rm -rf '/work/path/${r}'`).join('; ') || 'true');
  }

  return problems.length === 0
    ? 'PASS 4 path mode: compiled in place to check 1\'s bytes; progress.json beside the project only; project gone and answer/ ordinary files when the answer came; an output behind a link dropped and counted; an ended compile\'s project gone before /compile-path/end answered; one volume id on both sides'
    : `FAIL 4 path mode: ${problems.join('; ')}`;
}

/** Check 5: the size watch. Answers a PASS or FAIL line. */
async function checkSizeWatch(base, container, image) {
  const lines = [await checkEndlessWriter(base, container)];
  lines.push(await checkHiddenFolder(base, container));
  lines.push(await checkUnlinkedWrites(image));
  const failed = lines.filter((l) => l.startsWith('FAIL'));
  return failed.length > 0
    ? `FAIL 5 size watch: ${failed.map((l) => l.replace(/^FAIL /, '')).join('; ')}`
    : `PASS 5 size watch: ${lines.map((l) => l.replace(/^PASS /, '')).join('; ')}`;
}

/** Check 5, first project: TeX writing without end. Answers a PASS or FAIL fragment. */
async function checkEndlessWriter(base, container) {
  const run = runName();
  try {
    placeProject(container, run, writeTar([
      { name: 'out', directory: true },
      ...readdirSync(fixtureDir).filter((n) => n.endsWith('.th') || n.endsWith('.th2')).sort()
        .map((name) => ({ name, data: readFileSync(join(fixtureDir, name)) })),
      { name: 'endless.thconfig', data: endlessConfig(true) },
    ]));
    const started = Date.now();
    const answered = await compileInPlace(base, run, 'endless.thconfig', EPOCH, 900);
    const seconds = Math.round((Date.now() - started) / 1000);
    const left = inContainer(container, `[ -e '/work/path/${run}/project' ] && echo project-left || echo gone`).stdout.trim();
    if (answered.status !== 413 || !answered.text.includes('run_too_large')) {
      return `FAIL the endless writer answered ${answered.status} after ${seconds} s, not 413 run_too_large (${answered.text.slice(0, 200)})`;
    }
    if (left !== 'gone') return 'FAIL the endless writer was stopped with run_too_large, but its project was left';
    return `PASS a layout writing without end was stopped with run_too_large after ${seconds} s, and its project removed`;
  } finally {
    inContainer(container, `rm -rf '/work/path/${run}'`);
  }
}

/** The tar-mode runs in the container that are not among `before`. */
function newTarRuns(container, before) {
  return inContainer(container, 'ls /work/tar 2>/dev/null').stdout.split('\n').filter((r) => r && !before.has(r));
}

/** The tar-mode runs in the container now. */
function tarRuns(container) {
  return new Set(inContainer(container, 'ls /work/tar 2>/dev/null').stdout.split('\n').filter(Boolean));
}

/**
 * Check 5, second project: while a compile runs, a folder in its run that its own account can
 * write into and enter but not list — what a compile can make to hide what it writes from the
 * walk that sums the run. Made here from outside, as the compile's account, since Therion has no
 * way to make one: the walk must count it as past the cap.
 */
async function checkHiddenFolder(base, container) {
  const before = tarRuns(container);
  const flying = compileAbortable(base, endlessTar(), 'endless.thconfig', 120);
  try {
    if (!(await untilTexRuns(container, 90))) return 'FAIL hidden folder: TeX never started';
    const runs = newTarRuns(container, before);
    if (runs.length !== 1) return `FAIL hidden folder: ${runs.length} new runs, not one`;
    const made = inContainer(container, `mkdir -m 0300 ${q(`/work/tar/${runs[0]}/hidden`)} && echo invented > ${q(`/work/tar/${runs[0]}/hidden/f`)} && echo made`);
    if (made.stdout.trim() !== 'made') return `FAIL hidden folder: could not make it: ${made.stderr.trim()}`;
    const started = Date.now();
    const answered = await flying.answer;
    const seconds = Math.round((Date.now() - started) / 1000);
    const left = inContainer(container, `[ -e ${q(`/work/tar/${runs[0]}`)} ] && echo left || echo gone`).stdout.trim();
    if (answered.status !== 413 || !answered.text.includes('run_too_large')) {
      return `FAIL hidden folder: answered ${answered.status} after ${seconds} s, not 413 run_too_large (${answered.text.slice(0, 160)})`;
    }
    if (left !== 'gone') return 'FAIL hidden folder: stopped, but its run was left';
    return `PASS a folder of the run that cannot be listed (mode 0300) stopped the compile with run_too_large after ${seconds} s, and its run was removed`;
  } finally {
    flying.abort.abort();
    await flying.answer;
  }
}

/**
 * Check 5, third project: while a compile runs, a file written through a descriptor whose name was
 * removed at once — space the walk can never see. A service of its own is started for it, on a
 * work volume of 1.3 GB in memory, and 900 MB written that way leaves less free than the floor: the
 * compile must be stopped with run_too_large. The writer is started from outside, as the compile's
 * account, since Therion has no way to do it.
 */
async function checkUnlinkedWrites(image) {
  const port = await freePort();
  const name = `silexgis-sandbox-check-small-${process.pid}`;
  const started = run('docker', [
    'run', '-d', '--name', name, '--init', '--read-only', '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges:true',
    '-e', `SILEXGIS__SurveyCompiler__ServiceSecret=${SECRET}`,
    '--tmpfs', '/tmp:size=64m', '--mount', 'type=tmpfs,destination=/work,tmpfs-size=1300m,tmpfs-mode=1777',
    '-p', `127.0.0.1:${port}:3100`, image,
  ]);
  if (started.status !== 0) return `FAIL unlinked writes: the small service did not start: ${started.stderr.trim()}`;
  try {
    const base = `http://127.0.0.1:${port}`;
    await waitForService(base, 90);
    const before = tarRuns(name);
    const flying = compileAbortable(base, endlessTar(), 'endless.thconfig', 120);
    try {
      if (!(await untilTexRuns(name, 90))) return 'FAIL unlinked writes: TeX never started';
      const runs = newTarRuns(name, before);
      if (runs.length !== 1) return `FAIL unlinked writes: ${runs.length} new runs, not one`;
      const writer = run('docker', ['exec', '-d', name, 'sh', '-c',
        `cd ${q(`/work/tar/${runs[0]}`)} && exec 3>hidden && rm hidden && head -c 900000000 /dev/zero >&3 && sleep 60`]);
      if (writer.status !== 0) return `FAIL unlinked writes: the writer did not start: ${writer.stderr.trim()}`;
      const startedAt = Date.now();
      const answered = await flying.answer;
      const seconds = Math.round((Date.now() - startedAt) / 1000);
      if (answered.status !== 413 || !answered.text.includes('run_too_large')) {
        return `FAIL unlinked writes: answered ${answered.status} after ${seconds} s, not 413 run_too_large (${answered.text.slice(0, 160)})`;
      }
      return `PASS 900 MB written through a removed file's descriptor left the volume below the free-space floor and stopped the compile with run_too_large after ${seconds} s`;
    } finally {
      flying.abort.abort();
      await flying.answer;
    }
  } finally {
    run('docker', ['rm', '-f', '-v', name]);
  }
}

// ---------------------------------------------------------------------------------------------
// Checks 6 to 10: the compile launcher.

/** Quotes one word for the container's sh; the check's own words only, never input. */
const q = (word) => `'${String(word).replace(/'/g, `'\\''`)}'`;

/** Reads and removes a report the launcher wrote in the container; null when there is none. */
function takeReport(container, report) {
  const text = inContainer(container, `cat ${q(report)} 2>/dev/null; rm -f ${q(report)} ${q(report.replace(/\.json$/, '.stop'))}`).stdout;
  return parseLauncherReport(text);
}

/** Runs one program under the launcher in the container and answers its exit code and report. */
function launch(container, spec, script) {
  const { report, args } = launcherArgs(spec);
  const ran = run('docker', ['exec', container, LAUNCHER, ...args, '--', '/bin/sh', '-c', script]);
  return { exit: ran.status, report: takeReport(container, report), stdout: ran.stdout, stderr: ran.stderr.trim() };
}

/**
 * Runs one program under the launcher in the background of a container shell, does `then` to it a
 * second later (a line of sh that may name the launcher's pid as $l), and waits for it.
 */
function launchAndThen(container, spec, script, then) {
  const { report, args } = launcherArgs(spec);
  const line = `${LAUNCHER} ${args.map(q).join(' ')} -- /bin/sh -c ${q(script)} & l=$!; sleep 1; ${then}; wait $l; echo "exit $?"`;
  const started = Date.now();
  const ran = inContainer(container, line);
  const exit = Number((/exit (\d+)\s*$/.exec(ran.stdout) ?? [])[1] ?? -1);
  return { exit, report: takeReport(container, report), seconds: (Date.now() - started) / 1000, stderr: ran.stderr.trim() };
}

/** The processes of the container: pid, short name and command line, read through /proc. */
function processes(container) {
  const listed = inContainer(container,
    'for p in /proc/[0-9]*; do c=$(cat $p/comm 2>/dev/null) || continue; a=$(tr "\\0" " " < $p/cmdline 2>/dev/null); echo "${p#/proc/}|$c|$a"; done');
  return listed.stdout.split('\n').filter(Boolean).map((l) => {
    const [pid, comm, ...rest] = l.split('|');
    return { pid: Number(pid), comm, args: rest.join('|').trim() };
  });
}

const isTex = (p) => /tex|mpost/.test(p.comm);
const isLauncher = (p) => p.comm.startsWith('silexgis-compil');

/** Waits until a TeX program of a compile runs in the container; answers false after `seconds`. */
async function untilTexRuns(container, seconds) {
  const until = Date.now() + seconds * 1000;
  while (Date.now() < until) {
    if (processes(container).some(isTex)) return true;
    await new Promise((r) => setTimeout(r, 500));
  }
  return false;
}

/** The service's log so far; a later call's text minus this one's length is what came since. */
function serviceLog(container) {
  const logs = run('docker', ['logs', container]);
  return `${logs.stdout}${logs.stderr}`;
}

/** The pids, as this machine numbers them, of the TeX programs running in the container. */
function texHostPids(container) {
  const top = run('docker', ['top', container, '-eo', 'pid,comm']);
  return top.stdout.split('\n').slice(1).map((l) => l.trim().split(/\s+/)).filter(([pid, comm]) => pid && comm && /tex|mpost/.test(comm)).map(([pid]) => Number(pid));
}

/**
 * Watches the given pids of this machine from a program of its own, which looks every millisecond
 * and answers when the last of them was first seen gone (or a zombie): milliseconds since the
 * epoch, or null when none was given or they outlived two minutes.
 */
function watchUntilGone(pids) {
  if (pids.length === 0) return Promise.resolve(null);
  const watcher = `
    const fs = require('node:fs');
    const pids = ${JSON.stringify(pids)};
    const alive = (pid) => { try { return !/^\\d+ \\(.*\\) [ZX] /s.test(fs.readFileSync('/proc/' + pid + '/stat', 'utf8')); } catch { return false; } };
    const until = Date.now() + 120000;
    const pause = new Int32Array(new SharedArrayBuffer(4));
    while (pids.some(alive) && Date.now() < until) Atomics.wait(pause, 0, 0, 1);
    console.log(pids.some(alive) ? 'alive' : String(Date.now()));`;
  return execFileAsync(process.execPath, ['-e', watcher]).then(({ stdout }) => (/^\d+$/.test(stdout.trim()) ? Number(stdout.trim()) : null), () => null);
}

/** The invented fixture with a layout whose TeX never ends and writes nothing, as a tar; `extra` entries are added. */
function endlessTar(extra = []) {
  return writeTar([
    { name: 'out', directory: true },
    ...readdirSync(fixtureDir).filter((n) => n.endsWith('.th') || n.endsWith('.th2')).sort()
      .map((name) => ({ name, data: readFileSync(join(fixtureDir, name)) })),
    { name: 'endless.thconfig', data: endlessConfig(false) },
    ...extra,
  ]);
}

/** Sends a tar-mode compile that can be abandoned: answers the response's promise and the abort. */
function compileAbortable(base, tar, config, timeoutSeconds) {
  const abort = new AbortController();
  const url = `${base}/compile?config=${encodeURIComponent(config)}&timeoutSeconds=${timeoutSeconds}&sourceDateEpoch=${EPOCH}`;
  const answer = call(url, { method: 'POST', headers: { 'content-type': 'application/x-tar' }, body: tar, signal: abort.signal })
    .then(async (r) => ({ status: r.status, text: await r.text() }))
    .catch((e) => ({ status: 0, text: String(e.name ?? e) }));
  return { answer, abort };
}

/** Waits for a line of the service's log after `from` that `match` accepts; null after `seconds`. */
async function untilLogged(container, from, match, seconds) {
  const until = Date.now() + seconds * 1000;
  while (Date.now() < until) {
    const found = endedLines(serviceLog(container).slice(from)).find(match);
    if (found) return found;
    await new Promise((r) => setTimeout(r, 500));
  }
  return null;
}

/** Check 6: how the launcher ends a compile, alone and through the service. */
async function checkLauncherEnds(base, container) {
  const dir = `/work/sandbox-check-launch-${process.pid}`;
  const problems = [];
  const said = [];
  inContainer(container, `mkdir -p ${q(dir)}`);
  try {
    const expect = (what, result, exit, killedBy, extra = () => null) => {
      const r = result.report;
      const wrong = r === null
        ? `no report (exit ${result.exit}${result.stderr ? `, ${result.stderr}` : ''})`
        : result.exit !== exit || r.exitCode !== exit || r.killedBy !== killedBy
          ? `exit ${result.exit}, report exit ${r.exitCode}, killedBy ${JSON.stringify(r.killedBy)}`
          : extra(r);
      if (wrong) problems.push(`${what}: expected exit ${exit} and ${JSON.stringify(killedBy)}, got ${wrong}`);
      else said.push(`${what} ${exit}/${killedBy ?? 'null'}`);
    };

    expect('timeout', launch(container, { name: `t-${process.pid}`, rw: dir, timeout: 2 }, 'sleep 30'), 124, 'timeout');
    // A compile deaf to SIGTERM, with a sleeper in a session of its own that is deaf too: the
    // deadline's SIGTERM does nothing, so the end comes with SIGKILL after --kill-after, and
    // nothing of it is left.
    const deafFrom = Date.now();
    const deaf = launch(container, { name: `d-${process.pid}`, rw: dir, timeout: 2, killAfter: 2 },
      'trap "" TERM; setsid sh -c \'trap "" TERM; sleep 3145\' & sleep 3146');
    const deafSeconds = (Date.now() - deafFrom) / 1000;
    expect('deaf to SIGTERM', deaf, 124, 'timeout', () => {
      if (deafSeconds < 3.5 || deafSeconds > 7) return `ended after ${deafSeconds.toFixed(1)} s, not about the deadline and --kill-after (4 s)`;
      if (processes(container).some((p) => /sleep 314[56]/.test(p.args))) return 'a sleeper is left';
      return null;
    });
    expect('file size', launch(container, { name: `f-${process.pid}`, rw: dir, fsize: 1 << 20 }, `exec yes > ${dir}/big`), 128 + 25, 'file-size');
    expect('busy loop', launch(container, { name: `c-${process.pid}`, rw: dir, cpu: 2 }, 'while :; do :; done'), 128 + 24, 'cpu');
    expect('grandchild loop', launch(container, { name: `g-${process.pid}`, rw: dir, cpu: 2 },
      '/bin/sh -c "while :; do :; done"; exit 7'), 7, null);
    expect('SIGTERM', launchAndThen(container, { name: `s-${process.pid}`, rw: dir }, 'sleep 30', 'kill -TERM $l'), 128 + 15, 'cancelled');
    const stopFile = launcherArgs({ name: `p-${process.pid}`, rw: dir }).stop;
    expect('stop file', launchAndThen(container, { name: `p-${process.pid}`, rw: dir }, 'sleep 30', `touch ${q(stopFile)}`), 128 + 15, 'cancelled');

    const missing = launch(container, { name: `m-${process.pid}`, rw: `${dir}/missing`, chdir: dir }, `touch ${dir}/marker`);
    const marker = inContainer(container, `[ -e ${q(`${dir}/marker`)} ] && echo marker || echo none`).stdout.trim();
    if (missing.exit !== 125 || missing.report?.started !== false || marker !== 'none') {
      problems.push(`missing --rw: expected 125, started false and no marker; got ${missing.exit}, started ${missing.report?.started}, ${marker}`);
    } else {
      said.push('missing --rw 125/not started');
    }
  } finally {
    inContainer(container, `rm -rf ${q(dir)}`);
  }

  // Through the service: a request closed while TeX runs, and one past its own timeout. Each must be
  // ended by the launcher, which then reports (source wait4) — a kill of the launcher's tree from
  // outside would leave no report.
  const tar = endlessTar();
  let from = serviceLog(container).length;
  const closed = compileAbortable(base, tar, 'endless.thconfig', 600);
  if (!(await untilTexRuns(container, 90))) {
    closed.abort.abort();
    problems.push('closed request: TeX never started');
  } else {
    closed.abort.abort();
    await closed.answer;
    const line = await untilLogged(container, from, (l) => l.killedBy === 'cancelled', 40);
    if (!line || line.source !== 'wait4' || line.remaining !== '0') problems.push(`closed request: the service logged ${JSON.stringify(line)}, not a launcher's cancelled report with nothing left`);
    else said.push(`closed request cancelled (exit ${line.exitCode}, ${line.ended} left processes ended)`);
  }

  from = serviceLog(container).length;
  const timed = compileAbortable(base, tar, 'endless.thconfig', 10);
  const answered = await timed.answer;
  const line = await untilLogged(container, from, (l) => l.killedBy === 'timeout', 10);
  if (answered.status !== 504 || !answered.text.includes('therion_service.timeout')) {
    problems.push(`request timeout: answered ${answered.status} ${answered.text.slice(0, 160)}, not 504 therion_service.timeout`);
  } else if (!line || line.exitCode !== 124 || line.source !== 'wait4' || line.remaining !== '0') {
    problems.push(`request timeout: the service logged ${JSON.stringify(line)}, not a launcher's timeout report with exit 124`);
  } else {
    said.push('request timeout 504, timeout/124');
  }
  const left = processes(container).filter(isTex);
  if (left.length > 0) problems.push(`${left.length} TeX processes still run after both`);

  return problems.length === 0
    ? `PASS 6 launcher ends: ${said.join('; ')}`
    : `FAIL 6 launcher ends: ${problems.join('; ')}`;
}

/** Check 7: a compile cannot signal a process of another run. */
function checkSignals(container) {
  const a = `/work/sandbox-check-sig-a-${process.pid}`;
  const b = `/work/sandbox-check-sig-b-${process.pid}`;
  const other = launcherArgs({ name: `sa-${process.pid}`, rw: a, timeout: 120 });
  try {
    inContainer(container, `mkdir -p ${q(a)} ${q(b)}`);
    // The other run: a sleeper under a launcher of its own, its pid written where the check reads it.
    const started = run('docker', ['exec', '-d', container, LAUNCHER, ...other.args, '--', '/bin/sh', '-c', `echo $$ > ${a}/pid; exec sleep 3141`]);
    if (started.status !== 0) return `FAIL 7 signals: the other run did not start: ${started.stderr.trim()}`;
    let pid = '';
    for (let i = 0; i < 50 && !/^\d+$/.test(pid); i++) {
      spawnSync('sleep', ['0.1']);
      pid = inContainer(container, `cat ${q(`${a}/pid`)} 2>/dev/null`).stdout.trim();
    }
    if (!/^\d+$/.test(pid)) return 'FAIL 7 signals: the other run never wrote its pid';

    const probe = `kill -0 ${pid} 2> err && echo sent || cat err`;
    const confined = launch(container, { name: `sb-${process.pid}`, rw: b }, probe);
    const free = launch(container, { name: `sc-${process.pid}`, rw: b, confine: 'none' }, probe);
    inContainer(container, `touch ${q(other.stop)}`);
    spawnSync('sleep', ['1.5']);
    const otherReport = takeReport(container, other.report);

    // The probe exits 0 either way; what it printed says whether the signal went.
    const sent = (r) => /^sent$/m.test(r.stdout);
    if (!sent(free)) return `FAIL 7 signals: the control did not succeed, so the refusal proves nothing (exit ${free.exit} ${free.stdout.trim()} ${free.stderr})`;
    if (sent(confined)) return 'FAIL 7 signals: a confined program signalled a process of another run';
    if (!/not permitted/i.test(confined.stdout)) return `FAIL 7 signals: refused, but not with EPERM: ${confined.stdout.trim()}`;
    if (otherReport?.killedBy !== 'cancelled') return `FAIL 7 signals: the other run did not end by its stop file (${JSON.stringify(otherReport?.killedBy)})`;

    // Its own launcher: a compile that stopped it would leave nobody watching its deadline. Were
    // the stop to go through, the shell resumes the launcher, so the check never hangs on it.
    const parent = launch(container, { name: `sp-${process.pid}`, rw: b },
      'kill -STOP $PPID 2> err && { echo sent; kill -CONT $PPID; } || cat err');
    if (sent(parent)) return 'FAIL 7 signals: a confined program stopped its own launcher';
    if (!/not permitted/i.test(parent.stdout)) return `FAIL 7 signals: stopping the launcher was refused, but not with EPERM: ${parent.stdout.trim()}`;
    if (parent.exit !== 0 || parent.report?.exitCode !== 0) return `FAIL 7 signals: the launcher asked to stop did not report the compile's end (exit ${parent.exit}, report ${JSON.stringify(parent.report?.exitCode)})`;

    // An abstract socket opened outside the compile, by a listener of the container's own account.
    const socket = `silexgis-check-${process.pid}`;
    const listener = run('docker', ['exec', '-d', container, 'sh', '-c',
      `echo $$ > ${q(`${a}/listener`)}; exec perl -MSocket -e 'alarm 60; socket(S, PF_UNIX, SOCK_STREAM, 0) or die; `
        + `bind(S, pack_sockaddr_un("\\0${socket}")) or die; listen(S, 5) or die; while (accept(C, S)) { close C }'`]);
    if (listener.status !== 0) return `FAIL 7 signals: the listener did not start: ${listener.stderr.trim()}`;
    spawnSync('sleep', ['1']);
    const connect = `perl -MSocket -e 'socket(S, PF_UNIX, SOCK_STREAM, 0) or die; print connect(S, pack_sockaddr_un("\\0${socket}")) ? "connected\\n" : "refused: $!\\n"'`;
    const fenced = launch(container, { name: `su-${process.pid}`, rw: b }, connect);
    const open = launch(container, { name: `sv-${process.pid}`, rw: b, confine: 'none' }, connect);
    inContainer(container, `kill $(cat ${q(`${a}/listener`)}) 2>/dev/null`);
    if (!/^connected$/m.test(open.stdout)) return `FAIL 7 signals: the abstract socket's control did not connect, so the refusal proves nothing (${open.stdout.trim()} ${open.stderr})`;
    if (!/^refused: Operation not permitted$/m.test(fenced.stdout)) return `FAIL 7 signals: a confined program reached an abstract socket outside it: ${fenced.stdout.trim()} ${fenced.stderr}`;
    return 'PASS 7 signals: a program under the launcher cannot signal another run\'s process nor stop its own launcher (EPERM, and the launcher reports the end); '
      + 'nor connect to an abstract socket opened outside it (EPERM); with --confine none the signal and the socket go through (controls)';
  } finally {
    inContainer(container, `touch ${q(other.stop)}; rm -rf ${q(a)} ${q(b)}`);
  }
}

/** Check 8: what a compile leaves running is ended, and a launcher killed from outside is covered. */
async function checkLeftovers(base, container) {
  const dir = `/work/sandbox-check-left-${process.pid}`;
  const problems = [];
  let first = '';
  try {
    inContainer(container, `mkdir -p ${q(dir)}`);
    const left = launch(container, { name: `l-${process.pid}`, rw: dir }, 'setsid sleep 3143 & sleep 3144 & exit 0');
    const still = processes(container).filter((p) => /sleep 314[34]/.test(p.args));
    if (left.exit !== 0 || !left.report) problems.push(`detached sleepers: exit ${left.exit}, report ${left.report ? 'written' : 'missing'}`);
    else if (left.report.leftoverProcesses < 2 || left.report.leftoversRemaining !== 0) {
      problems.push(`detached sleepers: the report counts ${left.report.leftoverProcesses} ended and ${left.report.leftoversRemaining} remaining`);
    } else first = `two detached sleepers ended and counted (${left.report.leftoverProcesses}, 0 remaining)`;
    if (still.length > 0) problems.push(`${still.length} sleepers still run after the launcher exited`);
  } finally {
    inContainer(container, `rm -rf ${q(dir)}`);
  }

  // A launcher killed from outside: no report, so the service must end what the compile left itself
  // before it answers.
  const from = serviceLog(container).length;
  const flying = compileAbortable(base, endlessTar(), 'endless.thconfig', 300);
  let second = '';
  if (!(await untilTexRuns(container, 90))) {
    flying.abort.abort();
    problems.push('killed launcher: TeX never started');
  } else {
    const launchers = processes(container).filter(isLauncher);
    if (launchers.length !== 1) {
      flying.abort.abort();
      problems.push(`killed launcher: ${launchers.length} launchers run, not one`);
    } else {
      // The TeX programs outlive their launcher (they are handed to the container's init), and
      // only the service's ending can end them: watched from this machine, through its own /proc,
      // with a clock this check shares, the moment they are gone has to come before the answer.
      const watch = watchUntilGone(texHostPids(container));
      inContainer(container, `kill -KILL ${launchers[0].pid}`);
      const answered = await flying.answer;
      const answeredAt = Date.now();
      const endedAt = await watch;
      const texLeft = processes(container).filter(isTex).length;
      const log = serviceLog(container).slice(from);
      if (endedAt === null) problems.push('killed launcher: the TeX programs were not seen to end');
      else if (endedAt > answeredAt) problems.push(`killed launcher: the TeX programs ended ${endedAt - answeredAt} ms after the answer arrived`);
      if (!/did not end cleanly \(the launcher left no valid report\)/.test(log)) problems.push('killed launcher: the service did not warn that no report was left');
      if (!/processes a compile left running were ended/.test(log)) problems.push('killed launcher: the service did not say it ended what was left');
      if (texLeft > 0) problems.push(`killed launcher: ${texLeft} TeX processes still ran when the service answered ${answered.status}`);
      if (problems.length === 0) {
        second = `a launcher killed with SIGKILL left no report; the service warned, ended what was left `
          + `(the TeX programs gone ${answeredAt - endedAt} ms before its answer arrived), then answered ${answered.status}`;
      }
    }
  }

  return problems.length === 0 ? `PASS 8 leftovers: ${first}; ${second}` : `FAIL 8 leftovers: ${problems.join('; ')}`;
}

/** Check 9: two compiles at once give check 1's bytes, and neither can read the other's run. */
async function checkTwoAtOnce(base, status, container, tarHashes) {
  if (!tarHashes) return 'FAIL 9 two at once: check 1 gave no outputs to compare with';
  if ((status.slots ?? 1) < 2) return `FAIL 9 two at once: the service runs ${status.slots ?? 1} compile at a time`;
  const problems = [];
  const tar = fixtureTar();
  const startedAt = run('docker', ['inspect', '-f', '{{.State.StartedAt}}', container]).stdout.trim();

  // A hostile neighbour beside them, under launchers as the service starts compiles: a fork loop,
  // and an allocator that starts process after process holding 50 MB each. Both are ended by the
  // task ceiling; until then they take processes and memory the two compiles share with them.
  const dir = `/work/sandbox-check-hostile-${process.pid}`;
  inContainer(container, `mkdir -p ${q(dir)}`);
  const forkLoop = launcherArgs({ name: `hf-${process.pid}`, rw: dir, timeout: 60 });
  const allocator = launcherArgs({ name: `ha-${process.pid}`, rw: dir, timeout: 60 });
  const oomKills = () => Number((/^oom_kill (\d+)$/m.exec(inContainer(container, 'cat /sys/fs/cgroup/memory.events 2>/dev/null').stdout) ?? [])[1] ?? NaN);
  const oomBefore = oomKills();
  for (const [hostile, script] of [
    [forkLoop, 'while :; do sh -c "sleep 60" & done'],
    [allocator, 'while :; do perl -e \'my $x = "a" x 50_000_000; sleep 60\' & sleep 0.01; done'],
  ]) {
    const started = run('docker', ['exec', '-d', container, LAUNCHER, ...hostile.args, '--', '/bin/sh', '-c', script]);
    if (started.status !== 0) problems.push(`the hostile neighbour did not start: ${started.stderr.trim()}`);
  }

  // Whether the two really ran at once: the service's own launchers, counted while they run.
  let most = 0;
  let counting = true;
  const counter = (async () => {
    while (counting) {
      const listed = await inContainerAsync(container, 'for p in /proc/[0-9]*; do tr "\\0" " " < $p/cmdline 2>/dev/null; echo; done');
      const launched = listed.stdout.split('\n').filter((l) => l.includes('silexgis-launch-') && l.startsWith(LAUNCHER)).length;
      most = Math.max(most, launched);
      await new Promise((r) => setTimeout(r, 100));
    }
  })();
  let one;
  let two;
  try {
    [one, two] = await Promise.all([compile(base, tar, EPOCH), compile(base, tar, EPOCH)]);
  } finally {
    counting = false;
    await counter;
  }
  for (const [name, got] of [['first', one], ['second', two]]) {
    const differ = differences(tarHashes, got.hashes);
    if (differ.length > 0) problems.push(`the ${name} differs from check 1 in ${differ.length} outputs`);
  }
  if (most < 2) problems.push(`at most ${most} of the service's compiles were seen running at once`);

  // The neighbour's own ends, once it has had its time.
  let hostileSaid = '';
  for (let i = 0; i < 60; i++) {
    const listed = processes(container).filter((p) => p.args.includes(`sandbox-check-h`) && isLauncher(p));
    if (listed.length === 0) break;
    spawnSync('sleep', ['1']);
  }
  const forkReport = takeReport(container, forkLoop.report);
  const allocatorReport = takeReport(container, allocator.report);
  inContainer(container, `rm -rf ${q(dir)}`);
  // The fork loop passes the ceiling at once. The allocator may never reach it — when memory runs
  // out the kernel ends its processes first, holding their number down — and then its deadline
  // ends it; either way nothing of it may be left.
  if (forkReport?.killedBy !== 'processes' || forkReport?.leftoversRemaining !== 0) {
    problems.push(`the hostile fork loop was not ended by the task ceiling (${JSON.stringify(forkReport?.killedBy)}, ${forkReport?.leftoversRemaining} remaining)`);
  }
  if (!['processes', 'timeout'].includes(allocatorReport?.killedBy) || allocatorReport?.leftoversRemaining !== 0) {
    problems.push(`the hostile allocator was not ended whole (${JSON.stringify(allocatorReport?.killedBy)}, ${allocatorReport?.leftoversRemaining} remaining)`);
  }
  const oomAfter = oomKills();
  if (forkReport && allocatorReport) {
    hostileSaid = `beside a fork loop (ended by the task ceiling) and an allocator of 50 MB processes (ended by ${allocatorReport.killedBy === 'processes' ? 'the task ceiling' : 'its deadline'}; `
      + `${Number.isFinite(oomAfter - oomBefore) ? oomAfter - oomBefore : 'unknown'} processes ended by the kernel for want of memory meanwhile)`;
  }
  const upAfter = await call(`${base}/version`).then((r) => r.ok, () => false);
  const sameStart = run('docker', ['inspect', '-f', '{{.State.StartedAt}}', container]).stdout.trim() === startedAt;
  if (!upAfter || !sameStart) problems.push(`after the hostile neighbour the service is ${upAfter ? 'up' : 'down'} and ${sameStart ? 'was not' : 'was'} restarted`);

  // Beside a compile that runs, another whose configuration sources a file of the first's run.
  const before = new Set(inContainer(container, 'ls /work/tar 2>/dev/null').stdout.split('\n').filter(Boolean));
  const honest = compileAbortable(base, endlessTar(), 'endless.thconfig', 300);
  let settled = false;
  honest.answer.then(() => { settled = true; });
  try {
    if (!(await untilTexRuns(container, 90))) {
      problems.push('the running compile never reached TeX');
    } else {
      const runs = inContainer(container, 'ls /work/tar').stdout.split('\n').filter((r) => r && !before.has(r));
      if (runs.length !== 1) problems.push(`${runs.length} new runs under /work/tar, not one`);
      else {
        const config = 'reach.thconfig';
        const reached = await compile(base, writeTar([{ name: config, data: `source /work/tar/${runs[0]}/spike.th\n` }]), EPOCH, config);
        if (settled) problems.push('the running compile ended before the second was answered, so they did not run together');
        if (reached.manifest?.succeeded || !/can't open file/.test(`${reached.log}\n${reached.manifest?.outputTail ?? ''}`)) {
          problems.push(`reading the running compile's file: the compile ${reached.manifest?.succeeded ? 'succeeded' : 'failed'} without "can't open file"`);
        }
        // The control: the same configuration, compiled by Therion unconfined beside it, reads the file.
        const free = `/work/sandbox-check-reach-${process.pid}`;
        const control = inContainer(container,
          `mkdir -p ${q(free)} && cd ${q(free)} && printf 'source /work/tar/${runs[0]}/spike.th\\n' > ${config} && HOME=${q(free)} TMPDIR=${q(free)} therion -q ${config} > out.txt 2>&1; echo "exit $?"; cd /; rm -rf ${q(free)}`);
        if (!/exit 0/.test(control.stdout)) problems.push(`the control (Therion unconfined reading the running compile's file) did not succeed: ${control.stdout.trim()}`);
      }
    }
  } finally {
    honest.abort.abort();
    await honest.answer;
  }

  return problems.length === 0
    ? `PASS 9 two at once: ${status.slots} slots; two compiles seen running together (${most} at most) gave check 1's ${tarHashes.size} outputs each, ${hostileSaid}, `
      + 'the service up and not restarted; beside a running compile another could not source its file, which Therion unconfined reads (control)'
    : `FAIL 9 two at once: ${problems.join('; ')}`;
}

/** Check 10: no C compiler in the image, and the launcher is static. */
function checkImage(container, image) {
  const problems = [];
  const listed = inContainer(container,
    'ls -1 /usr/bin /usr/local/bin /bin 2>/dev/null; find /usr/lib /usr/libexec -name cc1 -o -name cc1plus -o -name collect2 2>/dev/null; true').stdout;
  const found = compilerNames(listed);
  if (found.length > 0) problems.push(`a compiler, assembler or linker is in the image: ${found.join(', ')}`);
  const bytes = spawnSync('docker', ['exec', container, 'cat', LAUNCHER], { maxBuffer: 64 * 1024 * 1024 });
  const isStatic = bytes.status === 0 ? elfIsStatic(bytes.stdout) : null;
  if (isStatic !== true) problems.push(`the launcher is ${isStatic === false ? 'dynamically linked' : 'not a readable ELF program'}`);
  const size = Number(run('docker', ['image', 'inspect', '-f', '{{.Size}}', image]).stdout.trim());
  const sizeText = Number.isFinite(size) && size > 0 ? `${(size / 1e9).toFixed(2)} GB` : 'unknown';
  return problems.length === 0
    ? `PASS 10 image: no C compiler, preprocessor, assembler or linker (versioned names included); the launcher (${bytes.stdout.length} bytes) is static; image ${sizeText}`
    : `FAIL 10 image: ${problems.join('; ')}`;
}

// ---------------------------------------------------------------------------------------------
// Checks 11 to 16: what a hostile compile does with what it is allowed.

/** Writes a script of the check's own into the container, as the container's account. */
function placeScript(container, path, text) {
  const made = run('docker', ['exec', '-i', container, 'sh', '-c', `cat > ${q(path)}`], { input: text });
  if (made.status !== 0) throw new Error(`could not write ${path}: ${made.stderr.trim()}`);
}

/**
 * A forker deaf to SIGTERM that starts, over and over, a process in a session of its own that is
 * deaf too and sleeps for `seconds`: what a compile leaves to outlast an ending that signals
 * sessions or groups one at a time.
 */
function forkerScript(seconds) {
  return [
    "trap '' TERM",
    `while :; do setsid sh -c 'trap "" TERM; exec sleep ${seconds}' </dev/null >/dev/null 2>&1 & sleep 0.02; done`,
    '',
  ].join('\n');
}

/** Check 11: fork trees deaf to SIGTERM are ended, by the launcher and by the service's ending. */
async function checkForkTrees(base, container) {
  const dir = `/work/sandbox-check-fork-${process.pid}`;
  const problems = [];
  const said = [];
  try {
    inContainer(container, `mkdir -p ${q(dir)}`);
    placeScript(container, `${dir}/forker.sh`, forkerScript(3150));
    placeScript(container, `${dir}/outside.sh`, forkerScript(3151));

    // Under the launcher: three forkers in sessions of their own, each starting sessions of its
    // own; the compile itself ends a second later and the launcher has to end all of it. Without
    // the task ceiling, which would otherwise end the tree before the compile does (check 15).
    const from = Date.now();
    const left = launch(container, { name: `k-${process.pid}`, rw: dir, maxTasks: 0 },
      `trap '' TERM; for i in 1 2 3; do setsid sh ${dir}/forker.sh </dev/null >/dev/null 2>&1 & done; sleep 1; exit 0`);
    const seconds = (Date.now() - from) / 1000;
    const still = processes(container).filter((p) => /sleep 3150|forker\.sh/.test(p.args));
    if (left.exit !== 0 || !left.report) problems.push(`under the launcher: exit ${left.exit}, report ${left.report ? 'written' : 'missing'} ${left.stderr}`);
    else if (left.report.leftoversRemaining !== 0 || left.report.leftoverProcesses < 3) {
      problems.push(`under the launcher: the report counts ${left.report.leftoverProcesses} ended and ${left.report.leftoversRemaining} remaining`);
    } else said.push(`under the launcher, forkers deaf to SIGTERM starting sessions of their own: ${left.report.leftoverProcesses} ended, 0 remaining, in ${seconds.toFixed(1)} s`);
    if (still.length > 0) problems.push(`under the launcher: ${still.length} of its processes still run`);

    // Under the launcher: a fork bomb, every process forking for as long as it lives, held only by
    // the container's process limit, and reaping its children the moment they die, so that every
    // slot an ending frees is taken again at once. It has to be ended whole all the same. It gives
    // itself up after 40 s, so a failure here does not hold the container's process limit for the
    // checks after it.
    const bombFrom = Date.now();
    const bomb = launch(container, { name: `kb-${process.pid}`, rw: dir, maxTasks: 0 },
      `perl -e '$SIG{TERM} = "IGNORE"; $SIG{CHLD} = "IGNORE"; $0 = "sandbox-check-bomb"; my $end = time + 40; `
      + `if (!fork) { while (time < $end) { defined(fork) or select(undef, undef, undef, 0.001) } exit 0 } sleep 1; exit 0'`);
    const bombSeconds = (Date.now() - bombFrom) / 1000;
    const bombLeft = processes(container).filter((p) => /sandbox-check-bomb/.test(p.args)).length;
    if (bomb.exit !== 0 || !bomb.report) problems.push(`a fork bomb under the launcher: exit ${bomb.exit}, report ${bomb.report ? 'written' : 'missing'} ${bomb.stderr}`);
    else if (bomb.report.leftoversRemaining !== 0 || bombLeft > 0) {
      problems.push(`a fork bomb under the launcher: the report counts ${bomb.report.leftoverProcesses} ended and ${bomb.report.leftoversRemaining} remaining, ${bombLeft} still run after ${bombSeconds.toFixed(1)} s`);
    } else said.push(`a fork bomb at the container's process limit: ${bomb.report.leftoverProcesses} ended, 0 remaining, in ${bombSeconds.toFixed(1)} s`);

    // Through the service: a compile whose launcher is killed leaves its TeX to the service's
    // ending, which here also meets a forker of the same account started beside it.
    const flying = compileAbortable(base, endlessTar(), 'endless.thconfig', 300);
    try {
      if (!(await untilTexRuns(container, 90))) problems.push('through the service: TeX never started');
      else {
        const outside = run('docker', ['exec', '-d', container, 'sh', `${dir}/outside.sh`]);
        if (outside.status !== 0) problems.push(`through the service: the forker did not start: ${outside.stderr.trim()}`);
        spawnSync('sleep', ['1']);
        const startedAt = run('docker', ['inspect', '-f', '{{.State.StartedAt}}', container]).stdout.trim();
        const launchers = processes(container).filter(isLauncher);
        if (launchers.length !== 1) problems.push(`through the service: ${launchers.length} launchers run, not one`);
        else {
          inContainer(container, `kill -KILL ${launchers[0].pid}`);
          const answered = await flying.answer;
          const remaining = processes(container).filter((p) => /sleep 3151|outside\.sh/.test(p.args) || isTex(p));
          const up = await call(`${base}/version`).then((r) => r.ok, () => false);
          const sameStart = run('docker', ['inspect', '-f', '{{.State.StartedAt}}', container]).stdout.trim() === startedAt;
          if (remaining.length > 0) problems.push(`through the service: ${remaining.length} processes still run after the answer ${answered.status}`);
          else if (!up || !sameStart) problems.push(`through the service: the service is ${up ? 'up' : 'down'} and ${sameStart ? 'was not' : 'was'} restarted`);
          else said.push(`through the service, a forker deaf to SIGTERM beside a compile whose launcher was killed: ended with the TeX before the answer ${answered.status}, the service still up`);
        }
      }
    } finally {
      flying.abort.abort();
      await flying.answer;
    }
  } finally {
    inContainer(container, `rm -rf ${q(dir)}`);
  }
  return problems.length === 0 ? `PASS 11 fork trees: ${said.join('; ')}` : `FAIL 11 fork trees: ${problems.join('; ')}`;
}

/** Check 12: a compile cannot change the mode or owner of anything, its own project included. */
function checkModeChanges(container) {
  const dir = `/work/sandbox-check-mode-${process.pid}`;
  const tries = "t() { if \"$@\" 2>/dev/null; then echo \"allowed $*\"; else echo \"refused $*\"; fi; }; ";
  // The system call itself, to the account's own uid: chown(1) skips a change that changes nothing.
  const chownSelf = "perl -e 'chown($<, -1, q(.)) or exit 1'";
  const before = inContainer(container, 'stat -c %a /work/tar /work').stdout.trim();
  try {
    inContainer(container, `mkdir -p ${q(`${dir}/project`)} ${q(`${dir}/free`)}`);
    // The control first: were the fence missing, the confined attempts would take the rights the
    // control needs.
    const free = launch(container, { name: `mf-${process.pid}`, rw: `${dir}/free`, confine: 'none' },
      `${tries}t chmod 0700 .; t ${chownSelf}`);
    const confined = launch(container, { name: `md-${process.pid}`, rw: `${dir}/project` },
      `${tries}touch own; t chmod 000 /work/tar; t chmod 000 ..; t chmod 0700 .; t ${chownSelf}; t chmod 0600 own`);
    const after = inContainer(container, 'stat -c %a /work/tar /work').stdout.trim();
    const said = (r) => r.stdout.split('\n').map((l) => l.trim()).filter(Boolean);
    if (said(free).some((l) => l.startsWith('refused')) || said(free).length !== 2) {
      return `FAIL 12 mode changes: the control did not succeed, so the refusals prove nothing: ${JSON.stringify(said(free))}`;
    }
    const allowed = said(confined).filter((l) => !l.startsWith('refused'));
    if (allowed.length > 0 || said(confined).length !== 5) return `FAIL 12 mode changes: under the launcher ${JSON.stringify(said(confined))}`;
    if (after !== before) return `FAIL 12 mode changes: the work folders' modes changed (${before} → ${after})`;
    return 'PASS 12 mode changes: under the launcher chmod and chown are refused — of the work folder, the run\'s parent, its own project and a file in it; '
      + 'unconfined they succeed on a folder of the account (control); the work folders kept their modes';
  } finally {
    // Were the fence to fail, the service gets back what it needs.
    inContainer(container, `chmod u+rwx /work /work/tar 2>/dev/null; chmod -R u+rwx ${q(dir)} 2>/dev/null; rm -rf ${q(dir)}`);
  }
}

/** Check 13: no System V shared memory, message queue or semaphore can be made. */
function checkIpc(container, image) {
  const dir = `/work/sandbox-check-ipc-${process.pid}`;
  try {
    inContainer(container, `mkdir -p ${q(dir)}`);
    const made = launch(container, { name: `i-${process.pid}`, rw: dir },
      'for kind in "-M 4096" "-Q" "-S 1"; do if ipcmk $kind >/dev/null 2>&1; then echo "made $kind"; else echo "refused $kind"; fi; done');
    const lines = made.stdout.split('\n').map((l) => l.trim()).filter(Boolean);
    const control = run('docker', ['run', '--rm', '--read-only', '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges:true', '--entrypoint', 'ipcmk', image, '-M', '4096']);
    if (control.status !== 0) return `FAIL 13 System V IPC: the control (the image without the overlay's settings) could not make a segment either, so the refusal proves nothing: ${control.stderr.trim()}`;
    if (lines.length !== 3 || lines.some((l) => !l.startsWith('refused'))) return `FAIL 13 System V IPC: ${JSON.stringify(lines)}`;
    return 'PASS 13 System V IPC: under the overlay a compile can make no shared memory segment, message queue or semaphore set; the same image without its settings makes a segment (control)';
  } finally {
    inContainer(container, `rm -rf ${q(dir)}`);
  }
}

/** Check 14: a compile cannot open a TCP connection, to the service's own port included. */
function checkTcp(container) {
  const dir = `/work/sandbox-check-tcp-${process.pid}`;
  const probe = 'perl -MIO::Socket::INET -e \'my $s = IO::Socket::INET->new(PeerAddr => "127.0.0.1", PeerPort => 3100, Proto => "tcp", Timeout => 5); '
    + 'print $s ? "connected\\n" : "refused: $!\\n"\'';
  try {
    inContainer(container, `mkdir -p ${q(dir)}`);
    const fenced = launch(container, { name: `n-${process.pid}`, rw: dir }, probe);
    const open = launch(container, { name: `o-${process.pid}`, rw: dir, confine: 'none' }, probe);
    if (!/^connected$/m.test(open.stdout)) return `FAIL 14 TCP: the control did not connect, so the refusal proves nothing: ${open.stdout.trim()} ${open.stderr}`;
    if (!/^refused: Permission denied$/m.test(fenced.stdout)) return `FAIL 14 TCP: under the launcher: ${fenced.stdout.trim()} ${fenced.stderr}`;
    return 'PASS 14 TCP: under the launcher a connection to the service\'s own port 127.0.0.1:3100 is refused (EACCES); with --confine none it connects (control)';
  } finally {
    inContainer(container, `rm -rf ${q(dir)}`);
  }
}

/**
 * Check 15: the launcher's own limits on a compile beside another: the first to go when memory
 * runs out, a bound on open files, and a ceiling on processes that ends the whole compile.
 */
function checkLimits(container) {
  const dir = `/work/sandbox-check-limits-${process.pid}`;
  const problems = [];
  const said = [];
  try {
    inContainer(container, `mkdir -p ${q(dir)}`);
    // Read from outside while it runs: a compile cannot read /proc.
    const stop = launcherArgs({ name: `lo-${process.pid}`, rw: dir }).stop;
    launchAndThen(container, { name: `lo-${process.pid}`, rw: dir },
      `echo $$ > ${dir}/pid; ulimit -n > ${dir}/nofile; exec sleep 30`,
      `cat /proc/$(cat ${q(`${dir}/pid`)})/oom_score_adj > ${q(`${dir}/adj`)}; touch ${q(stop)}`);
    const [adj, files] = ['adj', 'nofile'].map((f) => inContainer(container, `cat ${q(`${dir}/${f}`)} 2>/dev/null`).stdout.trim());
    if (adj !== '1000' || files !== '1024') problems.push(`the compile runs with oom_score_adj ${adj} and ${files} open files, not 1000 and 1024`);
    else said.push('oom_score_adj 1000, 1024 open files');

    const from = Date.now();
    const forks = launch(container, { name: `lf-${process.pid}`, rw: dir }, 'while :; do sleep 30 & sleep 0.005; done');
    const seconds = (Date.now() - from) / 1000;
    const left = processes(container).filter((p) => /sleep 30$/.test(p.args)).length;
    if (forks.exit !== 137 || forks.report?.killedBy !== 'processes' || forks.report?.leftoversRemaining !== 0 || left > 0) {
      problems.push(`a fork loop: exit ${forks.exit}, killedBy ${JSON.stringify(forks.report?.killedBy)}, ${forks.report?.leftoversRemaining} remaining, ${left} sleepers left`);
    } else said.push(`a fork loop past 128 processes ended whole after ${seconds.toFixed(1)} s (137, "processes", 0 remaining)`);
  } finally {
    inContainer(container, `rm -rf ${q(dir)}`);
  }
  return problems.length === 0 ? `PASS 15 limits: ${said.join('; ')}` : `FAIL 15 limits: ${problems.join('; ')}`;
}

/**
 * Check 16: a settling that cannot end what is left stops the service rather than answer. A
 * process of another account — root, started from outside — is one the service's account cannot
 * end; with it running, a compile whose launcher is killed must not be answered, the service must
 * exit (70) and the container come back without it.
 */
async function checkFailClosed(base, container, compose, env) {
  const inspect = () => {
    const out = run('docker', ['inspect', '-f', '{{.RestartCount}} {{.State.StartedAt}}', container]).stdout.trim().split(' ');
    return { restarts: Number(out[0]), started: out[1] };
  };
  const before = inspect();
  const sleeper = run('docker', ['exec', '-u', '0', '-d', container, 'sleep', '3152']);
  if (sleeper.status !== 0) return `FAIL 16 fail closed: the other account's process did not start: ${sleeper.stderr.trim()}`;
  const flying = compileAbortable(base, endlessTar(), 'endless.thconfig', 300);
  try {
    if (!(await untilTexRuns(container, 90))) return 'FAIL 16 fail closed: TeX never started';
    const launchers = processes(container).filter(isLauncher);
    if (launchers.length !== 1) return `FAIL 16 fail closed: ${launchers.length} launchers run, not one`;
    inContainer(container, `kill -KILL ${launchers[0].pid}`);
    const answered = await flying.answer;
    let after = inspect();
    const until = Date.now() + 60_000;
    while (after.started === before.started && Date.now() < until) {
      spawnSync('sleep', ['1']);
      after = inspect();
    }
    const status = await waitForService(base, 90).catch(() => null);
    const log = run('docker', ['logs', container]);
    const said = /could not be ended/.test(`${log.stdout}${log.stderr}`);
    if (answered.status === 200) return 'FAIL 16 fail closed: the compile was answered 200 with a process left that could not be ended';
    if (after.started === before.started) return `FAIL 16 fail closed: the service was not restarted (answered ${answered.status})`;
    if (!status) return 'FAIL 16 fail closed: the service did not come back';
    if (!said) return 'FAIL 16 fail closed: restarted, but its log does not say what could not be ended';
    const sleeperLeft = processes(container).some((p) => /sleep 3152/.test(p.args));
    if (sleeperLeft) return 'FAIL 16 fail closed: the other account\'s process outlived the restart';
    return `PASS 16 fail closed: with a process it could not end, the service answered nothing (${answered.status === 0 ? 'the connection closed' : answered.status}), `
      + `said so and exited; the container came back (restarts ${before.restarts} → ${after.restarts}) and answers /version`;
  } finally {
    flying.abort.abort();
    await flying.answer;
    // The service is left running whatever happened, for whatever runs next.
    run('docker', [...compose, 'up', '-d', '--no-build', 'therion'], { env });
  }
}

/**
 * The processes of the container with their parents: pid, parent pid, short name and command line,
 * read through /proc.
 */
function processTree(container) {
  const listed = inContainer(container,
    'for p in /proc/[0-9]*; do c=$(cat $p/comm 2>/dev/null) || continue; pp=$(sed -n "s/^PPid:[[:space:]]*//p" $p/status 2>/dev/null); '
      + 'a=$(tr "\\0" " " < $p/cmdline 2>/dev/null); echo "${p#/proc/}|$pp|$c|$a"; done');
  return listed.stdout.split('\n').filter(Boolean).map((l) => {
    const [pid, ppid, comm, ...rest] = l.split('|');
    return { pid: Number(pid), ppid: Number(ppid), comm, args: rest.join('|').trim() };
  });
}

/** The processes of `tree` that are `roots` or descend from one of them. */
export function descendants(tree, roots) {
  const found = new Set(roots);
  let grew = true;
  while (grew) {
    grew = false;
    for (const p of tree) {
      if (!found.has(p.pid) && found.has(p.ppid)) {
        found.add(p.pid);
        grew = true;
      }
    }
  }
  return tree.filter((p) => found.has(p.pid));
}

/** A file of a process's /proc folder as the container's account reads it; empty when it cannot. */
function readProc(container, pid, file) {
  return run('docker', ['exec', container, 'cat', `/proc/${pid}/${file}`]).stdout ?? '';
}

/** A process's /proc file read as root with every capability, as nothing in the container may. */
function readProcPrivileged(container, pid, file) {
  return run('docker', ['exec', '--privileged', '--user', '0', container, 'cat', `/proc/${pid}/${file}`]).stdout ?? '';
}

/** Waits until Docker calls the container healthy; answers the last status it said after `seconds`. */
async function untilHealthy(container, seconds) {
  const until = Date.now() + seconds * 1000;
  let status = 'unknown';
  while (Date.now() < until) {
    status = run('docker', ['inspect', '-f', '{{if .State.Health}}{{.State.Health.Status}}{{else}}without a health check{{end}}', container]).stdout.trim();
    if (status === 'healthy' || status === 'without a health check') return status;
    await new Promise((r) => setTimeout(r, 1000));
  }
  return status;
}

/**
 * Check 17: the secret the service shares with the application. Every route but the health check
 * refuses a caller without it or with a wrong one, before anything is done; the health check
 * answers an empty 200, and is what Docker reads. A compile never sees it: while one runs, none of
 * its processes — the launcher and everything under it, found by ancestry — carries it in its
 * environment or command line, no file it can read holds it (the table's read-only roots,
 * /dev/null and its own run, searched from outside with a file that does hold it beside them, as
 * the control). The service's own environment holds it — read as root with every capability, the
 * control — and no program of its account can read it, whether the launcher confines it or not:
 * the service keeps its process files from the rest of its account, so a compile on a kernel
 * without Landlock cannot take the secret from it. The container's process 1, Docker's init,
 * holds it in its environment too; a program the launcher confines cannot read it, which the same
 * program with --confine none can (the control, and the proof that the probe would find the
 * secret where it can be read). With `inject` the secret is put into the compile's project, and
 * the check must fail.
 */
async function checkSecret(base, container, inject) {
  const problems = [];
  const said = [];
  const other = runName();
  const routes = [
    ['GET', '/version'],
    ['POST', `/compile?config=spike.thconfig&sourceDateEpoch=${EPOCH}`],
    ['POST', `/compile-path?run=${other}&config=spike.thconfig&sourceDateEpoch=${EPOCH}`],
    ['POST', `/compile-path/end?run=${other}`],
    ['POST', `/COMPILE-PATH/END?run=${other}`],
    ['GET', '/no-such-route'],
  ];
  let refused = 0;
  for (const [method, route] of routes) {
    for (const [what, headers] of [['no secret', {}], ['a wrong one', { [SECRET_HEADER]: `${SECRET}0` }], ['a shorter one', { [SECRET_HEADER]: SECRET.slice(0, -1) }]]) {
      const answer = await fetch(`${base}${route}`, { method, headers }).catch(() => null);
      if (answer) await answer.arrayBuffer();
      if (answer?.status === 401) refused++;
      else problems.push(`${method} ${route.split('?')[0]} with ${what} answered ${answer?.status ?? 'nothing'}, not 401`);
    }
  }
  if (refused === routes.length * 3) said.push(`${routes.length} routes answer 401 without the secret, with a wrong one and with a shorter one`);

  const health = await fetch(`${base}/health`).catch(() => null);
  const healthBody = health ? Buffer.from(await health.arrayBuffer()) : null;
  const healthy = await untilHealthy(container, 90);
  if (health?.status !== 200 || healthBody.length !== 0) problems.push(`/health without the secret answered ${health?.status ?? 'nothing'} with ${healthBody?.length ?? 0} bytes, not an empty 200`);
  else if (healthy !== 'healthy') problems.push(`Docker says the container is ${healthy}, not healthy`);
  else said.push('/health answers an empty 200 without it, and Docker calls the container healthy');

  const dir = `/work/sandbox-check-secret-${process.pid}`;
  const control = `/tmp/sandbox-check-secret-control-${process.pid}`;
  const before = tarRuns(container);
  const flying = compileAbortable(base, endlessTar(inject ? [{ name: 'planted.txt', data: SECRET }] : []), 'endless.thconfig', 300);
  try {
    inContainer(container, `mkdir -p ${q(dir)}`);
    if (!(await untilTexRuns(container, 90))) {
      problems.push('TeX never started');
    } else {
      const runs = newTarRuns(container, before);
      const tree = processTree(container);
      const launchers = tree.filter(isLauncher);
      const compile = descendants(tree, launchers.map((p) => p.pid));
      // The service itself, not Docker's init whose command line names it too.
      const service = tree.find((p) => p.pid !== 1 && /^\S*dotnet\s.*SilexGis\.TherionService\.dll/.test(p.args));

      // Read from outside: a process of the container's account outside any Landlock domain may
      // read a compile's /proc files. The service keeps its own from its account, so they are read
      // as root with every capability; its environment is the control.
      const serviceHolds = service ? readProcPrivileged(container, service.pid, 'environ').includes(SECRET) : false;
      const carrying = compile.filter((p) => ['environ', 'cmdline'].some((f) => readProc(container, p.pid, f).includes(SECRET)));
      if (!service) problems.push('the service\'s own process was not found apart from process 1');
      else if (!serviceHolds) problems.push('control: the service\'s own environment does not hold the secret, so finding it in no compile\'s proves nothing');
      else if (launchers.length !== 1 || compile.length < 3) problems.push(`the compile was not found whole: ${launchers.length} launchers, ${compile.length} processes`);
      else if (carrying.length > 0) problems.push(`${carrying.length} of the compile's ${compile.length} processes carry the secret (${carrying.map((p) => p.comm).join(', ')})`);
      else said.push(`none of the compile's ${compile.length} processes (${[...new Set(compile.map((p) => p.comm))].join(', ')}) carries it in its environment or command line; the service's does (control)`);

      inContainer(container, `printf %s ${q(SECRET)} > ${q(control)}`);
      const places = [...READ_ONLY_ROOTS, '/dev/null', ...runs.map((r) => `/work/tar/${r}`)];
      const searched = inContainer(container, `grep -rlsF -e ${q(SECRET)} ${[...places, control].map(q).join(' ')}; echo "exit $?"`);
      const holding = searched.stdout.split('\n').map((l) => l.trim()).filter((l) => l && !/^exit \d+$/.test(l));
      const readable = holding.filter((f) => f !== control);
      if (runs.length !== 1) problems.push(`${runs.length} new runs, not one`);
      else if (!holding.includes(control)) problems.push(`control: the search did not find the file that holds the secret (${searched.stdout.trim().slice(-200)} ${searched.stderr.trim().slice(0, 200)})`);
      else if (readable.length > 0) problems.push(`files a compile can read hold the secret: ${readable.join(', ')}`);
      else said.push(`no file a compile can read holds it (${places.length} places searched; the control file is found)`);

      // A program the launcher confines, started with the emptied environment the service gives,
      // and the same program with nothing confining it, as a compile runs on a kernel without
      // Landlock: each reads the environment of process 1 and of the service.
      const reads = {};
      for (const confine of ['landlock', 'none']) {
        for (const [whose, pid] of [['init', 1], ['service', service?.pid]]) {
          if (pid === undefined) continue;
          const { report, args } = launcherArgs({ name: `secret-${confine}-${whose}-${process.pid}`, rw: dir, confine });
          const ran = run('docker', ['exec', container, 'env', '-i', LAUNCHER, ...args, '--', '/bin/sh', '-c', `/bin/cat /proc/${pid}/environ 2>/dev/null; echo`]);
          takeReport(container, report);
          reads[`${whose}-${confine}`] = (ran.stdout ?? '').includes(SECRET);
        }
      }
      if (!reads['init-none']) problems.push('control: with --confine none the program could not read process 1\'s environment either, so finding the secret nowhere else proves nothing');
      else if (reads['init-landlock'] || reads['service-landlock']) problems.push(`a program under the launcher read the environment of ${['init', 'service'].filter((w) => reads[`${w}-landlock`]).join(' and ')}`);
      else if (reads['service-none']) problems.push('a program of the service\'s account under no confinement read the service\'s own environment');
      else said.push('a program under the launcher reads neither the service\'s environment nor process 1\'s; with no confinement it still cannot read the service\'s, while process 1\'s it can (control)');
    }
  } finally {
    flying.abort.abort();
    await flying.answer;
    inContainer(container, `rm -rf ${q(dir)} ${q(control)}`);
  }
  return problems.length === 0 ? `PASS 17 shared secret: ${said.join('; ')}` : `FAIL 17 shared secret: ${problems.join('; ')}`;
}

async function waitForService(base, seconds) {
  const until = Date.now() + seconds * 1000;
  while (Date.now() < until) {
    try {
      const response = await call(`${base}/version`);
      if (response.ok) return await response.json();
    } catch {
      // Not up yet.
    }
    await new Promise((r) => setTimeout(r, 1000));
  }
  throw new Error(`the service did not answer /version within ${seconds} s`);
}

async function main() {
  let options;
  try {
    options = parseArgs(process.argv.slice(2));
  } catch (e) {
    console.error(e.message);
    process.exit(2);
  }

  if (process.platform !== 'linux' || run('docker', ['version', '--format', '{{.Server.Version}}']).status !== 0) {
    console.log('SKIP the compiler container check needs Linux and a Docker engine; neither is here.');
    process.exit(0);
  }

  if (options.build) {
    console.log(`building ${options.image} (behind the shared heavy lock)…`);
    const built = heavy('docker', ['build', '-f', join('deploy', 'therion', 'Dockerfile'), '-t', options.image, 'server'], { cwd: repoRoot });
    if (built.status !== 0) {
      console.log(`FAIL build: the image did not build\n${(built.stderr || built.stdout).split('\n').slice(-20).join('\n')}`);
      process.exit(1);
    }
  }

  const port = await freePort();
  mkdirSync(scratchRoot, { recursive: true });
  const override = join(scratchRoot, `override-${process.pid}.yml`);
  writeFileSync(override, composeOverride(options.image, port));
  const project = `silexgis-sandbox-check-${process.pid}`;
  const compose = ['compose', '-p', project, '-f', join(repoRoot, 'deploy', 'docker-compose.therion.yml'), '-f', override];
  const env = { ...process.env, SILEXGIS__SurveyCompiler__Mode: 'service', SILEXGIS__SurveyCompiler__ServiceSecret: SECRET };

  const failures = [];
  try {
    const up = run('docker', [...compose, 'up', '-d', '--no-build', 'therion'], { env });
    if (up.status !== 0) throw new Error(`the service did not start: ${up.stderr.split('\n').slice(-10).join('\n')}`);
    const base = `http://127.0.0.1:${port}`;
    const status = await waitForService(base, 90);
    console.log(
      `service: ${status.version ?? 'no version'}, environment ${status.environment ?? 'not said'}, `
        + `confinement ${status.confinement ?? 'not said'} (Landlock ${status.landlockAbi ?? '?'}), `
        + `launcher ${status.launcher ?? 'not said'}, path mode ${status.pathMode ?? 'not said'}, ${status.slots ?? '?'} compile(s) at once`);
    const container = run('docker', [...compose, 'ps', '-q', 'therion'], { env }).stdout.trim();

    // Check 1.
    let tarHashes = null;
    if (options.only && !options.only.has(1)) {
      // Not asked for.
    } else try {
      const tar = fixtureTar();
      const first = await compile(base, tar, EPOCH);
      const second = await compile(base, tar, EPOCH);
      const later = await compile(base, tar, EPOCH + DAY);
      const pdfs = [...first.hashes.keys()].filter((n) => n.endsWith('.pdf'));
      const same = differences(first.hashes, second.hashes);
      const moved = differences(first.hashes, later.hashes).filter((n) => n.endsWith('.pdf'));
      if (!first.manifest?.succeeded || first.hashes.size === 0) {
        failures.push(1);
        console.log(`FAIL 1 tar mode: the fixture did not compile (exit ${first.manifest?.exitCode})`);
      } else if (same.length > 0) {
        failures.push(1);
        console.log(`FAIL 1 tar mode: compiled twice, ${same.length} of ${first.hashes.size} outputs differ (${same.join(', ')})`);
      } else if (pdfs.length === 0 || moved.length === 0) {
        failures.push(1);
        console.log(`FAIL 1 tar mode: the control did not bite — with the time a day later ${moved.length} of ${pdfs.length} PDFs differ`);
      } else {
        tarHashes = first.hashes;
        console.log(`PASS 1 tar mode: compiled twice, all ${first.hashes.size} outputs identical; a day later ${moved.length} of ${pdfs.length} PDFs differ (control)`);
      }
    } catch (e) {
      failures.push(1);
      console.log(`FAIL 1 tar mode: ${e.message}`);
    }

    // Checks 2 to 18; 16 restarts the service, so it comes last.
    for (const [number, check] of [
      [2, () => checkConfinement(base, status, container)],
      [3, () => checkHardening(container)],
      [4, () => checkPathMode(base, status, container, compose, env, options.image, tarHashes)],
      [5, () => checkSizeWatch(base, container, options.image)],
      [6, () => checkLauncherEnds(base, container)],
      [7, () => checkSignals(container)],
      [8, () => checkLeftovers(base, container)],
      [9, () => checkTwoAtOnce(base, status, container, tarHashes)],
      [10, () => checkImage(container, options.image)],
      [11, () => checkForkTrees(base, container)],
      [12, () => checkModeChanges(container)],
      [13, () => checkIpc(container, options.image)],
      [14, () => checkTcp(container)],
      [15, () => checkLimits(container)],
      [17, () => checkSecret(base, container, options.injectSecret)],
      [18, () => checkOwnExports(base)],
      [16, () => checkFailClosed(base, container, compose, env)],
    ]) {
      if (options.only && !options.only.has(number)) continue;
      try {
        const line = await check();
        if (line.startsWith('FAIL')) failures.push(number);
        console.log(line);
      } catch (e) {
        failures.push(number);
        console.log(`FAIL ${number}: ${e.message}`);
      }
    }
  } catch (e) {
    failures.push('start');
    console.log(`FAIL start: ${e.message}`);
  } finally {
    if (!options.keep) {
      run('docker', [...compose, 'down', '-v', '--remove-orphans'], { env });
    } else {
      console.log(`left running: docker ${compose.join(' ')} down -v`);
    }
  }

  process.exit(failures.length === 0 ? 0 : 1);
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  if (!existsSync(fixtureDir)) {
    console.error(`the invented fixture is not at ${fixtureDir}`);
    process.exit(2);
  }
  await main();
}
