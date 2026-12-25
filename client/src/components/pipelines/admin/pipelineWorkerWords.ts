// SPDX-License-Identifier: AGPL-3.0-or-later
import type { useTranslation } from 'react-i18next';
import { ApiError } from '../../../api/client.ts';
import type { PipelineWorker } from '../../../api/hooks/pipelineWorkers.ts';

type Translate = ReturnType<typeof useTranslation>['t'];

const known = <T extends string>(list: readonly T[], value: string): value is T => (list as readonly string[]).includes(value);

/** Every state a build worker is shown in, each with its words. */
export const WORKER_STATES = ['online', 'onDemand', 'quiet', 'off', 'withdrawn'] as const;
export type WorkerState = (typeof WORKER_STATES)[number];

export const WORKER_STATE_COLOURS: Record<WorkerState, string | undefined> = {
  online: 'green',
  onDemand: 'blue',
  quiet: undefined,
  off: 'orange',
  withdrawn: 'red',
};

/** What a worker can be let do, each with its words; what a newer server names besides is shown as it names it. */
export const WORKER_CAPABILITIES = ['therion'] as const;

/** The reasons about a worker itself: true of it now, whatever build is waiting. */
export const WORKER_OWN_REASONS = [
  'disabled',
  'capability_not_allowed',
  'step_type_not_announced',
  'sandbox_not_attested',
  'sandbox_unmet',
  'operator_missing',
] as const;

/** The reasons about particular builds, met when the worker last asked for one. */
export const WORKER_BUILD_REASONS = ['limits_too_small', 'operator_may_not_hold', 'exact_locations_off', 'busy'] as const;

/**
 * The state of a worker that is not withdrawn and is switched on, from what it last did. One that is
 * started when there is work is not amiss for being silent.
 */
export function callingState(worker: { online: boolean; onDemand: boolean }): WorkerState {
  return worker.online ? 'online' : worker.onDemand ? 'onDemand' : 'quiet';
}

export function workerState(worker: PipelineWorker): WorkerState {
  return worker.revokedAt ? 'withdrawn' : worker.enabled ? callingState(worker) : 'off';
}

/** A capability in words; as the server names it where this client has none. */
export function capabilityText(capability: string, t: Translate): string {
  return known(WORKER_CAPABILITIES, capability) ? t(`pipelineWorkers.capability.${capability}`) : capability;
}

/** A reason in a sentence; the code itself where this client has none for it. */
export function reasonText(reason: string, t: Translate): string {
  return known(WORKER_OWN_REASONS, reason) || known(WORKER_BUILD_REASONS, reason)
    ? t(`pipelineWorkers.reason.${reason}`)
    : reason;
}

/**
 * Why a worker is not offered builds, each reason once: those that hold of the worker now, and those
 * its last request met. The second list is as old as that request, so a reason about the worker
 * itself that no longer holds is left out of it — it was put right since. A worker that is off or
 * withdrawn has its state to say so, and nothing here.
 */
export function notOfferedReasons(worker: PipelineWorker): { reason: string; count: number | null }[] {
  if (worker.revokedAt || !worker.enabled) {
    return [];
  }
  const now = [...new Set(worker.offers.filter((offer) => !offer.offered && offer.reason).map((offer) => offer.reason!))];
  const counts = new Map(worker.notOffered.map((left) => [left.reason, left.count]));
  return [
    ...now.map((reason) => ({ reason, count: counts.get(reason) ?? null })),
    ...worker.notOffered.filter((left) => !known(WORKER_OWN_REASONS, left.reason) && !now.includes(left.reason)),
  ];
}

/** What a change can open to a worker's machine that was closed to it before, each with its words. */
export const WORKER_OPENINGS = ['protected', 'operator', 'capability'] as const;
export type WorkerOpening = (typeof WORKER_OPENINGS)[number];

/**
 * What a worker's machine may be sent now that it could not be sent before: caves under location
 * protection, what another person may open, another kind of work. A token handed out before such a
 * change opens all of it, to whoever holds it.
 *
 * Stating that the machine runs the shipped set-up is not one of them, though nothing is offered
 * without it: it is the last step of setting a machine up with the token just handed out, and
 * widens nothing about whose files or which caves that token was meant for.
 */
export function openings(before: PipelineWorker, now: PipelineWorker): WorkerOpening[] {
  return [
    ...(now.exactLocations && !before.exactLocations ? (['protected'] as const) : []),
    ...(now.operator && now.operator.id !== before.operator?.id ? (['operator'] as const) : []),
    ...(now.capabilities.some((capability) => !before.capabilities.includes(capability)) ? (['capability'] as const) : []),
  ];
}

/** What the server can refuse an act on a worker with, in words. */
export const WORKER_REFUSAL_KEYS: Record<string, string> = {
  'pipeline_worker.not_found': 'pipelineWorkers.refusals.notFound',
  'pipeline_worker.name_taken': 'pipelineWorkers.refusals.nameTaken',
  'pipeline_worker.capability_unknown': 'pipelineWorkers.refusals.capabilityUnknown',
  'pipeline_worker.operator_unknown': 'pipelineWorkers.refusals.operatorUnknown',
  'pipeline_worker.operator_forbidden': 'pipelineWorkers.refusals.operatorForbidden',
  'pipeline_worker.exact_locations_forbidden': 'pipelineWorkers.refusals.exactLocationsForbidden',
};

export function workerRefusalText(error: unknown, t: Translate): string {
  const key = error instanceof ApiError && error.code ? WORKER_REFUSAL_KEYS[error.code] : undefined;
  return key ? t(key) : t('common.saveFailed');
}
