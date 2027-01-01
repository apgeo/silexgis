// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { App } from 'antd';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type {
  PipelineArtefact,
  PipelineJoinUpload,
  PipelineProject,
  PipelinePublication,
  PipelineRun,
  PipelineSlot,
  PipelineStatus,
  PipelineStep,
  PipelineStepLog,
} from '../../api/hooks.ts';

/**
 * A cave's linked repositories: shown only where builds are offered and the cave's survey may be
 * seen, each with its builds, a way to start one, and a form that never shows a kept token back.
 */

let status: PipelineStatus | undefined;
let projects: PipelineProject[] | null | undefined;
let runs: PipelineRun[];
let stepLog: PipelineStepLog | undefined;
let canLink = true;
const build = vi.fn();
const save = vi.fn();
const cancel = vi.fn();
const retry = vi.fn();
const keep = vi.fn();
const removeProject = vi.fn();
const setLimit = vi.fn();
let keptRuns: PipelineRun[];
const logAsked = vi.fn();
const runsAsked = vi.fn();
const handOver = vi.fn();
const linkOptionsAsked = vi.fn();
let artefacts: PipelineArtefact[] | undefined;
const artefactsAsked = vi.fn();
const downloadFile = vi.fn();
let slots: PipelineSlot[] = [];
let joinUploads: PipelineJoinUpload[] = [];
const beginJoin = vi.fn();
let livePublication: PipelinePublication | undefined;
let watch: { watching: boolean } | undefined = { watching: false };

vi.mock('../../api/download.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/download.ts')>('../../api/download.ts');
  return { ...actual, downloadFile: (url: string) => downloadFile(url) };
});

// The account signed in: automatic publishing is said to run as somebody else unless it is this one.
let signedIn = 'u-me';
vi.mock('../../auth/auth.tsx', async () => {
  const actual = await vi.importActual<typeof import('../../auth/auth.tsx')>('../../auth/auth.tsx');
  return { ...actual, useAuth: () => ({ user: { profile: { sub: signedIn } }, loading: false }) };
});

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return {
    ...actual,
    usePipelineStatus: () => ({ data: status }),
    usePipelineProjects: (_caveId: string, enabled: boolean) => ({ data: enabled ? projects : undefined }),
    usePipelineLinkOptions: (_caveId: string, enabled: boolean) => {
      linkOptionsAsked(enabled);
      return { data: enabled ? { canLink, cavingGroups: [] } : undefined };
    },
    usePipelineRuns: (projectId: string, enabled = true, kept = false) => {
      runsAsked(projectId, enabled, kept);
      return { data: enabled ? (kept ? keptRuns : runs) : undefined };
    },
    usePipelineRun: (runId: string) => ({ data: runs.find((run) => run.id === runId) }),
    usePipelineStepLog: (runId: string, stepId: string, options: { enabled: boolean }) => {
      logAsked(runId, stepId, options.enabled);
      return { data: stepLog, error: null };
    },
    usePipelineArtefacts: (runId: string, enabled: boolean) => {
      artefactsAsked(runId, enabled);
      return { data: enabled ? artefacts : undefined, isError: false };
    },
    usePipelineOutputDocument: () => ({ data: undefined, isError: false }),
    useCancelPipelineRun: () => ({ mutateAsync: cancel, isPending: false, variables: undefined }),
    useRetryPipelineRun: () => ({ mutateAsync: retry, isPending: false, variables: undefined }),
    useBuildPipelineProject: () => ({ mutateAsync: build, isPending: false, variables: undefined }),
    useDeletePipelineProject: () => ({ mutateAsync: removeProject, isPending: false }),
    useKeepPipelineRun: () => ({ mutateAsync: keep, isPending: false, variables: undefined }),
    useSetPipelineProjectStoreLimit: () => ({ mutateAsync: setLimit, isPending: false }),
    useSavePipelineProject: () => ({ mutateAsync: save, isPending: false }),
    useCave: () => ({ data: undefined }),
    usePipelineTemplates: () => ({ data: [] }),
    usePipelineTemplate: () => ({ data: undefined }),
    useValidatePipeline: () => ({ mutateAsync: vi.fn(), isPending: false }),
    useHandOverPipelineProject: () => ({ mutateAsync: handOver, isPending: false }),
    useCavingGroups: () => ({ data: [] }),
    useUserSearch: (query: string) => ({ data: query ? [{ id: 'u2', label: 'Invented Receiver', email: null }] : [] }),
    useCaveWatch: () => ({ data: watch, isError: false }),
    useSetCaveWatch: () => ({ mutateAsync: vi.fn(), isPending: false }),
    usePipelinePublication: (_projectId: string, number: number | null | undefined) => ({ data: number != null ? livePublication : undefined }),
    usePipelineSlots: () => ({ data: slots }),
    useJoinUploads: () => ({ data: joinUploads, isError: false }),
    useCreatePipelineJoin: () => ({ mutateAsync: beginJoin, isPending: false }),
    usePipelineReleases: () => ({ data: [], isError: false, isPending: false }),
    usePipelinePublications: () => ({ data: [], isError: false, isPending: false }),
    usePublishPreview: () => ({ data: undefined, isError: false, isPending: true }),
    usePublishPipelineRelease: () => ({ mutateAsync: vi.fn(), isPending: false }),
    useSetPipelinePublishMode: () => ({ mutateAsync: vi.fn(), isPending: false }),
  };
});

const { default: CaveRepositoriesSection } = await import('./CaveRepositoriesSection.tsx');
const { DownloadError } = await import('../../api/download.ts');
const { queryKeys } = await import('../../api/hooks.ts');

function allRights(value: boolean): PipelineProject['can'] {
  return {
    edit: value,
    editSource: value,
    operate: value,
    build: value,
    logs: value,
    manage: value,
    handOver: value,
    unlink: value,
    publish: value,
    setAutoPublish: value,
  };
}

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
    watching: true,
    everyCommit: false,
    lastSeenCommit: 'a'.repeat(40),
    lastPolledAt: null,
    pollErrorCode: null,
    createdAt: '2026-12-01T10:00:00Z',
    owner: { id: 'u1', name: 'Invented Owner' },
    visibility: 'authenticated',
    cavingGroupId: null,
    audienceWiderThanCave: false,
    watchPausedCode: null,
    watchPausedSince: null,
    can: allRights(true),
    storeBytes: 1024 * 1024 * 1024,
    keptRuns: 0,
    storeMaxBytes: null,
    storeLimitBytes: 5 * 1024 * 1024 * 1024,
    canSetStoreLimit: false,
    maxKeptRuns: 10,
    publishing: { mode: 'manual', by: null, since: null, powers: [], pausedCode: null, pausedSince: null },
    commands: { allowed: false, by: null, at: null, canSet: false },
    live: null,
    newestRelease: null,
    applying: null,
    targets: [],
    slotsNeedProtecting: 0,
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
    progressCode: null,
    resources: null,
    worker: null,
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
    checks: [],
    canCancel: false,
    canRetry: false,
    superseded: false,
    keptAt: null,
    keptNote: null,
    canKeep: false,
    trialScale: null,
    mapTooLarge: null,
    canTryScale: false,
    canUseScale: false,
    joinTrial: false,
    ...over,
  };
}

