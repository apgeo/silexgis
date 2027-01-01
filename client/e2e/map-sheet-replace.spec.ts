// SPDX-License-Identifier: AGPL-3.0-or-later
import { readFileSync } from 'node:fs';
import { expect, type Page } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { confirmOk, login } from './helpers.ts';
import { apiJson, bearerToken } from './rastermapApi.ts';
import { uniquePng } from './png.ts';

/**
 * A map sheet's file replaced in place: the sheet keeps its id, its name and the place it was
 * given by hand, and is drawn again from the new file. A file of the other kind (a picture for a
 * PDF) is refused, and the row says why.
 *
 * Both documents are the generated pages the sheet suite uses; the second one carries a WGS 84
 * frame of its own, which a hand placement must still outrank. Neither is a map of anything.
 */

const SHEET = 'e2e-replace-sheet';

interface SheetDto {
  id: string;
  name: string;
  status: string;
  placementSource: string | null;
  hasEmbeddedPlacement: boolean;
  sourceFileId: string | null;
}

const fixture = (file: string) => readFileSync(`e2e/fixtures/${file}`);

async function openRasterTab(page: Page) {
  await page.goto('/geodata');
  await page.getByRole('tab', { name: 'Raster maps' }).click();
}

/** Every row of the name, removed — earlier aborted runs may have left some behind. */
async function deleteAll(page: Page) {
  const rows = page.getByRole('row', { name: new RegExp(`^${SHEET}\\b`) });
  for (let remaining = await rows.count(); remaining > 0; remaining--) {
    await rows.first().getByRole('button', { name: 'delete' }).click();
    await confirmOk(page, { exact: true });
    await expect(rows).toHaveCount(remaining - 1, { timeout: 15_000 });
  }
}

test('a sheet whose file is replaced keeps its id, name and hand placement', async ({ page, consoleErrors }) => {
  test.setTimeout(300_000);
  await login(page);
  await openRasterTab(page);
  await deleteAll(page);
  const token = await bearerToken(page);

  // A plain sheet, uploaded under a name of this suite's own.
  const uploading = page.waitForResponse(
    (r) => r.request().method() === 'POST' && new URL(r.url()).pathname === '/api/v1/georeferenced-maps',
  );
  await page
    .locator('input[type=file][accept=".tif,.tiff,.pdf,.png,.jpg,.jpeg"]')
    .setInputFiles({ name: `${SHEET}.pdf`, mimeType: 'application/pdf', buffer: fixture('e2e-sheet.pdf') });
  const created = (await (await uploading).json()) as SheetDto;
  const row = page.getByRole('row', { name: new RegExp(`^${SHEET}\\b`) }).first();
  await expect(row.getByText('Needs placement')).toBeVisible({ timeout: 60_000 });

  // Placed by hand, through the same route the placement editor saves with.
  await apiJson(page, token, 'PUT', `/api/v1/georeferenced-maps/${created.id}/placement`, {
    version: 1,
    transformation: 'affine',
    crs: 'EPSG:4326',
    gcps: [
      { u: 0, v: 0, x: 24.0, y: 45.502, label: 'NW' },
      { u: 1, v: 0, x: 24.004, y: 45.502, label: 'NE' },
      { u: 1, v: 1, x: 24.004, y: 45.5, label: 'SE' },
      { u: 0, v: 1, x: 24.0, y: 45.5, label: 'SW' },
    ],
  });
  // The list learns of a write made beside it only when it is read again.
  await openRasterTab(page);
  await expect(row.getByText('Ready')).toBeVisible({ timeout: 60_000 });

  // A picture is not a PDF: refused, and the row's message says what may replace what. The
  // refusal is the answer under test, so the browser's line about the failed request is too.
  consoleErrors.allow(/\/api\/v1\/georeferenced-maps\/[0-9a-f-]+\/source/, 'a picture is offered for a PDF on purpose');
  const replaceInput = row.locator('.ant-upload input[type=file]');
  await replaceInput.setInputFiles({ name: 'not-a-pdf.png', mimeType: 'image/png', buffer: uniquePng(64) });
  await expect(page.getByText('Replace a PDF with a PDF, and a picture with a picture.')).toBeVisible({
    timeout: 15_000,
  });

  // The new file: a page that carries a place of its own. The sheet is drawn again from it.
  const replacing = page.waitForResponse(
    (r) => r.request().method() === 'POST' && r.url().endsWith(`/api/v1/georeferenced-maps/${created.id}/source`),
  );
  await expect(row.getByRole('button', { name: 'Replace file…' })).toBeEnabled();
  await replaceInput.setInputFiles({
    name: 'e2e-geo-sheet.pdf',
    mimeType: 'application/pdf',
    buffer: fixture('e2e-geo-sheet.pdf'),
  });
  const replaced = await replacing;
  expect(replaced.status()).toBe(200);
  await expect(page.getByText('The sheet is being drawn from the new file.')).toBeVisible({ timeout: 15_000 });
  // Waited for where the sheet is kept, not in the row: until the list has been read again the row
  // still says "Ready" about the old file, and what the new one carries is known only once drawn.
  const readSheet = async () =>
    (await apiJson(page, token, 'GET', `/api/v1/georeferenced-maps/${created.id}`)) as SheetDto;
  await expect.poll(async () => (await readSheet()).status.toLowerCase(), { timeout: 90_000 }).toBe('ready');
  await expect(row.getByText('Ready')).toBeVisible({ timeout: 30_000 });

  const after = await readSheet();
  expect(after.id).toBe(created.id);
  expect(after.name).toBe(SHEET);
  expect(after.sourceFileId).not.toBe(created.sourceFileId);
  expect(after.hasEmbeddedPlacement).toBe(true);
  expect(after.placementSource).toBe('manual');
  await expect(page.getByRole('row', { name: new RegExp(`^${SHEET}\\b`) })).toHaveCount(1);

  await deleteAll(page);
});
