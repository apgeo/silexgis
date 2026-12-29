// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { App } from 'antd';
import { MemoryRouter } from 'react-router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { PipelineAdminBuilds, PipelineQueue } from '../../api/hooks.ts';

// The administrators' page of the queue and the repository builds: its panels for whoever may read
// jobs, the builds only for a full administrator, and a clean-up asked for by whoever may run jobs.

const state = {
  capabilities: { domains: { jobs: 'read, execute' }, isFullAdmin: true } as
    | { domains: Record<string, string>; isFullAdmin: boolean }
    | undefined,
  queue: undefined as PipelineQueue | undefined,
  builds: undefined as PipelineAdminBuilds | undefined,
  buildsAsked: [] as boolean[],
  collected: 0,
  collectOutcome: undefined as unknown,
};

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return {
    ...actual,
    useCapabilities: () => ({ data: state.capabilities }),
    usePipelineQueue: () =>
      state.queue
        ? { isPending: false, isError: false, data: state.queue }
        : { isPending: true, isError: false, data: undefined },
    usePipelineAdminBuilds: (enabled: boolean) => {
      state.buildsAsked.push(enabled);
      return { isError: false, data: enabled ? state.builds : undefined };
    },
    useRunPipelineRetention: () => ({
      isPending: false,
      mutateAsync: async () => {
        state.collected += 1;
        if (state.collectOutcome instanceof Error) {
          throw state.collectOutcome;
        }
        return { jobId: 7 };
      },
    }),
  };
});

// The public shares' own panel is tested where it lives; here only where it is placed and for whom.
vi.mock('../../components/pipelines/admin/PublicSharesAdmin.tsx', () => ({
  default: () => <div data-testid="public-shares-admin-stub" />,
}));

const { default: PipelineQueuePage } = await import('./PipelineQueuePage.tsx');

function queue(over: Partial<PipelineQueue> = {}): PipelineQueue {
  return {
    enabled: true,
    lanes: [
      { lane: 'general', queued: 2, running: 1, oldestQueuedSeconds: 45, failedLastDay: 0 },
      { lane: 'heavy', queued: 0, running: 0, oldestQueuedSeconds: null, failedLastDay: 0 },
      { lane: 'scans', queued: 1, running: 1, oldestQueuedSeconds: 30, failedLastDay: 0 },
      { lane: 'render-node', queued: 0, running: 0, oldestQueuedSeconds: null, failedLastDay: 0 },
      { lane: 'pipeline', queued: 3, running: 1, oldestQueuedSeconds: 600, failedLastDay: 2 },
    ],
    stepWorkers: 2,
    stepsElsewhere: null,
    runningSteps: [
      { jobId: 91, attempt: 1, stepType: 'therion.compile@3', startedAt: '2026-12-18T10:00:00Z', progressCode: 'compile.waiting', progressFraction: 0.25 },
    ],
    runningScanSteps: [{ jobId: 92, stepId: 'py3dtiles.tile', attempt: 2, startedAt: '2026-12-18T10:05:00Z' }],
    compiler: {
      mode: 'local',
      available: true,
      version: 'therion 6.3.4',
      environment: 'd'.repeat(64),
      confinement: 'landlock',
      landlockAbi: null,
      scopes: [],
      launcher: false,
      pathMode: false,
      isolatesCompiles: false,
      slots: 1,
      turns: 1,
      turnsInUse: 1,
      turnsWaiting: 2,
      serviceState: null,
      serviceStateAgeSeconds: null,
    },
    runners: [
      {
        name: 'therion-worker',
        confined: true,
        perJobIsolation: true,
        resourceLimits: true,
        resourceMetrics: false,
        networkIsolation: true,
        inputProtection: 'copy',
        toolVersion: 'therion 6.3.4',
      },
    ],
    workers: [],
    store: {
      namedBytes: 3 * 1024 * 1024,
      freeBytes: 50 * 1024 * 1024 * 1024,
      minFreeBytes: 2 * 1024 * 1024 * 1024,
      storeMaxBytes: 20 * 1024 * 1024 * 1024,
      projectStoreMaxBytes: 0,
      lastRetentionAt: '2026-12-18T03:00:00Z',
      lastRetentionStatus: 'succeeded',
    },
    ...over,
  } as PipelineQueue;
}

