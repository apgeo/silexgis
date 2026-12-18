// SPDX-License-Identifier: AGPL-3.0-or-later
// The labels and colours of the activity log's kinds and clients. Shared by the activity page and
// the activity settings page, so it lives beside the page slices rather than inside one of them.
import type { ActivityClient, ActivityKind } from '../api/hooks.ts';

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
