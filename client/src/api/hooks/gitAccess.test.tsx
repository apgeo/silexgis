// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

vi.mock('../../auth/auth.tsx', () => ({
  userManager: { getUser: () => Promise.resolve(null) },
}));

const BrowserlessRequest = globalThis.Request;
vi.stubGlobal(
  'Request',
  class extends BrowserlessRequest {
    constructor(input: RequestInfo | URL, init?: RequestInit) {
      super(typeof input === 'string' ? new URL(input, 'http://localhost') : input, init);
    }
  },
);

const INVENTED_SECRET = 'invented0secret0of0forty0characters00000';

vi.stubGlobal(
  'fetch',
  vi.fn(() =>
    Promise.resolve(
      new Response(
        JSON.stringify({
          token: { id: 't1', name: 'laptop', access: 'read', lastEight: INVENTED_SECRET.slice(-8) },
          secret: INVENTED_SECRET,
        }),
        { status: 201, headers: { 'Content-Type': 'application/json' } },
      ),
    ),
  ),
);

const { useCreateGitToken } = await import('./gitAccess.ts');

describe('making a git token', () => {
  // The answer carries the secret. The dialog shows it once; once the dialog is gone, nothing the
  // browser keeps for the page may hold it, the mutation's own last answer included.
  it('keeps the answer that holds the secret nowhere once the dialog that made it is gone', async () => {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const wrapper = ({ children }: { children: ReactNode }) => (
      <QueryClientProvider client={client}>{children}</QueryClientProvider>
    );
    const { result, unmount } = renderHook(() => useCreateGitToken(), { wrapper });

    const made = await act(() => result.current.mutateAsync({ name: 'laptop', access: 'read', expiresInDays: null }));
    expect(made.secret).toBe(INVENTED_SECRET);

    unmount();

    await waitFor(() => expect(JSON.stringify(client.getMutationCache().getAll().map((m) => m.state.data))).not.toContain(INVENTED_SECRET));
    expect(JSON.stringify(client.getQueryCache().getAll().map((q) => q.state.data))).not.toContain(INVENTED_SECRET);
  });
});
