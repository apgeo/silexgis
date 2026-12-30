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

const json = (value: unknown, status = 200) =>
  new Response(JSON.stringify(value), { status, headers: { 'Content-Type': 'application/json' } });

let reads = 0;
let answerFirstRead: () => void = () => {};
vi.stubGlobal(
  'fetch',
  vi.fn((request: Request) => {
    if (request.method === 'POST') {
      return Promise.resolve(json({ id: 'r1', status: 'succeeded' }, 202));
    }
    reads += 1;
    // The first read was answered by the server before the build was there, and arrives after it.
    return reads === 1
      ? new Promise<Response>((resolve) => {
          answerFirstRead = () => resolve(json([]));
        })
      : Promise.resolve(json([{ id: 'r1', status: 'succeeded' }]));
  }),
);

const { useBuildPipelineProject, usePipelineRuns } = await import('./pipelines.ts');

describe('the list of a repository’s builds', () => {
  it('shows a build started while the list was on its first read', async () => {
    const client = new QueryClient();
    const wrapper = ({ children }: { children: ReactNode }) => (
      <QueryClientProvider client={client}>{children}</QueryClientProvider>
    );
    const { result } = renderHook(() => ({ runs: usePipelineRuns('p1'), build: useBuildPipelineProject('c1') }), { wrapper });
    await waitFor(() => expect(reads).toBe(1));

    await act(() => result.current.build.mutateAsync('p1'));
    await act(async () => answerFirstRead());

    await waitFor(() => expect(result.current.runs.data?.map((run) => run.id)).toEqual(['r1']));
  });
});
