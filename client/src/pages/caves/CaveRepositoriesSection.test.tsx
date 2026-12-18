// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { App } from 'antd';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import i18n from '../../i18n';
import type { PipelineProject, PipelineRun, PipelineStatus, PipelineStep, PipelineStepLog } from '../../api/hooks.ts';

/**
 * A cave's linked repositories: shown only where builds are offered and the cave's survey may be
 * seen, each with its builds, a way to start one, and a form that never shows a kept token back.
 */

let status: PipelineStatus | undefined;
let projects: PipelineProject[] | null | undefined;
let runs: PipelineRun[];
let stepLog: PipelineStepLog | undefined;
const build = vi.fn();
const save = vi.fn();
const cancel = vi.fn();
const retry = vi.fn();
const logAsked = vi.fn();
const runsAsked = vi.fn();

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return {
    ...actual,
    usePipelineStatus: () => ({ data: status }),
    usePipelineProjects: (_caveId: string, enabled: boolean) => ({ data: enabled ? projects : undefined }),
    usePipelineRuns: (projectId: string, enabled = true) => {
      runsAsked(projectId, enabled);
      return { data: enabled ? runs : undefined };
    },
    usePipelineRun: (runId: string) => ({ data: runs.find((run) => run.id === runId) }),
    usePipelineStepLog: (runId: string, stepId: string, options: { enabled: boolean }) => {
      logAsked(runId, stepId, options.enabled);
      return { data: stepLog, error: null };
    },
    useCancelPipelineRun: () => ({ mutateAsync: cancel, isPending: false, variables: undefined }),
    useRetryPipelineRun: () => ({ mutateAsync: retry, isPending: false, variables: undefined }),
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

function step(over: Partial<PipelineStep> = {}): PipelineStep {
  return {
    stepId: 'fetch',
    stepType: 'git.fetch@2',
    position: 0,
    status: 'succeeded',
    attempt: 1,
    toolVersion: null,
    errorCode: null,
    startedAt: '2026-12-02T10:00:00Z',
    finishedAt: '2026-12-02T10:00:04Z',
    placement: 'api',
    dependsOn: [],
    targetId: null,
    reused: false,
    cancellable: true,
    errorMessage: null,
    progressFraction: null,
    progressMessage: null,
    logBytes: 10,
    logTruncated: false,
    ...over,
  };
}

function run(over: Partial<PipelineRun> = {}): PipelineRun {
  return {
    id: 'r1',
    trigger: 'poll',
    ref: 'refs/heads/main',
    commitSha: 'b'.repeat(40),
    status: 'failed',
    errorCode: 'survey_pipeline.config_refused',
    errorMessage: 'The Therion configuration, or a file it inputs, asks for something a build does not allow.',
    surveyUploadId: 'u1',
    planSchema: 'silexgis/run-plan@2',
    createdAt: '2026-12-02T10:00:00Z',
    startedAt: null,
    finishedAt: null,
    steps: [
      step(),
      step({ stepId: 'compile.main', stepType: 'therion.compile@2', position: 1, status: 'failed', errorCode: 'survey_pipeline.config_refused', targetId: 'main' }),
    ],
    definitionSource: 'project',
    template: 'silexgis/default@1',
    cancelRequested: false,
    retryOfRunId: null,
    retryFromStep: null,
    problems: [],
    warnings: [],
    canCancel: false,
    canRetry: false,
    superseded: false,
    ...over,
  };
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
  status = { enabled: true, compilerAvailable: true, pollMinutes: 10, localRepositories: false, fileSchema: 'therion-1.json' };
  projects = [project()];
  runs = [run()];
  stepLog = undefined;
  runsAsked.mockReset();
  build.mockReset().mockResolvedValue({});
  save.mockReset().mockResolvedValue({});
  cancel.mockReset().mockResolvedValue({});
  retry.mockReset().mockResolvedValue({});
  logAsked.mockReset();
});

/** Opens the repository's builds, and the first build's steps. */
async function openRun() {
  fireEvent.click(screen.getAllByRole('button', { name: /expand row/i })[0]);
  await screen.findByTestId('pipeline-runs-p1');
  fireEvent.click(within(screen.getByTestId('pipeline-runs-p1')).getAllByRole('button', { name: /expand row/i })[0]);
  return screen.findByTestId('pipeline-run-detail-r1');
}

afterEach(cleanup);

