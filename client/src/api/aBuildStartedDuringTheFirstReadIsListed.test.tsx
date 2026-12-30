// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { AppQueryClient } from './appQueryClient.ts';

// The transport is stubbed: what is under test is whether the builds are asked for again after one
// is started, not what either answer holds.
const reads: { resolve: (v: unknown) => void }[] = [];
const answered = (data: unknown) => ({ data, response: new Response(null, { status: 200 }) });

vi.mock('./client.ts', () => ({
  api: {
    GET: () =>
      new Promise((resolve) => {
        reads.push({ resolve });
      }),
    POST: () => Promise.resolve(answered({ id: 'run-1', status: 'queued' })),
  },
  ApiError: class ApiError extends Error {},
  retryAfterOf: () => undefined,
  retryQuery: () => false,
}));

const { useBuildPipelineProject, usePipelineRuns } = await import('./hooks/pipelines.ts');

beforeEach(() => {
  reads.length = 0;
});

/**
 * A build started while the card is still reading the repository's builds for the first time. The
 * server may have answered that read before the build existed, and the list is asked for at
 * intervals only while it holds a build that has not ended — so a list that came back empty stayed
 * empty, and the build ran without ever showing, until the page was loaded again.
 */
describe('a build started during the first read of the builds', () => {
  it('reads the builds again once the server has it', async () => {
    const client = new AppQueryClient({ defaultOptions: { queries: { retry: false } } });
    const wrapper = ({ children }: { children: ReactNode }) => (
      <QueryClientProvider client={client}>{children}</QueryClientProvider>
    );
    const { result, unmount } = renderHook(() => ({ runs: usePipelineRuns('project-1'), build: useBuildPipelineProject('cave-1') }), {
      wrapper,
    });
    await waitFor(() => expect(reads).toHaveLength(1));

    await act(() => result.current.build.mutateAsync('project-1'));
    // The first read comes back with the builds as they were before this one…
    await act(async () => reads[0]!.resolve(answered([])));

    // …and a second read, made after it, is what the list shows.
    await waitFor(() => expect(reads).toHaveLength(2));
    await act(async () => reads[1]!.resolve(answered([{ id: 'run-1', status: 'succeeded' }])));
    await waitFor(() => expect(result.current.runs.data?.map((run) => run.id)).toEqual(['run-1']));
    unmount();
  });
});
