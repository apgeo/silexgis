// SPDX-License-Identifier: AGPL-3.0-or-later
import type { TFunction } from 'i18next';

/**
 * What an upload's line under the drop zone says once the server has the file. The import runs
 * in the background, so "queued" is only true until the file's row in the list moves on; the
 * line follows that row, rather than keeping a status the table beside it already contradicts.
 * A file not on the page being looked at (another page, or filtered out) stays "queued": nothing
 * on screen says otherwise.
 */
export function geofileUploadLine(
  t: TFunction,
  created: { id?: string; name: string },
  rows: readonly { id: string; importStatus: string; featureCount: number }[] | undefined,
): string {
  const row = rows?.find((r) => r.id === created.id);
  if (row?.importStatus === 'imported') {
    return t('geodata.uploadImported', { name: created.name, count: row.featureCount });
  }
  if (row?.importStatus === 'failed') {
    return t('geodata.uploadImportFailed', { name: created.name });
  }
  return t('geodata.uploadQueued', { name: created.name });
}

/** The same for a raster map, whose preparation ends ready, unplaced or failed. */
export function rasterUploadLine(
  t: TFunction,
  created: { id?: string; name: string },
  rows: readonly { id: string; status: string }[] | undefined,
): string {
  const row = rows?.find((r) => r.id === created.id);
  switch (row?.status) {
    case 'ready':
      return t('geodata.uploadReady', { name: created.name });
    case 'unplaced':
      return t('geodata.uploadUnplaced', { name: created.name });
    case 'failed':
      return t('geodata.uploadImportFailed', { name: created.name });
    default:
      return t('geodata.uploadQueued', { name: created.name });
  }
}
