// SPDX-License-Identifier: AGPL-3.0-or-later
//
// Tests for the native-install scripts: everything about them that can be wrong without a
// database, a .NET SDK or a web server to show it — where an installation lives and how a re-run
// decides what to keep, how the configuration file and the connection string are read and written,
// how the shipped nginx site and systemd unit are adapted, which restore errors are let through,
// and how each installation check judges an answer.
//
// Importing the scripts does not run them: each acts only as the entry point. Runs on Linux and
// Windows alike — the paths an installation would have on the other platform are tested by
// naming that platform, not by being on it. The whole install, update, backup and restore is
// proved end to end by the native-install workflow, on a real machine.
//
// Run with the rest: `node --test "deploy/**/*.test.mjs"`.

import assert from 'node:assert/strict';
import { once } from 'node:events';
import fs from 'node:fs';
import { createServer } from 'node:http';
import { spawnSync } from 'node:child_process';
import { gzipSync } from 'node:zlib';
import os from 'node:os';
import path from 'node:path';
import { after, before, describe, it, mock } from 'node:test';
import { fileURLToPath } from 'node:url';

import { answers, judgeApiProxy, judgeDiscovery, judgeHealth, judgeScriptType, judgeWebApp, moduleScripts } from './check.mjs';
import { resolveDatabase } from './install.mjs';
import { feedDump, runRestore } from './restore.mjs';
import { runBackup } from './backup.mjs';
import {
  Failure,
  acquireLock,
  fail,
  apiEnvironment,
  backupKeepFor,
  backupStamp,
  backupsToPrune,
  buildConnectionString,
  databaseProblems,
  defaultLayout,
  dotnetHas,
  formatEnvValue,
  generateSecret,
  httpGet,
  installConfigFile,
  isHealthy,
  mergeEnvFile,
  migrationIdsFromSource,
  missingMigrations,
  needsBuild,
  parseConnectionString,
  parseEnvFile,
  parsePostgresUrl,
  parseVersion,
  pgVersionFromNum,
  renderBackupUnits,
  renderNginx,
  renderUnit,
  requiredDotnetMajor,
  requiredNodeMajor,
  resolveLayout,
  sqlIdent,
  sqlLiteral,
  substituteLiterals,
  unexpectedRestoreErrors,
  versionAtLeast,
} from './lib.mjs';

const nativeDir = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.join(nativeDir, '..', '..');
const read = (...parts) => fs.readFileSync(path.join(repoRoot, ...parts), 'utf8');

const linuxRoot = { platform: 'linux', systemd: true, nginx: true, root: true };

/** Strips the commentary, so a check cannot pass by a comment mentioning the right thing. */
const directives = (text) =>
  text
    .split('\n')
    .filter((line) => !line.trimStart().startsWith('#'))
    .join('\n');

const scratch = () => fs.mkdtempSync(path.join(os.tmpdir(), 'silexgis-native-'));

describe('where an installation lives', () => {
  it('follows the filesystem hierarchy on Linux and Program Files / ProgramData on Windows', () => {
    assert.deepEqual(defaultLayout('linux', {}), {
      appDir: '/opt/silexgis',
      dataDir: '/var/lib/silexgis',
      configDir: '/etc/silexgis',
      logDir: '/var/log/silexgis',
      backupDir: '/var/backups/silexgis',
    });
    const win = defaultLayout('win32', { ProgramFiles: 'D:\\Programs', ProgramData: 'D:\\Data' });
    assert.equal(win.appDir, 'D:\\Programs\\SilexGIS');
    assert.equal(win.dataDir, 'D:\\Data\\SilexGIS\\data');
    assert.equal(win.configDir, 'D:\\Data\\SilexGIS\\config');
  });

  it('takes the command line over the environment over the earlier install over the default', () => {
    const recorded = { appDir: '/srv/recorded', dataDir: '/srv/recorded-data', publicUrl: 'https://old.example.org' };
    const layout = resolveLayout(
      { 'app-dir': '/srv/option' },
      { SILEXGIS_APP_DIR: '/srv/env', SILEXGIS_DATA_DIR: '/srv/env-data' },
      recorded,
      linuxRoot,
    );
    assert.equal(layout.appDir, '/srv/option');
    assert.equal(layout.dataDir, '/srv/env-data');
    assert.equal(layout.publicUrl, 'https://old.example.org');
    assert.equal(layout.logDir, '/var/log/silexgis');
    // Only what was asked for on this run may change what an earlier run wrote.
    assert.deepEqual([...layout.explicit].sort(), ['appDir', 'dataDir']);
  });

  it('derives every path from the three roots, and the server name from the public address', () => {
    const layout = resolveLayout({ 'public-url': 'https://caves.example.org/' }, {}, undefined, linuxRoot);
    assert.equal(layout.apiDir, '/opt/silexgis/api');
    assert.equal(layout.webRoot, '/opt/silexgis/web');
    assert.equal(layout.filesDir, '/var/lib/silexgis/files');
    assert.equal(layout.keysDir, '/var/lib/silexgis/keys');
    assert.equal(layout.envFile, '/etc/silexgis/silexgis.env');
    assert.equal(layout.serverName, 'caves.example.org');
    assert.equal(layout.apiUrl, 'http://127.0.0.1:5080');
    assert.equal(layout.httpPort, 80);
  });

  it('runs under systemd as root on a systemd host, and as a plain process anywhere else', () => {
    assert.equal(resolveLayout({}, {}, undefined, linuxRoot).service, 'systemd');
    assert.equal(resolveLayout({}, {}, undefined, { ...linuxRoot, systemd: false }).service, 'process');
    assert.equal(resolveLayout({}, {}, undefined, { ...linuxRoot, root: false }).service, 'process');
    assert.equal(resolveLayout({}, {}, undefined, { platform: 'win32', systemd: false, nginx: false, root: false }).service, 'process');
    assert.equal(resolveLayout({}, {}, undefined, { ...linuxRoot, nginx: false }).webServer, 'none');
    assert.equal(resolveLayout({}, {}, undefined, linuxRoot).serviceUser, 'silexgis');
  });

  it('refuses a choice it does not offer and a port that is not one', () => {
    assert.throws(() => resolveLayout({ service: 'upstart' }, {}, undefined, linuxRoot), Failure);
    assert.throws(() => resolveLayout({ 'web-server': 'apache' }, {}, undefined, linuxRoot), Failure);
    assert.throws(() => resolveLayout({ 'http-port': '80a' }, {}, undefined, linuxRoot), Failure);
    assert.throws(() => resolveLayout({ 'api-port': '70000' }, {}, undefined, linuxRoot), Failure);
  });
});

