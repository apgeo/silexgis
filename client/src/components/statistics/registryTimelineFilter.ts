// SPDX-License-Identifier: AGPL-3.0-or-later
import type { RegistryTimelineParams } from '../../api/hooks.ts';

/** What a timeline can be about. */
export const TimelineScopeKinds = ['registry', 'area', 'cave', 'cavingGroup'] as const;

export type TimelineScopeKind = (typeof TimelineScopeKinds)[number];

/** What is being asked about, kept in the address so that a timeline is a link. */
export interface RegistryTimelineFilter {
  kind: TimelineScopeKind;
  /** Absent for the whole registry, and while a kind is chosen and the thing itself is not yet. */
  id?: string;
}

const KEYS = { area: 'areaId', cave: 'caveId', cavingGroup: 'cavingGroupId' } as const;

export function readRegistryTimelineFilter(params: URLSearchParams): RegistryTimelineFilter {
  for (const kind of ['area', 'cave', 'cavingGroup'] as const) {
    const id = params.get(KEYS[kind])?.trim();
    if (id) {
      return { kind, id };
    }
  }
  // A kind with nothing chosen yet is in the address too, so that going back undoes one step.
  const asked = params.get('about');
  return {
    kind: (TimelineScopeKinds as readonly string[]).includes(asked ?? '') ? (asked as TimelineScopeKind) : 'registry',
  };
}

export function writeRegistryTimelineFilter(filter: RegistryTimelineFilter): URLSearchParams {
  const params = new URLSearchParams();
  if (filter.kind === 'registry') {
    return params;
  }
  if (filter.id === undefined) {
    params.set('about', filter.kind);
  } else {
    params.set(KEYS[filter.kind], filter.id);
  }
  return params;
}

export function registryTimelineQuery(filter: RegistryTimelineFilter): RegistryTimelineParams {
  return filter.kind === 'registry' || filter.id === undefined ? {} : { [KEYS[filter.kind]]: filter.id };
}
