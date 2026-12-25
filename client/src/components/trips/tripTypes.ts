// SPDX-License-Identifier: AGPL-3.0-or-later
import type { TFunction } from 'i18next';
import type { TripType } from '../../api/hooks.ts';

/**
 * The trip purposes this client ships wording for, with the English name each is installed
 * under. An installation may add its own rows, which are shown exactly as whoever added them
 * wrote them — one list, two sources of wording.
 *
 * The shipped codes are immutable on the server, so a code here always names the row it names.
 */
const INSTALLED_TRIP_TYPE_NAMES = {
  exploration: 'Exploration',
  survey: 'Survey / mapping',
  maintenance: 'Maintenance / rigging',
  training: 'Training',
  tourism: 'Tourism / visit',
  rescue: 'Rescue',
  science: 'Science',
  other: 'Other',
} as const;

export type SeededTripTypeCode = keyof typeof INSTALLED_TRIP_TYPE_NAMES;

export const SEEDED_TRIP_TYPE_CODES = Object.keys(INSTALLED_TRIP_TYPE_NAMES) as SeededTripTypeCode[];

export function isSeededTripTypeCode(code: string): code is SeededTripTypeCode {
  return (SEEDED_TRIP_TYPE_CODES as readonly string[]).includes(code);
}

/**
 * A shipped purpose still under its installed name reads in the caller's language; one an
 * administrator renamed, and a club's own, read as they were written, in either language.
 */
export function tripTypeLabel(type: Pick<TripType, 'code' | 'name'>, t: TFunction): string {
  return isSeededTripTypeCode(type.code) && type.name === INSTALLED_TRIP_TYPE_NAMES[type.code]
    ? t(`trips.typeValues.${type.code}`)
    : type.name;
}

/**
 * The label for the purpose a trip names, or null when it names none — or names one this caller's
 * copy of the vocabulary does not have yet, which is a list still loading rather than a purpose
 * worth inventing wording for.
 */
export function tripTypeLabelOf(
  tripTypeId: number | null | undefined,
  types: TripType[] | undefined,
  t: TFunction,
): string | null {
  if (tripTypeId == null) {
    return null;
  }

  const type = types?.find((row) => row.id === tripTypeId);
  return type ? tripTypeLabel(type, t) : null;
}
