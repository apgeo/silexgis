// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import i18n from '../../i18n';
import type { PipelineRun, PipelineScaleChange } from '../../api/hooks.ts';

/**
 * Trying a build whose map was too large for its page at a smaller scale, and taking a trial's
 * scale for good: the scales offered and one's own, and what taking it changes — the link's
 * settings, or a line of the repository shown to be changed by hand.
 */

const tryScale = vi.fn();
const useScale = vi.fn();
const build = vi.fn();
let change: PipelineScaleChange | undefined;

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return {
    ...actual,
    useTryPipelineScale: () => ({ mutateAsync: tryScale, isPending: false }),
    usePipelineScaleChange: () => ({ data: change, error: null }),
    useUsePipelineScale: () => ({ mutateAsync: useScale, isPending: false }),
    useBuildPipelineProject: () => ({ mutateAsync: build, isPending: false }),
  };
});

const { MapTooLargeLine, TrialScaleDialog, UseScaleDialog } = await import('./PipelineScaleDialogs.tsx');

function run(over: Partial<PipelineRun> = {}): PipelineRun {
  return {
    id: 'r1',
    trigger: 'manual',
    ref: 'refs/heads/main',
    commitSha: 'b'.repeat(40),
    status: 'succeeded',
    errorCode: null,
    errorMessage: null,
    surveyUploadId: 'u1',
    planSchema: 'silexgis/run-plan@2',
    createdAt: '2026-12-02T10:00:00Z',
    startedAt: null,
    finishedAt: '2026-12-02T10:01:00Z',
    steps: [],
    definitionSource: 'project',
    template: 'silexgis/default@1',
    cancelRequested: false,
    retryOfRunId: null,
    retryFromStep: null,
    problems: [],
    warnings: [],
    checks: [],
    canCancel: false,
    canRetry: true,
    superseded: false,
    keptAt: null,
    keptNote: null,
    canKeep: false,
    trialScale: null,
    mapTooLarge: {
      drawnAt: 500,
      pageLongestM: 6.6,
      maximalScale: null,
      proposals: [
        { scale: 1000, widthM: 3.3, heightM: 1.3 },
        { scale: 2000, widthM: 1.7, heightM: 0.7 },
        { scale: 2500, widthM: 1.3, heightM: 0.5 },
      ],
      noScaleFits: false,
    },
    canTryScale: true,
    canUseScale: false,
    joinTrial: false,
    ...over,
  };
}

function settingsChange(over: Partial<PipelineScaleChange> = {}): PipelineScaleChange {
  return { scale: 2000, where: 'settings', path: null, line: null, text: null, adds: false, inSettings: true, canEdit: true, ...over };
}

const renderIn = (node: React.ReactNode) => render(<App>{node}</App>);

beforeEach(async () => {
  await i18n.changeLanguage('en');
  tryScale.mockReset().mockResolvedValue({ id: 'r2' });
  useScale.mockReset().mockResolvedValue({});
  build.mockReset().mockResolvedValue({});
  change = undefined;
});

afterEach(cleanup);

describe('MapTooLargeLine', () => {
  const none = { drawnAt: 500, pageLongestM: 6.6, maximalScale: 750_000, proposals: [], noScaleFits: true };

  it('says that no scale fits, and where to look, when Therion rules every scale out', () => {
    renderIn(<MapTooLargeLine tooLarge={none} />);

    expect(screen.getByText(/no scale down to 1:100000, the smallest a build draws at, fits it/)).toBeTruthy();
  });

  it('says nothing of it when a scale may fit', () => {
    renderIn(<MapTooLargeLine tooLarge={{ ...none, noScaleFits: false }} />);

    expect(screen.getByText(/too large for a page at 1:500/)).toBeTruthy();
    expect(screen.queryByText(/no scale down to/)).toBeNull();
  });
});