function show(address = '/admin/pipelines') {
  return render(
    <MemoryRouter initialEntries={[address]}>
      <App>
        <PipelineQueuePage />
      </App>
    </MemoryRouter>,
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  state.capabilities = { domains: { jobs: 'read, execute' }, isFullAdmin: true };
  state.queue = queue();
  state.builds = {
    active: [
      {
        runId: 'r1',
        projectId: 'p1',
        projectName: 'Invented repository',
        caveId: 'c1',
        caveName: 'Invented cave',
        status: 'running',
        trigger: 'manual',
        currentStepType: 'therion.compile@3',
        createdAt: '2026-12-18T10:00:00Z',
        startedAt: '2026-12-18T10:00:01Z',
        finishedAt: null,
        errorCode: null,
        caveDeleted: false,
        traceId: null,
      },
    ],
    recent: [],
    largest: [
      {
        projectId: 'p1',
        projectName: 'Invented repository',
        caveId: 'c1',
        caveName: 'Invented cave',
        storeBytes: 1024,
        runs: 4,
        keptRuns: 2,
        storeMaxBytes: 20 * 1024 * 1024 * 1024,
        storeLimitBytes: 20 * 1024 * 1024 * 1024,
        caveDeleted: false,
      },
      {
        projectId: 'p2',
        projectName: 'Another invented repository',
        caveId: 'c2',
        caveName: 'Another invented cave',
        storeBytes: 512,
        runs: 1,
        keptRuns: 0,
        storeMaxBytes: null,
        storeLimitBytes: 5 * 1024 * 1024 * 1024,
        caveDeleted: true,
      },
    ],
  } as PipelineAdminBuilds;
  state.buildsAsked = [];
  state.collected = 0;
  state.collectOutcome = undefined;
});

afterEach(cleanup);

