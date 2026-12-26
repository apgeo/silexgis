// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * How many related items of each kind one step brings in before "+N more". The largest choice is
 * the most the server answers in one request.
 */
export const NEIGHBOUR_LIMITS = [10, 20, 40, 100, 200] as const;

export type NeighbourLimit = (typeof NEIGHBOUR_LIMITS)[number];

export const DEFAULT_NEIGHBOUR_LIMIT: NeighbourLimit = 40;

export const isNeighbourLimit = (value: unknown): value is NeighbourLimit =>
  (NEIGHBOUR_LIMITS as readonly unknown[]).includes(value);