describe('the configuration file', () => {
  it('reads plain, double-quoted and single-quoted values, and skips comments', () => {
    const { values } = parseEnvFile(
      '# comment\n\nA=plain\nB="with space and \\"quote\\" and \\\\"\nC=\'literal $x\'\r\nD=x=y;z\n',
    );
    assert.deepEqual(values, { A: 'plain', B: 'with space and "quote" and \\', C: 'literal $x', D: 'x=y;z' });
  });

  it('writes back what it reads', () => {
    for (const value of ['plain', 'Host=db;Port=5432;Password=x', 'two words', 'a"b\\c', '#hash', '']) {
      const text = `K=${formatEnvValue(value)}\n`;
      assert.equal(parseEnvFile(text).values.K, value, `round trip of ${JSON.stringify(value)}`);
    }
    assert.throws(() => formatEnvValue('a\nb'), Failure);
  });

  it('keeps what is there unless asked, appends what is missing, and touches no other line', () => {
    const before = '# mine\nSILEXGIS__PublicUrl=https://kept.example.org\nSILEXGIS__Mail__Host=smtp.example.org\n';
    const after = mergeEnvFile(before, {
      SILEXGIS__PublicUrl: { value: 'https://new.example.org', force: false },
      SILEXGIS__Files__Root: { value: '/var/lib/silexgis/files', force: false, comment: 'Data.' },
    });
    assert.equal(
      after,
      '# mine\nSILEXGIS__PublicUrl=https://kept.example.org\nSILEXGIS__Mail__Host=smtp.example.org\n\n# Data.\nSILEXGIS__Files__Root=/var/lib/silexgis/files\n',
    );
    const forced = mergeEnvFile(after, { SILEXGIS__PublicUrl: { value: 'https://new.example.org', force: true } });
    assert.match(forced, /^SILEXGIS__PublicUrl=https:\/\/new\.example\.org$/m);
    assert.equal(forced.match(/SILEXGIS__PublicUrl=/g).length, 1);
    // Converged: a second identical run changes nothing.
    assert.equal(mergeEnvFile(forced, { SILEXGIS__PublicUrl: { value: 'https://new.example.org', force: true } }), forced);
  });

  it('updates the line of a repeated key that is in force — the last — and says the key repeats', () => {
    const before = 'SILEXGIS__PublicUrl=https://first.example.org\n# later, by hand\nSILEXGIS__PublicUrl=https://last.example.org\n';
    const repeated = [];
    const after = mergeEnvFile(
      before,
      { SILEXGIS__PublicUrl: { value: 'https://new.example.org', force: true } },
      { onDuplicate: (key) => repeated.push(key) },
    );
    assert.equal(after, 'SILEXGIS__PublicUrl=https://first.example.org\n# later, by hand\nSILEXGIS__PublicUrl=https://new.example.org\n');
    assert.equal(parseEnvFile(after).values.SILEXGIS__PublicUrl, 'https://new.example.org', 'the update is the value in force');
    assert.deepEqual(repeated, ['SILEXGIS__PublicUrl']);
  });

  it('generates passwords that need no quoting anywhere they are written', () => {
    const secret = generateSecret(32);
    assert.equal(secret.length, 32);
    assert.match(secret, /^[A-Za-z0-9]+$/);
    assert.notEqual(generateSecret(32), secret);
    assert.equal(formatEnvValue(secret), secret);
  });

  it('gives the API its own settings from the file and none of the caller\'s', () => {
    const env = apiEnvironment(
      { PATH: '/usr/bin', SILEXGIS__Db__ConnectionString: 'leaked', SILEXGIS_DB_PASSWORD: 'leaked', ASPNETCORE_URLS: 'http://0.0.0.0:1' },
      { SILEXGIS__PublicUrl: 'https://caves.example.org' },
      { apiUrl: 'http://127.0.0.1:5080', dataDir: '/var/lib/silexgis' },
    );
    assert.equal(env.PATH, '/usr/bin');
    assert.equal(env.SILEXGIS__Db__ConnectionString, undefined);
    assert.equal(env.SILEXGIS_DB_PASSWORD, undefined);
    assert.equal(env.ASPNETCORE_URLS, 'http://127.0.0.1:5080');
    assert.equal(env.SILEXGIS__PublicUrl, 'https://caves.example.org');
  });
});

describe('the database connection', () => {
  it('reads an Npgsql connection string, quoted values and unknown keys included', () => {
    const conn = parseConnectionString("Host=db.local;Port=5433;Database=gis;Username=app;Password='a;b''c';SSL Mode=Require");
    assert.equal(conn.host, 'db.local');
    assert.equal(conn.port, 5433);
    assert.equal(conn.database, 'gis');
    assert.equal(conn.username, 'app');
    assert.equal(conn.password, "a;b'c");
    assert.deepEqual(conn.extra, [['SSL Mode', 'Require']]);
  });

  it('accepts the other key spellings Npgsql does', () => {
    const conn = parseConnectionString('Server=h;User ID=u;PWD=p;DB=d');
    assert.deepEqual([conn.host, conn.username, conn.password, conn.database], ['h', 'u', 'p', 'd']);
  });

  it('writes a string that reads back the same, whatever the password holds', () => {
    for (const password of ['plain', "a;b'c", 'with space', 'x=y', '"dq"']) {
      const conn = { host: 'localhost', port: 5432, database: 'silexgis', username: 'silexgis', password, extra: [['Timeout', '30']] };
      const back = parseConnectionString(buildConnectionString(conn));
      assert.equal(back.password, password);
      assert.deepEqual(back.extra, [['Timeout', '30']]);
    }
  });

  it('reads an administrative URL, percent-encoded password and socket host included', () => {
    const conn = parsePostgresUrl('postgres://postgres:p%40ss%3Aword@db.example.org:6543/template1');
    assert.deepEqual(conn, { host: 'db.example.org', port: 6543, database: 'template1', username: 'postgres', password: 'p@ss:word' });
    assert.equal(parsePostgresUrl('postgresql://postgres@localhost/postgres?host=/var/run/postgresql').host, '/var/run/postgresql');
    assert.throws(() => parsePostgresUrl('mysql://root@x/db'), Failure);
  });

  it('quotes literals and identifiers so nothing in them is read as SQL', () => {
    assert.equal(sqlLiteral("it's"), "'it''s'");
    assert.equal(sqlIdent('we"ird'), '"we""ird"');
  });

  it('takes the database settings from the options, then the existing file, then the defaults', () => {
    const existing = parseConnectionString('Host=old;Port=5432;Database=gis;Username=app;Password=kept');
    const { db, explicit } = resolveDatabase({}, {}, existing);
    assert.equal(explicit, false);
    assert.deepEqual([db.host, db.database, db.username, db.password], ['old', 'gis', 'app', 'kept']);
    const fresh = resolveDatabase({ 'db-name': 'other' }, { SILEXGIS_DB_PASSWORD: 'fromenv' }, undefined);
    assert.equal(fresh.explicit, true);
    assert.deepEqual([fresh.db.host, fresh.db.database, fresh.db.username, fresh.db.password], ['localhost', 'other', 'silexgis', 'fromenv']);
  });
});

