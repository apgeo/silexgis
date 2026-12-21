// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';

/**
 * "Bind to another cave…": the warning about who stops seeing the repository shown before anything
 * is sent, the cave picked from the search (the repository's own and the current one not offered),
 * the request sent, the server's refusal shown in place, and what the binding did to automatic
 * publishing said. Every id and name below is invented.
 */

const put = vi.fn();
vi.mock('../../api/client.ts', async (original) => ({
  ...(await original<typeof import('../../api/client.ts')>()),
  api: { PUT: (...args: unknown[]) => put(...args) },
}));

// The cave search asks the server; here it offers one invented cave to pick.
vi.mock('../selector/ObjectSelector.tsx', () => ({
  default: ({ onPick, exclude }: { onPick?: (hit: { id: string; title: string } | null) => void; exclude?: string[] }) => (
    <button type="button" data-testid="pick-cave" data-exclude={(exclude ?? []).join(',')} onClick={() => onPick?.({ id: 'cave-b', title: 'Invented second cave' })}>
      pick
    </button>
  ),
}));

const { default: TargetCaveDialog } = await import('./TargetCaveDialog.tsx');

function answer(autoPublish = 'unchanged') {
  return {
    data: { targets: [{ targetId: 'second', inDefinition: true, caveId: 'cave-b', caveName: 'Invented second cave', bound: true, boundCaveGone: false }], autoPublish },
    response: new Response(null, { status: 200 }),
  };
}

function refusal(status: number, code: string) {
  return { error: { status, code, detail: 'invented' }, response: new Response(null, { status }) };
}

function show(onClose: () => void = () => {}, children?: ReactNode) {
  const client = new QueryClient({ defaultOptions: { mutations: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <App>
        <TargetCaveDialog projectId="link-1" targetId="second" exclude={['cave-a']} onClose={onClose} />
        {children}
      </App>
    </QueryClientProvider>,
  );
}

function bindButton() {
  return within(screen.getByRole('dialog')).getByRole('button', { name: 'Bind' });
}

beforeEach(async () => {
  put.mockReset();
  await i18n.changeLanguage('en');
});
afterEach(cleanup);

describe('binding a target of a repository to another cave', () => {
  it('warns who stops seeing the repository before anything is sent, and waits for a cave', () => {
    show();
    expect(screen.getByTestId('target-cave-warning').textContent).toContain(
      "People who cannot see that cave's exact position will no longer see this repository.",
    );
    expect(bindButton()).toHaveProperty('disabled', true);
    expect(screen.getByTestId('pick-cave').getAttribute('data-exclude')).toBe('cave-a');
    expect(put).not.toHaveBeenCalled();
  });

  it('binds the target to the cave picked and closes', async () => {
    put.mockResolvedValue(answer());
    const onClose = vi.fn();
    show(onClose);

    fireEvent.click(screen.getByTestId('pick-cave'));
    expect(screen.getByTestId('target-cave-picked').textContent).toBe('Invented second cave');
    fireEvent.click(bindButton());

    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    const [path, init] = put.mock.calls[0] as [string, { params: { path: Record<string, string> }; body: unknown }];
    expect(path).toBe('/api/v1/pipeline-projects/{id}/targets/{targetId}/cave');
    expect(init.params.path).toEqual({ id: 'link-1', targetId: 'second' });
    expect(init.body).toEqual({ caveId: 'cave-b' });
  });

  it.each([
    [403, 'pipeline_project.cave_write_required', 'needs the right to change both caves'],
    [404, 'cave.not_found', 'That cave was not found, or you cannot see its exact position.'],
    [409, 'pipeline_publish.in_progress', 'A publication of this repository is under way'],
    [409, 'pipeline_target.owner_would_lose_link', "The repository's owner cannot see that cave's exact position"],
    [409, 'pipeline_target.auto_publisher_would_lose_link', 'The account automatic publishing runs as cannot see'],
  ])('shows a %i %s refusal in place and stays open', async (status, code, words) => {
    put.mockResolvedValue(refusal(status, code));
    const onClose = vi.fn();
    show(onClose);

    fireEvent.click(screen.getByTestId('pick-cave'));
    fireEvent.click(bindButton());

    await waitFor(() => expect(screen.getByTestId('target-cave-refusal').textContent).toContain(words));
    expect(onClose).not.toHaveBeenCalled();
  });

  it('says so when the binding switched automatic publishing off', async () => {
    put.mockResolvedValue(answer('switchedOff'));
    show();

    fireEvent.click(screen.getByTestId('pick-cave'));
    fireEvent.click(bindButton());

    await waitFor(() => expect(document.body.textContent).toContain('Automatic publishing was switched off'));
  });

  it('says so when the binding cleared what automatic publishing was agreed to create', async () => {
    put.mockResolvedValue(answer('powersCleared'));
    show();

    fireEvent.click(screen.getByTestId('pick-cave'));
    fireEvent.click(bindButton());

    await waitFor(() => expect(document.body.textContent).toContain('agree again for the new cave'));
  });

  it('speaks Romanian, to the person as tu', async () => {
    await i18n.changeLanguage('ro');
    put.mockResolvedValue(refusal(404, 'cave.not_found'));
    show();
    expect(screen.getByTestId('target-cave-warning').textContent).toContain('nu vor mai vedea acest depozit');

    fireEvent.click(screen.getByTestId('pick-cave'));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Leagă' }));

    await waitFor(() => expect(screen.getByTestId('target-cave-refusal').textContent).toContain('nu poți vedea'));
  });
});