describe('the cave repositories section', () => {
  it('draws nothing where the installation does not build repositories', () => {
    status = { enabled: false, compilerAvailable: false, pollMinutes: 0, localRepositories: false, fileSchema: 'therion-1.json' };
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
    expect(await screen.findByText(/asks for something a build does not allow/)).toBeTruthy();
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

  it('shows each step with its status, reused and stopped ones included, its attempts and why it failed', async () => {
    runs = [
      run({
        status: 'cancelled',
        errorCode: null,
        errorMessage: null,
        steps: [
          step({ reused: true }),
          step({ stepId: 'compile.main', position: 1, status: 'failed', attempt: 2, errorCode: 'pipeline.step_timeout', errorMessage: 'server words' }),
          step({ stepId: 'ingest', position: 2, status: 'cancelled', startedAt: null, finishedAt: null }),
          step({ stepId: 'report.extra', position: 3, status: 'skipped' }),
          step({ stepId: 'compile.other', position: 4, status: 'running', progressMessage: 'Compiling with Therion.', finishedAt: null }),
          step({ stepId: 'ingest.second', position: 5, status: 'queued', startedAt: null, finishedAt: null }),
        ],
      }),
    ];
    show();
    const detail = await openRun();
    const statusOf = (id: string) => within(detail).getByTestId(`pipeline-step-status-r1-${id}`).textContent;
    expect(statusOf('fetch')).toBe('BuiltReused');
    expect(statusOf('compile.main')).toBe('FailedAttempt 2');
    expect(statusOf('ingest')).toBe('Stopped');
    expect(statusOf('report.extra')).toBe('Skipped');
    expect(statusOf('compile.other')).toBe('Running');
    expect(statusOf('ingest.second')).toBe('Queued');
    // A step made for a target is named as its kind; an unknown kind by its id.
    expect(within(detail).getAllByText('Compile').length).toBe(2);
    expect(within(detail).getByText('report.extra')).toBeTruthy();
    expect(within(detail).getByText('The step ran out of time.')).toBeTruthy();
    expect(within(detail).getByText('Compiling with Therion.')).toBeTruthy();
    expect(within(detail).getAllByText('4 s').length).toBe(3);
    expect(screen.getByTestId('pipeline-run-status-r1').textContent).toBe('Stopped');
  });

  it("lists a pipeline file's problems with their line and column, in the reader's words where it has them", async () => {
    runs = [
      run({
        errorCode: 'pipeline.file_duplicate_key',
        problems: [
          { code: 'pipeline.file_duplicate_key', message: 'The key version is given twice.', line: 3, column: 1 },
          { code: 'pipeline.file_something_new', message: 'A sentence only the server has.', line: 7, column: 12 },
        ],
        steps: [step()],
      }),
    ];
    show();
    const detail = await openRun();
    const problems = within(detail).getByTestId('pipeline-run-problems-r1');
    expect(within(problems).getByText('3:1')).toBeTruthy();
    expect(within(problems).getByText(/gives the same key twice/)).toBeTruthy();
    expect(within(problems).getByText('7:12')).toBeTruthy();
    expect(within(problems).getByText(/A sentence only the server has/)).toBeTruthy();
  });

  it('offers stopping and running again only where the server says the caller may', async () => {
    runs = [
      run({ id: 'r1', status: 'running', errorCode: null, canCancel: true, cancelRequested: false }),
      run({ id: 'r2', status: 'running', errorCode: null, canCancel: false, cancelRequested: true }),
      run({ id: 'r3', status: 'failed', canRetry: true }),
      run({ id: 'r4', status: 'succeeded', errorCode: null, canRetry: true }),
      run({ id: 'r5', status: 'failed', canRetry: false }),
    ];
    show();
    fireEvent.click(screen.getByRole('button', { name: /expand row/i }));
    const list = await screen.findByTestId('pipeline-runs-p1');
    expect(within(list).getByTestId('pipeline-cancel-r1')).toBeTruthy();
    expect(within(list).queryByTestId('pipeline-cancel-r2')).toBeNull();
    expect(within(list).getByText('Stopping')).toBeTruthy();
    expect(within(list).getByTestId('pipeline-retry-r3')).toBeTruthy();
    // A build that succeeded has no step that failed: it is run again only from a step chosen.
    expect(within(list).queryByTestId('pipeline-retry-r4')).toBeNull();
    expect(within(list).queryByTestId('pipeline-retry-r5')).toBeNull();

    fireEvent.click(within(list).getByTestId('pipeline-retry-r3'));
    await waitFor(() => expect(retry).toHaveBeenCalledWith({ runId: 'r3', fromStep: null }));

    fireEvent.click(within(list).getByTestId('pipeline-cancel-r1'));
    fireEvent.click(await screen.findByRole('button', { name: 'OK' }));
    await waitFor(() => expect(cancel).toHaveBeenCalledWith('r1'));
  });

  it('marks a build that stopped short and was superseded by a later one, and offers it no running again', async () => {
    runs = [
      run({ id: 'r1', status: 'failed', canRetry: true }),
      run({ id: 'r2', status: 'failed', superseded: true }),
      run({ id: 'r3', status: 'cancelled', errorCode: null, superseded: true }),
      run({ id: 'r4', status: 'succeeded', errorCode: null, superseded: true }),
    ];
    show();
    fireEvent.click(screen.getByRole('button', { name: /expand row/i }));
    const list = await screen.findByTestId('pipeline-runs-p1');
    expect(within(list).queryByTestId('pipeline-run-superseded-r1')).toBeNull();
    expect(within(list).getByTestId('pipeline-run-superseded-r2').textContent).toBe('Superseded');
    expect(within(list).getByTestId('pipeline-run-superseded-r3')).toBeTruthy();
    // A build that succeeded is not one anybody would run again from where it stopped.
    expect(within(list).queryByTestId('pipeline-run-superseded-r4')).toBeNull();
    for (const id of ['r2', 'r3', 'r4']) {
      expect(within(list).queryByTestId(`pipeline-retry-${id}`)).toBeNull();
    }
  });

  it('runs a build again from the step chosen', async () => {
    runs = [run({ canRetry: true })];
    show();
    const detail = await openRun();
    fireEvent.click(within(detail).getByTestId('pipeline-retry-from-r1-compile.main'));
    await waitFor(() => expect(retry).toHaveBeenCalledWith({ runId: 'r1', fromStep: 'compile.main' }));
  });

  it("opens a step's log for those who may change the cave, and says when it was cut", async () => {
    stepLog = { text: 'Commit abc: 2 files\n', nextOffset: 20, complete: true, truncated: true };
    show();
    const detail = await openRun();
    fireEvent.click(within(detail).getByTestId('pipeline-log-r1-fetch'));
    const drawer = await screen.findByTestId('pipeline-log-drawer');
    expect(within(drawer).getByTestId('pipeline-log-text').textContent).toBe('Commit abc: 2 files\n');
    expect(within(drawer).getByTestId('pipeline-log-cut')).toBeTruthy();
    expect(logAsked).toHaveBeenCalledWith('r1', 'fetch', true);
  });

  it('offers no log to a reader who may not change the cave', async () => {
    projects = [project({ writable: false })];
    show(false);
    const detail = await openRun();
    expect(within(detail).queryByTestId('pipeline-log-r1-fetch')).toBeNull();
  });

  it('says a build is described by the pipeline file, and marks the settings it replaces', async () => {
    runs = [
      run({ id: 'r9', status: 'running', definitionSource: null, errorCode: null }),
      run({ definitionSource: 'repository', warnings: [{ code: 'pipeline.compiler_unavailable', message: 'x' }] }),
    ];
    show();
    // A closed repository does not ask for its builds, so it cannot say yet.
    expect(screen.queryByTestId('pipeline-from-file-p1')).toBeNull();
    expect(runsAsked).not.toHaveBeenCalledWith('p1', true);

    fireEvent.click(screen.getByRole('button', { name: /expand row/i }));
    expect((await screen.findByTestId('pipeline-from-file-p1')).textContent).toContain('silexgis.pipeline.yaml');

    fireEvent.click(screen.getByTestId('pipeline-edit-p1'));
    expect((await screen.findAllByText(/Not used while the repository has silexgis.pipeline.yaml/)).length).toBe(2);
  });

  it('says a build was archived and not compiled', async () => {
    runs = [run({ status: 'succeeded', errorCode: null, warnings: [{ code: 'pipeline.compiler_unavailable', message: 'x' }] })];
    show();
    fireEvent.click(screen.getByRole('button', { name: /expand row/i }));
    expect((await screen.findByTestId('pipeline-run-warning-r1')).textContent).toMatch(/Archived, not compiled/);
  });
});