describe('restoring a backup', () => {
  it('lets through only the three schemas the PostGIS image makes itself', () => {
    const stderr = [
      'psql:<stdin>:40: ERROR:  schema "tiger" already exists',
      'psql:<stdin>:41: ERROR:  schema "tiger_data" already exists',
      'psql:<stdin>:42: ERROR:  schema "topology" already exists',
      'NOTICE:  drop cascades to 3 other objects',
    ].join('\n');
    assert.deepEqual(unexpectedRestoreErrors(stderr), []);
    const bad = `${stderr}\npsql:<stdin>:90: ERROR:  relation "caves" already exists\npsql:<stdin>:91: ERROR:  schema "public" already exists`;
    assert.equal(unexpectedRestoreErrors(bad).length, 2);
    assert.equal(unexpectedRestoreErrors('psql:<stdin>:1: ERROR:  unrecognized configuration parameter "transaction_timeout"').length, 1);
  });

  it('allows exactly what the Docker path\'s restore allows, so a backup fails the same way on both', () => {
    const restoreSh = read('deploy', 'scripts', 'restore.sh');
    const pattern = /grep -Ev '([^']+)'/.exec(restoreSh)?.[1];
    assert.ok(pattern, 'restore.sh still names the errors it lets through');
    assert.equal(pattern, 'ERROR: +schema "(tiger|tiger_data|topology)" already exists');
    const lib = fs.readFileSync(path.join(nativeDir, 'lib.mjs'), 'utf8');
    assert.ok(lib.includes(`/${pattern}/`), 'lib.mjs lets through the same pattern');
  });

  it('names backups the way the Docker path does and prunes only those', () => {
    assert.equal(backupStamp(new Date('2026-10-17T19:40:05.123Z')), '20261017T194005Z');
    const names = ['20261010T031500Z', '20261011T031500Z', '20261012T031500Z', 'before-upgrade', '20261009T031500Z'];
    assert.deepEqual(backupsToPrune(names, 2), ['20261010T031500Z', '20261009T031500Z']);
    assert.deepEqual(backupsToPrune(names, 0), []);
  });
});

// The restore drops the schema and empties the uploads directory before it unpacks anything, so a
// backup that does not read back whole has to be refused before either happens. These runs use a
// stand-in psql that records every call, and a real tar on archives built for the test.
describe('restoring a backup that is not whole', { skip: process.platform === 'win32' && 'the stand-in psql is a shell script' }, () => {
  const COMPLETE = '-- PostgreSQL database dump complete';
  const dumpText = (lines, last) => `${Array.from({ length: lines }, (_, i) => `-- line ${i} of an invented dump`).join('\n')}\n${last}\n\n`;

  function sandbox() {
    const root = scratch();
    const bin = path.join(root, 'bin');
    const backup = path.join(root, 'backup');
    const filesDir = path.join(root, 'data', 'files');
    const terrainDir = path.join(root, 'data', 'terrain');
    for (const dir of [bin, backup, filesDir, terrainDir]) fs.mkdirSync(dir, { recursive: true });
    const log = path.join(root, 'psql.log');
    fs.writeFileSync(path.join(bin, 'psql'), `#!/bin/sh\necho "psql $*" >> '${log}'\ncat >> '${log}'\nexit 0\n`, { mode: 0o755 });
    fs.writeFileSync(path.join(filesDir, 'upload-already-there.txt'), 'kept\n');
    const content = path.join(root, 'content');
    fs.mkdirSync(content);
    for (let i = 0; i < 50; i++) fs.writeFileSync(path.join(content, `invented-${i}.bin`), generateSecret(4000));
    const tarball = (name) => {
      const out = path.join(backup, name);
      const r = spawnSync('tar', ['-czf', out, '-C', content, '.']);
      assert.equal(r.status, 0, String(r.stderr));
      return out;
    };
    const installation = {
      layout: { pgBin: bin, service: 'none', filesDir, terrainDir, serviceUser: 'silexgis' },
      db: { host: 'db.example.invalid', port: 5432, database: 'silexgis', username: 'silexgis', password: 'invented' },
    };
    return { root, backup, filesDir, log, tarball, installation };
  }

  const cutShort = (file) => {
    const bytes = fs.readFileSync(file);
    fs.writeFileSync(file, bytes.subarray(0, Math.floor(bytes.length / 2)));
  };
  const psqlCalls = (box) => (fs.existsSync(box.log) ? fs.readFileSync(box.log, 'utf8') : '');
  const untouched = (box) => {
    assert.equal(psqlCalls(box), '', 'psql was never started, so no schema was dropped');
    assert.deepEqual(fs.readdirSync(box.filesDir), ['upload-already-there.txt'], 'the uploads directory was not emptied');
  };
  const refuses = (box, pattern) =>
    assert.rejects(runRestore(box.installation, box.backup, { start: false }), (error) => {
      assert.ok(error instanceof Failure, error.stack);
      assert.match(error.message, pattern);
      assert.match(error.message, /nothing was changed/);
      return true;
    });

  it('restores a whole backup (the stand-ins do what the refusals below rely on)', async () => {
    const box = sandbox();
    try {
      fs.writeFileSync(path.join(box.backup, 'db.sql.gz'), gzipSync(dumpText(20, COMPLETE)));
      box.tarball('files.tar.gz');
      await runRestore(box.installation, box.backup, { start: false });
      assert.match(psqlCalls(box), /DROP SCHEMA public CASCADE/);
      assert.match(psqlCalls(box), /-- PostgreSQL database dump complete/);
      assert.equal(fs.readdirSync(box.filesDir).length, 50, 'the archive replaced the uploads');
    } finally {
      fs.rmSync(box.root, { recursive: true, force: true });
    }
  });

  it('refuses a db.sql.gz cut short in transfer', async () => {
    const box = sandbox();
    try {
      const db = path.join(box.backup, 'db.sql.gz');
      fs.writeFileSync(db, gzipSync(dumpText(20_000, COMPLETE)));
      cutShort(db);
      box.tarball('files.tar.gz');
      await refuses(box, /db\.sql\.gz/);
      untouched(box);
    } finally {
      fs.rmSync(box.root, { recursive: true, force: true });
    }
  });

  it('refuses a dump that decompresses but stopped before pg_dump finished', async () => {
    const box = sandbox();
    try {
      fs.writeFileSync(path.join(box.backup, 'db.sql.gz'), gzipSync(dumpText(20, '-- a dump that ended early')));
      box.tarball('files.tar.gz');
      await refuses(box, /completion line/);
      untouched(box);
    } finally {
      fs.rmSync(box.root, { recursive: true, force: true });
    }
  });

  it('refuses a files.tar.gz that does not read back', async () => {
    const box = sandbox();
    try {
      fs.writeFileSync(path.join(box.backup, 'db.sql.gz'), gzipSync(dumpText(20, COMPLETE)));
      cutShort(box.tarball('files.tar.gz'));
      await refuses(box, /files\.tar\.gz/);
      untouched(box);
    } finally {
      fs.rmSync(box.root, { recursive: true, force: true });
    }
  });

  it('refuses a terrain-uploads.tar.gz that does not read back', async () => {
    const box = sandbox();
    try {
      fs.writeFileSync(path.join(box.backup, 'db.sql.gz'), gzipSync(dumpText(20, COMPLETE)));
      box.tarball('files.tar.gz');
      cutShort(box.tarball('terrain-uploads.tar.gz'));
      await refuses(box, /terrain-uploads\.tar\.gz/);
      untouched(box);
    } finally {
      fs.rmSync(box.root, { recursive: true, force: true });
    }
  });
});