function show(mayLink = true, caveProtected = false) {
  canLink = mayLink;
  return render(
    <QueryClientProvider client={new QueryClient()}>
      <App>
        <MemoryRouter>
          <CaveRepositoriesSection caveId="c1" caveProtected={caveProtected} />
        </MemoryRouter>
      </App>
    </QueryClientProvider>,
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  status = { enabled: true, compilerAvailable: true, pollMinutes: 10, localRepositories: false, fileSchema: 'therion-1.json', templateSchema: 'pipeline-template-1.json', publishEveryBuildOffered: false, joinsOffered: false, shellImages: [] };
  projects = [project()];
  runs = [run()];
  stepLog = undefined;
  runsAsked.mockReset();
  build.mockReset().mockResolvedValue({});
  save.mockReset().mockResolvedValue({});
  cancel.mockReset().mockResolvedValue({});
  retry.mockReset().mockResolvedValue({});
  keep.mockReset().mockResolvedValue({});
  removeProject.mockReset().mockResolvedValue(undefined);
  setLimit.mockReset().mockResolvedValue(undefined);
  keptRuns = [];
  logAsked.mockReset();
  handOver.mockReset().mockResolvedValue({});
  linkOptionsAsked.mockReset();
  artefacts = [];
  artefactsAsked.mockReset();
  downloadFile.mockReset().mockResolvedValue(undefined);
  slots = [];
  livePublication = undefined;
  watch = { watching: false };
  signedIn = 'u-me';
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
    status = { enabled: false, compilerAvailable: false, pollMinutes: 0, localRepositories: false, fileSchema: 'therion-1.json', templateSchema: 'pipeline-template-1.json', publishEveryBuildOffered: false, joinsOffered: false, shellImages: [] };
    show();
    expect(screen.queryByTestId('cave-repositories')).toBeNull();
  });

  it('draws nothing for a reader the server answers as if the cave had no survey', () => {
    projects = null;
    show();
    expect(screen.queryByTestId('cave-repositories')).toBeNull();
  });

  it('asks for the link options only once the cave answered its repositories', () => {
    projects = null;
    show();
    expect(linkOptionsAsked).toHaveBeenCalled();
    expect(linkOptionsAsked).not.toHaveBeenCalledWith(true);

    cleanup();
    linkOptionsAsked.mockReset();
    projects = [project()];
    show();
    expect(linkOptionsAsked).toHaveBeenCalledWith(true);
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
    projects = [project({ can: allRights(false) })];
    show(false);
    expect(screen.queryByTestId('pipeline-build-p1')).toBeNull();
    expect(screen.queryByTestId('pipeline-add')).toBeNull();
  });

  it('offers each action on a repository only where the server says the caller holds its right', () => {
    projects = [project({ can: { ...allRights(false), build: true } })];
    show(false);
    expect(screen.getByTestId('pipeline-build-p1')).toBeTruthy();
    expect(screen.queryByTestId('pipeline-edit-p1')).toBeNull();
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
    // Why a step failed, and what a running one is doing, stand in the cell that names the step, the
    // first of its row: any further right is out of sight until the table is scrolled.
    const firstCellOf = (id: string) =>
      within(detail).getByTestId(`pipeline-step-status-r1-${id}`).closest('tr')!.cells[0].textContent;
    expect(firstCellOf('compile.main')).toBe('CompileThe step ran out of time.');
    expect(firstCellOf('compile.other')).toBe('CompileCompiling with Therion.');
    expect(within(detail).getAllByText('4 s').length).toBe(3);
    expect(screen.getByTestId('pipeline-run-status-r1').textContent).toBe('Stopped');
  });

  it('says why a stopped step that could not be confirmed ended kept its folder', async () => {
    runs = [
      run({
        status: 'cancelled',
        errorCode: null,
        errorMessage: null,
        steps: [
          step({ stepId: 'compile.main', position: 1, status: 'cancelled', errorCode: 'pipeline.compile_unsettled', errorMessage: 'server words' }),
          step({ stepId: 'ingest', position: 2, status: 'cancelled', startedAt: null, finishedAt: null }),
        ],
      }),
    ];
    show();
    const detail = await openRun();
    expect(within(detail).getByText(i18n.t('pipelines.errors.compile_unsettled'))).toBeTruthy();
    expect(within(detail).queryByText('server words')).toBeNull();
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

  it('says a map was too large for its page, offers a smaller scale where the server says, and marks a trial with its scale', async () => {
    const tooLarge = { drawnAt: 500, pageLongestM: 6.6, maximalScale: null, proposals: [{ scale: 1000, widthM: 3.3, heightM: 1.3 }], noScaleFits: false };
    runs = [
      run({ id: 'r1', status: 'succeeded', errorCode: null, mapTooLarge: tooLarge, canTryScale: true }),
      run({ id: 'r2', status: 'succeeded', errorCode: null, trialScale: 2000 }),
      run({ id: 'r3', status: 'succeeded', errorCode: null, trialScale: 1000, mapTooLarge: { ...tooLarge, drawnAt: 1000 } }),
      run({ id: 'r4', status: 'succeeded', errorCode: null, mapTooLarge: tooLarge, canTryScale: false }),
      run({ id: 'r5', status: 'succeeded', errorCode: null, joinTrial: true }),
    ];
    show();
    fireEvent.click(screen.getByRole('button', { name: /expand row/i }));
    const list = await screen.findByTestId('pipeline-runs-p1');

    expect(within(list).getByTestId('pipeline-run-too-large-r1').textContent).toContain('too large for a page at 1:500');
    expect(within(list).getByTestId('pipeline-try-scale-r1').textContent).toBe('Try a smaller scale…');
    expect(within(list).queryByTestId('pipeline-run-trial-r1')).toBeNull();
    // Without the right to build, the reason is still said and nothing is offered.
    expect(within(list).getByTestId('pipeline-run-too-large-r4')).toBeTruthy();
    expect(within(list).queryByTestId('pipeline-try-scale-r4')).toBeNull();

    expect(within(list).getByTestId('pipeline-run-trial-r2').textContent).toBe('Trial 1:2000');
    // A build that tries a joined survey is a trial too, and has no scale of its own.
    expect(within(list).getByTestId('pipeline-run-trial-r5').textContent).toBe('Trial of a join');
    expect(within(list).queryByTestId('pipeline-use-scale-r5')).toBeNull();
    expect(within(list).getByTestId('pipeline-use-scale-r2').textContent).toBe('Use 1:2000 from now on…');
    // A trial still too large has no scale to take.
    expect(within(list).getByTestId('pipeline-run-trial-r3')).toBeTruthy();
    expect(within(list).queryByTestId('pipeline-use-scale-r3')).toBeNull();

    fireEvent.click(within(list).getByTestId('pipeline-try-scale-r1'));
    expect(await screen.findByText('Try a smaller scale')).toBeTruthy();
  });

  it('lists the other builds when one is listed without its steps or warnings', async () => {
    const bare = run({ id: 'r2' }) as Partial<PipelineRun>;
    delete bare.steps;
    delete bare.warnings;
    runs = [bare as PipelineRun, run()];
    show();
    fireEvent.click(screen.getAllByRole('button', { name: /expand row/i })[0]);
    const list = await screen.findByTestId('pipeline-runs-p1');
    expect(within(list).getByTestId('pipeline-run-status-r2')).toBeTruthy();
    expect(within(list).getByTestId('pipeline-run-status-r1')).toBeTruthy();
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
    projects = [project({ can: allRights(false) })];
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
    expect((await screen.findByTestId('pipeline-definition-unused')).textContent).toMatch(
      /Not used while the repository has silexgis.pipeline.yaml/,
    );
  });

  it('says a build was archived and not compiled', async () => {
    runs = [run({ status: 'succeeded', errorCode: null, warnings: [{ code: 'pipeline.compiler_unavailable', message: 'x' }] })];
    show();
    fireEvent.click(screen.getByRole('button', { name: /expand row/i }));
    expect((await screen.findByTestId('pipeline-run-warning-r1')).textContent).toMatch(/Archived, not compiled/);
  });

  it("names each repository's owner", () => {
    show();
    expect(screen.getByTestId('pipeline-owner-p1').textContent).toBe('Owner: Invented Owner');
  });

  it('says why automatic builds are paused, for each reason, whether or not a commit is waiting', () => {
    projects = [project({ watchPausedCode: 'pipeline_project.owner_unfit', watchPausedSince: '2026-12-01T10:00:00Z' })];
    show();
    expect(screen.getByTestId('pipeline-paused-p1').textContent).toMatch(/the owner can no longer build this repository/);
    cleanup();
    projects = [project({ watchPausedCode: 'pipeline_project.owner_unconfirmed', watching: false })];
    show();
    expect(screen.getByTestId('pipeline-paused-p1').textContent).toMatch(/given to its cave's owner/);
    cleanup();
    projects = [project()];
    show();
    expect(screen.queryByTestId('pipeline-paused-p1')).toBeNull();
  });

  it("marks a repository whose template is newer, retired or missing, and not one whose template is current", () => {
    for (const [state, words] of [
      // A newer shipped template is an offer, not a fault of the link.
      ['newer', 'Newer template offered'],
      ['retired', 'Template retired'],
      ['missing', 'Template missing'],
    ] as const) {
      projects = [project({ template: 'local/invented@1', templateState: state } as Partial<PipelineProject>)];
      show();
      expect(screen.getByTestId('pipeline-template-state-p1').textContent).toBe(words);
      cleanup();
    }
    projects = [project({ template: 'silexgis/default@1', templateState: 'current' } as Partial<PipelineProject>)];
    show();
    expect(screen.queryByTestId('pipeline-template-state-p1')).toBeNull();
  });

  it('says when a repository is shown to more people than its cave', () => {
    projects = [project({ audienceWiderThanCave: true })];
    show();
    expect(screen.getByTestId('pipeline-audience-wider-p1')).toBeTruthy();
  });

  it('offers access only to a manager, and handing over only where the server says the caller may give it', () => {
    projects = [project({ can: { ...allRights(false), manage: true } })];
    show(false);
    expect(screen.getByTestId('pipeline-access-p1')).toBeTruthy();
    expect(screen.queryByTestId('pipeline-hand-over-p1')).toBeNull();
    cleanup();
    projects = [project({ can: { ...allRights(false), handOver: true } })];
    show(false);
    expect(screen.queryByTestId('pipeline-access-p1')).toBeNull();
    expect(screen.getByTestId('pipeline-hand-over-p1')).toBeTruthy();
  });

  it('hands a repository over to the account chosen, saying what that means, and says a refusal in words', async () => {
    handOver.mockRejectedValueOnce(new ApiError(422, 'pipeline_project.owner_unfit'));
    show();
    fireEvent.click(screen.getByTestId('pipeline-hand-over-p1'));
    const dialog = await screen.findByTestId('pipeline-hand-over');
    expect(dialog.textContent).toMatch(/saved access token stays in use/);
    expect(dialog.textContent).toMatch(/holds every right on this repository/);
    const picker = within(dialog).getByRole('combobox');
    fireEvent.change(picker, { target: { value: 'Inv' } });
    fireEvent.click(await screen.findByText('Invented Receiver'));
    fireEvent.click(screen.getByRole('button', { name: 'Hand over' }));
    expect((await screen.findByTestId('pipeline-hand-over-refusal')).textContent).toMatch(/could not build this repository/);
    expect(handOver).toHaveBeenCalledWith({ id: 'p1', userId: 'u2' });

    fireEvent.click(screen.getByRole('button', { name: 'Hand over' }));
    await waitFor(() => expect(handOver).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(screen.queryByTestId('pipeline-hand-over')).toBeNull());
  });
});

function artefact(over: Partial<PipelineArtefact> = {}): PipelineArtefact {
  return {
    id: 'a1',
    stepId: 'compile.main',
    port: 'outputs',
    kind: 'therion.output',
    path: 'files/cave.pdf',
    fileName: 'cave.pdf',
    sizeBytes: 2048,
    sha256: 'c'.repeat(64),
    outputId: 'plan-pdf',
    targetId: 'main',
    available: true,
    maySaveAsDocument: false,
    ...over,
  };
}

describe('a build opened: its stage, its figures, its notes and its files', () => {
  it('words a running step by its stage code in the reader\'s language, and shows the server\'s words for a code it does not know', async () => {
    await i18n.changeLanguage('ro');
    runs = [
      run({
        status: 'running',
        errorCode: null,
        steps: [
          step({ status: 'running', finishedAt: null, progressCode: 'compile.waiting', progressMessage: 'Waiting for a free compiler.' }),
          step({ stepId: 'compile.main', position: 1, status: 'running', finishedAt: null, progressCode: 'compile.later-stage', progressMessage: 'Some later stage.' }),
        ],
      }),
    ];
    show();
    await openRun();
    expect(screen.getByTestId('pipeline-step-stage-r1-fetch').textContent).toBe('Se așteaptă un compilator liber.');
    expect(screen.getByTestId('pipeline-step-stage-r1-compile.main').textContent).toBe('Some later stage.');
  });

  it('names the build worker a step ran on, and nothing for a step this server ran', async () => {
    runs = [run({ steps: [step(), step({ stepId: 'compile.main', position: 1, worker: 'invented-workstation' })] })];
    show();
    await openRun();
    expect(screen.getByTestId('pipeline-step-worker-r1-compile.main')).toHaveTextContent('On invented-workstation');
    expect(screen.queryByTestId('pipeline-step-worker-r1-fetch')).toBeNull();
  });

  it('shows the processor time and the largest program after the duration, and a tag for why a step was stopped', async () => {
    runs = [
      run({
        steps: [
          step({ resources: { source: 'wait4', wallMs: 4000, cpuMs: 3500, maxRssBytes: 64 * 1024 * 1024, outputBytes: 10, killedBy: null, confinement: 'landlock' } }),
          step({
            stepId: 'compile.main',
            position: 1,
            status: 'failed',
            resources: { source: 'wait4', wallMs: 9000, cpuMs: null, maxRssBytes: null, outputBytes: null, killedBy: 'cpu', confinement: null },
          }),
        ],
      }),
    ];
    show();
    await openRun();
    expect(screen.getByTestId('pipeline-step-figures-r1-fetch').textContent).toBe('CPU 3.5 s · largest program 64 MB');
    expect(screen.queryByTestId('pipeline-step-figures-r1-compile.main')).toBeNull();
    expect(screen.getByTestId('pipeline-step-killed-r1-compile.main').textContent).toBe('Processor limit');
    expect(screen.queryByTestId('pipeline-step-killed-r1-fetch')).toBeNull();
  });

  it('lists an ended build\'s files by step, each a button that downloads it with the account\'s token and no link to the API', async () => {
    runs = [run({ status: 'succeeded', errorCode: null })];
    artefacts = [
      artefact({ id: 'a0', stepId: 'fetch', port: 'snapshot', kind: 'git.snapshot', path: 'snapshot.tar', fileName: 'snapshot.tar', outputId: null }),
      artefact(),
      artefact({ id: 'a2', path: 'files/cave.3d', fileName: 'cave.3d', sizeBytes: 300 * 1024 * 1024, outputId: '3d' }),
    ];
    show();
    const detail = await openRun();
    expect(artefactsAsked).toHaveBeenCalledWith('r1', true);
    const files = within(detail).getByTestId('pipeline-run-files-r1');
    expect(within(files).getByText('Fetch')).toBeTruthy();
    expect(within(files).getByText('Compile')).toBeTruthy();
    expect(files.querySelectorAll('a[href*="/api/"]')).toHaveLength(0);

    fireEvent.click(within(files).getByTestId('pipeline-file-a1'));
    await waitFor(() => expect(downloadFile).toHaveBeenCalledWith('/api/v1/pipeline-runs/r1/artefacts/a1'));

    // A file over 256 MB says, before it is pressed, that it passes through the browser's memory.
    expect(within(files).getByTestId('pipeline-file-large-a2').textContent).toBe(
      'A large file: it is loaded into the browser before it is saved.',
    );
    expect(within(files).queryByTestId('pipeline-file-large-a1')).toBeNull();
  });

  it.each([
    [404, 'This file is no longer there. The list of files has been refreshed.'],
    [403, 'You may no longer download this file. The list of files has been refreshed.'],
  ])('says a file answered %i is gone or not allowed, and reads the list again', async (code, said) => {
    const invalidate = vi.spyOn(QueryClient.prototype, 'invalidateQueries');
    runs = [run({ status: 'succeeded', errorCode: null })];
    artefacts = [artefact()];
    downloadFile.mockRejectedValue(new DownloadError(code, { code: code === 404 ? 'pipeline_artefact.not_found' : 'acl.forbidden' }));
    show();
    const detail = await openRun();

    fireEvent.click(within(within(detail).getByTestId('pipeline-run-files-r1')).getByTestId('pipeline-file-a1'));

    expect(await screen.findByText(said)).toBeTruthy();
    expect(screen.queryByText('The file could not be downloaded.')).toBeNull();
    expect(invalidate).toHaveBeenCalledWith({ queryKey: queryKeys.pipelineArtefacts('r1') });
    invalidate.mockRestore();
  });

  it('says only that a download failed for any other failure, and leaves the list as it is', async () => {
    const invalidate = vi.spyOn(QueryClient.prototype, 'invalidateQueries');
    runs = [run({ status: 'succeeded', errorCode: null })];
    artefacts = [artefact()];
    downloadFile.mockRejectedValue(new DownloadError(500));
    show();
    const detail = await openRun();

    fireEvent.click(within(within(detail).getByTestId('pipeline-run-files-r1')).getByTestId('pipeline-file-a1'));

    expect(await screen.findByText('The file could not be downloaded.')).toBeTruthy();
    expect(invalidate).not.toHaveBeenCalledWith({ queryKey: queryKeys.pipelineArtefacts('r1') });
    invalidate.mockRestore();
  });

  it('offers saving a file as a document only where the server says this account may, and while the file is stored', async () => {
    runs = [run({ status: 'succeeded', errorCode: null })];
    artefacts = [
      artefact({ maySaveAsDocument: true }),
      artefact({ id: 'a2', fileName: 'cave.svg' }),
      artefact({ id: 'a3', fileName: 'gone.pdf', maySaveAsDocument: true, available: false }),
    ];
    show();
    const detail = await openRun();
    const files = within(detail).getByTestId('pipeline-run-files-r1');
    expect(Array.from(files.querySelectorAll('[data-testid^="pipeline-save-file-"]')).map((b) => b.getAttribute('data-testid'))).toEqual([
      'pipeline-save-file-a1',
    ]);
    // Found by its id: asked by role, the table inside a table costs jsdom minutes of computed styles.
    const button = within(files).getByTestId('pipeline-save-file-a1');
    expect(button).toHaveAttribute('aria-label', 'Save cave.pdf as a document of the cave');
    fireEvent.click(button);
    expect(await screen.findByTestId('save-output-dialog')).toBeTruthy();
  });

  it('shows a reader only the files the server listed', async () => {
    projects = [project({ can: allRights(false) })];
    runs = [run({ status: 'succeeded', errorCode: null })];
    artefacts = [artefact()];
    show(false);
    const detail = await openRun();
    const files = within(detail).getByTestId('pipeline-run-files-r1');
    const buttons = Array.from(files.querySelectorAll('[data-testid^="pipeline-file-"]')).map((b) => b.getAttribute('data-testid'));
    expect(buttons).toEqual(['pipeline-file-a1']);
  });

  it('asks for no files for a build that has not ended', async () => {
    runs = [run({ status: 'running', errorCode: null })];
    show();
    const running = await openRun();
    expect(within(running).queryByTestId('pipeline-run-files-r1')).toBeNull();
    expect(artefactsAsked).not.toHaveBeenCalled();
  });

  it('shows the unchanged note as information and the other notes as warnings', async () => {
    runs = [
      run({
        status: 'succeeded',
        errorCode: null,
        warnings: [
          { code: 'pipeline.unchanged', message: 'Nothing this survey reads has changed.' },
          { code: 'pipeline.outputs_not_repeatable', message: 'Compiling the same files again gave different outputs.' },
        ],
      }),
    ];
    show();
    await openRun();
    const unchanged = screen.getByTestId('pipeline-run-note-r1-pipeline.unchanged');
    expect(unchanged.className).toContain('ant-alert-info');
    expect(unchanged.textContent).toContain(i18n.t('pipelines.warnings.unchanged'));
    expect(screen.getByTestId('pipeline-run-note-r1-pipeline.outputs_not_repeatable').className).toContain('ant-alert-warning');
  });

  it('words a build refused for want of space by its code, for the repository and for the whole store', async () => {
    runs = [
      run({ id: 'r1', errorCode: 'pipeline.project_store_full', errorMessage: 'server words' }),
      run({ id: 'r2', errorCode: 'pipeline.store_full', errorMessage: 'server words' }),
    ];
    show();
    fireEvent.click(screen.getAllByRole('button', { name: /expand row/i })[0]);
    const list = await screen.findByTestId('pipeline-runs-p1');
    expect(within(list).getByText(i18n.t('pipelines.errors.project_store_full'))).toBeTruthy();
    expect(within(list).getByText(i18n.t('pipelines.errors.store_full'))).toBeTruthy();
  });
});

describe('kept builds and the space a repository uses', () => {
  it('keeps an ended build with the note written for it', async () => {
    runs = [run({ canKeep: true })];
    show();
    fireEvent.click(screen.getByRole('button', { name: /expand row/i }));
    fireEvent.click(await screen.findByTestId('pipeline-keep-r1'));
    fireEvent.change(await screen.findByTestId('pipeline-keep-note'), { target: { value: '  Sent to the invented journal  ' } });
    fireEvent.click(screen.getByRole('button', { name: i18n.t('pipelines.keep') }));
    await waitFor(() => expect(keep).toHaveBeenCalledWith({ runId: 'r1', keep: true, note: 'Sent to the invented journal' }));
  });

  it('marks a kept build with its note, and stops keeping it only once asked', async () => {
    runs = [run({ canKeep: true, keptAt: '2026-12-10T10:00:00Z', keptNote: 'Invented reason' })];
    show();
    fireEvent.click(screen.getByRole('button', { name: /expand row/i }));
    expect((await screen.findByTestId('pipeline-run-kept-note-r1')).textContent).toContain('Invented reason');
    expect(screen.getByTestId('pipeline-run-kept-r1')).toBeTruthy();

    fireEvent.click(screen.getByTestId('pipeline-keep-r1'));
    expect(keep).not.toHaveBeenCalled();
    fireEvent.click(await screen.findByRole('button', { name: /ok|yes/i }));
    await waitFor(() => expect(keep).toHaveBeenCalledWith({ runId: 'r1', keep: false }));
  });

  it('offers no keeping to somebody who may not keep the build', async () => {
    runs = [run({ canKeep: false, keptAt: '2026-12-10T10:00:00Z' })];
    show(false);
    fireEvent.click(screen.getByRole('button', { name: /expand row/i }));
    expect(await screen.findByTestId('pipeline-run-kept-r1')).toBeTruthy();
    expect(screen.queryByTestId('pipeline-keep-r1')).toBeNull();
  });

  it('lists only the kept builds when asked, and says when there are none', async () => {
    runs = [run(), run({ id: 'r2' })];
    keptRuns = [];
    show();
    fireEvent.click(screen.getByRole('button', { name: /expand row/i }));
    await screen.findByTestId('pipeline-runs-p1');
    fireEvent.click(screen.getByTestId('pipeline-kept-only-p1'));
    await waitFor(() => expect(runsAsked).toHaveBeenLastCalledWith('p1', true, true));
    expect(await screen.findByText(i18n.t('pipelines.noKeptRuns'))).toBeTruthy();
  });

  it('asks before unlinking a repository with kept builds, naming how many go with it', async () => {
    projects = [project({ keptRuns: 3 })];
    show();
    fireEvent.click(screen.getByTestId('pipeline-remove-p1'));
    expect(await screen.findByText(i18n.t('pipelines.removeConfirmKept', { count: 3 }))).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: /ok|yes/i }));
    await waitFor(() => expect(removeProject).toHaveBeenCalledWith({ id: 'p1', deleteKept: true }));
  });

  it('unlinks a repository with no kept builds with the plain question', async () => {
    show();
    fireEvent.click(screen.getByTestId('pipeline-remove-p1'));
    expect(await screen.findByText(i18n.t('pipelines.removeConfirm'))).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: /ok|yes/i }));
    await waitFor(() => expect(removeProject).toHaveBeenCalledWith({ id: 'p1', deleteKept: false }));
  });

  it('shows the space used against the limit, and lets only a full administrator set the repository its own', async () => {
    show();
    expect(screen.getByTestId('pipeline-store-p1').textContent).toContain('5');
    expect(screen.queryByTestId('pipeline-store-own-p1')).toBeNull();
    expect(screen.queryByTestId('pipeline-store-limit-p1')).toBeNull();
    cleanup();

    projects = [project({ canSetStoreLimit: true, storeMaxBytes: 2 * 1024 ** 3, storeLimitBytes: 2 * 1024 ** 3 })];
    show();
    expect(screen.getByTestId('pipeline-store-own-p1')).toBeTruthy();
    fireEvent.click(screen.getByTestId('pipeline-store-limit-p1'));
    const input = await screen.findByTestId('pipeline-store-limit-gb');
    expect((input as HTMLInputElement).value).toBe('2');
    fireEvent.change(input, { target: { value: '8' } });
    fireEvent.click(screen.getByRole('button', { name: i18n.t('common.save') }));
    await waitFor(() => expect(setLimit).toHaveBeenCalledWith({ id: 'p1', storeMaxBytes: 8 * 1024 ** 3 }));
  });
});

