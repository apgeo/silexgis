// SPDX-License-Identifier: AGPL-3.0-or-later
//
// Operational limits the deployment files are expected to carry, pinned where they are written.
//
//   - every service a compose file defines has a bounded log (docker's default `json-file` driver
//     never rotates, so an unbounded container log is a disk that fills in the night);
//   - the application and the web server report whether they are healthy, and the web server waits
//     for the application, so `docker compose up` does not announce success over a front that has
//     nothing behind it;
//   - the compose files still resolve together, for the combinations an installation uses;
//   - the installation's own git server publishes nothing and reaches nothing by default, runs with
//     no capability and within limits, and the web server in front of it refuses its administration.
//
// The groups that run `docker compose config` are skipped on a machine that has no compose.
//
// Run with the rest: `node --test "deploy/**/*.test.mjs"`.
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

const deployDir = path.dirname(fileURLToPath(import.meta.url));
const read = (name) => fs.readFileSync(path.join(deployDir, name), 'utf8');
const composeFiles = fs.readdirSync(deployDir).filter((name) => /^docker-compose.*\.yml$/.test(name));

/** The services a file defines, each with the text of its own block. */
function servicesOf(text) {
  const lines = text.split('\n');
  const start = lines.findIndex((line) => /^services:\s*$/.test(line));
  assert.notEqual(start, -1, 'a compose file with a services section');
  const services = {};
  let current = null;
  for (const line of lines.slice(start + 1)) {
    if (/^\S/.test(line) && !line.startsWith('#')) break; // the next top-level section
    const header = /^  ([A-Za-z0-9_-]+):\s*$/.exec(line);
    if (header) {
      current = header[1];
      services[current] = [];
    } else if (current) {
      services[current].push(line);
    }
  }
  return Object.fromEntries(Object.entries(services).map(([name, body]) => [name, body.join('\n')]));
}

// Development stacks are started by hand on a developer's machine and thrown away; they define their
// own database and API with throwaway settings and are not what an installation runs.
const developmentOnly = new Set(['docker-compose.dev.yml', 'docker-compose.speleoloc-dev.yml']);

describe('every service has a bounded log', () => {
  for (const file of composeFiles.filter((name) => !developmentOnly.has(name))) {
    it(`${file}`, () => {
      for (const [name, body] of Object.entries(servicesOf(read(file)))) {
        // An overlay that only adjusts a service defined elsewhere names neither an image nor a build.
        if (!/^    (image|build):/m.test(body)) continue;
        assert.match(body, /^    logging:\s*$/m, `${file}: ${name} has no logging section`);
        assert.match(body, /^      driver: json-file\s*$/m, `${file}: ${name} does not use json-file`);
        assert.match(body, /^        max-size: "20m"\s*$/m, `${file}: ${name} has no size bound`);
        assert.match(body, /^        max-file: "5"\s*$/m, `${file}: ${name} has no file-count bound`);
      }
    });
  }

  it('covers the three services of the base file', () => {
    const services = servicesOf(read('docker-compose.yml'));
    assert.deepEqual(Object.keys(services).sort(), ['api', 'db', 'web']);
  });
});

