// SPDX-License-Identifier: AGPL-3.0-or-later

// The pure parts of the compiler container check: the tar it sends and reads, the comparison, and
// the compose override, which must publish the service on the loopback address only; the setpriv
// rules of check 2, which are the table's and nothing wider; and check 3's reading of the container.
//
// Run from the repository root with `node --test "scripts/**/*.test.mjs"`.

import { strict as assert } from 'node:assert';
import { readFileSync } from 'node:fs';
import { describe, it } from 'node:test';
import {
  compilerNames,
  composeOverride,
  descendants,
  differences,
  elfIsStatic,
  endedLines,
  endlessConfig,
  hardeningProblems,
  LAST_CHECK,
  LAUNCHER,
  launcherArgs,
  notOrdinary,
  outputHashes,
  ownExportsTar,
  ownExportsVerdict,
  parseArgs,
  parseHashes,
  parseLauncherReport,
  READ_ONLY_ROOTS,
  readTar,
  runName,
  SECRET_HEADER,
  setprivRules,
  writeTar,
} from './therion-sandbox-check.mjs';

describe('the compiler container check', () => {
  it('writes a tar it reads back, folders as folders and files byte for byte', () => {
    const tar = writeTar([
      { name: 'out', directory: true },
      { name: 'spike.thconfig', data: 'source spike.th\n' },
      { name: 'empty.th', data: '' },
      { name: 'a/b.th2', data: Buffer.alloc(1300, 7) },
    ]);
    assert.equal(tar.length % 512, 0);
    const files = readTar(tar);
    assert.deepEqual([...files.keys()], ['spike.thconfig', 'empty.th', 'a/b.th2']);
    assert.equal(files.get('spike.thconfig').toString('utf8'), 'source spike.th\n');
    assert.equal(files.get('a/b.th2').length, 1300);
  });

  it('reads a long name given in a pax header, as the service writes one', () => {
    const long = `${'d/'.repeat(60)}plan.pdf`;
    const text = ` path=${long}\n`;
    let length = text.length;
    while (`${length}${text}`.length !== length) length = `${length}${text}`.length;
    const pax = writeTar([{ name: 'PaxHeader', data: `${length}${text}` }]);
    pax[156] = 'x'.charCodeAt(0);
    const body = writeTar([{ name: 'short', data: 'pdf' }]);
    const files = readTar(Buffer.concat([pax.subarray(0, pax.length - 1024), body]));
    assert.deepEqual([...files.keys()], [long]);
    assert.equal(files.get(long).toString('utf8'), 'pdf');
  });

  it('compares the outputs only, and names every one that differs or is missing', () => {
    const a = outputHashes(new Map([['result.json', Buffer.from('{}')], ['therion.log', Buffer.from('a')], ['x.pdf', Buffer.from('1')], ['y.svg', Buffer.from('2')]]));
    const b = outputHashes(new Map([['result.json', Buffer.from('{"x":1}')], ['therion.log', Buffer.from('b')], ['x.pdf', Buffer.from('1')], ['y.svg', Buffer.from('3')], ['z.lox', Buffer.from('4')]]));
    assert.deepEqual([...a.keys()].sort(), ['x.pdf', 'y.svg']);
    assert.deepEqual(differences(a, b), ['y.svg', 'z.lox']);
    assert.deepEqual(differences(a, a), []);
  });

  it('publishes the service on the loopback address only, never on every address', () => {
    const text = composeOverride('silexgis-therion-sandbox-check:local', 41234);
    assert.match(text, /- "127\.0\.0\.1:41234:3100"/);
    assert.doesNotMatch(text, /0\.0\.0\.0/);
    const ports = text.split('\n').filter((l) => /^\s+- "?[\d.:]+"?$/.test(l));
    assert.ok(ports.every((l) => l.includes('127.0.0.1:')), ports.join('\n'));
    assert.match(text, /image: silexgis-therion-sandbox-check:local/);
  });

  it('takes its options and refuses others', () => {
    assert.deepEqual(parseArgs([]), { build: true, keep: false, image: 'silexgis-therion-sandbox-check:local', only: null, injectSecret: false });
    assert.deepEqual(
      parseArgs(['--no-build', '--keep', '--image', 'x:y']), { build: false, keep: true, image: 'x:y', only: null, injectSecret: false });
    assert.equal(parseArgs(['--inject-secret']).injectSecret, true);
    assert.deepEqual([...parseArgs(['--only', '7,1']).only], [7, 1]);
    assert.deepEqual([...parseArgs(['--only', '18']).only], [18]);
    assert.equal(LAST_CHECK, 18);
    assert.throws(() => parseArgs(['--only', '19']));
    assert.throws(() => parseArgs(['--only', '0']));
    assert.throws(() => parseArgs(['--only', 'a']));
    assert.throws(() => parseArgs(['--only']));
    assert.throws(() => parseArgs(['--publish-everywhere']));
  });
  it('builds the setpriv rules from the table: the system read-only, /dev/null, the project, and no /proc or /tmp', () => {
    const files = new Set(['/etc/therion.ini', '/etc/ld.so.cache']);
    const rules = setprivRules('/work/x/project', READ_ONLY_ROOTS, files);
    assert.deepEqual(rules.slice(0, 2), ['--landlock-access', 'fs']);
    const paths = rules.filter((r) => r.startsWith('path-beneath:')).map((r) => r.split(':').slice(2).join(':'));
    assert.deepEqual(paths, [...READ_ONLY_ROOTS, '/dev/null', '/work/x/project']);
    assert.ok(!paths.includes('/etc'), 'never the whole of /etc');
    assert.ok(!rules.some((r) => /:\/(proc|tmp)\b/.test(r)));
    const writable = rules.filter((r) => r.includes('write-file')).map((r) => r.split(':').slice(2).join(':'));
    assert.deepEqual(writable, ['/dev/null', '/work/x/project']);
    assert.ok(!rules.some((r) => /make-(char|block)/.test(r)));
    const rights = (path) => rules.find((r) => r.endsWith(`:${path}`)).split(':')[1].split(',');
    assert.deepEqual(rights('/etc/therion.ini'), ['execute', 'read-file'], 'a file is given a file\'s rights only');
    assert.ok(rights('/etc/texmf').includes('read-dir'));
    assert.ok(!rights('/work/x/project').includes('execute'), 'nothing written into the project is run');
  });

  it('names every compiler, assembler and linker in a listing, and not the loader', () => {
    const listing = ['bash', 'perl', 'ld.so', 'ldd', 'gcc-14', 'x86_64-linux-gnu-ld.bfd', 'cpp', 'as', 'ccache-like', '/usr/lib/gcc/x86_64-linux-gnu/14/cc1', 'clang++-18', 'tcc'].join('\n');
    assert.deepEqual(compilerNames(listing), ['/usr/lib/gcc/x86_64-linux-gnu/14/cc1', 'as', 'clang++-18', 'cpp', 'gcc-14', 'tcc', 'x86_64-linux-gnu-ld.bfd']);
    assert.deepEqual(compilerNames('bash\nperl\nld.so\nkpsewhich\nmpost\n'), []);
  });

  it('finds the container hardened only when every part of it is', () => {
    const inspect = { HostConfig: { Privileged: false, CapDrop: ['ALL'], CapAdd: null, SecurityOpt: ['no-new-privileges:true'] } };
    const status = 'Name:\tdocker-init\nNoNewPrivs:\t1\nSeccomp:\t2\nCapEff:\t0000000000000000\n';
    assert.deepEqual(hardeningProblems(inspect, status), []);

    const relaxed = [
      { HostConfig: { ...inspect.HostConfig, SecurityOpt: ['no-new-privileges:true', 'seccomp=unconfined'] } },
      { HostConfig: { ...inspect.HostConfig, SecurityOpt: ['no-new-privileges:true', 'apparmor=unconfined'] } },
      { HostConfig: { ...inspect.HostConfig, SecurityOpt: [] } },
      { HostConfig: { ...inspect.HostConfig, CapDrop: [] } },
      { HostConfig: { ...inspect.HostConfig, CapAdd: ['SYS_ADMIN'] } },
      { HostConfig: { ...inspect.HostConfig, Privileged: true } },
    ];
    for (const one of relaxed) assert.equal(hardeningProblems(one, status).length, 1, JSON.stringify(one));
    assert.equal(hardeningProblems(inspect, status.replace('Seccomp:\t2', 'Seccomp:\t0')).length, 1);
    assert.equal(hardeningProblems(inspect, status.replace('NoNewPrivs:\t1', 'NoNewPrivs:\t0')).length, 1);
    assert.equal(hardeningProblems(inspect, status.replace('CapEff:\t0000000000000000', 'CapEff:\t00000000a80425fb')).length, 1);
  });

  it('reads the hashes of an answer folder by the names check 1 gives', () => {
    const a = 'a'.repeat(64);
    const b = 'b'.repeat(64);
    const hashes = parseHashes(`${a}  ./out/plan.pdf\n${b} *./out/plan-shp/x.shp\nnoise\n`);
    assert.deepEqual([...hashes.entries()], [['out/plan.pdf', a], ['out/plan-shp/x.shp', b]]);
  });

  it('names whatever in an answer is neither an ordinary file nor a folder', () => {
    assert.deepEqual(notOrdinary('d files\nd files/out\nf files/out/plan.pdf\n'), []);
    assert.deepEqual(notOrdinary('f therion.log\nl files/out/plan.pdf\np files/fifo\ns sock\n'), ['files/out/plan.pdf', 'files/fifo', 'sock']);
  });

  it('names a run as the application does, and writes an endless layout only when asked to write', () => {
    assert.match(runName(), /^[0-9a-f]{32}$/);
    assert.notEqual(runName(), runName());
    const writing = endlessConfig(true);
    const looping = endlessConfig(false);
    for (const config of [writing, looping]) {
      assert.match(config, /^source spike\.th$/m);
      assert.match(config, /\\loop/);
      assert.match(config, /\\iftrue\\repeat/);
      assert.match(config, /^export map .* -layout endless /m);
    }
    assert.match(writing, /\\immediate\\openout\\endless=endless\\the\\endlessfile\.txt/);
    assert.match(writing, /\\immediate\\closeout/);
    assert.doesNotMatch(looping, /openout|\\write/);
  });
});

