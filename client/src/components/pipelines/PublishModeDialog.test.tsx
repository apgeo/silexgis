// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { PipelineProject } from '../../api/hooks.ts';

/**
 * How a repository's releases reach its caves: by hand, after an approved change, or after every
 * build where the installation offers it — that one only once its warning is ticked — and, for the
 * automatic two, what the standing agreement may do.
 */

const save = vi.fn();

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return { ...actual, useSetPipelinePublishMode: () => ({ mutateAsync: save, isPending: false }) };
});

const { default: PublishModeDialog } = await import('./PublishModeDialog.tsx');

function project(mode: PipelineProject['publishing']['mode'] = 'manual', powers: string[] = []): PipelineProject {
  return {
    id: 'p1',
    publishing: { mode, by: null, since: null, powers, pausedCode: null, pausedSince: null },
  } as unknown as PipelineProject;
}

const onClose = vi.fn();

function show(p = project(), everyBuildOffered = false) {
  return render(
    <App>
      <PublishModeDialog caveId="c1" project={p} everyBuildOffered={everyBuildOffered} onClose={onClose} />
    </App>,
  );
}

/** Picks a radio or ticks a checkbox by its test id, wherever antd put the id. */
function choose(testId: string) {
  const element = screen.getByTestId(testId);
  const input = element.tagName === 'INPUT' ? element : (element.querySelector('input') ?? element);
  fireEvent.click(input);
}

const saveButton = () => screen.getByTestId('publish-mode-save') as HTMLButtonElement;

beforeEach(async () => {
  await i18n.changeLanguage('en');
  save.mockReset().mockResolvedValue({});
  onClose.mockReset();
});
afterEach(cleanup);

describe('the publishing mode dialog', () => {
  it('offers every build only where the installation does', () => {
    show();
    expect(screen.queryByTestId('publish-mode-everyBuild')).toBeNull();
    cleanup();
    show(project(), true);
    expect(screen.getByTestId('publish-mode-everyBuild')).toBeTruthy();
  });

  it('saves publishing after an approved change with the powers ticked, each once', async () => {
    show();
    expect(screen.queryByTestId('publish-mode-powers')).toBeNull();
    choose('publish-mode-afterApproval');
    expect(screen.getByText(i18n.t('pipelines.mode.afterApprovalNote'))).toBeTruthy();
    const powers = await screen.findByTestId('publish-mode-powers');
    expect(within(powers).getByText(i18n.t('pipelines.mode.standingLimits'))).toBeTruthy();
    fireEvent.click(within(powers).getByText(i18n.t('pipelines.powers.cave-record')));
    fireEvent.click(saveButton());
    await waitFor(() => expect(save).toHaveBeenCalledWith({ mode: 'afterApproval', acknowledge: ['cave-record'] }));
    expect(onClose).toHaveBeenCalled();
  });

  it('says who sees a layer of a repository with a protected cave, once automatic publishing may add one', async () => {
    show();
    choose('publish-mode-afterApproval');
    const powers = await screen.findByTestId('publish-mode-powers');
    expect(screen.queryByTestId('publish-mode-layer-note')).toBeNull();
    fireEvent.click(within(powers).getByText(i18n.t('pipelines.powers.new-vector-layer')));
    expect((await screen.findByTestId('publish-mode-layer-note')).textContent).toBe(
      'If a cave of the repository has a protected location, the layer is seen only by people allowed to see exactly where every cave of the repository is.',
    );
  });

  it('says who sees a map sheet of a repository with a protected cave, once automatic publishing may add one', async () => {
    show();
    choose('publish-mode-afterApproval');
    const powers = await screen.findByTestId('publish-mode-powers');
    expect(screen.queryByTestId('publish-mode-sheet-note')).toBeNull();
    fireEvent.click(within(powers).getByText(i18n.t('pipelines.powers.new-map-sheet')));
    expect((await screen.findByTestId('publish-mode-sheet-note')).textContent).toBe(
      'If a cave of the repository has a protected location, the map sheet is seen only by people allowed to see exactly where every protected cave of the repository is.',
    );
    expect(screen.queryByTestId('publish-mode-layer-note')).toBeNull();
  });

  it('holds every build back until its warning is ticked', async () => {
    show(project(), true);
    choose('publish-mode-everyBuild');
    expect(await screen.findByTestId('publish-mode-every-build-warning')).toBeTruthy();
    expect(saveButton().disabled).toBe(true);
    choose('publish-mode-understood');
    expect(saveButton().disabled).toBe(false);
    fireEvent.click(saveButton());
    await waitFor(() => expect(save).toHaveBeenCalledWith({ mode: 'everyBuild', acknowledge: [] }));
  });

  it('agrees to no power when publishing goes back to by hand', async () => {
    show(project('afterApproval', ['current-model']));
    choose('publish-mode-manual');
    fireEvent.click(saveButton());
    await waitFor(() => expect(save).toHaveBeenCalledWith({ mode: 'manual', acknowledge: [] }));
  });

  it("says why the mode was refused, in the reader's words, and stays open", async () => {
    save.mockRejectedValue(new ApiError(409, 'pipeline_publish.mode_not_offered'));
    show(project('afterApproval'));
    fireEvent.click(saveButton());
    expect(await screen.findByText(i18n.t('pipelines.publishCodes.pipeline_publish.mode_not_offered'))).toBeTruthy();
    expect(onClose).not.toHaveBeenCalled();
  });

  it('says the live public shares stop once every build is chosen, and nothing before', async () => {
    show({ ...project(), shares: { live: 1, waiting: 0 } } as unknown as PipelineProject, true);
    expect(screen.queryByTestId('publish-mode-shares-line')).toBeNull();
    choose('publish-mode-everyBuild');
    expect((await screen.findByTestId('publish-mode-shares-line')).textContent).toContain(
      '1 public share of this repository stops while it publishes by itself.',
    );
    choose('publish-mode-afterApproval');
    await waitFor(() => expect(screen.queryByTestId('publish-mode-shares-line')).toBeNull());
  });
});