function publication(over: Partial<PipelinePublication> = {}): PipelinePublication {
  return {
    number: 4,
    releaseNumber: 3,
    previousReleaseNumber: 2,
    kind: 'publish',
    mode: 'manual',
    status: 'applied',
    queued: false,
    errorCode: null,
    publishedBy: { id: 'u5', name: 'Invented Publisher' },
    startedAt: '2026-12-03T10:00:00Z',
    finishedAt: '2026-12-03T10:00:05Z',
    targets: ['main'],
    acknowledged: [],
    actions: [],
    caveRecord: [],
    ...over,
  };
}

function slot(over: Partial<PipelineSlot> = {}): PipelineSlot {
  return {
    targetId: 'main',
    outputId: 'plan-pdf',
    role: 'document',
    caveId: 'c1',
    entityKind: 'document',
    entityId: 'd1',
    entityThere: true,
    lastReleaseNumber: 3,
    lastPublicationNumber: 4,
    changedByHand: false,
    needsProtecting: false,
    retired: false,
    ...over,
  };
}

const live = { releaseNumber: 3, publicationNumber: 4, publishedAt: '2026-12-03T10:00:05Z', uniform: true };
const newest = (number: number, waiting: boolean) => ({ number, commitSha: 'c'.repeat(40), createdAt: '2026-12-04T10:00:00Z', waiting });

