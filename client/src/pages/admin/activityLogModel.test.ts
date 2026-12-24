// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import {
  isNarrowed,
  paramsFromView,
  searchedWords,
  serverFilter,
  viewFromParams,
  viewOfGroup,
  type ActivityView,
} from './activityLogModel.ts';

/** The activity page's view lives in the address; these pin how it is read, written and sent. */

const plain: ActivityView = { kinds: [], sort: 'newest' };

describe('the activity view in the address', () => {
  it('reads back what it wrote', () => {
    const view: ActivityView = {
      from: '2026-12-01T00:00:00.000Z',
      user: '11111111-1111-1111-1111-111111111111',
      kinds: ['action', 'failed'],
      outcome: 'failed',
      reference: 'abcd1234',
      session: 42,
      client: 'web',
      sort: 'slowest',
      by: 'day',
    };
    expect(viewFromParams(paramsFromView(view))).toEqual({ ...view, to: undefined, visitors: undefined, operation: undefined, target: undefined, targetId: undefined, changeSet: undefined });
  });

  it('gives the plain page a plain address', () => {
    expect(paramsFromView(plain).toString()).toBe('');
  });

  it('drops what the page could not have written instead of sending it', () => {
    const view = viewFromParams(new URLSearchParams('kind=action,nonsense&session=abc&client=fax&outcome=maybe&sort=random&by=colour'));
    expect(view).toEqual({ ...viewFromParams(new URLSearchParams()), kinds: ['action'] });
  });
});

describe('the filters sent to the server', () => {
  it('sends kinds as one list and leaves out what is not set', () => {
    const filter = serverFilter({ ...plain, kinds: ['signedIn', 'signInFailed'], visitors: true });
    expect(filter.Kind).toBe('signedIn,signInFailed');
    expect(filter.Visitors).toBe(true);
    expect(filter.User).toBeUndefined();
  });

  it('tells a narrowed view from an ordered or grouped one', () => {
    expect(isNarrowed({ ...plain, sort: 'oldest', by: 'kind' })).toBe(false);
    expect(isNarrowed({ ...plain, kinds: ['export'] })).toBe(true);
    expect(isNarrowed({ ...plain, session: 3 })).toBe(true);
  });
});

describe('a summary row opened', () => {
  it('lists the acts of that group under the same filters', () => {
    const view = { ...plain, by: 'kind' as const, client: 'web' as const };
    expect(viewOfGroup(view, 'kind', 'export')).toEqual({ ...view, by: undefined, kinds: ['export'] });
  });

  it('opens a day as that UTC day', () => {
    const view = viewOfGroup({ ...plain, by: 'day' }, 'day', '2026-12-14');
    expect(view.from).toBe('2026-12-14T00:00:00.000Z');
    expect(view.to).toBe('2026-12-15T00:00:00.000Z');
  });

  it('opens the group of nobody signed in as the visitors', () => {
    expect(viewOfGroup({ ...plain, by: 'user', user: 'x' }, 'user', null)).toEqual({ ...plain, by: undefined, user: undefined, visitors: true });
  });
});

it('reads the words of a search and of nothing else', () => {
  expect(searchedWords({ kind: 'search', data: { words: 'vântului' } })).toBe('vântului');
  expect(searchedWords({ kind: 'search', data: null })).toBeNull();
  expect(searchedWords({ kind: 'job', data: { words: 'vântului' } })).toBeNull();
});