describe('versions', () => {
  it('reads and compares versions', () => {
    assert.deepEqual(parseVersion('psql (PostgreSQL) 17.6 (Ubuntu 17.6-1)'), [17, 6, 0]);
    assert.deepEqual(parseVersion('10.0.402'), [10, 0, 402]);
    assert.equal(versionAtLeast([3, 5, 2], [3, 3, 0]), true);
    assert.equal(versionAtLeast([3, 2, 9], [3, 3, 0]), false);
    assert.deepEqual(pgVersionFromNum('170006'), [17, 6, 0]);
  });

  it('takes the .NET and Node versions from the project files, so they cannot go stale here', () => {
    assert.equal(requiredDotnetMajor(read('server', 'src', 'SilexGis.Api', 'SilexGis.Api.csproj')) >= 10, true);
    assert.equal(requiredNodeMajor(read('client', 'package.json')) >= 24, true);
  });

  it('finds an SDK and the ASP.NET Core runtime in what dotnet lists', () => {
    const sdks = '8.0.404 [/usr/share/dotnet/sdk]\n10.0.402 [/usr/share/dotnet/sdk]\n';
    const runtimes = 'Microsoft.AspNetCore.App 10.0.2 [/x]\nMicrosoft.NETCore.App 10.0.2 [/x]\n';
    assert.equal(dotnetHas(sdks, 10), true);
    assert.equal(dotnetHas(sdks, 11), false);
    assert.equal(dotnetHas(runtimes, 10, 'Microsoft.AspNetCore.App'), true);
    assert.equal(dotnetHas('Microsoft.NETCore.App 10.0.2 [/x]', 10, 'Microsoft.AspNetCore.App'), false);
  });

  it('reports a server, an extension or a right that is missing, each by name', () => {
    const fine = {
      serverVersionNum: '160004',
      extensions: { postgis: { installed: '3.4.2' }, unaccent: { available: '1.1' }, ltree: { installed: '1.2' } },
      canCreate: true,
    };
    assert.deepEqual(databaseProblems(fine), []);
    assert.equal(databaseProblems({ ...fine, serverVersionNum: '140010' }).length, 1);
    assert.equal(databaseProblems({ ...fine, extensions: { ...fine.extensions, postgis: { installed: '3.2.1' } } }).length, 1);
    assert.match(databaseProblems({ ...fine, extensions: { ...fine.extensions, postgis: { available: '3.4.2' } } })[0], /CREATE EXTENSION postgis/);
    assert.match(databaseProblems({ ...fine, extensions: { postgis: fine.extensions.postgis, ltree: fine.extensions.ltree } })[0], /unaccent/);
    assert.match(databaseProblems({ ...fine, canCreate: false })[0], /own the database/);
  });
});

describe('migrations', () => {
  it('reads the identifiers EF Core records, in order', () => {
    const ids = migrationIdsFromSource(repoRoot);
    assert.ok(ids.length > 0);
    for (const id of ids) assert.match(id, /^\d{14}_\w+$/);
    assert.deepEqual([...ids].sort(), ids);
  });

  it('names what a database has not applied', () => {
    assert.deepEqual(missingMigrations(['1_a', '2_b', '3_c'], ['1_a', '3_c', '0_extra']), ['2_b']);
  });

  it('rebuilds only when the tree is not what is installed', () => {
    const state = { commit: 'abc', dirty: false };
    assert.equal(needsBuild(undefined, state, false), true);
    assert.equal(needsBuild({ commit: 'abc' }, state, false), false);
    assert.equal(needsBuild({ commit: 'abc' }, state, true), true);
    assert.equal(needsBuild({ commit: 'abc' }, { ...state, dirty: true }, false), true);
    assert.equal(needsBuild({ commit: 'old' }, state, false), true);
  });
});

