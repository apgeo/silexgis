// SPDX-License-Identifier: AGPL-3.0-or-later
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const { getUser } = vi.hoisted(() => ({ getUser: vi.fn() }));
vi.mock('../auth/auth.tsx', () => ({ userManager: { getUser } }));

import { pageShapeOf, QUIET_AFTER_NO, reportPageOpened, resetPageReports } from './activity.ts';

describe('the shape of a page', () => {
  it('keeps the route words and names the record an address shows', () => {
    expect(pageShapeOf('/caves/0193D6B2-0000-7000-8000-000000000001/entrances')).toEqual({
      page: '/caves/:id/entrances',
      targetType: 'caves',
      targetId: '0193d6b2-0000-7000-8000-000000000001',
    });
    expect(pageShapeOf('/')).toEqual({ page: '/' });
    expect(pageShapeOf('/settings/profile')).toEqual({ page: '/settings/profile' });
  });

  it('never keeps a token or a code, only that there was one', () => {
    expect(pageShapeOf('/shared/trips/Ab3_xYz9-QwErTy').page).toBe('/shared/trips/:key');
    expect(pageShapeOf('/links/K7Q2').page).toBe('/links/:key');
    expect(pageShapeOf('/trips/42').page).toBe('/trips/:id');
  });
});

describe('reporting a page', () => {
  let fetchSpy: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    resetPageReports();
    fetchSpy = vi.fn(() => Promise.resolve(Response.json({ keep: true })));
    vi.stubGlobal('fetch', fetchSpy);
    getUser.mockResolvedValue({ access_token: 'token-1' });
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    getUser.mockReset();
  });

  it('sends a signed-in browser’s page once, as its account, with its tab', async () => {
    await reportPageOpened('/caves/0193d6b2-0000-7000-8000-000000000001');
    await reportPageOpened('/caves/0193d6b2-0000-7000-8000-000000000001');

    expect(fetchSpy).toHaveBeenCalledTimes(1);
    const [url, init] = fetchSpy.mock.calls[0] as unknown as [string, RequestInit];
    expect(url).toBe('/api/v1/activity/pages');
    const headers = init.headers as Record<string, string>;
    expect(headers.Authorization).toBe('Bearer token-1');
    expect(headers['X-SilexGis-Tab']).toMatch(/^\d+$/);
    expect(JSON.parse(init.body as string)).toEqual({
      page: '/caves/:id',
      targetType: 'caves',
      targetId: '0193d6b2-0000-7000-8000-000000000001',
    });
  });

  it('sends nothing for a browser nobody is signed in on', async () => {
    getUser.mockResolvedValue(null);
    await reportPageOpened('/map');
    expect(fetchSpy).not.toHaveBeenCalled();
  });

  it('stops asking for a while once told pages are not kept', async () => {
    fetchSpy.mockImplementation(() => Promise.resolve(Response.json({ keep: false })));
    await reportPageOpened('/map', 1_000);
    await reportPageOpened('/caves', 2_000);
    expect(fetchSpy).toHaveBeenCalledTimes(1);
    await reportPageOpened('/trip-logs', 1_000 + QUIET_AFTER_NO + 1);
    expect(fetchSpy).toHaveBeenCalledTimes(2);
  });
});
