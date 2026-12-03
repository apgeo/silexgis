// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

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

const fetchMock = vi.fn<() => Promise<Response>>();
vi.stubGlobal('fetch', fetchMock);

const { useStorageReport } = await import('./storage.ts');

function renderReport() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
  return renderHook(() => useStorageReport(), { wrapper });
}

describe('the storage report before the first has been written', () => {
  beforeEach(() => fetchMock.mockReset());

  // The server answers an empty 204 until the first daily run, so the page shows "no report yet"
  // instead of the browser recording a failed request.
  it('reads the empty answer as no report, not as an error', async () => {
    fetchMock.mockResolvedValue(new Response(null, { status: 204 }));
    const { result } = renderReport();

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toBeNull();
  });

  it('still reads a written report as the report', async () => {
    fetchMock.mockResolvedValue(
      new Response(JSON.stringify({ takenAt: '2026-11-30T03:00:00Z' }), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      }),
    );
    const { result } = renderReport();

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toMatchObject({ takenAt: '2026-11-30T03:00:00Z' });
  });
});