describe('the shipped web server and service configuration, adapted', () => {
  const layout = resolveLayout(
    { 'public-url': 'https://gis.club.example', 'app-dir': '/srv/sx', 'data-dir': '/srv/sx-data', 'api-port': '5099', 'http-port': '8080' },
    {},
    undefined,
    linuxRoot,
  );

  it('points the nginx site at this installation and leaves no example value behind', () => {
    const rendered = directives(renderNginx(read('deploy', 'nginx', 'silexgis.conf'), layout));
    assert.match(rendered, /^\s+listen 8080;$/m);
    assert.match(rendered, /^\s+server_name gis\.club\.example;$/m);
    assert.match(rendered, /^\s+root \/srv\/sx\/web;$/m);
    assert.match(rendered, /alias \/srv\/sx-data\/terrain\/published\/;/);
    assert.ok(rendered.includes('proxy_pass http://127.0.0.1:5099;'));
    for (const example of ['caves.example.org', '/var/www/silexgis', '127.0.0.1:5080', '/var/lib/silexgis/terrain/published']) {
      assert.ok(!rendered.includes(example), `${example} is left in the rendered site`);
    }
  });

  it('serves module scripts as JavaScript, as the packaged web server does', () => {
    const block = /location ~ \\\.mjs\$ \{([^}]*)\}/.exec(directives(read('deploy', 'nginx', 'silexgis.conf')));
    assert.ok(block, 'the standalone site has a location for .mjs files');
    assert.match(block[1], /default_type text\/javascript;/);
  });

  it('points the systemd unit at this installation', () => {
    const unit = renderUnit(read('deploy', 'systemd', 'silexgis-api.service'), { ...layout, serviceUser: 'gis' }, '/usr/lib/dotnet/dotnet');
    const lines = directives(unit);
    assert.match(lines, /^User=gis$/m);
    assert.match(lines, /^Group=gis$/m);
    assert.match(lines, /^WorkingDirectory=\/srv\/sx\/api$/m);
    assert.match(lines, /^ExecStart=\/usr\/lib\/dotnet\/dotnet \/srv\/sx\/api\/SilexGis\.Api\.dll$/m);
    assert.match(lines, /^Environment=ASPNETCORE_URLS=http:\/\/127\.0\.0\.1:5099$/m);
    assert.match(lines, /^EnvironmentFile=\/etc\/silexgis\/silexgis\.env$/m);
    assert.match(lines, /^ReadWritePaths=\/srv\/sx-data$/m);
    assert.match(lines, /^Type=simple$/m);
  });

  it('stops rather than install a template whose example value has gone', () => {
    assert.throws(() => substituteLiterals('listen 81;', [['listen 80;', 'listen 8080;']], 'x'), /no longer contains "listen 80;"/);
  });

  it('runs the nightly backup with the node that installed it, against this configuration', () => {
    const { service, timer } = renderBackupUnits({ ...layout, sourceDir: '/opt/src' }, '/usr/bin/node', 14);
    assert.match(service, /^ExecStart=\/usr\/bin\/node \/opt\/src\/deploy\/native\/backup\.mjs --config-dir \/etc\/silexgis --keep 14$/m);
    assert.match(timer, /^OnCalendar=\*-\*-\* 03:20:00$/m);
  });
});

describe('installing a configuration file', () => {
  let dir;
  before(() => {
    dir = scratch();
  });
  after(() => fs.rmSync(dir, { recursive: true, force: true }));

  it('writes it, keeps it while unchanged, replaces its own, and leaves an edited one alone', () => {
    const file = path.join(dir, 'site.conf');
    const first = installConfigFile(file, 'v1\n', undefined);
    assert.equal(first.changed, true);
    assert.equal(installConfigFile(file, 'v1\n', first.hash).changed, false);

    const second = installConfigFile(file, 'v2\n', first.hash);
    assert.equal(second.changed, true);
    assert.equal(fs.readFileSync(file, 'utf8'), 'v2\n');

    fs.writeFileSync(file, 'v2 plus a certificate tool\'s TLS lines\n');
    const third = installConfigFile(file, 'v3\n', second.hash);
    assert.equal(third.kept, true);
    assert.equal(third.hash, second.hash, 'the record keeps naming what the installer wrote');
    assert.equal(fs.readFileSync(file, 'utf8'), 'v2 plus a certificate tool\'s TLS lines\n');
    assert.equal(fs.readFileSync(`${file}.new`, 'utf8'), 'v3\n');
  });

  it('treats a file it has no record of writing as somebody else\'s', () => {
    const file = path.join(dir, 'foreign.conf');
    fs.writeFileSync(file, 'by hand\n');
    assert.equal(installConfigFile(file, 'mine\n', undefined).kept, true);
    assert.equal(fs.readFileSync(file, 'utf8'), 'by hand\n');
  });

  it('lets one installer run at a time, and takes over a lock whose process is gone', () => {
    const lock = path.join(dir, 'install.lock');
    const release = acquireLock(lock);
    assert.throws(() => acquireLock(lock), /another install or update is running/);
    release();
    fs.writeFileSync(lock, '2147483646\n');
    acquireLock(lock)();
    assert.equal(fs.existsSync(lock), false);
  });

  it('counts a lock that holds no pid yet as held, until it is a minute old', () => {
    // What a second process sees while the first is between creating its lock and writing into
    // it: an empty file. Taking that for a dead holder's lock let two updaters run at once.
    const lock = path.join(dir, 'starting.lock');
    fs.writeFileSync(lock, '');
    assert.throws(() => acquireLock(lock), /another install or update is starting/);
    assert.equal(fs.readFileSync(lock, 'utf8'), '', 'the other process\'s lock is left alone');
    const later = () => fs.statSync(lock).mtimeMs + 61_000;
    acquireLock(lock, { now: later })();
    assert.equal(fs.existsSync(lock), false);
    assert.deepEqual(fs.readdirSync(dir).filter((f) => f.startsWith('starting.lock')), [], 'no pid file is left behind');
  });

  it('writes the pid into the lock as it creates it', () => {
    const lock = path.join(dir, 'whole.lock');
    const release = acquireLock(lock, { startTime: () => '4242' });
    assert.equal(fs.readFileSync(lock, 'utf8'), `${process.pid} 4242\n`);
    release();
  });

  it('takes over a lock whose pid now belongs to an unrelated process', () => {
    // A run that crashed leaves its pid behind, and the system may give that number to something
    // long-lived. The holder's start time is recorded beside the pid, so the newcomer is not it.
    const lock = path.join(dir, 'reused.lock');
    fs.writeFileSync(lock, `${process.pid} 1\n`);
    acquireLock(lock, { startTime: () => '987654' })();
    assert.equal(fs.existsSync(lock), false);
    fs.writeFileSync(lock, `${process.pid} 987654\n`);
    assert.throws(() => acquireLock(lock, { startTime: () => '987654' }), /another install or update is running/, 'the same process is still the holder');
    fs.writeFileSync(lock, `${process.pid}\n`);
    assert.throws(() => acquireLock(lock, { startTime: () => '987654' }), /another install or update is running/, 'a lock with no start time is judged by its pid');
    fs.rmSync(lock);
  });

  it('lets only one of two processes take over the same stale lock', () => {
    // Both see the dead pid. The first replaces the stale lock with its own and runs; the second,
    // acting on what it read before that, must not remove the first one's live lock.
    const lock = path.join(dir, 'contested.lock');
    fs.writeFileSync(lock, '2147483646\n');
    const first = `${process.pid} 111\n`;
    const beforeTakeover = () => {
      fs.rmSync(lock);
      fs.writeFileSync(lock, first);
    };
    assert.throws(() => acquireLock(lock, { startTime: () => '111', beforeTakeover }), /another install or update is (starting|running)/);
    assert.equal(fs.readFileSync(lock, 'utf8'), first, "the first process's lock is still in place");
    assert.deepEqual(fs.readdirSync(dir).filter((f) => f.startsWith('contested.lock.')), [], 'nothing is left beside it');
    fs.rmSync(lock);
  });
});

