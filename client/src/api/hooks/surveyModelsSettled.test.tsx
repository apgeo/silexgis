// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { queryKeys } from './queryKeys.ts';
import type { SurveyModelInfo } from './surveys.ts';

vi.mock('../../auth/auth.tsx', () => ({
  userManager: { getUser: () => Promise.resolve(null) },
}));

const { useSurveyModels } = await import('./surveys.ts');

const model = (id: string, status: SurveyModelInfo['status'], updatedAt = '10:00', readingAgain = false) =>
  ({ id, status, updatedAt: `2026-01-01T${updatedAt}:00Z`, readingAgain }) as SurveyModelInfo;

/** The list as the page found it, and what each later answer makes of the centerlines beside it. */
function page(found: SurveyModelInfo[]) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
  client.setQueryData(queryKeys.surveyModels('cave'), found);
  client.setQueryData(queryKeys.centerlines('cave'), []);
  const { unmount } = renderHook(() => useSurveyModels('cave'), {
    wrapper: ({ children }: { children: ReactNode }) => (
      <QueryClientProvider client={client}>{children}</QueryClientProvider>
    ),
  });
  const askedAgain = () => client.getQueryState(queryKeys.centerlines('cave'))!.isInvalidated;
  return {
    askedAgain,
    unmount,
    answered: async (models: SurveyModelInfo[]) => {
      client.setQueryData(queryKeys.centerlines('cave'), []);
      await act(async () => {
        client.setQueryData(queryKeys.surveyModels('cave'), models);
        await new Promise((resolve) => setTimeout(resolve, 0));
      });
      return askedAgain();
    },
  };
}

describe('the centerlines beside a list of surveys', () => {
  it('are asked for again when a survey being read is ready', async () => {
    const { answered, unmount } = page([model('a', 'processing')]);
    expect(await answered([model('a', 'ready', '10:01')])).toBe(true);
    unmount();
  });

  it('are asked for again when a new survey was read before the list was asked for', async () => {
    const { answered, unmount } = page([]);
    expect(await answered([model('a', 'ready')])).toBe(true);
    unmount();
  });

  it('are asked for again when one survey is ready and another is still being read', async () => {
    const { answered, unmount } = page([model('a', 'processing'), model('b', 'pending')]);
    expect(await answered([model('a', 'ready', '10:01'), model('b', 'pending')])).toBe(true);
    unmount();
  });

  it('are asked for again when a second reading ended before the list was asked for', async () => {
    const { answered, unmount } = page([model('a', 'ready')]);
    expect(await answered([model('a', 'ready', '10:05')])).toBe(true);
    unmount();
  });

  it('are left alone when the page finds every survey read, and while one is being read', async () => {
    const { askedAgain, answered, unmount } = page([model('a', 'ready')]);
    expect(askedAgain()).toBe(false);
    expect(await answered([model('a', 'ready'), model('b', 'pending')])).toBe(false);
    unmount();
  });
});
