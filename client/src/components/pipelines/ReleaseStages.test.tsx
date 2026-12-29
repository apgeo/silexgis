// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { PipelineRelease, PipelineStageState, ReleaseStage } from '../../api/hooks.ts';

/**
 * A repository's stages: which release is on each, what keeps a release from one in words, and that
 * moving is offered only where the server says the reader may.
 */

let stages: PipelineStageState[] = [];
const move = vi.fn();

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return {
    ...actual,
    usePipelineStages: (_projectId: string, enabled: boolean) => ({ data: enabled ? stages : undefined }),
    useMovePipelineRelease: () => ({ mutateAsync: move, isPending: false }),
  };
});

const { StageLines, StageTags, StagesButton } = await import('./ReleaseStages.tsx');

const stage = (over: Partial<ReleaseStage> = {}): ReleaseStage => ({
  id: 'review',
  title: 'For review',
  here: false,
  been: false,
  mayMove: false,
  refusal: null,
  missing: [],
  ...over,
});

const release = (...of: ReleaseStage[]) => ({ number: 4, stages: of }) as unknown as PipelineRelease;

const show = (what: React.ReactNode) => render(<App>{what}</App>);

beforeEach(async () => {
  await i18n.changeLanguage('en');
  stages = [];
  move.mockReset().mockResolvedValue([]);
});
afterEach(cleanup);

describe('the stages of a repository', () => {
  it('says which release is on each, and which stage is gone from the pipeline file', () => {
    stages = [
      { id: 'review', title: 'For review', inDefinition: true, releaseNumber: 4, movedAt: '2026-12-20T10:00:00Z', movedBy: { id: 'u1', name: 'Invented Reviewer' } },
      { id: 'drawn', title: null, inDefinition: true, releaseNumber: null, movedAt: null, movedBy: null },
      { id: 'old', title: null, inDefinition: false, releaseNumber: 2, movedAt: null, movedBy: null },
    ];
    show(<StageLines projectId="p1" enabled />);
    expect(screen.getByTestId('pipeline-stage-review').textContent).toContain('For review: release 4, moved there by Invented Reviewer');
    expect(screen.getByTestId('pipeline-stage-drawn').textContent).toBe('drawn: no release yet');
    expect(screen.getByTestId('pipeline-stage-old').textContent).toBe('old: release 2 (no longer in the pipeline file)');
  });

  it('draws nothing for a repository without stages', () => {
    show(
      <>
        <StageLines projectId="p1" enabled />
        <StageTags release={release()} />
        <StagesButton projectId="p1" release={release()} />
      </>,
    );
    expect(screen.queryByTestId('pipeline-stages')).toBeNull();
    expect(screen.queryByTestId('release-stages-4')).toBeNull();
  });

  it('says what each stage still asks for, and offers a move only where the reader may make it', async () => {
    show(
      <StagesButton
        projectId="p1"
        release={release(
          stage({ mayMove: true }),
          stage({ id: 'done', title: null, refusal: 'pipeline_stage.stage_needed', missing: ['review'] }),
          stage({ id: 'clean', title: 'Clean', refusal: 'pipeline_stage.checks_needed' }),
          stage({ id: 'here', title: 'Here', here: true, been: true }),
        )}
      />,
    );
    fireEvent.click(screen.getByTestId('release-stages-4'));
    const list = await screen.findByTestId('release-stages-list-4');
    expect(list.textContent).toContain('First: For review');
    expect(list.textContent).toContain('It is there now.');
    // The refusal in words, never its code.
    expect(list.textContent).not.toContain('pipeline_stage');
    expect(list.querySelectorAll('button')).toHaveLength(1);

    fireEvent.click(screen.getByRole('button', { name: 'Move here: For review' }));
    await waitFor(() => expect(move).toHaveBeenCalledWith({ stage: 'review', release: 4 }));
    expect(await screen.findByText('Release 4 is now on For review.')).toBeTruthy();
  });

  it('says why a move was refused', async () => {
    move.mockRejectedValue(new ApiError(409, 'pipeline_stage.already_there', 'This release is there already.'));
    show(<StagesButton projectId="p1" release={release(stage({ mayMove: true }))} />);
    fireEvent.click(screen.getByTestId('release-stages-4'));
    fireEvent.click(await screen.findByTestId('release-move-4-review'));
    await waitFor(() => expect(document.querySelector('.ant-message-error')?.textContent).toBeTruthy());
    expect(document.querySelector('.ant-message-error')?.textContent).not.toContain('pipeline_stage');
  });

  it('marks a release with the stages it is on', () => {
    show(<StageTags release={release(stage({ here: true }), stage({ id: 'other' }))} />);
    expect(screen.getByTestId('release-stage-4-review').textContent).toBe('On For review');
    expect(screen.queryByTestId('release-stage-4-other')).toBeNull();
  });
});
