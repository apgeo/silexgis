// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { ProcessingJob } from '../../api/hooks/imports.ts';
import type { MaintenanceSweep, MaintenanceSweepKind } from '../../api/hooks/maintenance.ts';
import MaintenancePage from './MaintenancePage.tsx';

// The maintenance sweeps: listed with what each does to whoever may read jobs, started by whoever
// may run them, and a start refused because one is already under way told apart from a failure.

const state = {
  capabilities: { domains: { jobs: 'read, execute' }, isFullAdmin: false } as
    | { domains: Record<string, string>; isFullAdmin: boolean }
    | undefined,
  sweeps: [] as MaintenanceSweep[],
  due: { readerVersion: 2, readByOlderReader: 3, readingQueued: 1 } as
    | { readerVersion: number; readByOlderReader: number; readingQueued: number }
    | undefined,
  started: [] as MaintenanceSweepKind[],
  startOutcome: undefined as unknown,
};

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return {
    // The real predicate: the read/run split is only worth asserting with the one that ships.
    hasAccessAction: actual.hasAccessAction,
    useCapabilities: () => ({ data: state.capabilities }),
  };
});

vi.mock('../../api/hooks/maintenance.ts', async (original) => ({
  ...(await original<typeof import('../../api/hooks/maintenance.ts')>()),
  useMaintenanceSweeps: (enabled: boolean) =>
    enabled ? { isPending: false, isError: false, data: state.sweeps } : { isPending: true, isError: false },
  useSurveyReaderStatus: () => ({ isError: false, data: state.due }),
  useStartMaintenanceSweep: () => ({
    isPending: false,
    mutateAsync: async (kind: MaintenanceSweepKind) => {
      state.started.push(kind);
      if (state.startOutcome instanceof Error) {
        throw state.startOutcome;
      }
      return state.startOutcome;
    },
  }),
}));

function job(kind: string, status: ProcessingJob['status'], extra: Partial<ProcessingJob> = {}): ProcessingJob {
  return {
    id: 41,
    kind,
    status,
    error: null,
    createdAt: '2026-12-05T10:00:00Z',
    startedAt: status === 'queued' ? null : '2026-12-05T10:00:05Z',
    completedAt: status === 'succeeded' || status === 'failed' ? '2026-12-05T10:01:00Z' : null,
    attempts: status === 'queued' ? 0 : 1,
    notBefore: null,
    progressDone: null,
    progressTotal: null,
    ...extra,
  };
}

const KINDS: MaintenanceSweepKind[] = [
  'text-extraction-backfill',
  'document-conversion-backfill',
  'photo-geo-backfill',
  'survey-reading-backfill',
  'survey-leg-dates-backfill',
];

beforeEach(() => {
  state.capabilities = { domains: { jobs: 'read, execute' }, isFullAdmin: false };
  state.sweeps = KINDS.map((kind) => ({ kind, latest: null }));
  state.due = { readerVersion: 2, readByOlderReader: 3, readingQueued: 1 };
  state.started = [];
  state.startOutcome = job('survey-reading-backfill', 'queued');
});

afterEach(() => {
  cleanup();
});

function show() {
  render(
    <App>
      <MaintenancePage />
    </App>,
  );
}

