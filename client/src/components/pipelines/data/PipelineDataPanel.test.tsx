// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, render, screen } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../../i18n';

/** What the panel says of a reading that left sessions out. Every name and id is invented. */

const get = vi.fn();
vi.mock('../../../api/client.ts', async (original) => ({
  ...(await original<typeof import('../../../api/client.ts')>()),
  api: { GET: (...args: unknown[]) => get(...args) },
}));

const { default: PipelineDataPanel } = await import('./PipelineDataPanel.tsx');

function target(leftOut: number) {
  return {
    targetId: 'main',
    asked: false,
    allowed: true,
    kinds: ['persons', 'sessions'],
    exportStatus: 'ready',
    errorCode: null,
    publicationNumber: 1,
    readAt: null,
    surveys: 1,
    sessions: 2,
    people: 1,
    hasModel: true,
    stationsFromOutput: null,
    stationsModelGone: false,
    stationsOtherOutputs: [],
    unnamedStations: 0,
    stationsReadAt: null,
    refreshing: false,
    georeferenced: true,
    mayIncludeOtherSurveys: false,
    leftOut,
  };
}

function show(leftOut: number) {
  get.mockImplementation((path: string) =>
    Promise.resolve({
      data: path.endsWith('/data') ? { targets: [target(leftOut)] } : { items: [], page: 1, pageSize: 50, totalItems: 0 },
      response: new Response(null, { status: 200 }),
    }),
  );
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <App>
        <PipelineDataPanel projectId="link-1" canBind={false} />
      </App>
    </QueryClientProvider>,
  );
}

beforeEach(async () => {
  get.mockReset();
  await i18n.changeLanguage('en');
});
afterEach(cleanup);

describe("the survey data's panel on a repository's card", () => {
  it('says how many sessions were left out, and why, in both languages', async () => {
    show(3);
    const line = await screen.findByTestId('pipeline-data-left-out-main');
    expect(line.textContent).toBe("main: 3 sessions were left out, because their surveys are not in this target's 3D model");

    await i18n.changeLanguage('ro');
    expect((await screen.findByTestId('pipeline-data-left-out-main')).textContent).toBe(
      'main: 3 sesiuni au fost lăsate deoparte, pentru că ridicările lor nu sunt în modelul 3D al acestei ținte',
    );
  });

  it('says nothing of it when none was', async () => {
    show(0);
    await screen.findByTestId('pipeline-data-state-main');
    expect(screen.queryByTestId('pipeline-data-left-out-main')).toBeNull();
  });
});
