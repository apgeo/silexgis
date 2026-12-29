// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../../i18n';
import { ApiError } from '../../../api/client.ts';
import type { PipelineProject } from '../../../api/hooks.ts';
import type { PipelineShare, PipelineShareOptions } from '../../../api/hooks/pipelineShares.ts';

/**
 * The share dialog: the six sentences always shown, both boxes required, the second naming the
 * caves the server says the repository covers now, and those caves sent back with the request; the
 * step for caves whose location is protected; and the choice between the newest version and one kept.
 */

const make = vi.fn();
const refetch = vi.fn();
const change = vi.fn();
const asked = vi.fn();
let placeholder = false;
let options: PipelineShareOptions;

vi.mock('../../../api/hooks/pipelineShares.ts', async () => {
  const actual = await vi.importActual<typeof import('../../../api/hooks/pipelineShares.ts')>('../../../api/hooks/pipelineShares.ts');
  return {
    ...actual,
    usePipelineShareOptions: (_: string, __: boolean, publication: number | null) => {
      asked(publication);
      return { data: options, isPending: false, isError: false, isSuccess: true, isPlaceholderData: placeholder, refetch };
    },
    useMakePipelineShare: () => ({ mutateAsync: make, isPending: false }),
    useChangePipelineShare: () => ({ mutateAsync: change, isPending: false }),
  };
});

const { default: MakeShareDialog } = await import('./MakeShareDialog.tsx');

const project = { id: 'p1' } as unknown as PipelineProject;
const onClose = vi.fn();

function show(share?: PipelineShare) {
  return render(
    <App>
      <MakeShareDialog caveId="c1" project={project} share={share} onClose={onClose} />
    </App>,
  );
}

function tick(testId: string) {
  const element = screen.getByTestId(testId);
  fireEvent.click(element.tagName === 'INPUT' ? element : (element.querySelector('input') ?? element));
}

const save = () => screen.getByTestId('make-share-save') as HTMLButtonElement;

beforeEach(async () => {
  await i18n.changeLanguage('en');
  make.mockReset().mockResolvedValue({ address: 'https://silex.example/p/builds/t' });
  change.mockReset().mockResolvedValue({});
  asked.mockReset();
  placeholder = false;
  refetch.mockReset();
  onClose.mockReset();
  options = {
    outputs: [{ targetId: 'main', outputId: 'plan', fileName: 'plan.pdf', latestReleaseNumber: 3 }],
    coveredCaves: [
      { id: 'cave-a', name: 'Invented cave A' },
      { id: 'cave-b', name: 'Invented cave B' },
    ],
    maxLifetimeDays: null,
    protectedCaves: [],
    heldCaves: [],
    versions: [
      { publication: 7, releaseNumber: 3, publishedAt: '2026-12-20T10:00:00Z' },
      { publication: 4, releaseNumber: 2, publishedAt: '2026-11-20T10:00:00Z' },
    ],
  };
});
afterEach(cleanup);

function fill() {
  fireEvent.change(screen.getByTestId('make-share-title'), { target: { value: 'Invented share' } });
  fireEvent.click(screen.getByText(/plan\.pdf/));
}

