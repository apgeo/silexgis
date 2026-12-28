// SPDX-License-Identifier: AGPL-3.0-or-later
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import { App } from 'antd';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n/index.ts';

// The transport is stubbed and the hooks are the application's own: what is under test is which
// questions the pages that carry something about repositories ask of an installation without them.
const get = vi.hoisted(() => vi.fn());

vi.mock('../../api/client.ts', async (original) => ({
  ...(await original<typeof import('../../api/client.ts')>()),
  api: { GET: get },
}));

const { EntityWrittenBy } = await import('./WrittenByRepository.tsx');
const { default: CaveRepositoriesSection } = await import('../../pages/caves/CaveRepositoriesSection.tsx');

const STATUS = '/api/v1/pipelines/status';
const SLOT = '/api/v1/pipeline-slots/by-entity';

let enabled: boolean | undefined;

const answer = (data: unknown) => Promise.resolve({ data, response: new Response(null, { status: 200 }) });
const refusal = () =>
  Promise.resolve({ error: { code: 'pipeline.disabled', status: 404 }, response: new Response(null, { status: 404 }) });

beforeEach(() => {
  get.mockReset();
  get.mockImplementation((path: string) => {
    if (path === STATUS) {
      return enabled === undefined ? new Promise(() => {}) : answer({ enabled, compiles: false });
    }
    if (enabled !== true) {
      return refusal();
    }
    return path === SLOT ? answer({ slot: { projectName: 'Invented survey', lastRelease: 4 } }) : answer([]);
  });
});

/** Everything of a repository that a page not about repositories draws, beside something of its own. */
function show() {
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <App>
        <MemoryRouter>
          <p>the page</p>
          <EntityWrittenBy kind="survey-model" id="m1" />
          <EntityWrittenBy kind="document" id="d1" />
          <EntityWrittenBy kind="map-sheet" id="s1" />
          <EntityWrittenBy kind="vector-layer" id="l1" />
          <CaveRepositoriesSection caveId="c1" />
        </MemoryRouter>
      </App>
    </QueryClientProvider>,
  );
}

const asked = () => [...new Set(get.mock.calls.map(([path]) => path as string))].filter((path) => path.includes('pipeline'));

describe('an installation that builds no repositories', () => {
  it('is asked only whether it does, and the page still draws', async () => {
    enabled = false;
    show();
    await waitFor(() => expect(get).toHaveBeenCalledWith(STATUS));
    // Long enough for a question that waited for the answer to have gone out.
    await new Promise((resolve) => setTimeout(resolve, 100));
    expect(asked()).toEqual([STATUS]);
    expect(screen.getByText('the page')).toBeInTheDocument();
    expect(screen.queryByText(/Invented survey/)).not.toBeInTheDocument();
  });

  it('is asked nothing more while it has not answered', async () => {
    enabled = undefined;
    show();
    await new Promise((resolve) => setTimeout(resolve, 100));
    expect(asked()).toEqual([STATUS]);
  });

  it('is told from one that does, which is asked for each thing', async () => {
    enabled = true;
    show();
    await waitFor(() => expect(screen.getAllByText(/Invented survey/)).toHaveLength(4));
    expect(get.mock.calls.filter(([path]) => path === SLOT)).toHaveLength(4);
  });
});