describe("the cave repositories section's publishing", () => {
  it('says what is published, by whom, and opens the releases', async () => {
    projects = [project({ live, newestRelease: newest(3, false) })];
    livePublication = publication();
    show();
    const line = screen.getByTestId('pipeline-live-p1').textContent;
    expect(line).toContain('Published: release 3');
    expect(line).toContain('by Invented Publisher');
    expect(screen.queryByTestId('pipeline-waiting-p1')).toBeNull();
    fireEvent.click(screen.getByTestId('pipeline-releases-p1'));
    expect(await screen.findByTestId('releases-drawer')).toBeTruthy();
  });

  it('says nothing is published yet', () => {
    projects = [project({ live: null, newestRelease: null, lastSeenCommit: 'a'.repeat(40) })];
    runs = [run({ status: 'succeeded', errorCode: null, releaseNumber: null })];
    show();
    expect(screen.getByTestId('pipeline-live-p1').textContent).toContain('Nothing published yet');
  });

  it('offers a newer release to whoever may publish it, and opens the publish dialog on it', async () => {
    projects = [project({ live, newestRelease: newest(5, true) })];
    show();
    expect(screen.getByTestId('pipeline-waiting-p1').textContent).toContain('Release 5 is built and waits to be published');
    fireEvent.click(screen.getByTestId('pipeline-publish-p1'));
    expect((await screen.findByTestId('publish-dialog-title')).textContent).toContain('Publish release 5');
  });

  it('tells somebody who may not publish whom to ask, and offers the right to whoever manages the link', () => {
    projects = [project({ live, newestRelease: newest(5, true), can: { ...allRights(false), manage: true } })];
    show();
    expect(screen.queryByTestId('pipeline-publish-p1')).toBeNull();
    expect(screen.getByTestId('pipeline-ask-publish-p1').textContent).toContain('Ask somebody who has Publish');
    expect(screen.getByTestId('pipeline-give-publish-p1')).toBeTruthy();

    cleanup();
    projects = [project({ live, newestRelease: newest(5, true), can: allRights(false) })];
    show();
    expect(screen.getByTestId('pipeline-ask-publish-p1')).toBeTruthy();
    expect(screen.queryByTestId('pipeline-give-publish-p1')).toBeNull();
  });

  it('says a publication is queued, then under way, in place of the release waiting', () => {
    projects = [project({ live, newestRelease: newest(5, false), applying: { number: 6, releaseNumber: 5, queued: true } })];
    show();
    expect(screen.getByTestId('pipeline-applying-p1').textContent).toContain('Release 5 is queued for publishing');
    cleanup();
    projects = [project({ live, newestRelease: newest(5, false), applying: { number: 6, releaseNumber: 5, queued: false } })];
    show();
    expect(screen.getByTestId('pipeline-applying-p1').textContent).toContain('Publishing release 5');
    expect(screen.queryByTestId('pipeline-waiting-p1')).toBeNull();
  });

  it('shows one line per target when the targets do not show the same release', () => {
    projects = [
      project({
        live: { ...live, uniform: false },
        targets: [
          { targetId: 'main', inDefinition: true, caveId: 'c1', caveName: null, bound: false, boundCaveGone: false, liveReleaseNumber: 3, livePublicationNumber: 4 },
          { targetId: 'annex', inDefinition: true, caveId: 'c1', caveName: null, bound: false, boundCaveGone: false, liveReleaseNumber: null, livePublicationNumber: null },
        ],
      }),
    ];
    show();
    const lines = screen.getByTestId('pipeline-live-p1').textContent;
    expect(lines).toContain('main: release 3');
    expect(lines).toContain('annex: nothing published');
  });

  it("lists the cave each target feeds, offers binding and unbinding to whoever may change the source, and to nobody else", async () => {
    const targets = [
      { targetId: 'main', inDefinition: true, caveId: 'c1', caveName: 'Invented Cave', bound: false, boundCaveGone: false, liveReleaseNumber: 3, livePublicationNumber: 4 },
      { targetId: 'annex', inDefinition: true, caveId: 'c2', caveName: 'Invented Annex', bound: true, boundCaveGone: false, liveReleaseNumber: null, livePublicationNumber: null },
      { targetId: 'binned', inDefinition: true, caveId: null, caveName: null, bound: true, boundCaveGone: true, liveReleaseNumber: null, livePublicationNumber: null },
    ];
    projects = [project({ targets })];
    show();
    fireEvent.click(screen.getAllByRole('button', { name: /expand row/i })[0]);
    const table = await screen.findByTestId('pipeline-targets-p1');
    expect(within(table).getByText('Cave')).toBeTruthy();
    expect(within(table).getByTestId('target-cave-main').textContent).toContain('Invented Cave');
    const annex = within(table).getByTestId('target-cave-annex');
    expect(annex.textContent).toContain('Invented Annex');
    expect(within(annex).getByTestId('target-cave-bound')).toBeTruthy();
    expect(within(annex).getByTestId('target-cave-unbind')).toBeTruthy();
    expect(within(table).getByTestId('target-cave-gone')).toBeTruthy();
    expect(within(table).getAllByTestId('target-cave-bind-open')).toHaveLength(3);

    cleanup();
    projects = [project({ targets, can: allRights(false) })];
    show();
    fireEvent.click(screen.getAllByRole('button', { name: /expand row/i })[0]);
    const readOnly = await screen.findByTestId('pipeline-targets-p1');
    expect(within(readOnly).getByTestId('target-cave-annex').textContent).toContain('Invented Annex');
    expect(within(readOnly).queryByTestId('target-cave-bind-open')).toBeNull();
    expect(within(readOnly).queryByTestId('target-cave-unbind')).toBeNull();
  });

  it("shows a single target's cave only once it is bound, so the binding can be undone", async () => {
    projects = [project({ targets: [{ targetId: 'main', inDefinition: true, caveId: 'c1', caveName: 'Invented Cave', bound: false, boundCaveGone: false, liveReleaseNumber: null, livePublicationNumber: null }] })];
    show();
    fireEvent.click(screen.getAllByRole('button', { name: /expand row/i })[0]);
    await screen.findByTestId('pipeline-runs-p1');
    expect(screen.queryByTestId('pipeline-targets-p1')).toBeNull();

    cleanup();
    projects = [project({ targets: [{ targetId: 'main', inDefinition: true, caveId: 'c2', caveName: 'Invented Annex', bound: true, boundCaveGone: false, liveReleaseNumber: null, livePublicationNumber: null }] })];
    show();
    fireEvent.click(screen.getAllByRole('button', { name: /expand row/i })[0]);
    expect(within(await screen.findByTestId('pipeline-targets-p1')).getByTestId('target-cave-unbind')).toBeTruthy();
  });

  it("names the cave a repository hangs from on the page of a cave one of its targets is bound to, and not on its own cave's page", () => {
    projects = [project({ caveId: 'c9', caveName: 'Invented Mother Cave' })];
    show();
    expect(screen.getByTestId('pipeline-linked-on').textContent).toBe('Linked on Invented Mother Cave');

    cleanup();
    projects = [project({ caveName: 'Invented Cave' })];
    show();
    expect(screen.queryByTestId('pipeline-linked-on')).toBeNull();
  });

  it('says how publishing runs and opens the mode dialog, offering every build only where the installation does', async () => {
    projects = [project({ publishing: { mode: 'afterApproval', by: { id: 'u5', name: 'Invented Publisher' }, since: null, powers: [], pausedCode: null, pausedSince: null } })];
    show();
    expect(screen.getByTestId('pipeline-mode-p1').textContent).toBe('Publishing: after an approved change, as Invented Publisher');
    fireEvent.click(screen.getByTestId('pipeline-mode-change-p1'));
    expect(await screen.findByTestId('publish-mode-dialog')).toBeTruthy();
    expect(screen.getByTestId('publish-mode-afterApproval')).toBeTruthy();
    expect(screen.queryByTestId('publish-mode-everyBuild')).toBeNull();
  });

  it('says why automatic publishing is paused, in the reader\'s words', () => {
    projects = [
      project({
        newestRelease: newest(5, true),
        publishing: { mode: 'everyBuild', by: { id: 'u5', name: 'Invented Publisher' }, since: null, powers: [], pausedCode: 'pipeline_publish.new_power', pausedSince: null },
      }),
    ];
    show();
    const paused = screen.getByTestId('pipeline-publish-paused-p1').textContent ?? '';
    expect(paused).toContain('Automatic publishing is paused:');
    expect(paused).toContain(i18n.t('pipelines.publishCodes.pipeline_publish.new_power'));
    expect(paused).not.toContain('pipeline_publish');
  });

  it('says the new model could not be read and offers to roll back to the release before it', async () => {
    projects = [project({ live, newestRelease: newest(3, false) })];
    livePublication = publication({
      actions: [
        { targetId: 'main', caveId: 'c1', caveName: null, outputId: 'lox', role: 'model', outcome: 'update', code: null, entityId: 'm1', changedByHand: false, changedSinceRelease: null, notes: null, stationLinksLost: null, readingFailed: true, notOnCaveDocuments: false, onlyForPlacers: false, readByFewer: false },
      ],
    });
    show();
    expect(screen.getByTestId('pipeline-model-unreadable-p1').textContent).toContain('The new 3D model could not be read');
    fireEvent.click(screen.getByTestId('pipeline-rollback-p1'));
    expect((await screen.findByTestId('publish-dialog-title')).textContent).toContain('Roll back to release 2');
  });

  it('lists what the repository writes, with the two warnings, and offers a protected cave\'s document as a download', async () => {
    slots = [
      slot({ changedByHand: true }),
      slot({ outputId: 'lox', role: 'model', entityKind: 'survey-model', entityId: 'm1' }),
      slot({ outputId: 'extended-pdf', entityId: 'd2', needsProtecting: true }),
    ];
    show(true, true);
    fireEvent.click(screen.getByRole('button', { name: /expand row/i }));
    const table = await screen.findByTestId('pipeline-slots-p1');
    expect(within(table).getByTestId('pipeline-slot-hand-plan-pdf').textContent).toContain('Changed by hand');
    expect(within(table).getByTestId('pipeline-slot-protect-extended-pdf')).toBeTruthy();
    // The model is opened where it is; a document of a protected cave is downloaded as published.
    expect(within(table).getByRole('link', { name: 'Open' }).getAttribute('href')).toBe('/caves/c1');
    fireEvent.click(within(table).getByTestId('pipeline-slot-download-plan-pdf'));
    await waitFor(() => expect(downloadFile).toHaveBeenCalledWith('/api/v1/pipeline-projects/p1/latest/plan-pdf?target=main'));
  });

  it('links a document a repository writes on a cave that is not protected', async () => {
    slots = [slot()];
    show();
    fireEvent.click(screen.getByRole('button', { name: /expand row/i }));
    const table = await screen.findByTestId('pipeline-slots-p1');
    expect(within(table).getByRole('link', { name: 'Open' }).getAttribute('href')).toBe('/documents/d1');
    expect(within(table).queryByTestId('pipeline-slot-download-plan-pdf')).toBeNull();
  });

  it('names the release a build made, or that it changed nothing, in place of a survey version', async () => {
    runs = [run({ status: 'succeeded', errorCode: null, releaseNumber: 4, releaseUnchanged: false })];
    show();
    fireEvent.click(screen.getByRole('button', { name: /expand row/i }));
    expect((await screen.findByTestId('pipeline-run-release-r1')).textContent).toBe('Release 4');
    expect(screen.queryByText('Open the version')).toBeNull();
    cleanup();
    runs = [run({ status: 'succeeded', errorCode: null, releaseNumber: 4, releaseUnchanged: true })];
    show();
    fireEvent.click(screen.getByRole('button', { name: /expand row/i }));
    expect((await screen.findByTestId('pipeline-run-release-r1')).textContent).toBe('Unchanged (release 4)');
  });

  it('offers to follow the cave from the card header', () => {
    show();
    expect(screen.getByTestId('cave-repositories-watch')).toBeTruthy();
  });

  it('warns before saving settings that automatic publishing run in another name will be switched off, and says so after', async () => {
    projects = [project({ can: { ...allRights(true), publish: false }, publishing: { mode: 'afterApproval', by: { id: 'u5', name: 'Invented Publisher' }, since: null, powers: [], pausedCode: null, pausedSince: null } })];
    save.mockResolvedValue({ ...project(), autoPublish: 'switchedOff' });
    show();
    fireEvent.click(screen.getByTestId('pipeline-edit-p1'));
    expect((await screen.findByTestId('pipeline-auto-publish-warning')).textContent).toContain(
      'Automatic publishing runs as Invented Publisher. Saving this change will switch it off.',
    );
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Automatic publishing was switched off.')).toBeTruthy();
  });

  it('opens the mode dialog after a save that made the caller the account automatic publishing runs as', async () => {
    projects = [project({ publishing: { mode: 'afterApproval', by: { id: 'u5', name: 'Invented Publisher' }, since: null, powers: [], pausedCode: null, pausedSince: null } })];
    save.mockResolvedValue({ ...projects[0], autoPublish: 'takenOver' });
    show();
    fireEvent.click(screen.getByTestId('pipeline-edit-p1'));
    expect((await screen.findByTestId('pipeline-auto-publish-warning')).textContent).toContain('will make you the account it runs as');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByTestId('publish-mode-dialog')).toBeTruthy();
  });

  it('gives no warning to the account automatic publishing runs as', async () => {
    signedIn = 'u5';
    projects = [project({ publishing: { mode: 'afterApproval', by: { id: 'u5', name: 'Invented Publisher' }, since: null, powers: [], pausedCode: null, pausedSince: null } })];
    show();
    fireEvent.click(screen.getByTestId('pipeline-edit-p1'));
    await screen.findByTestId('pipeline-form');
    expect(screen.queryByTestId('pipeline-auto-publish-warning')).toBeNull();
  });
});

