// SPDX-License-Identifier: AGPL-3.0-or-later
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';
import {
  formatTripDates,
  formatUndergroundTime,
  isMultiDay,
  parseTripDay,
  tripDateEndForWrite,
  undergroundMinutes,
} from './tripDates.ts';

describe('trip dates', () => {
  it('reads a calendar day as that day wherever the reader is', () => {
    // The zone matters: parsed as an instant, "2026-03-14" is UTC midnight, which is the 13th
    // for every reader west of Greenwich. The day is a day, not a moment.
    const day = parseTripDay('2026-03-14');
    expect(day.getFullYear()).toBe(2026);
    expect(day.getMonth()).toBe(2);
    expect(day.getDate()).toBe(14);
    expect(formatTripDates('2026-03-14', null, 'en-GB')).toBe('14/03/2026');
  });

  it('reads a single-day trip as a date and a multi-day trip as a range', () => {
    expect(formatTripDates('2026-03-14', null, 'en-GB')).toBe('14/03/2026');
    expect(formatTripDates('2026-03-14', '2026-03-16', 'en-GB')).toBe('14/03/2026 – 16/03/2026');
  });

  it('does not make a range out of a trip that started and ended on the same day', () => {
    expect(isMultiDay('2026-03-14', '2026-03-14')).toBe(false);
    expect(isMultiDay('2026-03-14', null)).toBe(false);
    expect(isMultiDay('2026-03-14', '2026-03-15')).toBe(true);
    expect(formatTripDates('2026-03-14', '2026-03-14', 'en-GB')).toBe('14/03/2026');
  });
});

interface DurationCase {
  name: string;
  tripDate: string;
  tripDateEnd: string | null;
  entry: string | null;
  exit: string | null;
  minutes: number | null;
}

/**
 * The server derives the same figure for its totals, and this one is shown while a trip is still
 * being written. The cases are the server's own test cases, read from where they stand: a rule
 * changed on one side alone fails here or there.
 */
const durationCases = JSON.parse(
  readFileSync(
    path.resolve(process.cwd(), '../server/tests/SilexGis.Domain.Tests/TripDurationCases.json'),
    'utf8',
  ),
) as DurationCase[];

describe('underground time', () => {
  it('has cases to agree on', () => {
    expect(durationCases.length).toBeGreaterThan(10);
  });

  it.each(durationCases)('agrees with the server on $name', (trip) => {
    expect(undergroundMinutes(trip.tripDate, trip.tripDateEnd, trip.entry, trip.exit)).toBe(
      trip.minutes,
    );
  });

  it('writes the length beside the two times', () => {
    expect(formatUndergroundTime('2026-03-14', null, '09:00:00', '17:30:00')).toBe(
      '09:00 – 17:30 (8h 30m)',
    );
    expect(formatUndergroundTime('2026-03-14', '2026-03-15', '09:00:00', '15:00:00')).toBe(
      '09:00 – 15:00 (30h 0m)',
    );
  });

  it('shows the times but derives no length when the pair cannot give one', () => {
    expect(formatUndergroundTime('2026-03-14', null, null, '17:30:00')).toBe('— – 17:30');
    expect(formatUndergroundTime('2026-03-14', null, '09:00:00', null)).toBe('09:00 – —');
    expect(formatUndergroundTime('2026-03-14', null, null, null)).toBeNull();
    expect(formatUndergroundTime('2026-03-16', '2026-03-14', '09:00:00', '17:00:00')).toBe(
      '09:00 – 17:00',
    );
  });
});

describe('the end date as it is stored', () => {
  it('stores nothing when the picked range is one day', () => {
    expect(tripDateEndForWrite('2026-03-14', '2026-03-14')).toBeNull();
    expect(tripDateEndForWrite('2026-03-14', null)).toBeNull();
  });

  it('stores the end of a range that ran on', () => {
    expect(tripDateEndForWrite('2026-03-14', '2026-03-16')).toBe('2026-03-16');
  });
});
