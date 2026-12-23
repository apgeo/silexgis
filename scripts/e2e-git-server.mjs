// SPDX-License-Identifier: AGPL-3.0-or-later
//
// The git-server specs, against a git server that exists for the length of the run.
//
//   node scripts/e2e-git-server.mjs            # start it, run the specs, take it down
//   node scripts/e2e-git-server.mjs --keep     # leave it standing afterwards
//
// Why this exists. An installation may run a git server of its own beside the application, and two
// browser specs check what a person does with it: making an account and a token on their settings
// page, and linking a cave to a repository on that server, pushing to it and cloning it as somebody
// the link's rules allow and then refuse. They need a git server the application administers, with
// nothing in it but what the specs put there — so they skip in the ordinary browser run, which has
// none, and run here.
//
// The server is the image and environment the deployment's git overlay names, read from that file
// rather than repeated, so what is tested is what an operator starts. Two things differ, both
// because the browser and the application reach it from this machine rather than through the
// deployment's web server: its address is a loopback port, and that port is published (on loopback
// only). The one step an operator takes by hand — making the account the application administers
// the server with — is taken here through the server's own command line. Everything after that,
// the organisation and the service account's token included, is the application's own doing.
//
// Afterwards the container and its volume are removed, and the run fails if either is still there.
//
// Needs Docker, and git on the PATH for the specs.

import { spawnSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import process from 'node:process';

const repoRoot = join(dirname(fileURLToPath(import.meta.url)), '..');
const OVERLAY = join(repoRoot, 'deploy', 'docker-compose.git.yml');

// Beside the server's own port (3000), never on it.
const PORT = process.env.SILEXGIS_E2E_GIT_PORT ?? '3093';
const GIT_URL = `http://127.0.0.1:${PORT}`;
// Named after the port for the reason the browser stack's database is: two runs that differ only by
// port must not find, and remove, each other's container and volume.
const NAME = process.env.SILEXGIS_E2E_GIT_NAME ?? `silexgis-e2e-git-${PORT}`;
const VOLUME = `${NAME}-data`;
// The account the application administers the server with. A password for a container that lives
// for the length of this run, on loopback, holding invented repositories: in the open for the same
// reason the browser stack's are.
const SERVICE_USER = 'silexgis-service';
const SERVICE_PASSWORD = 'e2e-git-service-pass-1';

const args = process.argv.slice(2);
const keep = args.includes('--keep');
const passthrough = args.filter((a) => a !== '--keep');

/**
 * The git service of the overlay: its image and its environment, each `${VARIABLE:-default}` read as
 * its default and each `${VARIABLE:?message}` — a value the operator must give — left out for the
 * caller to set.
 */
export function overlayOf(text) {
  const image = /^ {2}git:\s*\n(?: {4}.*\n)*? {4}image:\s*(\S+)\s*$/m.exec(text)?.[1];
  if (!image) throw new Error('the git overlay names no image for its git service');
  const defaults = (value) => value.replace(/\$\{[A-Z0-9_]+:-([^}]*)\}/g, (_, d) => d);
  const environment = {};
  for (const [, key, raw] of text.matchAll(/^ {6}(FORGEJO__[A-Za-z0-9_.]+):\s*(.+?)\s*$/gm)) {
    const value = raw.length >= 2 && raw.startsWith('"') && raw.endsWith('"') ? raw.slice(1, -1) : raw;
    if (/\$\{[A-Z0-9_]+:\?[^}]*\}/.test(value)) continue;
    environment[key] = defaults(value);
  }
  if (Object.keys(environment).length === 0) throw new Error('the git overlay sets no FORGEJO__ setting');
  return { image: defaults(image), environment };
}

/**
 * The `docker run` arguments that start the overlay's server: published on loopback only, with the
 * overlay's hardening, and its address the loopback one the specs reach it by.
 */
export function dockerRunArgs({ name, volume, port, overlay }) {
  const environment = { ...overlay.environment, FORGEJO__server__ROOT_URL: `http://127.0.0.1:${port}/` };
  return [
    'run', '-d', '--name', name,
    '-p', `127.0.0.1:${port}:3000`,
    '--cap-drop', 'ALL',
    '--security-opt', 'no-new-privileges:true',
    '--memory', '1g',
    '--pids-limit', '512',
    '-v', `${volume}:/var/lib/gitea`,
    ...Object.entries(environment).flatMap(([key, value]) => ['-e', `${key}=${value}`]),
    overlay.image,
  ];
}

function step(message) {
  console.log(`\n=== ${message}`);
}

function run(cmd, argv, opts = {}) {
  const r = spawnSync(cmd, argv, { stdio: 'inherit', ...opts });
  if (r.error) throw r.error;
  return r.status ?? 1;
}

