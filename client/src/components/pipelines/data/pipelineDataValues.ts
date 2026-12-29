// SPDX-License-Identifier: AGPL-3.0-or-later

/** The filters of a survey data tab: each state a row can be in, and all of them. */
export const EVIDENCE_FILTERS = ['open', 'bound', 'ignored', 'gone', 'all'] as const;

export type EvidenceFilterChoice = (typeof EVIDENCE_FILTERS)[number];

/** Why an entrance bound to a station cannot be moved to it, as the server answers it. */
export const MOVE_REFUSALS = ['no_right', 'not_georeferenced', 'station_gone'] as const;

export type MoveRefusal = (typeof MOVE_REFUSALS)[number];

/** The rungs of a name's match that are not the whole name, so the reader is told which one matched. */
export const WEAK_RUNGS = ['givenAndInitial', 'initialAndSurname', 'givenName'] as const;

export type WeakRung = (typeof WEAK_RUNGS)[number];

/** Whether a rung the server answered is one of the weak ones. */
export function isWeakRung(rung: string | null | undefined): rung is WeakRung {
  return (WEAK_RUNGS as readonly string[]).includes(rung ?? '');
}