describe('the application and the web server report their health', () => {
  const services = servicesOf(read('docker-compose.yml'));

  it('probes the application at its readiness address, with no tool the image lacks', () => {
    const api = services.api;
    assert.match(api, /^    healthcheck:\s*$/m);
    assert.match(api, /GET \/health\/ready HTTP\/1\.0/);
    assert.match(api, /\/dev\/tcp\/127\.0\.0\.1\/8080/);
    // The runtime image has bash and neither curl nor wget; a probe naming one would be unhealthy
    // from the first second and nothing would say why.
    assert.ok(!/\b(curl|wget)\b/.test(api.replace(/^\s*#.*$/gm, '')), 'the api probe names a tool its image lacks');
    assert.match(api, /start_period: \d+s/, 'a slow first start (migrations) must not count as unhealthy');
  });

  it('probes the web server on its own front page, over IPv4', () => {
    const web = services.web;
    assert.match(web, /^    healthcheck:\s*$/m);
    assert.match(web, /"wget", "-q", "-O", "\/dev\/null", "http:\/\/127\.0\.0\.1\/"/);
  });

  it('starts the web server only once the application is healthy', () => {
    assert.match(services.web, /depends_on:\s*\n\s+api:\s*\n\s+condition: service_healthy/);
  });

  it('still lets the database gate the application', () => {
    assert.match(services.api, /depends_on:\s*\n\s+db:\s*\n\s+condition: service_healthy/);
  });
});

// Values for the settings the files insist on (`${NAME:?…}`); none is used for anything but
// letting the file resolve.
const required = {
  SILEXGIS_DB_PASSWORD: 'x',
  SILEXGIS_DOMAIN: 'caves.example.org',
  SILEXGIS_TLS_EMAIL: 'admin@example.org',
  SILEXGIS_TERRAIN_DIR: '/srv/terrain-tiles',
  SILEXGIS__Terrain__BakeEnabled: 'true',
  SILEXGIS__SurveyCompiler__Mode: 'service',
  SILEXGIS__SurveyCompiler__ServiceSecret: 'x',
  SILEXGIS__Analysis__Whitebox__Mode: 'service',
  SILEXGIS__Scans__ProcessingEnabled: 'true',
  SILEXGIS__Karstnet__Enabled: 'true',
  SILEXGIS_SHELL_IMAGE: `docker.io/library/debian@sha256:${'0'.repeat(64)}`,
  SILEXGIS_PGADMIN_PASSWORD: 'x',
  SILEXGIS_PGADMIN_EMAIL: 'admin@example.org',
  SILEXGIS_OTEL_API_KEY: 'x',
  SILEXGIS_IMMICH_VERSION: 'v3.0.0',
  SILEXGIS_IMMICH_DB_PASSWORD: 'x',
  SILEXGIS_IMMICH_LIBRARY_DIR: '/srv/photos',
  SILEXGIS_PHOTOPRISM_VERSION: '260101',
  SILEXGIS_PHOTOPRISM_ADMIN_PASSWORD: 'long-enough-password',
  SILEXGIS_PHOTOPRISM_LIBRARY_DIR: '/srv/photos',
  SILEXGIS_GIT_PUBLIC_URL: 'https://git.caves.example.org',
  SILEXGIS_GIT_SERVICE_PASSWORD: 'x',
  SILEXGIS_GIT_DOMAIN: 'git.caves.example.org',
  SILEXGIS__Worker__Server: 'https://caves.example.org',
};

describe('the compose files resolve together', () => {
  const compose = spawnSync('docker', ['compose', 'version'], { encoding: 'utf8' });
  const available = compose.status === 0;

  const combinations = {
    'the base file alone': ['docker-compose.yml'],
    'with TLS': ['docker-compose.yml', 'docker-compose.tls.yml'],
    'with terrain': ['docker-compose.yml', 'docker-compose.terrain.yml'],
    'with every optional service': [
      'docker-compose.yml',
      'docker-compose.basemap.yml',
      'docker-compose.terrain-worker.yml',
      'docker-compose.therion.yml',
      'docker-compose.whitebox.yml',
      'docker-compose.scans.yml',
      'docker-compose.karstnet.yml',
      'docker-compose.shell.yml',
      'docker-compose.convert.yml',
      'docker-compose.pgadmin.yml',
      'docker-compose.otel.yml',
      'docker-compose.dbport.yml',
      'docker-compose.tls.yml',
      'docker-compose.git.yml',
      'docker-compose.git-tls.yml',
    ],
    'with telemetry': ['docker-compose.yml', 'docker-compose.otel.yml'],
    'with Immich': ['docker-compose.yml', 'docker-compose.immich.yml'],
    'with PhotoPrism': ['docker-compose.yml', 'docker-compose.photoprism.yml'],
    'with the git server': ['docker-compose.yml', 'docker-compose.git.yml'],
    'with the git server on a port': ['docker-compose.yml', 'docker-compose.git.yml', 'docker-compose.git-port.yml'],
    'with the git server behind TLS': [
      'docker-compose.yml',
      'docker-compose.tls.yml',
      'docker-compose.git.yml',
      'docker-compose.git-tls.yml',
    ],
  };

  for (const [name, files] of Object.entries(combinations)) {
    it(name, { skip: available ? false : 'docker compose is not installed' }, () => {
      // The API parses uploaded files of many kinds; whichever overlays run, it keeps no Linux
      // capability and cannot gain privileges, as resolved rather than as written in one file.
      const api = resolve(files).services.api;
      assert.deepEqual(api.cap_drop, ['ALL'], 'the api service drops every capability');
      assert.ok(api.security_opt?.includes('no-new-privileges:true'), 'the api service may not gain privileges');
    });
  }
});

/**
 * The configuration `docker compose config` resolves from the files, in a scratch copy of the
 * deployment folder: the files name `.env` as an env_file, so it must exist beside them, and the
 * working tree stays clean. Build contexts are not read by `config`.
 */
function resolve(files) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'sx-compose-'));
  try {
    for (const file of composeFiles) fs.copyFileSync(path.join(deployDir, file), path.join(dir, file));
    fs.copyFileSync(path.join(deployDir, '.env.example'), path.join(dir, '.env'));
    const result = spawnSync('docker', ['compose', ...files.flatMap((f) => ['-f', f]), 'config', '--format', 'json'], {
      cwd: dir,
      encoding: 'utf8',
      env: { ...process.env, ...required, COMPOSE_FILE: '' },
      maxBuffer: 16 * 1024 * 1024,
    });
    assert.equal(result.status, 0, result.stderr);
    return JSON.parse(result.stdout);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
}

// A build worker's file is for another machine and is combined with none of the others; what it has to
// keep true beyond this is held in pipeline-worker.test.mjs.
describe('the build worker', () => {
  const available = spawnSync('docker', ['compose', 'version'], { encoding: 'utf8' }).status === 0;

  it('resolves by itself, both its services without capabilities or a port', { skip: available ? false : 'docker compose is not installed' }, () => {
    const { services } = resolve(['docker-compose.worker.yml']);
    assert.deepEqual(Object.keys(services).sort(), ['therion', 'worker']);
    for (const [name, service] of Object.entries(services)) {
      assert.deepEqual(service.cap_drop, ['ALL'], `${name} drops every capability`);
      assert.ok(service.security_opt?.includes('no-new-privileges:true'), `${name} may not gain privileges`);
      assert.equal(service.ports, undefined, `${name} publishes a port`);
    }
  });
});

// The runner of a repository's own commands: what holds them is mostly how its container is run.
describe('the command runner overlay', () => {
  const available = spawnSync('docker', ['compose', 'version'], { encoding: 'utf8' }).status === 0;
  const skip = available ? false : 'docker compose is not installed';
  const files = ['docker-compose.yml', 'docker-compose.shell.yml'];

  it('gives the runner no network, no privilege and no writable filesystem but the shared folder', { skip }, () => {
    const { shell } = resolve(files).services;
    assert.equal(shell.network_mode, 'none');
    assert.equal(shell.networks, undefined);
    assert.equal(shell.ports, undefined);
    assert.equal(shell.read_only, true);
    assert.deepEqual(shell.cap_drop, ['ALL']);
    assert.deepEqual(shell.security_opt, ['no-new-privileges:true']);
    assert.ok(Number(shell.mem_limit) > 0 && shell.pids_limit > 0 && shell.cpus > 0, 'limits on memory, processes and processors');
    assert.deepEqual(shell.volumes.map((v) => [v.type, v.source, v.target]), [['volume', 'silexgis-shell-work', '/work']]);
  });

  it('makes the runner the first process of its own container, which starts anew after every job', { skip }, () => {
    const { shell } = resolve(files).services;
    assert.equal(shell.init, false, 'said, because Docker can be set to add an init to every container');
    assert.equal(shell.pid, undefined);
    assert.equal(shell.ipc, undefined);
    assert.equal(shell.restart, 'unless-stopped');
    assert.equal(shell.deploy?.replicas ?? 1, 1);
  });

  it('gives the runner an account of its own in the application\'s group, because the kernel counts per account', { skip }, () => {
    const { shell } = resolve(files).services;
    assert.equal(shell.user, undefined, 'the image says it');
    const image = read('shell/Dockerfile');
    const accounts = [...image.matchAll(/^USER (.*)$/gm)].map((m) => m[1]);
    assert.deepEqual(accounts, ['0:0', '1655:1654']);
    assert.match(image, /mkdir -p \/work && chown 1654:1654 \/work && chmod 770 \/work\n/);
    assert.match(read('../server/Dockerfile'), /chmod 770 \/data\/shell-work\n/, 'whichever container makes the volume');
  });

  it('gives the runner none of the application\'s settings', { skip }, () => {
    const { shell } = resolve(files).services;
    assert.equal(shell.env_file, undefined);
    assert.deepEqual(Object.keys(shell.environment).sort(), [
      'SILEXGIS_SHELL_FILE_BYTES', 'SILEXGIS_SHELL_MEMORY_BYTES', 'SILEXGIS_SHELL_TASKS', 'SILEXGIS_SHELL_TIMEOUT_SECONDS',
    ]);
  });

  it('builds the runner from the image the application is told of', { skip }, () => {
    const { api, shell } = resolve(files).services;
    assert.equal(api.environment.SILEXGIS__Pipeline__ShellImages__0__Image, shell.build.args.SILEXGIS_SHELL_IMAGE);
  });

  it('offers no image without the overlay', { skip }, () => {
    const { api } = resolve(['docker-compose.yml']).services;
    assert.deepEqual(Object.keys(api.environment).filter((k) => k.includes('ShellImages')), []);
  });
});

const composeAvailable = spawnSync('docker', ['compose', 'version'], { encoding: 'utf8' }).status === 0;

// The git server holds survey sources with fixed points and accepts pushes from every member who has
// an account on it. As written, then as resolved with each way of reaching it.
describe('the git server overlay', () => {
  const git = servicesOf(read('docker-compose.git.yml')).git;
  const port = servicesOf(read('docker-compose.git-port.yml')).git;

  it('publishes no port of its own', () => {
    assert.ok(!/^    ports:/m.test(git), 'the git service publishes a port in the base overlay');
    assert.ok(!/^\s+expose:/m.test(git), 'the git service exposes a port in the base overlay');
  });

  it('sits on an internal network only', () => {
    assert.match(git, /^    networks: \[git\]\s*$/m);
    assert.match(read('docker-compose.git.yml'), /^networks:\n  git:\n(?:    #.*\n)*    internal: true\s*$/m);
  });

  it('runs with no capability, no new privileges, a memory and a process limit and a health check', () => {
    assert.match(git, /^    cap_drop: \[ALL\]\s*$/m);
    assert.match(git, /^    security_opt: \["no-new-privileges:true"\]\s*$/m);
    assert.match(git, /^    mem_limit: \$\{SILEXGIS_GIT_MEMORY:-\d+[mg]\}\s*$/m, 'a fixed memory limit, never a share of the machine');
    assert.match(git, /^    pids_limit: \d+\s*$/m);
    assert.match(git, /^    healthcheck:\s*$/m);
    assert.match(git, /\/api\/healthz/);
  });

  it('pins the image to an exact version', () => {
    assert.match(git, /^    image: codeberg\.org\/forgejo\/forgejo:\$\{SILEXGIS_GIT_IMAGE_TAG:-\d+\.\d+\.\d+-rootless\}\s*$/m);
  });

  it('publishes on this machine only, unless told otherwise, in the port overlay', () => {
    assert.match(port, /"\$\{SILEXGIS_GIT_BIND:-127\.0\.0\.1\}:\$\{SILEXGIS_GIT_PORT:-\d+\}:3000"/);
  });

  it('is refused its administration by the TLS site', () => {
    const site = read('caddy/git.caddy').replace(/^\s*#.*$/gm, '');
    assert.match(site, /^import \/etc\/caddy\/Caddyfile\.app\s*$/m, 'the application\'s site is taken in unchanged');
    const matcher = /^\s*@administration path (.+)$/m.exec(site);
    assert.ok(matcher, 'a matcher for the administration routes');
    const paths = matcher[1].trim().split(/\s+/);
    for (const prefix of ['/api/v1/admin', '/admin', '/-/admin']) {
      assert.ok(paths.includes(prefix) && paths.includes(`${prefix}/*`), `${prefix} is not refused`);
    }
    assert.match(site, /^\s*respond @administration 404\s*$/m);
    assert.ok(site.indexOf('respond @administration') < site.indexOf('reverse_proxy git:3000'), 'refused before it is proxied');
  });

  it('refuses the git server\'s internal routes too, which nobody outside needs', () => {
    // Forgejo serves its internal routes on the same port, guarded by a token every copy of its
    // volume holds; from outside they are refused like the administration.
    const site = read('caddy/git.caddy').replace(/^\s*#.*$/gm, '');
    const paths = /^\s*@administration path (.+)$/m.exec(site)[1].trim().split(/\s+/);
    assert.ok(paths.includes('/api/internal') && paths.includes('/api/internal/*'), '/api/internal is not refused');
    const install = fs.readFileSync(path.join(deployDir, '..', 'docs', 'INSTALL.md'), 'utf8');
    assert.match(install, /`\/api\/internal`/, 'the guide names it for a proxy of one\'s own');
  });

  const resolved = { skip: composeAvailable ? false : 'docker compose is not installed' };

  it('resolves with nothing published and the application on both networks', resolved, () => {
    const config = resolve(['docker-compose.yml', 'docker-compose.git.yml']);
    assert.equal(config.services.git.ports, undefined, 'the git service publishes a port');
    assert.deepEqual(Object.keys(config.services.git.networks), ['git']);
    assert.equal(config.networks.git.internal, true);
    assert.deepEqual(Object.keys(config.services.api.networks).sort(), ['default', 'git']);
    assert.equal(config.services.api.environment.SILEXGIS__Pipeline__GitServer__Enabled, 'true');
    assert.equal(config.services.api.environment.SILEXGIS__Pipeline__GitServer__InternalUrl, 'http://git:3000');
    assert.deepEqual(config.services.git.cap_drop, ['ALL']);
  });

  it('resolves on a port of this machine only, with the port overlay', resolved, () => {
    const config = resolve(['docker-compose.yml', 'docker-compose.git.yml', 'docker-compose.git-port.yml']);
    const ports = config.services.git.ports;
    assert.equal(ports.length, 1);
    assert.equal(ports[0].host_ip, '127.0.0.1');
    assert.equal(ports[0].target, 3000);
    assert.equal(config.networks.git.internal, true, 'the internal network stays internal');
  });

  it('resolves behind the TLS proxy with the application\'s site unchanged', resolved, () => {
    const config = resolve(['docker-compose.yml', 'docker-compose.tls.yml', 'docker-compose.git.yml', 'docker-compose.git-tls.yml']);
    const caddy = config.services.caddy;
    assert.deepEqual(Object.keys(caddy.networks).sort(), ['default', 'git']);
    const mounts = Object.fromEntries(caddy.volumes.filter((v) => v.type === 'bind').map((v) => [v.target, path.basename(v.source)]));
    assert.equal(mounts['/etc/caddy/Caddyfile'], 'git.caddy');
    assert.equal(mounts['/etc/caddy/Caddyfile.app'], 'Caddyfile');
    assert.equal(config.services.git.ports, undefined, 'the git service publishes a port');
  });

  it('leaves the stack without it exactly as it was', resolved, () => {
    const config = resolve(['docker-compose.yml']);
    assert.equal(config.services.git, undefined);
    assert.equal(config.networks?.git, undefined);
    assert.ok(!Object.keys(config.services.api.environment).some((k) => k.startsWith('SILEXGIS__Pipeline__GitServer__')));
    const tls = resolve(['docker-compose.yml', 'docker-compose.tls.yml']).services.caddy;
    const mounts = Object.fromEntries(tls.volumes.filter((v) => v.type === 'bind').map((v) => [v.target, path.basename(v.source)]));
    assert.deepEqual(mounts, { '/etc/caddy/Caddyfile': 'Caddyfile' });
  });
});