function quiet(cmd, argv) {
  const r = spawnSync(cmd, argv, { encoding: 'utf8' });
  if (r.error) throw r.error;
  return { status: r.status ?? 1, out: `${r.stdout ?? ''}${r.stderr ?? ''}` };
}

async function waitFor(label, check, timeoutMs = 180_000) {
  const started = Date.now();
  while (Date.now() - started < timeoutMs) {
    try {
      if (await check()) {
        console.log(`${label}: ready after ${Math.round((Date.now() - started) / 1000)}s`);
        return;
      }
    } catch {
      // Not answering yet is what is being waited out.
    }
    await new Promise((r) => setTimeout(r, 2000));
  }
  throw new Error(`${label}: not ready within ${timeoutMs / 1000}s`);
}

function remove() {
  quiet('docker', ['rm', '-fv', NAME]);
  quiet('docker', ['volume', 'rm', '-f', VOLUME]);
}

/** What of this run's is still there: the container and the volume, by exact name. */
function leftovers() {
  const left = [];
  if (quiet('docker', ['ps', '-aq', '--filter', `name=^/${NAME}$`]).out.trim()) left.push(`container ${NAME}`);
  if (quiet('docker', ['volume', 'ls', '-q', '--filter', `name=^${VOLUME}$`]).out.trim()) left.push(`volume ${VOLUME}`);
  return left;
}

async function main() {
  const overlay = overlayOf(readFileSync(OVERLAY, 'utf8'));
  let exitCode = 1;
  try {
    step(`The git server ${overlay.image} on ${GIT_URL}`);
    // A run killed before its clean-up leaves both behind under the same names.
    remove();
    if (run('docker', dockerRunArgs({ name: NAME, volume: VOLUME, port: PORT, overlay })) !== 0) {
      throw new Error('the git server did not start');
    }
    await waitFor('git server', async () => (await fetch(`${GIT_URL}/api/healthz`)).ok);

    step('The account the application administers it with');
    const made = quiet('docker', [
      'exec', NAME, 'forgejo', 'admin', 'user', 'create', '--admin',
      '--username', SERVICE_USER, '--password', SERVICE_PASSWORD,
      '--email', `${SERVICE_USER}@users.git.invalid`, '--must-change-password=false',
    ]);
    if (made.status !== 0) throw new Error(`the service account could not be made:\n${made.out}`);

    // The overlay's closure, seen from outside: nobody reads it unsigned, the service account does.
    const anonymous = await fetch(`${GIT_URL}/api/v1/version`);
    if (anonymous.ok) throw new Error('the git server answers a caller who is signed in as nobody');
    const basic = `Basic ${Buffer.from(`${SERVICE_USER}:${SERVICE_PASSWORD}`).toString('base64')}`;
    const signedIn = await fetch(`${GIT_URL}/api/v1/version`, { headers: { Authorization: basic } });
    if (!signedIn.ok) throw new Error(`the service account is refused (${signedIn.status})`);

    step('The specs');
    exitCode = run(
      process.execPath,
      [join(repoRoot, 'scripts', 'e2e.mjs'), 'git-access', 'hosted-link', '--project=desktop', '--workers=8', ...passthrough],
      {
        env: {
          ...process.env,
          SILEXGIS_E2E_GIT_SERVER: '1',
          SILEXGIS_E2E_GIT_URL: GIT_URL,
          SILEXGIS__Pipeline__GitServer__Enabled: 'true',
          SILEXGIS__Pipeline__GitServer__InternalUrl: GIT_URL,
          SILEXGIS__Pipeline__GitServer__PublicUrl: GIT_URL,
          SILEXGIS__Pipeline__GitServer__ServiceUser: SERVICE_USER,
          SILEXGIS__Pipeline__GitServer__ServicePassword: SERVICE_PASSWORD,
        },
      },
    );
  } catch (error) {
    console.error(`\n${error.message}`);
  } finally {
    if (keep) {
      console.log(`\nLeft standing (--keep): ${GIT_URL}. Remove it with: docker rm -fv ${NAME} && docker volume rm ${VOLUME}`);
    } else {
      step('Taking the git server down');
      remove();
      const left = leftovers();
      if (left.length > 0) {
        console.error(`Still there after the clean-up: ${left.join(', ')}`);
        exitCode = exitCode === 0 ? 1 : exitCode;
      } else {
        console.log('No container and no volume left behind.');
      }
    }
  }
  process.exit(exitCode);
}

if (process.argv[1] && fileURLToPath(import.meta.url) === process.argv[1]) {
  await main();
}