describe('TrialScaleDialog', () => {
  it('offers the scales that fit with the size of the plan at each, the first chosen, and starts a trial at it', async () => {
    const onClose = vi.fn();
    renderIn(<TrialScaleDialog run={run()} projectId="p1" onClose={onClose} />);

    expect(screen.getByText(/too large for a page at 1:500 \(about 6\.6 m\)/)).toBeTruthy();
    expect(screen.getByTestId('pipeline-trial-scale-1000').closest('label')?.textContent).toContain('1:1000 — about 3.3 × 1.3 m');
    expect(screen.getByTestId('pipeline-trial-scale-2500')).toBeTruthy();
    expect(screen.getByText(/does not change the repository or the survey/)).toBeTruthy();

    fireEvent.click(screen.getByTestId('pipeline-trial-scale-2000').closest('label')!);
    fireEvent.click(screen.getByTestId('pipeline-trial-start'));

    await waitFor(() => expect(tryScale).toHaveBeenCalledWith({ runId: 'r1', scale: 2000 }));
    await waitFor(() => expect(onClose).toHaveBeenCalled());
  });

  it('takes a scale of its own only when it is a whole number above the one drawn at', async () => {
    renderIn(<TrialScaleDialog run={run()} projectId="p1" onClose={vi.fn()} />);
    const own = screen.getByTestId('pipeline-trial-own-value');

    fireEvent.change(own, { target: { value: '400' } });
    fireEvent.blur(own);
    await waitFor(() => expect(screen.getByText(/Give a whole number above 500/)).toBeTruthy());
    expect((screen.getByTestId('pipeline-trial-start') as HTMLButtonElement).disabled).toBe(true);

    fireEvent.change(own, { target: { value: '7500' } });
    await waitFor(() => expect((screen.getByTestId('pipeline-trial-start') as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(screen.getByTestId('pipeline-trial-start'));
    await waitFor(() => expect(tryScale).toHaveBeenCalledWith({ runId: 'r1', scale: 7500 }));
  });

  it('with no scale reckoned to fit, starts from a scale of its own', () => {
    renderIn(
      <TrialScaleDialog
        run={run({ mapTooLarge: { drawnAt: 500, pageLongestM: null, maximalScale: null, proposals: [], noScaleFits: false } })}
        projectId="p1"
        onClose={vi.fn()}
      />,
    );

    expect(screen.getByText('The map is too large for a page at 1:500. The 3D model and the other drawings were made.')).toBeTruthy();
    expect((screen.getByTestId('pipeline-trial-start') as HTMLButtonElement).disabled).toBe(true);
  });
});

describe('UseScaleDialog', () => {
  const trial = run({ id: 't1', trialScale: 2000, mapTooLarge: null, canTryScale: false, canUseScale: true });

  it('changes the settings and builds again, when the settings give the scale and the reader may build', async () => {
    change = settingsChange();
    const onClose = vi.fn();
    renderIn(<UseScaleDialog run={trial} caveId="c1" projectId="p1" canBuild onClose={onClose} />);

    expect(screen.getByText(/reuses this trial's compile/)).toBeTruthy();
    fireEvent.click(screen.getByTestId('pipeline-use-scale-confirm'));

    await waitFor(() => expect(useScale).toHaveBeenCalledWith('t1'));
    await waitFor(() => expect(build).toHaveBeenCalledWith('p1'));
    await waitFor(() => expect(onClose).toHaveBeenCalled());
  });

  it('changes only the settings for a reader who may edit them and not build', async () => {
    change = settingsChange();
    renderIn(<UseScaleDialog run={trial} caveId="c1" projectId="p1" canBuild={false} onClose={vi.fn()} />);

    fireEvent.click(screen.getByTestId('pipeline-use-scale-confirm'));

    await waitFor(() => expect(useScale).toHaveBeenCalledWith('t1'));
    expect(build).not.toHaveBeenCalled();
  });

  it('says only an editor may take it, and offers nothing to press, to a reader who may not edit the settings', () => {
    change = settingsChange({ canEdit: false });
    renderIn(<UseScaleDialog run={trial} caveId="c1" projectId="p1" canBuild onClose={vi.fn()} />);

    expect(screen.getByText(/Only somebody who may change this link's settings/)).toBeTruthy();
    expect((screen.getByTestId('pipeline-use-scale-confirm') as HTMLButtonElement).disabled).toBe(true);
  });

  it("shows the line of the repository's pipeline file to change, and no button that would change the settings", () => {
    change = settingsChange({ where: 'pipeline-file', path: 'silexgis.pipeline.yaml', line: 5, text: 'scale: 2000', inSettings: false });
    renderIn(<UseScaleDialog run={{ ...trial, definitionSource: 'repository' }} caveId="c1" projectId="p1" canBuild onClose={vi.fn()} />);

    expect(screen.getByText('The repository sets the scale itself. Change line 5 of silexgis.pipeline.yaml to:')).toBeTruthy();
    expect(screen.getByTestId('pipeline-scale-change-text').textContent).toContain('scale: 2000');
    expect(screen.getByText(/SilexGIS does not write to the repository/)).toBeTruthy();
    expect(screen.queryByTestId('pipeline-use-scale-confirm')).toBeNull();
  });

  it("shows the Therion layout's line, and offers the settings in its place", async () => {
    change = settingsChange({ where: 'layout', path: 'thconfig', line: 4, text: 'scale 1 2000', inSettings: true });
    renderIn(<UseScaleDialog run={trial} caveId="c1" projectId="p1" canBuild={false} onClose={vi.fn()} />);

    expect(screen.getByText('The repository sets the scale itself. Change line 4 of thconfig to:')).toBeTruthy();
    expect(screen.getByTestId('pipeline-scale-change-text').textContent).toContain('scale 1 2000');
    expect(screen.getByText(/Or set 1:2000 in this link's settings instead/)).toBeTruthy();
    fireEvent.click(screen.getByTestId('pipeline-use-scale-confirm'));
    await waitFor(() => expect(useScale).toHaveBeenCalledWith('t1'));
  });
});
