// SPDX-License-Identifier: AGPL-3.0-or-later
//
// The write-up-as-PDF spec, in an installation that is configured with a document converter.
//
//   node scripts/e2e-write-up-pdf.mjs                    # anything after it goes to Playwright
//
// Why this exists. A write-up is offered as a PDF only where the installation has a conversion
// service and that service is answering, and the ordinary browser run configures none, so the spec
// skips there and runs here. This script only tells the application where the service would be; the
// spec itself answers at that address, because what it has to show is what a person sees while
// nothing answers there, once something does, and when it goes away again.
//
// What answers is a stand-in that speaks the converter's protocol, not an office suite: whether a
// page is laid out well is the converter's business, and its image is a download of its own. What
// is tested here is this application's side — that the choice appears and disappears with the
// service, that the document built for this reader is what is sent, and that the PDF is what comes
// down.

import { spawnSync } from 'node:child_process';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import process from 'node:process';

const repoRoot = join(dirname(fileURLToPath(import.meta.url)), '..');

/** The settings of a run whose application looks for its converter on `port` of this machine. */
export function converterEnvironment(port) {
  if (!/^\d+$/.test(port)) throw new Error(`'${port}' is not a port number`);
  return {
    SILEXGIS_E2E_CONVERTER_PORT: port,
    SILEXGIS__Conversion__Enabled: 'true',
    SILEXGIS__Conversion__Url: `http://127.0.0.1:${port}`,
  };
}

if (process.argv[1] && fileURLToPath(import.meta.url) === process.argv[1]) {
  const run = spawnSync(
    process.execPath,
    [join(repoRoot, 'scripts', 'e2e.mjs'), 'write-up-pdf', '--project=desktop', ...process.argv.slice(2)],
    {
      stdio: 'inherit',
      env: { ...process.env, ...converterEnvironment(process.env.SILEXGIS_E2E_CONVERTER_PORT ?? '3094') },
    },
  );
  if (run.error) throw run.error;
  process.exit(run.status ?? 1);
}
