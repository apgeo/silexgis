// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import { auditRecordRoute } from './auditRecordRoute.ts';

describe('auditRecordRoute', () => {
  it('opens a cave on the cave page and any other feature on the feature page', () => {
    expect(auditRecordRoute('Feature:Cave', 'c1')).toBe('/caves/c1');
    expect(auditRecordRoute('Feature:CaveEntrance', 'e1')).toBe('/features/e1');
    expect(auditRecordRoute('Feature:Generic', 'g1')).toBe('/features/g1');
  });

  it('opens trips, camps, events and documents on their own pages', () => {
    expect(auditRecordRoute('TripLog', 't1')).toBe('/trip-logs/t1');
    expect(auditRecordRoute('Expedition', 'x1')).toBe('/expeditions/x1');
    expect(auditRecordRoute('Event', 'v1')).toBe('/events/v1');
    expect(auditRecordRoute('Document', 'd1')).toBe('/documents/d1');
  });

  it('offers no page for a kind that has none, or a row with no record', () => {
    expect(auditRecordRoute('FeatureLink', 'l1')).toBeNull();
    expect(auditRecordRoute('StorageReclaimGroup', 'expiredUploads')).toBeNull();
    expect(auditRecordRoute(null, 'x')).toBeNull();
    expect(auditRecordRoute('TripLog', null)).toBeNull();
  });
});