describe('the compile launcher checks', () => {
  it('start the image\'s launcher with every limit, the table\'s roots and one writable place', () => {
    assert.equal(LAUNCHER, '/usr/local/bin/silexgis-compile-launch');
    const { report, stop, args } = launcherArgs({ name: 'x', rw: '/work/a', timeout: 2 });
    assert.equal(report, '/tmp/sandbox-check-x.json');
    assert.equal(stop, '/tmp/sandbox-check-x.stop');
    assert.equal(args[0], 'run');
    const values = (name) => args.flatMap((a, i) => (a === name ? [args[i + 1]] : []));
    assert.deepEqual(values('--rw'), ['/work/a']);
    assert.deepEqual(values('--ro'), READ_ONLY_ROOTS);
    assert.deepEqual(values('--confine'), ['landlock']);
    assert.deepEqual(values('--timeout'), ['2']);
    assert.deepEqual(values('--chdir'), ['/work/a']);
    for (const name of ['--report', '--stop-file', '--as', '--cpu', '--fsize', '--kill-after']) assert.equal(values(name).length, 1, name);
    assert.deepEqual(values('--nofile'), ['1024']);
    assert.deepEqual(values('--max-tasks'), ['128']);
    assert.deepEqual(values('--oom-from-container'), ['no'], 'beside another compile the container\'s OOM count is not this one\'s');
    assert.ok(!args.includes('--'), 'the program and its separator are the caller\'s');
    const free = launcherArgs({ name: 'y', rw: '/work/b', chdir: '/work', confine: 'none' }).args;
    assert.equal(free[free.indexOf('--confine') + 1], 'none');
    assert.equal(free[free.indexOf('--chdir') + 1], '/work');
  });

  it('read a launcher\'s report and nothing else', () => {
    const report = { schema: 'silexgis/step-resources@1', source: 'wait4', killedBy: 'timeout', exitCode: 124 };
    assert.deepEqual(parseLauncherReport(JSON.stringify(report)), report);
    assert.equal(parseLauncherReport(JSON.stringify({ ...report, source: 'runner' })), null);
    assert.equal(parseLauncherReport(JSON.stringify({ ...report, schema: 'other' })), null);
    assert.equal(parseLauncherReport(''), null);
    assert.equal(parseLauncherReport('{'), null);
  });

  it('read what the service logged of each ended compile, in order', () => {
    const log = [
      'info: SilexGis.TherionService.TherionServiceHost.CompileTurns[0]',
      '      A compile was ended by cancelled: exit 143, 1 processes it left were ended, 0 still running, report from wait4',
      'warn: SilexGis.TherionService.TherionServiceHost.CompileTurns[0]',
      '      A compile did not end cleanly (the launcher left no valid report); every process left in this container is ended once no compile runs',
      'info: SilexGis.TherionService.TherionServiceHost.CompileTurns[0]',
      '      A compile was ended by timeout: exit 124, unknown processes it left were ended, unknown still running, report from runner',
    ].join('\n');
    assert.deepEqual(endedLines(log), [
      { killedBy: 'cancelled', exitCode: 143, ended: '1', remaining: '0', source: 'wait4' },
      { killedBy: 'timeout', exitCode: 124, ended: 'unknown', remaining: 'unknown', source: 'runner' },
    ]);
    assert.deepEqual(endedLines('nothing here'), []);
  });

  it('tell a static program from one that names an interpreter', () => {
    const elf = (types, fileType = 2) => {
      const b = Buffer.alloc(64 + 56 * types.length);
      b.writeUInt32BE(0x7f454c46, 0);
      b[4] = 2;
      b[5] = 1;
      b.writeUInt16LE(fileType, 16);
      b.writeBigUInt64LE(64n, 32);
      b.writeUInt16LE(56, 54);
      b.writeUInt16LE(types.length, 56);
      types.forEach((type, i) => b.writeUInt32LE(type, 64 + 56 * i));
      return b;
    };
    assert.equal(elfIsStatic(elf([6, 1, 1, 4])), true);
    assert.equal(elfIsStatic(elf([6, 3, 1, 2])), false);
    assert.equal(elfIsStatic(elf([1], 1)), false, 'an object file is no program');
    assert.equal(elfIsStatic(Buffer.from('#!/bin/sh\n'.padEnd(80))), null);
    const truncated = elf([1, 1]).subarray(0, 100);
    assert.equal(elfIsStatic(truncated), null);
  });

  it('finds a compile’s processes by ancestry, and nothing beside them', () => {
    const tree = [
      { pid: 1, ppid: 0, comm: 'docker-init' },
      { pid: 7, ppid: 1, comm: 'dotnet' },
      { pid: 40, ppid: 7, comm: 'silexgis-compil' },
      { pid: 41, ppid: 40, comm: 'therion' },
      { pid: 42, ppid: 41, comm: 'mpost' },
      { pid: 43, ppid: 1, comm: 'sleep' },
      { pid: 50, ppid: 7, comm: 'silexgis-compil' },
    ];
    assert.deepEqual(descendants(tree, [40]).map((p) => p.pid), [40, 41, 42]);
    assert.deepEqual(descendants(tree, []).map((p) => p.pid), []);
  });

  it('lays the own-exports project out as a build does and reads where its files were written', () => {
    const files = readTar(ownExportsTar([['spike.th', 'survey invented\nendsurvey\n'], ['spike.thconfig', 'source spike.th\n']]));
    assert.deepEqual([...files.keys()].sort(), ['cave/silexgis-source.thconfig', 'cave/spike.th', 'silexgis-build.thconfig']);
    assert.match(files.get('silexgis-build.thconfig').toString(), /^input "cave\/silexgis-source\.thconfig"$/m);
    assert.match(files.get('cave/silexgis-source.thconfig').toString(), /-o outline\.kml$/m);

    const answer = ['cave/outline.kml', 'cave/sub/own.lox', 'silexgis-out/build.3d'];
    const log = answer.map((n) => `writing ${n} ... done`).join('\n');
    assert.deepEqual(ownExportsVerdict(answer, log), []);
    assert.equal(ownExportsVerdict(['outline.kml', 'cave/sub/own.lox', 'silexgis-out/build.3d'], log).length, 2);
    assert.equal(ownExportsVerdict(answer, 'writing cave/outline.kml ... done').length, 2);
  });

  it('sends the secret in the header the service reads it from', () => {
    const protocol = readFileSync(new URL('../server/src/SilexGis.Infrastructure/Surveys/ServiceSurveyCompiler.cs', import.meta.url), 'utf8');
    assert.match(protocol, new RegExp(`SecretHeader = "${SECRET_HEADER}";`));
  });
});
