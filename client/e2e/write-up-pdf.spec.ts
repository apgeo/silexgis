// SPDX-License-Identifier: AGPL-3.0-or-later
import { readFileSync } from 'node:fs';
import { expect, type Page } from '@playwright/test';
import { asPerson, localDay, tripBody, tryAsPerson } from './arrange.ts';
import { test } from './consoleGuard.ts';
import { CONVERTED, noConverterBecause, startConverter } from './converter.ts';
import { gotoRoute, login } from './helpers.ts';
import { flatPng } from './reportMap.ts';

test.skip(noConverterBecause !== null, noConverterBecause ?? '');

/** Opens a write-up's page afresh until it offers a PDF: the application looks twice a minute. */
async function openUntilOffered(page: Page, path: string, reportId: string, buttonId: string) {
  await expect(async () => {
    await gotoRoute(page, path);
    await expect(page.getByTestId(reportId)).toBeVisible({ timeout: 15_000 });
    await expect(page.getByTestId(buttonId)).toBeVisible({ timeout: 3_000 });
  }).toPass({ timeout: 90_000, intervals: [5_000] });
}

/** Presses a PDF button and answers with the file that comes down. */
async function pressForPdf(page: Page, buttonId: string) {
  const arriving = page.waitForEvent('download');
  await page.getByTestId(buttonId).click();
  const file = await arriving;
  return { name: file.suggestedFilename(), bytes: readFileSync(await file.path()) };
}

/**
 * A write-up as a PDF, from the reader's side: not offered while the installation's converter does
 * not answer, offered once it does, downloaded for a trip and for a camp, and — when the converter
 * goes away under an open page — refused in words that say what to do instead.
 */
test('a write-up is offered as a PDF while the converter answers, and comes down as one', async ({
  page,
  consoleErrors,
}) => {
  test.setTimeout(240_000);
  // The background of the map a trip's download carries, so that no real tile server is asked.
  const tile = flatPng(256, [118, 168, 208]);
  await page.route('**://tile.openstreetmap.org/**', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'image/png',
      headers: { 'access-control-allow-origin': '*' },
      body: tile,
    }),
  );

  await login(page);
  const stamp = Date.now();
  const trip = await asPerson<{ id: string }>(
    page, 'POST', '/api/v1/trip-logs/', tripBody(`E2E Portable Trip ${stamp}`, localDay(-3)));
  const camp = await asPerson<{ id: string }>(page, 'POST', '/api/v1/expeditions/', {
    name: `E2E Portable Camp ${stamp}`,
    startDate: localDay(-5),
    visibility: 'authenticated',
  });
  let converter: Awaited<ReturnType<typeof startConverter>> | undefined;
  try {
    // Configured, and nothing answering there: the page is whole, and says nothing of a PDF.
    const asked = page.waitForResponse((response) => response.url().includes('/api/v1/files/config'));
    await gotoRoute(page, `/trip-logs/${trip.id}/report`);
    await expect(page.getByTestId('trip-report')).toBeVisible({ timeout: 30_000 });
    expect(((await (await asked).json()) as { conversionAvailable: boolean }).conversionAvailable).toBe(false);
    await expect(page.getByTestId('trip-report-download')).toBeVisible();
    await expect(page.getByTestId('trip-report-download-pdf')).toHaveCount(0);

    converter = await startConverter();
    await openUntilOffered(page, `/trip-logs/${trip.id}/report`, 'trip-report', 'trip-report-download-pdf');

    const tripPdf = await pressForPdf(page, 'trip-report-download-pdf');
    expect(tripPdf.name).toMatch(/^Trip report - E2E Portable Trip .+\.pdf$/);
    expect(tripPdf.bytes.equals(CONVERTED)).toBe(true);
    // What was laid out is the document this application built, under a name saying what it is.
    expect(converter.sent).toHaveLength(1);
    expect(converter.sent[0].name).toMatch(/\.docx/);
    expect(converter.sent[0].isPackage).toBe(true);

    await openUntilOffered(
      page, `/expeditions/${camp.id}/report`, 'expedition-report', 'expedition-report-download-pdf');
    const campPdf = await pressForPdf(page, 'expedition-report-download-pdf');
    expect(campPdf.name).toMatch(/^expedition-report-.+\.pdf$/);
    expect(campPdf.bytes.equals(CONVERTED)).toBe(true);
    expect(converter.sent).toHaveLength(2);

    // Gone under an open page: the button was honest when the page was opened, and pressing it
    // now says what happened and what else there is.
    await converter.stop();
    converter = undefined;
    consoleErrors.allow(/503/, 'the converter is stopped by this test, so the PDF it asks for is refused');
    await page.getByTestId('expedition-report-download-pdf').click();
    await expect(page.locator('.ant-message-notice')).toContainText('download the Word document', {
      ignoreCase: true,
      timeout: 30_000,
    });
  } finally {
    await converter?.stop();
    await tryAsPerson(page, 'DELETE', `/api/v1/trip-logs/${trip.id}`);
    await tryAsPerson(page, 'DELETE', `/api/v1/expeditions/${camp.id}`);
  }
});
