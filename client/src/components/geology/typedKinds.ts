// SPDX-License-Identifier: AGPL-3.0-or-later
import type { TFunction } from 'i18next';
import {
  GEOPHYSICAL_ANOMALY_TYPE_CODE,
  GEOPHYSICAL_LINE_TYPE_CODE,
  LINEAMENT_TYPE_CODE,
} from '../../map/lineKindAppearance.ts';

const METHODS = ['ert', 'gpr', 'microgravity', 'seismic', 'magnetic', 'electromagnetic', 'other'];
const CONFIDENCE = ['certain', 'probable', 'possible'];

/**
 * The fields of the shipped kinds this module has words for, each with its closed list of values,
 * or null where the value is typed. A kind here shares its words with the others: a confidence
 * reads the same on a lineament and on an anomaly.
 */
export const TYPED_KIND_FIELDS: Readonly<Record<string, Readonly<Record<string, readonly string[] | null>>>> = {
  [LINEAMENT_TYPE_CODE]: {
    seen_on: ['hillshade', 'imagery', 'field', 'other'],
    confidence: CONFIDENCE,
    note: null,
  },
  [GEOPHYSICAL_LINE_TYPE_CODE]: {
    method: METHODS,
    surveyed_on: null,
    instrument: null,
    operator_note: null,
  },
  [GEOPHYSICAL_ANOMALY_TYPE_CODE]: {
    method: METHODS,
    interpretation: ['void', 'filled_void', 'fracture_zone', 'water', 'unclear'],
    depth_top_m: null,
    depth_bottom_m: null,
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
