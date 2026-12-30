// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * Which mapped lines a structure rose is built from, in the order they are offered. The first is
 * what the server answers with when nothing is asked: a fault was mapped at the rock, while a
 * lineament was read off a picture, so the second joins only by choice.
 */
export const STRUCTURE_LINES = ['faults', 'lineaments', 'both'] as const;

export type StructureLines = (typeof STRUCTURE_LINES)[number];

/** The choice an answer says it was built from; one this build does not know reads as the default. */
export function structureLinesOf(value: string | null | undefined): StructureLines {
  return STRUCTURE_LINES.find((each) => each === value) ?? 'faults';
}