describe('the builds and queue page', () => {
  it('shows the step each scan is in, with builds switched off too', () => {
    state.queue = queue({ enabled: false });
    const { unmount } = show();
    expect(within(screen.getByTestId('pipeline-queue-lanes')).getByText('Scans')).toBeTruthy();
    const scans = screen.getByTestId('pipeline-queue-running-scan-steps');
    expect(within(scans).getByText('Tiling')).toBeTruthy();
    expect(within(scans).getByText('92')).toBeTruthy();
    expect(within(scans).getByText('2')).toBeTruthy();
    unmount();

    // A step this client has no words for is shown as the server names it; and none, as none.
    state.queue = queue({ runningScanSteps: [{ jobId: 93, stepId: 'invented.step', attempt: 1, startedAt: '2026-12-18T10:05:00Z' }] });
    const second = show();
    expect(within(screen.getByTestId('pipeline-queue-running-scan-steps')).getByText('invented.step')).toBeTruthy();
    second.unmount();
    state.queue = queue({ runningScanSteps: [] });
    show();
    expect(within(screen.getByTestId('pipeline-queue-running-scan-steps')).getByText('No scan is being processed.')).toBeTruthy();
  });

  it('is refused to an account that may not read jobs', () => {
    state.capabilities = { domains: {}, isFullAdmin: false };
    show();
    expect(screen.queryByTestId('pipeline-queue-page')).toBeNull();
    expect(screen.getByText(i18n.t('admin.forbidden'))).toBeTruthy();
  });

  it('shows the lanes, the running steps, the compiler, the runners and the store', () => {
    show();
    const lanes = screen.getByTestId('pipeline-queue-lanes');
    expect(within(lanes).getByText('Repository builds')).toBeTruthy();
    expect(within(lanes).getByText('10 min')).toBeTruthy();
    expect(lanes).toHaveTextContent('Build steps this server runs at once: 2');
    expect(within(lanes).queryByTestId('pipeline-queue-steps-elsewhere')).toBeNull();
    const running = screen.getByTestId('pipeline-queue-running-steps');
    expect(within(running).getByText('Compile with Therion')).toBeTruthy();
    expect(within(running).getByText('Waiting for a free compiler. · 25 %')).toBeTruthy();

    const compiler = screen.getByTestId('pipeline-queue-compiler');
    expect(within(compiler).getByText('On this server')).toBeTruthy();
    expect(within(compiler).getByText('Landlock')).toBeTruthy();
    expect(within(compiler).getByTestId('pipeline-queue-launcher-needed')).toBeTruthy();
    expect(within(screen.getByTestId('pipeline-queue-runners')).getByText('therion-worker')).toBeTruthy();

    const store = screen.getByTestId('pipeline-queue-store');
    expect(within(store).getByText('3 MB')).toBeTruthy();
    expect(within(store).getByText('20 GB')).toBeTruthy();
    expect(within(store).getByText('No limit')).toBeTruthy();
    expect(within(store).getByText(i18n.t('admin.pipelines.storeFullNotice'))).toBeTruthy();
    expect(screen.queryByTestId('pipeline-queue-off')).toBeNull();
  });

  it('shows the trace a build has where a collector is told of builds, and no column where none is', () => {
    const { unmount } = show();
    expect(within(screen.getByTestId('pipeline-queue-builds')).queryByText('Trace')).toBeNull();
    unmount();

    state.builds = {
      ...state.builds!,
      active: state.builds!.active.map((b) => ({ ...b, traceId: '4bf92f3577b34da6a3ce929d0e0e4736' })),
    };
    show();
    const builds = within(screen.getByTestId('pipeline-queue-builds'));
    // The heading stands twice where the table scrolls: one of them only measures.
    expect(builds.getAllByText('Trace').length).toBeGreaterThan(0);
    expect(builds.getByText('4bf92f35')).toBeTruthy();
  });

  it('lists the build workers under the runners, and no table while there is none', () => {
    show();
    expect(screen.queryByTestId('pipeline-queue-workers')).toBeNull();
    cleanup();

    state.queue = queue({
      stepsElsewhere: 16,
      workers: [
        { name: 'invented-workstation', online: true, onDemand: false, holding: 1, maxConcurrent: 2 },
        { name: 'invented-ci', online: false, onDemand: true, holding: 0, maxConcurrent: 1 },
        { name: 'invented-laptop', online: false, onDemand: false, holding: 0, maxConcurrent: 1 },
      ],
      runningSteps: [
        { jobId: 91, attempt: 1, stepType: 'therion.compile@4', startedAt: '2026-12-18T10:00:00Z', progressCode: 'worker.waiting', progressFraction: null },
      ],
    });
    show();
    const row = (name: string) => within(screen.getByTestId('pipeline-queue-workers')).getByText(name).closest('tr')!;
    expect(row('invented-workstation')).toHaveTextContent('invented-workstationCalling in1 / 2');
    expect(row('invented-ci')).toHaveTextContent('Started on demand0 / 1');
    expect(row('invented-laptop')).toHaveTextContent('Not calling0 / 1');
    expect(within(screen.getByTestId('pipeline-queue-runners')).queryByText(/invented/)).toBeNull();
    expect(screen.getByTestId('pipeline-queue-steps-elsewhere').textContent).toBe(
      'Besides those, steps that may wait for build workers or run on them at once: 16',
    );
    expect(screen.getByTestId('pipeline-queue-running-steps')).toHaveTextContent('Waiting for a worker.');
  });

  it("shows the compiler's confinement, launcher, slots and path mode as the compiler says them", () => {
    state.queue = queue({
      compiler: {
        ...queue().compiler,
        mode: 'service',
        confinement: 'landlock',
        landlockAbi: 6,
        scopes: ['signal', 'abstract-unix-socket', 'tcp'],
        launcher: true,
        pathMode: true,
        isolatesCompiles: true,
        slots: 2,
        turns: 2,
      },
    });
    show();
    const compiler = screen.getByTestId('pipeline-queue-compiler');
    const text = compiler.textContent ?? '';
    expect(text).toContain('Landlock (ABI 6) · signals, local sockets, TCP connections');
    expect(text).toContain(`${i18n.t('admin.pipelines.launcher')}${i18n.t('admin.pipelines.yes')}`);
    expect(text).toContain(`${i18n.t('admin.pipelines.isolatesCompiles')}${i18n.t('admin.pipelines.yes')}`);
    expect(text).toContain(`${i18n.t('admin.pipelines.pathMode')}${i18n.t('admin.pipelines.yes')}`);
    expect(text).toContain(`${i18n.t('admin.pipelines.slots')}2`);
    expect(text).toContain(`${i18n.t('admin.pipelines.turns')}1 / 2`);
    expect(screen.queryByTestId('pipeline-queue-launcher-needed')).toBeNull();
  });

  it('says that compiles run one at a time only where nothing keeps them apart', () => {
    state.queue = queue({ compiler: { ...queue().compiler, confinement: 'bwrap', isolatesCompiles: true, slots: 8 } });
    show();
    expect(screen.queryByTestId('pipeline-queue-launcher-needed')).toBeNull();
  });

  it('says when there is no compiler', () => {
    state.queue = queue({ compiler: { ...queue().compiler, mode: 'none', available: false, version: null, confinement: 'none' } });
    show();
    expect(screen.getByTestId('pipeline-queue-no-compiler').textContent).toContain('No compiler');
    expect(screen.queryByTestId('pipeline-queue-launcher-needed')).toBeNull();
    expect(screen.queryByTestId('pipeline-queue-workers-compile')).toBeNull();
  });

  it('does not say that nothing is compiled where build workers do it for a server without a compiler', () => {
    state.queue = queue({
      compiler: { ...queue().compiler, mode: 'none', available: false, version: null, confinement: 'none' },
      workers: [{ name: 'invented-workstation', online: true, onDemand: false, holding: 0, maxConcurrent: 1 }],
    });
    show();
    expect(screen.queryByTestId('pipeline-queue-no-compiler')).toBeNull();
    expect(screen.getByTestId('pipeline-queue-workers-compile').textContent).toContain('the build workers below compile');
  });

  it('says when the compile service cannot compile now, and what it last answered', () => {
    state.queue = queue({
      compiler: {
        ...queue().compiler,
        mode: 'service',
        available: false,
        version: null,
        confinement: 'none',
        serviceState: 'secret_refused',
        serviceStateAgeSeconds: 42,
      },
    });
    show();
    const alert = screen.getByTestId('pipeline-queue-service-not-answering');
    expect(alert.textContent).toContain(i18n.t('admin.pipelines.serviceNotAnswering'));
    expect(alert.textContent).toContain(i18n.t('admin.pipelines.serviceState.secret_refused'));
    expect(screen.queryByTestId('pipeline-queue-no-compiler')).toBeNull();
    expect(screen.getByTestId('pipeline-queue-compiler').textContent).toContain(
      i18n.t('admin.pipelines.serviceStateAge', { state: i18n.t('admin.pipelines.serviceState.secret_refused'), seconds: 42 }),
    );
  });

  it('says nothing of a service that has answered that it can compile', () => {
    state.queue = queue({ compiler: { ...queue().compiler, mode: 'service', serviceState: 'answered', serviceStateAgeSeconds: 3 } });
    show();
    expect(screen.queryByTestId('pipeline-queue-service-not-answering')).toBeNull();
    expect(screen.queryByTestId('pipeline-queue-no-compiler')).toBeNull();
  });

  it('marks the builds of a deleted cave so, and only those', () => {
    show();
    const largest = screen.getByTestId('pipeline-builds-largest');
    const marked = within(largest).getAllByTestId('pipeline-build-cave-deleted');
    expect(marked).toHaveLength(1);
    expect(marked[0].textContent).toBe(i18n.t('admin.pipelines.caveDeleted'));
    expect(within(screen.getByTestId('pipeline-builds-active')).queryByTestId('pipeline-build-cave-deleted')).toBeNull();
  });

  it('says builds are switched off, and neither lists builds nor offers a clean-up', () => {
    state.queue = queue({ enabled: false });
    show();
    expect(screen.getByTestId('pipeline-queue-off')).toBeTruthy();
    expect(screen.getByTestId('pipeline-queue-lanes')).toBeTruthy();
    expect(screen.queryByTestId('pipeline-queue-builds')).toBeNull();
    expect(screen.queryByTestId('pipeline-collect-now')).toBeNull();
  });

  it('lists the builds across every cave for a full administrator', () => {
    show();
    const builds = screen.getByTestId('pipeline-queue-builds');
    expect(within(screen.getByTestId('pipeline-builds-active')).getByText('Invented cave')).toBeTruthy();
    expect(within(builds).getByTestId('pipeline-builds-largest')).toBeTruthy();
    expect(state.buildsAsked.every(Boolean)).toBe(true);
  });

  it("shows each repository's space limit, marked where it is the repository's own, and its kept builds", () => {
    show();
    const largest = screen.getByTestId('pipeline-builds-largest');
    const own = within(largest).getByTestId('pipeline-builds-limit-p1');
    expect(own.textContent).toBe(`20 GB${i18n.t('admin.pipelines.ownLimit')}`);
    expect(within(largest).getByTestId('pipeline-builds-limit-p2').textContent).toBe('5 GB');
    expect(within(largest).getAllByText(i18n.t('admin.pipelines.keptRuns')).length).toBeGreaterThan(0);
    const firstRow = own.closest('tr')!;
    expect(within(firstRow).getByText('2')).toBeTruthy();
  });

  it('gives full administrators a tab of the public shares, which the address can open, and nobody else', () => {
    show('/admin/pipelines?tab=shares');
    expect(screen.getByRole('tab', { name: i18n.t('admin.pipelines.shares.title') })).toBeTruthy();
    expect(screen.getByTestId('public-shares-admin-stub')).toBeTruthy();
    cleanup();
    state.capabilities = { domains: { jobs: 'read', settings: 'read' }, isFullAdmin: false };
    show('/admin/pipelines?tab=shares');
    expect(screen.queryByRole('tab', { name: i18n.t('admin.pipelines.shares.title') })).toBeNull();
    expect(screen.queryByTestId('public-shares-admin-stub')).toBeNull();
    // The address asked for a tab this caller may not open: the first one it may is shown instead.
    expect(screen.getByTestId('pipeline-queue-lanes')).toBeTruthy();
  });

  it('does not ask for the builds for anybody else, and says why they are not shown', () => {
    state.capabilities = { domains: { jobs: 'read' }, isFullAdmin: false };
    show();
    expect(screen.queryByTestId('pipeline-queue-builds')).toBeNull();
    expect(screen.getByTestId('pipeline-builds-full-admins').textContent).toBe(i18n.t('admin.pipelines.onlyFullAdmins'));
    expect(state.buildsAsked.some(Boolean)).toBe(false);
    // Reading jobs is not running them: no clean-up is offered.
    expect(screen.queryByTestId('pipeline-collect-now')).toBeNull();
  });

  it('queues a clean-up, and tells one already under way apart from a failure', async () => {
    show();
    fireEvent.click(screen.getByTestId('pipeline-collect-now'));
    await waitFor(() => expect(state.collected).toBe(1));
    expect(await screen.findByText(i18n.t('admin.pipelines.collectQueued'))).toBeTruthy();

    state.collectOutcome = new ApiError(409, 'job.sweep_in_progress', 'server wording', { code: 'job.sweep_in_progress', jobId: 7 });
    fireEvent.click(screen.getByTestId('pipeline-collect-now'));
    expect(await screen.findByText(i18n.t('admin.pipelines.collectInProgress'))).toBeTruthy();
  });

  it('offers no second clean-up while the last one is queued', () => {
    state.queue = queue({ store: { ...queue().store, lastRetentionStatus: 'queued', lastRetentionAt: null } });
    show();
    expect(screen.getByTestId('pipeline-collect-now').hasAttribute('disabled')).toBe(true);
  });
});
