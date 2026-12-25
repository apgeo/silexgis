// SPDX-License-Identifier: AGPL-3.0-or-later
import { ApiError } from '../client.ts';

/**
 * Asks a question that is cut at the reader's own day, and asks it again without naming that day
 * where the server will not have it.
 *
 * The server takes a day within one of its own, which is every day it can be anywhere on earth. A
 * device refused is a device whose date is wrong, and a list its owner cannot read until they
 * correct their clock is worse than a list cut at the server's day.
 */
export async function withCallerDay<P extends { today?: string }, T>(
  params: P,
  ask: (params: P) => Promise<T>,
): Promise<T> {
  try {
    return await ask(params);
  } catch (error) {
    if (params.today !== undefined && error instanceof ApiError && error.code === 'caller_day.out_of_range') {
      return ask({ ...params, today: undefined });
    }
    throw error;
  }
}
