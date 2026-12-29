// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import {
  readRegistryTimelineFilter,
  registryTimelineQuery,
  writeRegistryTimelineFilter,
  type RegistryTimelineFilter,
} from './registryTimelineFilter.ts';

describe('what a timeline is about, in the address', () => {
  it.each<[RegistryTimelineFilter, string, object]>([
    [{ kind: 'registry' }, '', {}],
    [{ kind: 'area', id: 'a1' }, 'areaId=a1', { areaId: 'a1' }],
    [{ kind: 'cave', id: 'c1' }, 'caveId=c1', { caveId: 'c1' }],
    [{ kind: 'cavingGroup', id: 'g1' }, 'cavingGroupId=g1', { cavingGroupId: 'g1' }],
    // A kind with nothing chosen yet asks nothing narrower than the registry; the page asks for
    // the choice instead of showing the registry's figures under an area's heading.
    [{ kind: 'area' }, 'about=area', {}],
  ])('writes and reads back %o', (filter, address, query) => {
    expect(writeRegistryTimelineFilter(filter).toString()).toBe(address);
    expect(readRegistryTimelineFilter(new URLSearchParams(address))).toEqual(filter);
    expect(registryTimelineQuery(filter)).toEqual(query);
  });

  it('asks about one thing where the address names two, and about the registry where it names none it knows', () => {
    expect(readRegistryTimelineFilter(new URLSearchParams('caveId=c1&areaId=a1'))).toEqual({ kind: 'area', id: 'a1' });
    expect(readRegistryTimelineFilter(new URLSearchParams('about=moon'))).toEqual({ kind: 'registry' });
  });
});
