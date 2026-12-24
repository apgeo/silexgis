// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../../i18n';
import { ApiError } from '../../../api/client.ts';
import type { PipelineProject } from '../../../api/hooks.ts';
import type { PipelineShareOptions } from '../../../api/hooks/pipelineShares.ts';

/**
 * The share dialog: the six sentences always shown, both boxes required, the second naming the
 * caves the server says the repository covers now, and those caves sent back with the request.
 */

const make = vi.fn();
const refetch = vi.fn();
let options: PipelineShareOptions;

vi.mock('../../../api/hooks/pipelineShares.ts', async () => {
  const actual = await vi.importActual<typeof import('../../../api/hooks/pipelineShares.ts')>('../../../api/hooks/pipelineShares.ts');
  return {
    ...actual,
    usePipelineShareOptions: () => ({ data: options, isPending: false, isError: false, isSuccess: true, refetch }),
    useMakePipelineShare: () => ({ mutateAsync: make, isPending: false }),
    useChangePipelineShare: () => ({ mutateAsync: vi.fn(), isPending: false }),
  };
});

const { default: MakeShareDialog } = await import('./MakeShareDialog.tsx');

const project = { id: 'p1' } as unknown as PipelineProject;
const onClose = vi.fn();

function show() {
  return render(
    <App>
      <MakeShareDialog caveId="c1" project={project} onClose={onClose} />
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
  refetch.mockReset();
  onClose.mockReset();
  options = {
    outputs: [{ targetId: 'main', outputId: 'plan', fileName: 'plan.pdf', latestReleaseNumber: 3 }],
    coveredCaves: [
      { id: 'cave-a', name: 'Invented cave A' },
      { id: 'cave-b', name: 'Invented cave B' },
    ],
    maxLifetimeDays: null,
  };
});
afterEach(cleanup);

function fill() {
  fireEvent.change(screen.getByTestId('make-share-title'), { target: { value: 'Invented share' } });
  fireEvent.click(screen.getByText(/plan\.pdf/));
}

describe('the share dialog', () => {
  it('always shows the six sentences, and says one protected cave among several closes the whole share', () => {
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
    });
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
