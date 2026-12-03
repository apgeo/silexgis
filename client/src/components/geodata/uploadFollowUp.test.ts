// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import i18n from '../../i18n';
import { geofileUploadLine, rasterUploadLine } from './uploadFollowUp.ts';

/**
 * The line an upload leaves under the drop zone. It was written once, when the server took the
 * file, and then said "import queued" beside a list that already read "Imported" — two statuses
 * for one file. It now follows the file's row in the list.
 */
describe('the line an upload leaves behind', () => {
  const t = i18n.t.bind(i18n);

  it('says a vector file is queued until the list says otherwise', () => {
    expect(geofileUploadLine(t, { id: 'g1', name: 'tracks' }, [])).toBe('tracks uploaded — import queued.');
    expect(geofileUploadLine(t, { id: 'g1', name: 'tracks' }, [{ id: 'g1', importStatus: 'importing', featureCount: 0 }])).toBe(
      'tracks uploaded — import queued.',
    );
  });

  it('says how many features a finished vector import gave, and that a failed one failed', () => {
    expect(geofileUploadLine(t, { id: 'g1', name: 'tracks' }, [{ id: 'g1', importStatus: 'imported', featureCount: 12 }])).toBe(
      'tracks imported — 12 features.',
    );
    expect(geofileUploadLine(t, { id: 'g1', name: 'tracks' }, [{ id: 'g1', importStatus: 'failed', featureCount: 0 }])).toBe(
      'tracks could not be imported — see its row below.',
    );
  });

  it('follows a raster map to ready or failed the same way', () => {
    expect(rasterUploadLine(t, { id: 'r1', name: 'sheet' }, [{ id: 'r1', status: 'processing' }])).toBe(
      'sheet uploaded — import queued.',
    );
    expect(rasterUploadLine(t, { id: 'r1', name: 'sheet' }, [{ id: 'r1', status: 'ready' }])).toBe('sheet is ready.');
    expect(rasterUploadLine(t, { id: 'r1', name: 'sheet' }, [{ id: 'r1', status: 'failed' }])).toBe(
      'sheet could not be imported — see its row below.',
    );
  });
});
