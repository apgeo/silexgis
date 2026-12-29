// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { SurveyModelInfo } from './surveys.ts';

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

/** Each asking is answered with its number, when `answer` is called. */
const waiting: (() => void)[] = [];
let asked = 0;
vi.stubGlobal(
  'fetch',
  vi.fn(() => {
    asked += 1;
    const lineName = `answer ${asked}`;
    return new Promise<Response>((resolve) => {
      waiting.push(() =>
        resolve(new Response(JSON.stringify({ lineName }), { status: 200, headers: { 'Content-Type': 'application/json' } })),
      );
    });
  }),
);
const answer = async () => {
  await waitFor(() => expect(waiting).toHaveLength(1));
  waiting.pop()!();
};

const { useSurveyModelSurveyLine } = await import('./surveys.ts');

const scan = { id: 'scan', anchorLongitude: 25.4, anchorLatitude: 45.5, updatedAt: '2026-01-01T10:00:00Z' } as SurveyModelInfo;
const line = { id: 'line', updatedAt: '2026-01-01T09:00:00Z' } as SurveyModelInfo;

function shown() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return renderHook(({ of, on }) => useSurveyModelSurveyLine(of, on, true), {
    initialProps: { of: scan, on: line },
    wrapper: ({ children }: { children: ReactNode }) => (
      <QueryClientProvider client={client}>{children}</QueryClientProvider>
    ),
  });
}

describe('a survey in the metres of a scan', () => {
  beforeEach(() => {
    asked = 0;
    waiting.length = 0;
  });

  // The scan's metres count from the zero of its tiles, and that moves when they are made anew.
  it('is asked for again when the scan was changed, and stays until the answer is there', async () => {
    const { result, rerender } = shown();
    await answer();
    await waitFor(() => expect(result.current.data?.lineName).toBe('answer 1'));
    rerender({ of: { ...scan, updatedAt: '2026-01-01T11:00:00Z' }, on: line });
    expect(result.current.data?.lineName).toBe('answer 1');
    await answer();
    await waitFor(() => expect(result.current.data?.lineName).toBe('answer 2'));
  });

  it('does not stay when the scan was moved or another survey was chosen: it would be drawn in the wrong place', async () => {
    const { result, rerender } = shown();
    await answer();
    await waitFor(() => expect(result.current.data?.lineName).toBe('answer 1'));
    rerender({ of: { ...scan, anchorLongitude: 25.5 }, on: line });
    expect(result.current.data).toBeUndefined();
    await answer();
    await waitFor(() => expect(result.current.data?.lineName).toBe('answer 2'));
    rerender({ of: { ...scan, anchorLongitude: 25.5 }, on: { ...line, id: 'another' } });
    expect(result.current.data).toBeUndefined();
  });
});
