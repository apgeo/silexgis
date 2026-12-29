// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import type { PipelineProject } from '../hooks.ts';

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

const sent: { url: string; body: unknown }[] = [];
vi.stubGlobal(
  'fetch',
  vi.fn(async (request: Request) => {
    sent.push({ url: request.url, body: await request.json() });
    return new Response(null, { status: 204 });
  }),
);

const { useSetPipelineTagPublications } = await import('./pipelines.ts');

describe('the switch of the tags a publication leaves', () => {
  // The page holds the repository as it was last read. Who may write to its branch may have been
  // changed since by somebody else, and switching the tags must not put the old answer back.
  it('sends the switch alone, never the branch rule the page happens to hold', async () => {
    const client = new QueryClient();
    const wrapper = ({ children }: { children: ReactNode }) => (
      <QueryClientProvider client={client}>{children}</QueryClientProvider>
    );
    const project = { id: 'p1', hosted: { protectBranch: false, tagPublications: true } } as unknown as PipelineProject;
    const { result } = renderHook(() => useSetPipelineTagPublications('c1', project), { wrapper });

    await act(() => result.current.mutateAsync(false));

    expect(sent).toHaveLength(1);
    expect(sent[0]?.url).toContain('/api/v1/pipeline-projects/p1/draft-settings');
    expect(sent[0]?.body).toEqual({ tagPublications: false });
  });
});
