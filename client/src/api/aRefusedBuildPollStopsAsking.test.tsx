// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

// The transport is stubbed rather than the network: what is under test is whether this browser
// asks again after the server refused, not what the refusal says.
let answers: Array<'running' | 'refused'> = [];
const asked: string[] = [];
const get = vi.fn((path: string) => {
  asked.push(path);
  const next = answers.length > 1 ? answers.shift()! : answers[0];
  if (next === 'refused') {
    return Promise.resolve({
      error: { code: 'pipeline_run.not_found', detail: 'Not there.' },
      response: new Response(null, { status: 404 }),
    });
  }
  const run = { id: 'run-1', status: 'running' };
  const data = path.endsWith('/runs')
    ? [run]
    : path.endsWith('/log')
      ? { offset: 0, nextOffset: 0, complete: false, truncated: false, text: '' }
      : run;
  return Promise.resolve({ data, response: new Response(null, { status: 200 }) });
});

vi.mock('./client.ts', () => ({
  api: { GET: (path: string) => get(path) },
  ApiError: class ApiError extends Error {
    status: number;
    code?: string;
    constructor(status: number, code?: string) {
      super(code);
      this.status = status;
      this.code = code;
    }
  },
  lastReadETag: () => undefined,
  retryAfterOf: () => undefined,
  retryQuery: () => false,
}));

const {
  PIPELINE_LOG_POLL_MS,
  PIPELINE_QUEUE_POLL_MS,
  PIPELINE_RUN_POLL_MS,
  usePipelineQueue,
  usePipelineRun,
  usePipelineRuns,
  usePipelineStepLog,
} = await import('./hooks.ts');

/**
 * A build's polls follow something that has not ended. Once the server refuses — the build was
 * pruned, the repository unlinked, the caller's right taken away — every further look would be
 * refused the same way, and an error in the browser's console every few seconds for as long as
 * the card or the drawer stays open.
 */
function harness() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={client}>{children}</QueryClientProvider>;
  // The query's own state is read from the cache: a hook result re-renders only for the members
  // a render has read, and the refusal changes none that this test reads before it.
  const status = () => client.getQueryCache().getAll()[0]?.state.status;
  return { wrapper, status };
}

async function waitOut(ms: number) {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(ms);
  });
}

beforeEach(() => {
  get.mockClear();
  asked.length = 0;
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

describe("a build's polls", () => {
  it('stop asking for a build once it is answered as not found, though the last answer had it running', async () => {
    answers = ['running', 'refused'];
    const { wrapper, status } = harness();
    const { result } = renderHook(() => usePipelineRun('run-1'), { wrapper });

    await waitOut(1);
    expect(result.current.data?.status).toBe('running');
    await waitOut(PIPELINE_RUN_POLL_MS);
    expect(asked.length).toBe(2);
    expect(status()).toBe('error');

    await waitOut(PIPELINE_RUN_POLL_MS * 5);
    expect(asked.length).toBe(2);
  });

  it("stop asking for a repository's builds once they are answered as not found", async () => {
    answers = ['running', 'refused'];
    const { wrapper } = harness();
    renderHook(() => usePipelineRuns('project-1'), { wrapper });

    await waitOut(1);
    await waitOut(PIPELINE_RUN_POLL_MS);
    expect(asked.length).toBe(2);

    await waitOut(PIPELINE_RUN_POLL_MS * 5);
    expect(asked.length).toBe(2);
  });

  it("stop asking for a step's log once it is answered as not found", async () => {
    answers = ['refused'];
    const { wrapper, status } = harness();
    renderHook(() => usePipelineStepLog('run-1', 'fetch', { enabled: true }), { wrapper });

    await waitOut(1);
    expect(asked.length).toBe(1);
    expect(status()).toBe('error');

    await waitOut(PIPELINE_LOG_POLL_MS * 5);
    expect(asked.length).toBe(1);
  });

  it('stop asking how the queue stands once the administrators\' page is refused', async () => {
    answers = ['running', 'refused'];
    const { wrapper, status } = harness();
    renderHook(() => usePipelineQueue(), { wrapper });

    await waitOut(1);
    await waitOut(PIPELINE_QUEUE_POLL_MS);
    expect(asked.length).toBe(2);
    expect(status()).toBe('error');

    await waitOut(PIPELINE_QUEUE_POLL_MS * 5);
    expect(asked.length).toBe(2);
  });

  it('keep asking how the queue stands while the answers are good', async () => {
    answers = ['running'];
    const { wrapper } = harness();
    renderHook(() => usePipelineQueue(), { wrapper });

    await waitOut(1);
    await waitOut(PIPELINE_QUEUE_POLL_MS * 2);
    expect(asked.length).toBe(3);
  });

  it('keep asking while the answers are good and the build has not ended', async () => {
    answers = ['running'];
    const { wrapper } = harness();
    renderHook(() => usePipelineRun('run-1'), { wrapper });

    await waitOut(1);
    await waitOut(PIPELINE_RUN_POLL_MS * 3);
    expect(asked.length).toBe(4);
  });
});
