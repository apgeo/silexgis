// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * The reference of a failed request: the first eight digits of the trace id the server wrote into
 * its answer. A person can read it out, and whoever looks after the installation finds the request
 * by it in the activity log and in the server's own log.
 */
export function referenceOf(traceId: string | null | undefined): string | null {
  // The server writes it the way it travels between services, `00-<trace>-<span>-<flags>`; the
  // activity log gives the trace alone.
  const trace = traceId?.split('-').find((part) => part.length === 32) ?? traceId;
  return trace && /^[0-9a-f]{8}/.test(trace) ? trace.slice(0, 8) : null;
}

/** The reference a caught failure carries, when it is a refusal the server wrote one into. */
export function referenceOfError(error: unknown): string | null {
  const problem = (error as { problem?: { traceId?: unknown } } | null | undefined)?.problem;
  return typeof problem?.traceId === 'string' ? referenceOf(problem.traceId) : null;
}

/**
 * How long after a request failed a message may still be about it. A message is shown in the same
 * turn the answer is read in, so this only has to outlast a slow machine; longer, and it would put
 * a background read's reference on a message about something else.
 */
const STILL_ABOUT_IT_MS = 1000;

let latest: { reference: string; at: number } | null = null;

/** Keeps the reference of a failure's body for the message about to be shown for it. */
export function noteFailure(status: number, body: unknown): void {
  // A sign-in that ran out is renewed or announced by the shell, and is not kept in the log.
  if (status < 400 || status === 401) {
    return;
  }
  const reference = referenceOfError({ problem: body as { traceId?: unknown } });
  latest = reference ? { reference, at: Date.now() } : null;
}

/** The same for an answer still to be read; leaves its body for the caller. */
export async function noteFailedResponse(response: Response): Promise<void> {
  // Asked for rather than assumed: an answer that did not come from the browser's own transport
  // may be no more than a status and a body.
  if (response.ok || typeof response.clone !== 'function') {
    return;
  }
  if (!response.headers?.get('Content-Type')?.includes('json')) {
    noteFailure(response.status, undefined);
    return;
  }
  try {
    noteFailure(response.status, await response.clone().json());
  } catch {
    // Not the problem it said it was: a message without a reference, never a failure of its own.
  }
}

/** The reference for a message being shown now, given once: the next message is about something else. */
export function takeReference(): string | null {
  const noted = latest;
  latest = null;
  return noted && Date.now() - noted.at <= STILL_ABOUT_IT_MS ? noted.reference : null;
}
