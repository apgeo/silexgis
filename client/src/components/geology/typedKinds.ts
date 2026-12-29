// SPDX-License-Identifier: AGPL-3.0-or-later
import type { TFunction } from 'i18next';
import { LINEAMENT_TYPE_CODE } from '../../map/lineKindAppearance.ts';

const CONFIDENCE = ['certain', 'probable', 'possible'];

/**
 * The fields of the shipped kinds this module has words for, each with its closed list of values,
 * or null where the value is typed.
 */
export const TYPED_KIND_FIELDS: Readonly<Record<string, Readonly<Record<string, readonly string[] | null>>>> = {
  [LINEAMENT_TYPE_CODE]: {
    seen_on: ['hillshade', 'imagery', 'field', 'other'],
    confidence: CONFIDENCE,
    note: null,
  },
};

/** The words for a field of one of these kinds, or null when it is not one this build ships. */
export function typedKindFieldLabel(t: TFunction, typeCode: string | null | undefined, field: string): string | null {
  const fields = typeCode ? TYPED_KIND_FIELDS[typeCode] : undefined;
  return fields && field in fields ? t(`typedKinds.fields.${field}`) : null;
}

/** The words for a stored code of one of these kinds, or null when it is not one this build ships. */
export function typedKindValueLabel(
  t: TFunction,
  typeCode: string | null | undefined,
  field: string,
  value: string,
): string | null {
  const values = typeCode ? TYPED_KIND_FIELDS[typeCode]?.[field] : undefined;
  return values?.includes(value) ? t(`typedKinds.${field}.${value}`) : null;
}
