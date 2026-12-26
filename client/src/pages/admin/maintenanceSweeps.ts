// SPDX-License-Identifier: AGPL-3.0-or-later
import type { MaintenanceSweepKind } from '../../api/hooks/maintenance.ts';

/**
 * Each sweep's wording, under `maintenance.sweeps.<key>`. Looked up through this table rather
 * than written out at the call, so it is exported for the check that both locales carry every key.
 */
export const MAINTENANCE_SWEEP_TEXT_KEYS: Record<MaintenanceSweepKind, string> = {
  'text-extraction-backfill': 'textExtraction',
  'document-conversion-backfill': 'documentConversion',
  'photo-geo-backfill': 'photoGeo',
  'survey-reading-backfill': 'surveyReading',
  'survey-leg-dates-backfill': 'surveyLegDates',
  'karst-reference-backfill': 'karstReference',
};