describe('judging the installation', () => {
  it('reads the readiness answer', () => {
    assert.equal(isHealthy(200, 'Healthy'), true);
    assert.equal(isHealthy(503, 'Unhealthy'), false);
    assert.equal(isHealthy(200, 'Unhealthy'), false);
    assert.equal(judgeHealth(200, 'Healthy'), undefined);
    assert.match(judgeHealth(502, '<html>Bad Gateway</html>'), /cannot reach the API/);
  });

  it('tells the built web application from the source page and from anything else', () => {
    const built = '<html><div id="root"></div><script type="module" crossorigin src="/assets/index-AbC123.js"></script></html>';
    assert.deepEqual(moduleScripts(built), ['/assets/index-AbC123.js']);
    assert.equal(judgeWebApp(200, 'text/html', built), undefined);
    assert.match(judgeWebApp(200, 'text/html', built.replace('/assets/index-AbC123.js', '/src/main.tsx')), /unbuilt source page/);
    assert.match(judgeWebApp(200, 'text/html', '<html>Welcome to nginx!</html>'), /not the web application/);
    assert.match(judgeWebApp(404, 'text/html', ''), /404/);
  });

  it('refuses a module script served as anything but JavaScript', () => {
    assert.equal(judgeScriptType(200, 'text/javascript'), undefined);
    assert.equal(judgeScriptType(200, 'application/javascript'), undefined);
    assert.match(judgeScriptType(200, 'application/octet-stream'), /refuses a module/);
  });

  it('knows a proxied API by its refusal, and the web application answering in its place', () => {
    assert.equal(judgeApiProxy(401, 'application/problem+json'), undefined);
    assert.match(judgeApiProxy(200, 'text/html'), /does not proxy it/);
    assert.match(judgeApiProxy(502, 'text/html'), /cannot reach the API/);
    assert.match(judgeApiProxy(404, 'text/html'), /expected the API's 401/);
  });

  it('checks the sign-in discovery names the address users reach', () => {
    const doc = JSON.stringify({
      issuer: 'https://gis.club.example/',
      authorization_endpoint: 'https://gis.club.example/connect/authorize',
      token_endpoint: 'https://gis.club.example/connect/token',
    });
    assert.equal(judgeDiscovery(200, 'application/json', doc, 'https://gis.club.example'), undefined);
    assert.match(judgeDiscovery(200, 'application/json', doc, 'http://gis.club.example'), /sign-in will be refused/);
    assert.match(judgeDiscovery(200, 'text/html', '<html>', undefined), /not JSON/);
    assert.match(judgeDiscovery(200, 'application/json', '{"issuer":"x"}', undefined), /authorization_endpoint/);
  });
});

describe('asking a web server by name', () => {
  let server;
  let base;
  before(async () => {
    server = createServer((req, res) => {
      if (req.url === '/moved') {
        res.writeHead(302, { Location: '/landed' });
        res.end();
        return;
      }
      res.writeHead(200, { 'Content-Type': 'text/plain' });
      res.end(`${req.url} for ${req.headers.host}`);
    });
    server.listen(0, '127.0.0.1');
    await once(server, 'listening');
    base = `http://127.0.0.1:${server.address().port}`;
  });
  after(() => server.close());

  it('sends the public host name when checking through another address', async () => {
    const res = await httpGet(`${base}/health/ready`, { hostHeader: 'gis.club.example' });
    assert.equal(res.body.toString(), '/health/ready for gis.club.example');
  });

  it('follows a redirect to where it leads', async () => {
    const res = await httpGet(`${base}/moved`);
    assert.equal(res.status, 200);
    assert.match(res.body.toString(), /^\/landed for 127\.0\.0\.1:/);
  });
});

it('emptyDirectory refuses a filesystem root or a directory directly under one', async () => {
  const { emptyDirectory } = await import('./lib.mjs');
  const root = path.parse(process.cwd()).root;
  assert.throws(() => emptyDirectory(root), /too close to the root/);
  assert.throws(() => emptyDirectory(path.join(root, 'var')), /too close to the root/);
});

describe('the Windows service', () => {
  const winLayout = {
    serviceName: 'silexgis-api',
    apiDir: 'C:\\Program Files\\SilexGIS\\api',
    apiUrl: 'http://127.0.0.1:5080',
    apiLog: 'C:\\ProgramData\\SilexGIS\\logs\\api.log',
  };

  it('is registered under its own virtual account, starting after boot, running the published API', async () => {
    const { windowsServiceScArgs } = await import('./lib.mjs');
    const args = windowsServiceScArgs('create', winLayout, 'C:\\Program Files\\dotnet\\dotnet.exe');
    assert.deepEqual(args.slice(0, 2), ['create', 'silexgis-api']);
    // sc.exe reads each option and its value as two words, the option ending in "=".
    assert.equal(args[args.indexOf('binPath=') + 1],
      '"C:\\Program Files\\dotnet\\dotnet.exe" "C:\\Program Files\\SilexGIS\\api\\SilexGis.Api.dll"');
    assert.equal(args[args.indexOf('start=') + 1], 'delayed-auto');
    assert.equal(args[args.indexOf('obj=') + 1], 'NT SERVICE\\silexgis-api');
    assert.equal(windowsServiceScArgs('config', winLayout, 'd.exe')[0], 'config');
  });

  it('starts with the settings file, its listening address and a log file, as one registry value', async () => {
    const { windowsServiceEnvironment, windowsServiceEnvironmentRegArgs } = await import('./lib.mjs');
    const entries = windowsServiceEnvironment({ SILEXGIS__PublicUrl: 'https://gis.example.org' }, winLayout);
    assert.ok(entries.includes('SILEXGIS__PublicUrl=https://gis.example.org'));
    assert.ok(entries.includes('ASPNETCORE_URLS=http://127.0.0.1:5080'));
    assert.ok(entries.includes('Serilog__WriteTo__1__Name=File'));
    assert.ok(entries.includes('Serilog__WriteTo__1__Args__path=C:\\ProgramData\\SilexGIS\\logs\\api.log'));
    const reg = windowsServiceEnvironmentRegArgs('silexgis-api', ['A=1', 'B=2']);
    assert.equal(reg[1], 'HKLM\\SYSTEM\\CurrentControlSet\\Services\\silexgis-api');
    assert.equal(reg[reg.indexOf('/t') + 1], 'REG_MULTI_SZ');
    // reg.exe separates the strings of a multi-string by the two characters backslash and zero.
    assert.equal(reg[reg.indexOf('/d') + 1], 'A=1\\0B=2');
  });

  it('refuses a setting that would split the registry value', async () => {
    const { windowsServiceEnvironment } = await import('./lib.mjs');
    assert.throws(() => windowsServiceEnvironment({ X: 'a\0b' }, winLayout), /cannot carry/);
  });

  it('names another separator when a value holds the two characters reg.exe splits at', async () => {
    const { windowsServiceEnvironmentRegArgs } = await import('./lib.mjs');
    const entries = ['SILEXGIS__Files__Root=D:\\0-data\\files', 'B=2'];
    const reg = windowsServiceEnvironmentRegArgs('silexgis-api', entries);
    const separator = reg[reg.indexOf('/s') + 1];
    assert.equal(separator.length, 1);
    assert.ok(entries.every((entry) => !entry.includes(separator)));
    assert.deepEqual(reg[reg.indexOf('/d') + 1].split(separator), entries, 'reg.exe gets the entries back whole');
  });

  it('gives the service account its directories and keeps the configuration to administrators', async () => {
    const { windowsGrantArgs, windowsProtectArgs } = await import('./lib.mjs');
    assert.deepEqual(windowsGrantArgs('D:\\data', 'silexgis-api').slice(1, 3), ['/grant', 'NT SERVICE\\silexgis-api:(OI)(CI)M']);
    const protect = windowsProtectArgs('C:\\ProgramData\\SilexGIS\\config');
    assert.ok(protect.includes('/inheritance:r'));
    // Well-known identifiers, so the grant works on a Windows in any language.
    assert.ok(protect.includes('*S-1-5-32-544:(OI)(CI)F'));
    assert.ok(protect.includes('*S-1-5-18:(OI)(CI)F'));
    // The directory alone: a recursive run would repeat the inheritance removal on each file and
    // leave the installer's own process unable to read the settings file it had just written.
    assert.ok(!protect.includes('/T'), 'restricting the directory must not recurse into its files');
  });

  it('puts one file back under a protected directory with inheritance on and no inheritance flags', async () => {
    const { windowsProtectFileArgs } = await import('./lib.mjs');
    const args = windowsProtectFileArgs('C:\\ProgramData\\SilexGIS\\config\\silexgis.env');
    assert.ok(args.includes('/inheritance:e'));
    assert.ok(args.includes('*S-1-5-32-544:F') && args.includes('*S-1-5-18:F'));
    assert.ok(!args.some((a) => /\((OI|CI|IO)\)/.test(a)), 'a file takes no inheritance flags');
    assert.ok(!args.includes('/T'));
  });

  it('restricts a directory, then proves its files can still be read, repairing one that cannot', async () => {
    const { protectWindowsDirectory } = await import('./lib.mjs');
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'sx-protect-'));
    try {
      fs.writeFileSync(path.join(dir, 'silexgis.env'), 'A=1\n');
      fs.mkdirSync(path.join(dir, 'sub'));
      const calls = [];
      let locked = true;
      const exec = (command, args) => {
        calls.push(args);
        // Only the repair of the file itself lets a read through, as it would on Windows.
        if (args[0].endsWith('silexgis.env')) locked = false;
        return { status: 0, stdout: '', stderr: '' };
      };
      protectWindowsDirectory(dir, { exec, canRead: () => !locked });
      assert.equal(calls[0][0], dir, 'the directory is restricted first');
      assert.equal(calls.length, 2, 'one directory run and one repair of the unreadable file; the subdirectory is left');
      assert.ok(calls[1].includes('/inheritance:e'));

      // Readable straight away: nothing beyond the directory is touched.
      calls.length = 0;
      protectWindowsDirectory(dir, { exec, canRead: () => true });
      assert.equal(calls.length, 1);

      // Still unreadable after the repair: a failure that shows what icacls reports.
      locked = true;
      assert.throws(
        () => protectWindowsDirectory(dir, { exec: () => ({ status: 0, stdout: 'ACL-LISTING', stderr: '' }), canRead: () => false }),
        /cannot be read[\s\S]*ACL-LISTING/,
      );
    } finally {
      fs.rmSync(dir, { recursive: true, force: true });
    }
  });

  it('reads the service state the way sc.exe reports it', async () => {
    const { parseScState } = await import('./lib.mjs');
    assert.equal(parseScState('SERVICE_NAME: silexgis-api\n        TYPE               : 10  WIN32_OWN_PROCESS\n        STATE              : 4  RUNNING\n', 0), 'RUNNING');
    assert.equal(parseScState('        STATE              : 1  STOPPED \n', 0), 'STOPPED');
    assert.equal(parseScState('[SC] EnumQueryServicesStatus:OpenService FAILED 1060:\n', 1060), 'MISSING');
  });

  it('is the default only on a Windows host run elevated', async () => {
    const { resolveLayout } = await import('./lib.mjs');
    const facts = { platform: 'win32', systemd: false, nginx: false, root: false };
    const env = { ProgramFiles: 'C:\\Program Files', ProgramData: 'C:\\ProgramData' };
    assert.equal(resolveLayout({}, env, undefined, { ...facts, windowsAdmin: true }).service, 'windows-service');
    assert.equal(resolveLayout({}, env, undefined, { ...facts, windowsAdmin: false }).service, 'process');
    assert.equal(resolveLayout({}, {}, undefined, { platform: 'linux', systemd: true, nginx: true, root: true }).service, 'systemd');
  });
});

