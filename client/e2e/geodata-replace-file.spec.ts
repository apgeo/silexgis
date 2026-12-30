// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect, type Page } from '@playwright/test';
import { asPerson } from './arrange.ts';
import { test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';
import { bearerToken } from './rastermapApi.ts';

/** A GeoJSON file of invented points, one for each name. */
const pointsFile = (...names: string[]) =>
  Buffer.from(
    JSON.stringify({
      type: 'FeatureCollection',
      features: names.map((name, i) => ({
        type: 'Feature',
        properties: { name },
        geometry: { type: 'Point', coordinates: [22.4 + i / 100, 45.4] },
      })),
    }),
  );

interface Layer {
  id: string;
  name: string;
  importStatus: string;
  featureCount: number;
}

async function uploadLayer(page: Page, fileName: string): Promise<string> {
  const upload = await page.request.post('/api/v1/geofiles', {
    headers: { Authorization: `Bearer ${await bearerToken(page)}` },
    multipart: { file: { name: fileName, mimeType: 'application/octet-stream', buffer: pointsFile('Invented point') } },
  });
  expect(upload.status(), await upload.text()).toBe(201);
  return ((await upload.json()) as { id: string }).id;
}

/**
 * Replacing the file of a layer from the list of vector files, through the whole server: a file of
 * another format is refused in words and changes nothing, one that cannot be read leaves the layer as
 * it was and says so beside it, and a newer file of the same format is read into the same layer, which
 * keeps its name and its place in the list.
 */
test('a layer takes a newer file and stays the same layer', async ({ page, consoleErrors }) => {
  test.setTimeout(180_000);
  consoleErrors.allow(/status of 400/, 'a file of another format is sent on purpose, to read the words it is refused with');
  const name = `e2e-replace-${Date.now()}`;
  await login(page);
  const id = await uploadLayer(page, `${name}.geojson`);
  const layer = () => asPerson<Layer>(page, 'GET', `/api/v1/geofiles/${id}`);
  try {
    await expect.poll(async () => (await layer()).importStatus, { timeout: 60_000 }).toBe('imported');
    const before = await layer();
    expect(before.featureCount).toBe(1);

    await gotoRoute(page, '/geodata');
    await page.getByPlaceholder('Search by name…').fill(name);
    const row = page.locator('.ant-table-tbody tr.ant-table-row');
    await expect(row).toHaveCount(1, { timeout: 30_000 });
    const button = page.getByTestId(`geodata-replace-file-${id}`);
    const input = row.locator('input[type="file"]');

    // Another format: refused in words, and the layer keeps what it shows.
    await input.setInputFiles({
      name: 'track.gpx',
      mimeType: 'application/gpx+xml',
      buffer: Buffer.from('<?xml version="1.0"?><gpx version="1.1" creator="e2e" xmlns="http://www.topografix.com/GPX/1/1"><wpt lat="45.4" lon="22.4"/></gpx>'),
    });
    const dialog = page.getByTestId('replace-layer-dialog');
    await expect(dialog).toContainText('track.gpx');
    await expect(dialog).toContainText(before.name);
    await expect(page.getByTestId('replace-layer-audience')).toContainText('Only its owner sees this layer');
    await page.getByTestId('replace-layer-confirm').click();
    await expect(page.getByTestId('replace-layer-failure')).toContainText('format', { timeout: 15_000 });
    await page.getByRole('dialog').getByRole('button', { name: 'Cancel' }).click();
    await expect(dialog).toHaveCount(0);
    expect((await layer()).featureCount).toBe(1);

    // The same format, but nothing in it to draw: the layer stays on the map as it was, and says so.
    await expect(button).toBeEnabled();
    await input.setInputFiles({ name: 'empty.geojson', mimeType: 'application/geo+json', buffer: pointsFile() });
    await page.getByTestId('replace-layer-confirm').click();
    await expect(page.getByTestId(`geodata-replacement-${id}`)).toHaveText('The new file was not taken', { timeout: 60_000 });
    const kept = await layer();
    expect(kept.importStatus).toBe('imported');
    expect(kept.featureCount).toBe(1);

    // The same format: read into this layer.
    await expect(button).toBeEnabled();
    await input.setInputFiles({
      name: 'newer.geojson',
      mimeType: 'application/geo+json',
      buffer: pointsFile('Invented point', 'Second point', 'Third point'),
    });
    await page.getByTestId('replace-layer-confirm').click();
    await expect(page.getByText(`The new file of ${before.name} is being read.`, { exact: false }).last()).toBeVisible({ timeout: 15_000 });
    await expect.poll(async () => (await layer()).featureCount, { timeout: 60_000 }).toBe(3);
    const after = await layer();
    expect(after.name).toBe(before.name);
    expect(after.importStatus).toBe('imported');
    await expect(row).toHaveCount(1);
  } finally {
    await asPerson(page, 'DELETE', `/api/v1/geofiles/${id}`).catch(() => undefined);
  }
});
