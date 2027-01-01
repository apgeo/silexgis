// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider, useQuery } from '@tanstack/react-query';
import { act, cleanup, renderHook, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { queryKeys } from './queryKeys.ts';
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

const json = (body: unknown) =>
  new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

/** What the server holds: the cave's list, and what a request to read a survey again answers. */
let list: SurveyModelInfo[] = [];
let readingAnswer: SurveyModelInfo | undefined;
vi.stubGlobal(
  'fetch',
  vi.fn((request: Request) => Promise.resolve(json(request.method === 'POST' ? readingAnswer : list))),
);

const { useReadSurveyModelAgain, useSurveyModels } = await import('./surveys.ts');

const model = (id: string, status: SurveyModelInfo['status'], readingAgain = false) =>
  ({ id, status, readingAgain }) as SurveyModelInfo;

/** A page with three things that show the list, as a cave's page has, and the centerlines beside them. */
async function page(found: SurveyModelInfo[]) {
  list = found;
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const centerlines = vi.fn(() => Promise.resolve([]));
  const { result } = renderHook(
    () => {
      useQuery({ queryKey: queryKeys.centerlines('cave'), queryFn: centerlines, staleTime: Infinity });
      useSurveyModels('cave');
      useSurveyModels('cave');
      return { models: useSurveyModels('cave'), again: useReadSurveyModelAgain() };
    },
    {
      wrapper: ({ children }: { children: ReactNode }) => (
        <QueryClientProvider client={client}>{children}</QueryClientProvider>
      ),
    },
  );
  await waitFor(() => expect(result.current.models.data).toEqual(found));
  await waitFor(() => expect(centerlines).toHaveBeenCalledTimes(1));
  const settled = () => act(() => new Promise((resolve) => setTimeout(resolve, 20)));
  await settled();
  return {
    /** How often the centerlines were asked for since the page stood. */
    askedAgain: () => centerlines.mock.calls.length - 1,
    answered: async (models: SurveyModelInfo[]) => {
      list = models;
      await act(async () => {
        await client.invalidateQueries({ queryKey: queryKeys.surveyModels('cave') });
      });
      await settled();
    },
    readAgain: async (answer: SurveyModelInfo, after: SurveyModelInfo[]) => {
      readingAnswer = answer;
      list = after;
      await act(async () => {
        await result.current.again.mutateAsync({ id: answer.id, caveId: 'cave' });
      });
      await settled();
    },
  };
}

describe('the centerlines beside a list of surveys', () => {
  afterEach(cleanup);

  it('are asked for again, once, when a survey being read is ready', async () => {
    const { answered, askedAgain } = await page([model('a', 'processing')]);
    await answered([model('a', 'ready')]);
    expect(askedAgain()).toBe(1);
  });

  it('are asked for again, once, when a new survey was read before the list was asked for', async () => {
    const { answered, askedAgain } = await page([]);
    await answered([model('a', 'ready')]);
    expect(askedAgain()).toBe(1);
  });

  it('are asked for again when one survey is ready and another is still being read', async () => {
    const { answered, askedAgain } = await page([model('a', 'processing'), model('b', 'pending')]);
    await answered([model('a', 'ready'), model('b', 'pending')]);
    expect(askedAgain()).toBe(1);
  });

  it('are asked for again when a second reading ended before the list was asked for', async () => {
    const { readAgain, askedAgain } = await page([model('a', 'ready')]);
    await readAgain(model('a', 'ready', true), [model('a', 'ready')]);
    expect(askedAgain()).toBe(1);
  });

  it('are left alone when every survey was found read, when one changed otherwise, and while one is being read', async () => {
    const { answered, askedAgain } = await page([model('a', 'ready')]);
    expect(askedAgain()).toBe(0);
    await answered([{ ...model('a', 'ready'), updatedAt: '2026-01-01T11:00:00Z' }]);
    await answered([model('a', 'ready'), model('b', 'pending')]);
    expect(askedAgain()).toBe(0);
  });
});