describe('the maintenance page', () => {
  it('lists every sweep with what it does and a Run button, and the survey-dates count', () => {
    show();
    expect(screen.getByRole('heading', { level: 1, name: /Maintenance/ })).toBeInTheDocument();
    for (const kind of KINDS) {
      const card = screen.getByTestId(`maintenance-sweep-${kind}`);
      expect(within(card).getByTestId(`maintenance-run-${kind}`)).toBeEnabled();
      expect(within(card).getByTestId(`maintenance-last-${kind}`)).toHaveTextContent('Never run here.');
    }
    expect(screen.getByTestId('maintenance-sweep-survey-reading-backfill')).toHaveTextContent(
      'The .3d a Therion upload keeps beside its .lox is left alone',
    );
    expect(screen.getByTestId('maintenance-due-survey-leg-dates-backfill')).toHaveTextContent(
      '3 surveys were read by an earlier version and would be read again (1 already waiting or being read).',
    );
    // Counts only on the one sweep that has them.
    expect(screen.getAllByTestId(/^maintenance-due-/)).toHaveLength(1);
  });

  it('says when the survey-dates sweep has nothing to do', () => {
    state.due = { readerVersion: 2, readByOlderReader: 0, readingQueued: 0 };
    show();
    expect(screen.getByTestId('maintenance-due-survey-leg-dates-backfill')).toHaveTextContent(
      'Nothing to do: every survey was read by the present version.',
    );
  });

  it('shows the sweeps without a Run button to somebody who may read jobs but not run them', () => {
    state.capabilities = { domains: { jobs: 'read' }, isFullAdmin: false };
    show();
    expect(screen.getByTestId('maintenance-read-only')).toHaveTextContent('needs the Run right on Jobs');
    expect(screen.getByTestId('maintenance-sweep-photo-geo-backfill')).toBeInTheDocument();
    expect(screen.queryAllByTestId(/^maintenance-run-/)).toHaveLength(0);
  });

  it('is refused to somebody who may not read jobs, and asks nothing of the server', () => {
    state.capabilities = { domains: { caves: 'read, write' }, isFullAdmin: false };
    show();
    expect(screen.getByText('You need administrator rights to see this page.')).toBeInTheDocument();
    expect(screen.queryByTestId('maintenance-page')).not.toBeInTheDocument();
  });

  it('starts a sweep and says it is queued', async () => {
    show();
    fireEvent.click(screen.getByTestId('maintenance-run-survey-reading-backfill'));
    await waitFor(() => expect(state.started).toEqual(['survey-reading-backfill']));
    expect(await screen.findByText('The sweep is queued. How it goes is shown on its card.')).toBeInTheDocument();
  });

  it('tells a sweep already under way apart from a failure to start one', async () => {
    state.startOutcome = new ApiError(409, 'job.sweep_in_progress', 'server wording', {
      code: 'job.sweep_in_progress',
      jobId: 7,
    });
    show();
    fireEvent.click(screen.getByTestId('maintenance-run-photo-geo-backfill'));
    expect(await screen.findByText(/This sweep is already queued or running\./)).toBeInTheDocument();
    cleanup();

    state.startOutcome = new ApiError(500);
    show();
    fireEvent.click(screen.getByTestId('maintenance-run-photo-geo-backfill'));
    expect(await screen.findByText('The sweep could not be started. Try again in a moment.')).toBeInTheDocument();
  });

  it('shows the run under way, and holds the button until it has ended', () => {
    state.sweeps = KINDS.map((kind) => ({
      kind,
      latest: kind === 'survey-leg-dates-backfill' ? job(kind, 'running') : null,
    }));
    show();
    expect(screen.getByTestId('maintenance-last-survey-leg-dates-backfill')).toHaveTextContent('Running');
    expect(screen.getByTestId('maintenance-run-survey-leg-dates-backfill')).toBeDisabled();
    expect(screen.getByTestId('maintenance-run-survey-reading-backfill')).toBeEnabled();
  });

  it('shows how the last run ended, and why when it failed', () => {
    state.sweeps = KINDS.map((kind) => ({
      kind,
      latest:
        kind === 'photo-geo-backfill'
          ? job(kind, 'failed', { error: 'invented failure' })
          : kind === 'text-extraction-backfill'
            ? job(kind, 'succeeded')
            : kind === 'document-conversion-backfill'
              ? job(kind, 'queued')
              : null,
    }));
    show();
    const failed = screen.getByTestId('maintenance-last-photo-geo-backfill');
    expect(failed).toHaveTextContent('Failed');
    expect(failed).toHaveTextContent('invented failure');
    expect(screen.getByTestId('maintenance-run-photo-geo-backfill')).toBeEnabled();
    expect(screen.getByTestId('maintenance-last-text-extraction-backfill')).toHaveTextContent('Finished');
    expect(screen.getByTestId('maintenance-last-document-conversion-backfill')).toHaveTextContent(
      'It is taken once no other work is waiting.',
    );
  });
});
