// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { PipelineProject } from '../../api/hooks.ts';

/** Whether a repository's own commands may run: allowed only once the warning is ticked, stopped at once. */

const save = vi.fn();

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return { ...actual, useSetPipelineCommands: () => ({ mutateAsync: save, isPending: false }) };
});

const { default: CommandsDialog } = await import('./CommandsDialog.tsx');

const onClose = vi.fn();

function show(allowed: boolean) {
  const project = {
    id: 'p1',
    name: 'Invented repository',
    commands: { allowed, by: allowed ? { id: 'u1', name: 'Invented Admin' } : null, at: null, canSet: true },
  } as unknown as PipelineProject;
  render(
    <App>
      <CommandsDialog caveId="c1" project={project} images={['tools']} onClose={onClose} />
    </App>,
  );
}

const saveButton = () => screen.getByTestId('commands-save') as HTMLButtonElement;

beforeEach(async () => {
  await i18n.changeLanguage('en');
  save.mockReset().mockResolvedValue({});
  onClose.mockReset();
});
afterEach(cleanup);

describe('CommandsDialog', () => {
  it('allows the commands only once the warning is ticked', async () => {
    show(false);
    expect(screen.getByText(i18n.t('pipelines.commands.warning'))).toBeTruthy();
    expect(screen.getByText(/tools/)).toBeTruthy();
    expect(saveButton().disabled).toBe(true);
    fireEvent.click(screen.getByText(i18n.t('pipelines.commands.understood')));
    fireEvent.click(saveButton());
    await waitFor(() => expect(save).toHaveBeenCalledWith(true));
    await waitFor(() => expect(onClose).toHaveBeenCalled());
  });

  it('says who allowed them and stops them without a question', async () => {
    show(true);
    expect(screen.getByText(/Invented Admin/)).toBeTruthy();
    fireEvent.click(saveButton());
    await waitFor(() => expect(save).toHaveBeenCalledWith(false));
  });

  it('stays open and says why when the server refuses', async () => {
    save.mockRejectedValue(new ApiError(409, 'pipeline_commands.not_offered'));
    show(false);
    fireEvent.click(screen.getByText(i18n.t('pipelines.commands.understood')));
    fireEvent.click(saveButton());
    expect(await screen.findByText(i18n.t('pipelines.commands.notOffered'))).toBeTruthy();
    expect(onClose).not.toHaveBeenCalled();
  });
});
