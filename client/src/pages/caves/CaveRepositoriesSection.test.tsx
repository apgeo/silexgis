// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { App } from 'antd';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import i18n from '../../i18n';
import type { PipelineProject, PipelineRun, PipelineStatus } from '../../api/hooks.ts';

/**
 * A cave's linked repositories: shown only where builds are offered and the cave's survey may be
 * seen, each with its builds, a way to start one, and a form that never shows a kept token back.
 */

let status: PipelineStatus | undefined;
let projects: PipelineProject[] | null | undefined;
let runs: PipelineRun[];
const build = vi.fn();
const save = vi.fn();

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return {
    ...actual,
    usePipelineStatus: () => ({ data: status }),
    usePipelineProjects: (_caveId: string, enabled: boolean) => ({ data: enabled ? projects : undefined }),
    usePipelineRuns: () => ({ data: runs }),
    useBuildPipelineProject: () => ({ mutateAsync: build, isPending: false, variables: undefined }),
    useDeletePipelineProject: () => ({ mutateAsync: vi.fn(), isPending: false }),
    useSavePipelineProject: () => ({ mutateAsync: save, isPending: false }),
  };
});

const { default: CaveRepositoriesSection } = await import('./CaveRepositoriesSection.tsx');

function project(over: Partial<PipelineProject> = {}): PipelineProject {
  return {
    id: 'p1',
    caveId: 'c1',
    caveSurveyId: 's1',
    name: 'Invented repository',
    repositoryUrl: 'https://git.example.invalid/club/cave.git',
    branch: 'main',
    username: null,
    hasToken: true,
    thconfig: 'thconfig',
    scale: null,
    watching: true,
    lastSeenCommit: 'a'.repeat(40),
    lastPolledAt: null,
    pollErrorCode: null,
    writable: true,
    createdAt: '2026-12-01T10:00:00Z',
    ...over,
  } as PipelineProject;
}

function show(canEdit = true) {
  return render(
    <QueryClientProvider client={new QueryClient()}>
      <App>
        <MemoryRouter>
          <CaveRepositoriesSection caveId="c1" canEdit={canEdit} />
        </MemoryRouter>
      </App>
    </QueryClientProvider>,
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  status = { enabled: true, compilerAvailable: true, pollMinutes: 10, localRepositories: false };
  projects = [project()];
  runs = [
    {
      id: 'r1',
      trigger: 'poll',
      ref: 'refs/heads/main',
      commitSha: 'b'.repeat(40),
      status: 'failed',
      errorCode: 'survey_pipeline.config_refused',
      errorMessage: "thconfig, line 3: 'system' runs a program on the server",
      surveyUploadId: 'u1',
      planSchema: 'silexgis/run-plan@1',
      createdAt: '2026-12-02T10:00:00Z',
      startedAt: null,
      finishedAt: null,
      steps: [
        { stepId: 'fetch', stepType: 'git.fetch@1', position: 0, status: 'succeeded', attempt: 1, toolVersion: null, errorCode: null, startedAt: null, finishedAt: null },
        { stepId: 'compile', stepType: 'therion.compile@1', position: 1, status: 'failed', attempt: 1, toolVersion: null, errorCode: null, startedAt: null, finishedAt: null },
      ],
    } as PipelineRun,
  ];
  build.mockReset().mockResolvedValue({});
  save.mockReset().mockResolvedValue({});
});

afterEach(cleanup);

describe('the cave repositories section', () => {
  it('draws nothing where the installation does not build repositories', () => {
    status = { enabled: false, compilerAvailable: false, pollMinutes: 0, localRepositories: false };
    show();
    expect(screen.queryByTestId('cave-repositories')).toBeNull();
  });

  it('draws nothing for a reader the server answers as if the cave had no survey', () => {
    projects = null;
    show();
    expect(screen.queryByTestId('cave-repositories')).toBeNull();
  });

  it('draws nothing for a cave with no repository to somebody who may not link one', () => {
    projects = [];
    show(false);
    expect(screen.queryByTestId('cave-repositories')).toBeNull();
  });

  it('lists a repository, starts a build of it, and opens its builds with the reason one failed', async () => {
    show();
    expect(screen.getByText('Invented repository')).toBeTruthy();
    expect(screen.getByText(/every 10 minutes/)).toBeTruthy();

    fireEvent.click(screen.getByTestId('pipeline-build-p1'));
    await waitFor(() => expect(build).toHaveBeenCalledWith('p1'));

    fireEvent.click(screen.getByRole('button', { name: /expand row/i }));
    expect(await screen.findByText(/'system' runs a program/)).toBeTruthy();
    expect(screen.getByTestId('pipeline-run-status-r1').textContent).toBe('Failed');
    expect(screen.getByRole('link', { name: 'Open the version' }).getAttribute('href')).toBe('/caves/c1/surveys/s1/uploads/u1');
  });

  it('offers no build, edit or unlink to a reader who may not change the cave', () => {
    projects = [project({ writable: false })];
    show(false);
    expect(screen.queryByTestId('pipeline-build-p1')).toBeNull();
    expect(screen.queryByTestId('pipeline-add')).toBeNull();
  });

  it('keeps a stored token unless a new one is typed, and never shows it back', async () => {
    show();
    fireEvent.click(screen.getByTestId('pipeline-edit-p1'));
    const token = await screen.findByLabelText('Access token');
    expect((token as HTMLInputElement).value).toBe('');
    expect(screen.getByText(/A token is kept/)).toBeTruthy();

    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(save).toHaveBeenCalled());
    const sent = save.mock.calls[0][0];
    expect(sent.id).toBe('p1');
    expect(sent.body.token).toBeNull();
    expect(sent.body.clearToken).toBe(false);
    expect(sent.body.repositoryUrl).toBe('https://git.example.invalid/club/cave.git');
  });
});