describe('a repository on the installation’s own git server, on the card', () => {
  const hosted = (over: Partial<NonNullable<PipelineProject['hosted']>> = {}) => ({
    name: 'invented-cave',
    cloneUrl: 'https://git.example.invalid/silexgis/invented-cave.git',
    protectBranch: false,
    tagPublications: true,
    pushers: 2,
    ...over,
  });

  it('shows where to clone it from, and who can change its branch by name and number', () => {
    projects = [project({ hosted: hosted() })];
    show();
    expect(screen.getByTestId('pipeline-clone-url-p1')).toHaveTextContent('https://git.example.invalid/silexgis/invented-cave.git');
    expect(screen.getByTestId('pipeline-branch-pushers-p1')).toHaveTextContent('SilexGIS, and 2 people who manage this link, can change main');
  });

  it('says only SilexGIS changes a protected branch', () => {
    projects = [project({ hosted: hosted({ protectBranch: true, pushers: 0 }) })];
    show();
    expect(screen.getByTestId('pipeline-branch-pushers-p1')).toHaveTextContent('Only SilexGIS can change main');
  });

  it('says who can clone it: that a clone is kept, and the rule ending with the caves it once held', async () => {
    projects = [project({ hosted: hosted() })];
    show();
    fireEvent.click(screen.getByTestId('pipeline-who-can-clone-open-p1'));
    const rule = await screen.findByTestId('pipeline-who-can-clone-p1');
    expect(rule).toHaveTextContent('Taking access away later does not take that copy back.');
    const lines = Array.from(rule.children, (line) => line.textContent);
    expect(lines.at(-1)).toBe('and it stays closed to people who may not see a cave this repository once held.');
    expect(lines).toHaveLength(6);
  });

  it('gives the two git lines that fill an empty repository, and not once something has been pushed', () => {
    projects = [project({ hosted: hosted(), lastSeenCommit: null, pollErrorCode: 'pipeline.branch_missing' })];
    show();
    const empty = screen.getByTestId('pipeline-hosted-empty-p1');
    expect(empty).toHaveTextContent('This repository is empty. Push your project to it:');
    expect(empty).toHaveTextContent('git remote add silexgis https://git.example.invalid/silexgis/invented-cave.git');
    expect(empty).toHaveTextContent('git push silexgis main');
    cleanup();

    projects = [project({ hosted: hosted() })];
    show();
    expect(screen.queryByTestId('pipeline-hosted-empty-p1')).toBeNull();
  });

  it('shows a link to an address as before, with none of this', () => {
    show();
    expect(screen.getByText('https://git.example.invalid/club/cave.git')).toBeInTheDocument();
    expect(screen.queryByTestId('pipeline-hosted-p1')).toBeNull();
  });

  // A private repository whose sign-in is refused answers the look as a refused sign-in. On a link
  // to an address that is the user name or token typed for it; on a hosted link there is none to
  // correct, so the card sends the reader to an administrator instead.
  it('says a refused sign-in in words that fit the link: its own token for an address, an administrator for a hosted one', async () => {
    const tooltipOf = async (id: string) => {
      fireEvent.mouseOver(screen.getByTestId(id));
      return (await screen.findByRole('tooltip')).textContent;
    };
    projects = [project({ hosted: hosted(), lastSeenCommit: 'a'.repeat(40), pollErrorCode: 'pipeline.git_auth' })];
    show();
    expect(screen.queryByTestId('pipeline-hosted-empty-p1')).toBeNull();
    expect(await tooltipOf('pipeline-poll-error-p1')).toBe(
      "This installation's git server refused SilexGIS's own sign-in. An administrator can see why on the git server's page.",
    );
    cleanup();

    projects = [project({ pollErrorCode: 'pipeline.git_auth' })];
    show();
    expect(await tooltipOf('pipeline-poll-error-p1')).toBe('The repository refused the user name or token.');
  });

  it('has the hosted sentences in both languages', async () => {
    const { HOSTED_POLL_ERROR_KEYS } = await import('./hostedLink.ts');
    expect(Object.keys(HOSTED_POLL_ERROR_KEYS)).toEqual(['pipeline.git_auth']);
    for (const key of Object.values(HOSTED_POLL_ERROR_KEYS)) {
      for (const language of ['en', 'ro']) {
        const text = i18n.getFixedT(language)(key);
        expect(text, `${language} ${key}`).not.toBe(key);
      }
    }
  });
});