it('reads a process state from its stat line, whatever its name holds', async () => {
  const { procStatState } = await import('./lib.mjs');
  assert.equal(procStatState('9089 (dotnet) Z 1 9089 9089 0 -1'), 'Z');
  assert.equal(procStatState('42 (a (strange) name) S 1 42 42'), 'S');
  assert.equal(procStatState('garbage'), undefined);
});

describe('whether the public address has anything behind it', () => {
  it('is yes for any HTTP answer, even an error, and no for a port nothing listens on', async () => {
    const { createServer } = await import('node:http');
    const server = createServer((req, res) => {
      res.statusCode = 503;
      res.end('down');
    });
    await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
    const { port } = server.address();
    try {
      assert.equal(await answers(`http://127.0.0.1:${port}/`), true);
    } finally {
      await new Promise((resolve) => server.close(resolve));
    }
    assert.equal(await answers(`http://127.0.0.1:${port}`), false);
  });
});

describe('a backup that fails part way', { skip: process.platform === 'win32' && 'uses the platform tar and a POSIX stand-in' }, () => {
  function installation() {
    const root = scratch();
    const filesDir = path.join(root, 'files');
    const terrainDir = path.join(root, 'terrain');
    fs.mkdirSync(filesDir, { recursive: true });
    fs.writeFileSync(path.join(filesDir, 'invented.txt'), 'invented upload\n');
    return { root, backupDir: path.join(root, 'backups'), layout: { filesDir, terrainDir, envFile: path.join(root, 'silexgis.env') }, db: {} };
  }

  it('leaves nothing the rotation would count as a backup', async () => {
    const { backupDir, layout, db } = installation();
    const outDir = path.join(backupDir, backupStamp(new Date('2026-11-17T03:15:00Z')));
    const failing = async (_layout, _db, file) => {
      fs.writeFileSync(file, 'half a dump');
      fail('pg_dump exited with 1: could not write (invented)');
    };
    await assert.rejects(runBackup({ layout, db }, outDir, { dump: failing }), /pg_dump exited/);
    const left = fs.existsSync(backupDir) ? fs.readdirSync(backupDir) : [];
    assert.deepEqual(left, [], `a failed backup left ${left.join(', ')}`);
    assert.deepEqual(backupsToPrune(left, 1), []);
  });

  it('gives a backup its timestamped name only once every part is in', async () => {
    const { backupDir, layout, db } = installation();
    const outDir = path.join(backupDir, backupStamp(new Date('2026-11-17T03:15:00Z')));
    let seenDuringDump;
    const dump = async (_layout, _db, file) => {
      seenDuringDump = fs.readdirSync(backupDir);
      fs.writeFileSync(file, gzipSync('-- invented dump\n'));
    };
    fs.writeFileSync(layout.envFile, 'SILEXGIS__Db__ConnectionString=Password=invented-password\n');
    const said = [];
    const log = mock.method(console, 'log', (...parts) => said.push(parts.join(' ')));
    try {
      await runBackup({ layout, db }, outDir, { dump });
    } finally {
      log.mock.restore();
    }
    // The settings file is named, for whoever keeps the backup to keep a copy of, and never copied.
    assert.ok(said.some((line) => line.includes(layout.envFile)), said.join('\n'));
    assert.ok(!said.join('\n').includes('invented-password'));
    assert.deepEqual(fs.readdirSync(outDir).sort(), ['db.sql.gz', 'files.tar.gz']);
    assert.deepEqual(seenDuringDump, ['20261117T031500Z.incomplete']);
    assert.deepEqual(fs.readdirSync(backupDir), ['20261117T031500Z']);
    assert.ok(fs.existsSync(path.join(outDir, 'db.sql.gz')));
    assert.ok(fs.existsSync(path.join(outDir, 'files.tar.gz')));
  });
});