describe('the share dialog', () => {
  it('always shows the six sentences, and says the files may show any of several caves', () => {
    show();
    const warnings = screen.getByTestId('make-share-warnings').textContent ?? '';
    for (const sentence of ['anybody', 'copies', 'latest', 'looked', 'address', 'closes']) {
      expect(warnings).toContain(i18n.t(`pipelines.share.warn.${sentence}`));
    }
    expect(warnings).toContain(i18n.t('pipelines.share.severalCaves'));
  });

  it('names in its second box the caves it was given', () => {
    show();
    expect(screen.getByTestId('make-share-checked').textContent).toContain('Invented cave A, Invented cave B');
  });

  it('cannot be sent with either box unticked', () => {
    show();
    fill();
    expect(save().disabled).toBe(true);
    tick('make-share-understood');
    expect(save().disabled).toBe(true);
    tick('make-share-checked');
    expect(save().disabled).toBe(false);
    tick('make-share-understood');
    expect(save().disabled).toBe(true);
  });

  it('sends the caves its second box named, with both ticks', async () => {
    show();
    fill();
    tick('make-share-understood');
    tick('make-share-checked');
    fireEvent.click(save());
    await waitFor(() => expect(make).toHaveBeenCalledTimes(1));
    expect(make.mock.calls[0]![0]).toMatchObject({
      title: 'Invented share',
      items: [{ target: 'main', output: 'plan' }],
      understood: true,
      checked: true,
      coveredCaves: ['cave-a', 'cave-b'],
      publication: null,
    });
    expect(make.mock.calls[0]![0]).not.toHaveProperty('protectedCaves');
  });

  it('asks in a step of its own for the caves whose location is protected, and sends exactly those', async () => {
    options = { ...options, protectedCaves: [{ id: 'cave-b', name: 'Invented cave B' }] };
    show();
    fill();
    tick('make-share-understood');
    tick('make-share-checked');
    const warning = screen.getByTestId('make-share-protected');
    for (const sentence of ['where', 'forever', 'yours']) {
      expect(warning.textContent).toContain(i18n.t(`pipelines.share.protected.${sentence}`));
    }
    expect(warning.textContent).toContain('Invented cave B');
    expect(warning.textContent).not.toContain('Invented cave A');
    expect(save().disabled).toBe(true);
    tick('make-share-protected-confirm');
    fireEvent.click(save());
    await waitFor(() => expect(make).toHaveBeenCalledTimes(1));
    expect(make.mock.calls[0]![0]).toMatchObject({ protectedCaves: ['cave-b'] });
  });

  it('does not let a tick given for one protected cave stand for another', () => {
    options = { ...options, protectedCaves: [{ id: 'cave-b', name: 'Invented cave B' }] };
    const { rerender } = show();
    fill();
    for (const box of ['make-share-understood', 'make-share-checked', 'make-share-protected-confirm']) {
      tick(box);
    }
    expect(save().disabled).toBe(false);
    options = { ...options, protectedCaves: [...options.protectedCaves, { id: 'cave-a', name: 'Invented cave A' }] };
    rerender(
      <App>
        <MakeShareDialog caveId="c1" project={project} onClose={onClose} />
      </App>,
    );
    expect(save().disabled).toBe(true);
    expect((screen.getByTestId('make-share-protected-confirm').querySelector('input') as HTMLInputElement).checked).toBe(false);
  });

  it('keeps one version when that is chosen, says so in place of the newest, and sends its publication', async () => {
    show();
    fireEvent.click(screen.getByText(i18n.t('pipelines.share.versionFixed')));
    const warnings = screen.getByTestId('make-share-warnings').textContent ?? '';
    expect(warnings).toContain(i18n.t('pipelines.share.warn.fixed'));
    expect(warnings).not.toContain(i18n.t('pipelines.share.warn.latest'));
    fill();
    tick('make-share-understood');
    tick('make-share-checked');
    expect(save().disabled).toBe(true);
    fireEvent.mouseDown(screen.getByTestId('make-share-version-pick').querySelector('.ant-select-content, .ant-select-selector') ?? screen.getByRole('combobox'));
    fireEvent.click(await screen.findByText(/^Release 2 ·/));
    await waitFor(() => expect(asked).toHaveBeenLastCalledWith(4));
    fireEvent.click(save());
    await waitFor(() => expect(make).toHaveBeenCalledTimes(1));
    expect(make.mock.calls[0]![0]).toMatchObject({ publication: 4 });
  });

  it('cannot be sent over the files of the version shown before, while the new one is asked for', () => {
    placeholder = true;
    show();
    fill();
    tick('make-share-understood');
    tick('make-share-checked');
    expect(save().disabled).toBe(true);
  });

  it('shows the version of a share being changed and does not offer another', async () => {
    const share = {
      id: 's1',
      title: 'Invented share',
      state: 'closedConfirmationLapsed',
      items: [{ slug: 'main-plan', label: null, targetId: 'main', outputId: 'plan' }],
      version: { publication: 4, releaseNumber: 2, publishedAt: '2026-11-20T10:00:00Z', newerExists: true },
    } as unknown as PipelineShare;
    show(share);
    expect(asked).toHaveBeenLastCalledWith(4);
    expect(screen.getByText(i18n.t('pipelines.share.confirmTitle'))).toBeTruthy();
    expect(screen.getByTestId('make-share-version-kept').textContent).toContain('Release 2');
    expect(screen.queryByTestId('make-share-version-pick')).toBeNull();
    expect((screen.getAllByRole('radio') as HTMLInputElement[]).every((r) => r.disabled)).toBe(true);
    tick('make-share-understood');
    tick('make-share-checked');
    fireEvent.click(save());
    await waitFor(() => expect(change).toHaveBeenCalledTimes(1));
    expect(change.mock.calls[0]![0]).toMatchObject({ shareId: 's1', body: { publication: 4 } });
  });

  it('names a cave the files were made over and the repository is not linked to now, and sends it', async () => {
    options = { ...options, heldCaves: [{ id: 'cave-c', name: 'Invented cave C' }] };
    show();
    fill();
    expect(screen.getByTestId('make-share-held').textContent).toContain('Invented cave C');
    expect(screen.getByTestId('make-share-checked').textContent).toContain('Invented cave A, Invented cave B, Invented cave C');
    tick('make-share-understood');
    tick('make-share-checked');
    fireEvent.click(save());
    await waitFor(() => expect(make).toHaveBeenCalledTimes(1));
    expect(make.mock.calls[0]![0]).toMatchObject({ coveredCaves: ['cave-a', 'cave-b'], heldCaves: ['cave-c'] });
  });

  it('does not let the second box, ticked for some caves, stand when the files are of one more', () => {
    const { rerender } = show();
    fill();
    tick('make-share-understood');
    tick('make-share-checked');
    expect(save().disabled).toBe(false);
    options = { ...options, heldCaves: [{ id: 'cave-c', name: 'Invented cave C' }] };
    rerender(
      <App>
        <MakeShareDialog caveId="c1" project={project} onClose={onClose} />
      </App>,
    );
    expect(save().disabled).toBe(true);
  });

  it('closes when somebody else changed the share meanwhile: it is no longer the one being edited', async () => {
    change.mockRejectedValue(new ApiError(409, 'pipeline_share.changed_since_seen'));
    show({
      id: 's1', title: 'Invented share', state: 'open', version: null,
      items: [{ slug: 'main-plan', label: null, targetId: 'main', outputId: 'plan' }],
    } as unknown as PipelineShare);
    tick('make-share-understood');
    tick('make-share-checked');
    fireEvent.click(save());
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(await screen.findByText(i18n.t('pipelines.share.refusals.changed_since_seen'))).toBeTruthy();
  });

  it('asks for the protected caves again when they changed meanwhile', async () => {
    options = { ...options, protectedCaves: [{ id: 'cave-b', name: 'Invented cave B' }] };
    make.mockRejectedValue(new ApiError(409, 'pipeline_share.protected_caves_changed'));
    show();
    fill();
    for (const box of ['make-share-understood', 'make-share-checked', 'make-share-protected-confirm']) {
      tick(box);
    }
    fireEvent.click(save());
    await waitFor(() => expect(refetch).toHaveBeenCalled());
    expect(save().disabled).toBe(true);
  });

  it('clears the second box and asks for the caves again when they changed meanwhile', async () => {
    make.mockRejectedValue(new ApiError(409, 'pipeline_share.caves_changed'));
    show();
    fill();
    tick('make-share-understood');
    tick('make-share-checked');
    fireEvent.click(save());
    await waitFor(() => expect(refetch).toHaveBeenCalled());
    expect(save().disabled).toBe(true);
    expect(onClose).not.toHaveBeenCalled();
  });
});
