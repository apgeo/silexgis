// SPDX-License-Identifier: AGPL-3.0-or-later
import { afterEach, describe, expect, it, vi } from 'vitest';
import { userManager } from './auth.tsx';
import { endSession } from './endSession.ts';
import { signInLapsed, useSignInLapsed } from './signInLapsed.ts';

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('endSession', () => {
  it('ends the sign-in cookie and leaves as a new document, without clearing the user in place', async () => {
    const steps: string[] = [];
    vi.spyOn(userManager, 'stopSilentRenew').mockImplementation(() => {
      steps.push('stop renewal');
    });
    vi.spyOn(userManager, 'revokeTokens').mockImplementation((types) => {
      steps.push(`revoke ${types?.join(',')}`);
      return Promise.resolve();
    });
    // Clearing the user while the page is still open is what let the page's own guard start a
    // sign-in of its own, answered by the cookie, before the sign-out had gone anywhere.
    const removeUser = vi.spyOn(userManager, 'removeUser');
    const signoutRedirect = vi.spyOn(userManager, 'signoutRedirect');
    vi.stubGlobal(
      'fetch',
      vi.fn((url: string, init: RequestInit) => {
        steps.push(`${init.method} ${url} (${init.credentials})`);
        return Promise.resolve(new Response(null, { status: 204 }));
      }),
    );
    vi.stubGlobal('location', { replace: (to: string) => steps.push(`replace ${to}`) });

    await endSession(userManager, '/');

    expect(steps).toEqual([
      'stop renewal',
      'revoke refresh_token',
      'POST /api/v1/auth/logout (same-origin)',
      'replace /',
    ]);
    expect(removeUser).not.toHaveBeenCalled();
    expect(signoutRedirect).not.toHaveBeenCalled();
  });

  it('still leaves when the server cannot be reached', async () => {
    vi.spyOn(userManager, 'stopSilentRenew').mockImplementation(() => undefined);
    vi.spyOn(userManager, 'revokeTokens').mockRejectedValue(new TypeError('offline'));
    vi.stubGlobal('fetch', vi.fn(() => Promise.reject(new TypeError('offline'))));
    const replace = vi.fn();
    vi.stubGlobal('location', { replace });

    await endSession(userManager, '/login?passwordChanged=1');

    expect(replace).toHaveBeenCalledWith('/login?passwordChanged=1');
  });

  it('ends the cookie and leaves even when cancelling the key is refused', async () => {
    const steps: string[] = [];
    vi.spyOn(userManager, 'stopSilentRenew').mockImplementation(() => undefined);
    vi.spyOn(userManager, 'revokeTokens').mockRejectedValue(new Error('invalid_client'));
    vi.stubGlobal(
      'fetch',
      vi.fn((url: string) => {
        steps.push(`fetch ${url}`);
        return Promise.resolve(new Response(null, { status: 204 }));
      }),
    );
    vi.stubGlobal('location', { replace: (to: string) => steps.push(`replace ${to}`) });

    await endSession(userManager, '/');

    expect(steps).toEqual(['fetch /api/v1/auth/logout', 'replace /']);
  });

  it('does not say the sign-in has lapsed for a read refused while it is being ended', async () => {
    // The access token stops being accepted the moment the sign-in is ended, so a poll that lands
    // between that and the page leaving is refused. That is the sign-out working.
    vi.spyOn(userManager, 'stopSilentRenew').mockImplementation(() => undefined);
    vi.spyOn(userManager, 'revokeTokens').mockImplementation(() => {
      signInLapsed();
      return Promise.resolve();
    });
    vi.stubGlobal('fetch', vi.fn(() => Promise.resolve(new Response(null, { status: 204 }))));
    vi.stubGlobal('location', { replace: vi.fn() });

    await endSession(userManager, '/');

    expect(useSignInLapsed.getState().lapsed).toBe(false);
  });
});