describe('a psql that stops reading the dump', () => {
  it('is reported with what psql said and the state it leaves, not as a bare broken pipe', async () => {
    const root = scratch();
    const file = path.join(root, 'db.sql.gz');
    // Large enough that the pipe is still being written when the stand-in psql exits.
    fs.writeFileSync(file, gzipSync(Buffer.from(`${'-- an invented line of a dump\n'.repeat(400_000)}`)));
    const spec = {
      command: process.execPath,
      args: ['-e', "process.stderr.write('psql: error: FATAL:  role \"invented\" does not exist\\n'); process.exit(2)"],
    };
    await assert.rejects(feedDump(spec, file), (error) => {
      assert.match(error.message, /psql stopped reading the dump/);
      assert.match(error.message, /role "invented" does not exist/);
      assert.match(error.message, /empty or partly loaded/);
      return true;
    });
  });
});

describe('how many backups are kept', () => {
  // The installer bakes its number into the nightly timer; the update used to prune the same folder
  // to its own default of 10 after every run, deleting backups the operator had chosen to keep.
  it('is the number the installation recorded, then the installer default, unless the environment says', () => {
    assert.equal(backupKeepFor({ backupKeep: 30 }, {}), 30);
    assert.equal(backupKeepFor(null, {}), 14);
    assert.equal(backupKeepFor({}, {}), 14);
    assert.equal(backupKeepFor({ backupKeep: 30 }, { SILEXGIS_BACKUP_KEEP: '7' }), 7);
  });

  it('refuses a number that is not a whole number, 1 or more', () => {
    assert.throws(() => backupKeepFor({}, { SILEXGIS_BACKUP_KEEP: '0' }), /whole number/);
    assert.throws(() => backupKeepFor({}, {}, 'many'), /whole number/);
    assert.equal(backupKeepFor({ backupKeep: 30 }, {}, '5'), 5);
  });
});
