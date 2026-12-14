// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ActivityKind } from '../../api/hooks.ts';
import type { components } from '../../api/schema';

export type ActivityClient = components['schemas']['ActivityClient'];
export type ActivityOutcome = 'succeeded' | 'refused' | 'failed';
export type ActivitySort = 'newest' | 'oldest' | 'slowest';
export type ActivityGrouping = 'user' | 'kind' | 'operation' | 'day' | 'target' | 'client';

/** What the activity page is filtered by. Kept in the address, so a filtered view is a link. */
export interface ActivityView {
  from?: string;
  to?: string;
  user?: string;
  visitors?: boolean;
  kinds: ActivityKind[];
  operation?: string;
  target?: string;
  targetId?: string;
  outcome?: ActivityOutcome;
  reference?: string;
  session?: number;
  client?: ActivityClient;
  changeSet?: string;
  sort: ActivitySort;
  /** When set the page counts acts by this property instead of listing them. */
  by?: ActivityGrouping;
}

/** Every kind of act, with the label it is shown under. The order is the order of the filter. */
export const ACTIVITY_KIND_KEYS: Record<ActivityKind, string> = {
  action: 'activityLog.kinds.action',
  signedIn: 'activityLog.kinds.signedIn',
  signInFailed: 'activityLog.kinds.signInFailed',
  signedOut: 'activityLog.kinds.signedOut',
  export: 'activityLog.kinds.export',
  refused: 'activityLog.kinds.refused',
  failed: 'activityLog.kinds.failed',
  job: 'activityLog.kinds.job',
  browserError: 'activityLog.kinds.browserError',
  pageOpened: 'activityLog.kinds.pageOpened',
  sensitiveRead: 'activityLog.kinds.sensitiveRead',
  visit: 'activityLog.kinds.visit',
  search: 'activityLog.kinds.search',
};

export const ACTIVITY_KIND_COLORS: Record<ActivityKind, string> = {
  action: 'blue',
  signedIn: 'green',
  signInFailed: 'orange',
  signedOut: 'default',
  export: 'purple',
  refused: 'orange',
  failed: 'red',
  job: 'cyan',
  browserError: 'red',
  pageOpened: 'default',
  sensitiveRead: 'gold',
  visit: 'default',
  search: 'geekblue',
};

export const ACTIVITY_CLIENT_KEYS: Record<ActivityClient, string> = {
  web: 'activityLog.clients.web',
  speleoLoc: 'activityLog.clients.speleoLoc',
  topoDroid: 'activityLog.clients.topoDroid',
  accessKey: 'activityLog.clients.accessKey',
  server: 'activityLog.clients.server',
  other: 'activityLog.clients.other',
};

export const ACTIVITY_DEVICE_KEYS: Record<components['schemas']['ActivityDeviceClass'], string> = {
  desktop: 'activityLog.devices.desktop',
  phone: 'activityLog.devices.phone',
  tablet: 'activityLog.devices.tablet',
  other: 'activityLog.devices.other',
};

export const ACTIVITY_OUTCOME_KEYS: Record<ActivityOutcome, string> = {
  succeeded: 'activityLog.outcomes.succeeded',
  refused: 'activityLog.outcomes.refused',
  failed: 'activityLog.outcomes.failed',
};

export const ACTIVITY_SORT_KEYS: Record<ActivitySort, string> = {
  newest: 'activityLog.sorts.newest',
  oldest: 'activityLog.sorts.oldest',
  slowest: 'activityLog.sorts.slowest',
};

export const ACTIVITY_GROUPING_KEYS: Record<ActivityGrouping, string> = {
  user: 'activityLog.groupings.user',
  kind: 'activityLog.groupings.kind',
  operation: 'activityLog.groupings.operation',
  day: 'activityLog.groupings.day',
  target: 'activityLog.groupings.target',
  client: 'activityLog.groupings.client',
};

const isKind = (value: string): value is ActivityKind => Object.hasOwn(ACTIVITY_KIND_KEYS, value);
const isClient = (value: string): value is ActivityClient => Object.hasOwn(ACTIVITY_CLIENT_KEYS, value);
const isOutcome = (value: string): value is ActivityOutcome => Object.hasOwn(ACTIVITY_OUTCOME_KEYS, value);
const isSort = (value: string): value is ActivitySort => Object.hasOwn(ACTIVITY_SORT_KEYS, value);
const isGrouping = (value: string): value is ActivityGrouping => Object.hasOwn(ACTIVITY_GROUPING_KEYS, value);