describe('joining a survey to a linked project', () => {
  beforeEach(() => {
    status = { ...status!, joinsOffered: true };
  });

  it('is offered to whoever may change the link and build it, and begins with the survey chosen', async () => {
    beginJoin.mockReset().mockResolvedValue({ id: 'j1' });
    joinUploads = [{ uploadId: 'u7', title: 'Invented branch', versionAt: '2026-12-01T10:00:00Z', caveId: 'c1', caveName: 'Invented Cave', joinId: null }];
    show();
    fireEvent.click(screen.getByTestId('pipeline-join-p1'));
    fireEvent.click(await screen.findByRole('radio', { name: /Invented branch/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Begin' }));
    await waitFor(() => expect(beginJoin).toHaveBeenCalledWith({ uploadId: 'u7', projectId: 'p1', targetId: null }));
  });

  it('is not offered to somebody who may only build', () => {
    projects = [project({ can: { ...allRights(false), build: true } })];
    show();
    expect(screen.getByTestId('pipeline-build-p1')).toBeInTheDocument();
    expect(screen.queryByTestId('pipeline-join-p1')).toBeNull();
  });

  it('is not offered where the installation does not join surveys', () => {
    status = { ...status!, joinsOffered: false };
    show();
    expect(screen.getByTestId('pipeline-build-p1')).toBeInTheDocument();
    expect(screen.queryByTestId('pipeline-join-p1')).toBeNull();
  });

  it('says what is missing when no survey of the caves can be joined', async () => {
    joinUploads = [];
    show();
    fireEvent.click(screen.getByTestId('pipeline-join-p1'));
    expect(await screen.findByText(/No survey of these caves/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Begin' })).toBeDisabled();
  });
});
