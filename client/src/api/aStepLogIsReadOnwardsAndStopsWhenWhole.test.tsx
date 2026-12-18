// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

interface Piece {
  offset: number;
  nextOffset: number;
  complete: boolean;
  truncated: boolean;
  text: string;
}

// The transport is stubbed rather than the network: what is under test is which offset this
// browser asks for next, and when it stops asking.
let pieces: Piece[] = [];
const asked: number[] = [];
const get = vi.fn((_path: string, init: { params: { query: { offset: number } } }) => {
  const offset = init.params.query.offset;
  asked.push(offset);
  const piece = pieces.find((p) => p.offset === offset) ?? { offset, nextOffset: offset, complete: false, truncated: false, text: '' };
  return Promise.resolve({ data: piece, response: new Response(null, { status: 200 }) });
});

vi.mock('./client.ts', () => ({
  api: { GET: (path: string, init: { params: { query: { offset: number } } }) => get(path, init) },
  ApiError: class ApiError extends Error {},
  lastReadETag: () => undefined,
}));

const { PIPELINE_LOG_POLL_MS, usePipelineStepLog } = await import('./hooks.ts');

/**
 * A step's log can be long, and is read while the step writes it. Each look asks only for what
 * comes after the offset already read and adds it to what is shown; asking again from the start
 * would send a growing log over and over to a drawer that is only following its end.
 */
function harness() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={client}>{children}</QueryClientProvider>;
  return { wrapper };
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

describe("a step's log", () => {
  it('is read onwards from where the last piece ended, appended, and no longer asked for once whole', async () => {
    pieces = [
      { offset: 0, nextOffset: 6, complete: false, truncated: false, text: 'first\n' },
      { offset: 6, nextOffset: 13, complete: false, truncated: false, text: 'second\n' },
    ];
    const { wrapper } = harness();
    const { result } = renderHook(() => usePipelineStepLog('run-1', 'fetch', { enabled: true }), { wrapper });

    await waitOut(1);
    // Two pieces were there, read one after the other; the third look found nothing new yet.
    expect(asked).toEqual([0, 6, 13]);
    expect(result.current.data?.text).toBe('first\nsecond\n');
    expect(result.current.data?.complete).toBe(false);

    // The step writes on and ends; the next look asks from the end of what was read.
    pieces.push({ offset: 13, nextOffset: 19, complete: true, truncated: true, text: 'third\n' });
    await waitOut(PIPELINE_LOG_POLL_MS);
    expect(asked).toEqual([0, 6, 13, 13]);
    expect(result.current.data).toEqual({ text: 'first\nsecond\nthird\n', nextOffset: 19, complete: true, truncated: true });

    await waitOut(PIPELINE_LOG_POLL_MS * 5);
    expect(asked).toEqual([0, 6, 13, 13]);
  });

  it('is not asked for while it is not wanted', async () => {
    pieces = [];
    const { wrapper } = harness();
    renderHook(() => usePipelineStepLog('run-1', 'fetch', { enabled: false }), { wrapper });
    await waitOut(PIPELINE_LOG_POLL_MS * 3);
    expect(get).not.toHaveBeenCalled();
  });
});