const text = (params: URLSearchParams, name: string) => params.get(name)?.trim() || undefined;

/**
 * The view an address names. A value the page could not have written — an unknown kind, a session
 * that is not a number — is dropped rather than sent, so a hand-edited link opens a wider view
 * instead of a refusal.
 */
export function viewFromParams(params: URLSearchParams): ActivityView {
  const session = Number(params.get('session'));
  const client = text(params, 'client');
  const outcome = text(params, 'outcome');
  const sort = text(params, 'sort');
  const by = text(params, 'by');
  return {
    from: text(params, 'from'),
    to: text(params, 'to'),
    user: text(params, 'user'),
    visitors: params.get('visitors') === 'true' || undefined,
    kinds: (params.get('kind') ?? '').split(',').filter(isKind),
    operation: text(params, 'operation'),
    target: text(params, 'target'),
    targetId: text(params, 'targetId'),
    outcome: outcome && isOutcome(outcome) ? outcome : undefined,
    reference: text(params, 'reference'),
    session: Number.isSafeInteger(session) && session > 0 ? session : undefined,
    client: client && isClient(client) ? client : undefined,
    changeSet: text(params, 'changeSet'),
    sort: sort && isSort(sort) ? sort : 'newest',
    by: by && isGrouping(by) ? by : undefined,
  };
}

/** The address of a view: only what narrows it, so the plain page has a plain address. */
export function paramsFromView(view: ActivityView): URLSearchParams {
  const params = new URLSearchParams();
  const put = (name: string, value: string | number | boolean | undefined) => {
    if (value !== undefined && value !== '' && value !== false) {
      params.set(name, String(value));
    }
  };
  put('from', view.from);
  put('to', view.to);
  put('user', view.user);
  put('visitors', view.visitors);
  put('kind', view.kinds.join(','));
  put('operation', view.operation);
  put('target', view.target);
  put('targetId', view.targetId);
  put('outcome', view.outcome);
  put('reference', view.reference);
  put('session', view.session);
  put('client', view.client);
  put('changeSet', view.changeSet);
  put('sort', view.sort === 'newest' ? undefined : view.sort);
  put('by', view.by);
  return params;
}

/** The filters as the server's list and summary read them. */
export function serverFilter(view: ActivityView) {
  return {
    From: view.from,
    To: view.to,
    User: view.user,
    Visitors: view.visitors,
    Kind: view.kinds.length > 0 ? view.kinds.join(',') : undefined,
    Operation: view.operation,
    Target: view.target,
    TargetId: view.targetId,
    Outcome: view.outcome,
    Reference: view.reference,
    Session: view.session,
    Client: view.client,
    ChangeSet: view.changeSet,
  };
}

/** Whether anything narrows the view beyond its order and grouping. */
export function isNarrowed(view: ActivityView): boolean {
  const { sort: _sort, by: _by, kinds, ...rest } = view;
  return kinds.length > 0 || Object.values(rest).some((value) => value !== undefined);
}

/**
 * The view a summary row opens: the acts of that group, listed. A group with no key (acts of
 * nobody signed in, acts on no record) has no filter that names it, so it narrows nothing.
 */
export function viewOfGroup(view: ActivityView, by: ActivityGrouping, key: string | null): ActivityView {
  const listed: ActivityView = { ...view, by: undefined };
  if (key === null) {
    return by === 'user' ? { ...listed, user: undefined, visitors: true } : listed;
  }
  switch (by) {
    case 'user':
      return { ...listed, user: key };
    case 'kind':
      return isKind(key) ? { ...listed, kinds: [key] } : listed;
    case 'operation':
      return { ...listed, operation: key };
    case 'day': {
      // A day is the UTC day the server grouped by.
      const from = new Date(`${key}T00:00:00Z`);
      if (Number.isNaN(from.getTime())) {
        return listed;
      }
      const to = new Date(from.getTime() + 24 * 60 * 60 * 1000);
      return { ...listed, from: from.toISOString(), to: to.toISOString() };
    }
    case 'target':
      return { ...listed, target: key };
    case 'client':
      return isClient(key) ? { ...listed, client: key } : listed;
  }
}

/** The reference an error page shows for a trace id: its first eight hex digits. */
export function referenceOf(traceId: string | null): string | null {
  return traceId ? traceId.slice(0, 8) : null;
}
