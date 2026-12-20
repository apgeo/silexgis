// SPDX-License-Identifier: AGPL-3.0-or-later
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';

/**
 * The watch switch over the real hooks, with the server stood in for at the client: what is
 * asserted is what the reader sees between pressing and the answer, and after a refusal.
 */

type Answer = { data?: unknown; error?: unknown; response: Response };
const get = vi.fn<(path: string, init: unknown) => Promise<Answer>>();
const put = vi.fn<(path: string, init: unknown) => Promise<Answer>>();
const del = vi.fn<(path: string, init: unknown) => Promise<Answer>>();

vi.mock('../../api/client.ts', async (original) => ({
  ...(await original<typeof import('../../api/client.ts')>()),
  api: {
    GET: (path: string, init: unknown) => get(path, init),
    PUT: (path: string, init: unknown) => put(path, init),
    DELETE: (path: string, init: unknown) => del(path, init),
  },
}));

const { default: CaveWatchButton } = await import('./CaveWatchButton.tsx');

const ok = (data: unknown): Answer => ({ data, response: new Response(null, { status: 200 }) });
const done = (): Answer => ({ response: new Response(null, { status: 204 }) });
const refused = (): Answer => ({
  error: { code: 'cave.not_found', detail: 'No such cave.' },
  response: new Response(null, { status: 404 }),
});

function draw(testId?: string) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <App>
        <CaveWatchButton caveId="cave-1" {...(testId ? { testId, size: 'small' as const } : {})} />
      </App>
    </QueryClientProvider>,
  );
}

afterEach(cleanup);
beforeEach(async () => {
  await i18n.changeLanguage('en');
  get.mockReset();
  put.mockReset();
  del.mockReset();
});

describe('the watch switch on a cave', () => {
  it('draws nothing until the server has said whether the reader watches, then says so', async () => {
    let answer!: (value: Answer) => void;
    get.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));
    draw();
    expect(screen.queryByTestId('cave-watch')).toBeNull();

    answer(ok({ watching: false }));
    const button = await screen.findByTestId('cave-watch');
    expect(button.textContent).toContain('Watch');
    expect(button.getAttribute('aria-pressed')).toBe('false');
    expect(get).toHaveBeenCalledWith('/api/v1/caves/{caveId}/watch', { params: { path: { caveId: 'cave-1' } } });
  });

  it('turns on as it is pressed, before the server answers, and asks the server for this cave', async () => {
    get.mockResolvedValueOnce(ok({ watching: false })).mockResolvedValue(ok({ watching: true }));
    let answer!: (value: Answer) => void;
    put.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));
    draw();

    fireEvent.click(await screen.findByTestId('cave-watch'));
    await waitFor(() => expect(screen.getByTestId('cave-watch').getAttribute('aria-pressed')).toBe('true'));
    expect(screen.getByTestId('cave-watch').textContent).toContain('Watching');
    expect(put).toHaveBeenCalledWith('/api/v1/caves/{caveId}/watch', { params: { path: { caveId: 'cave-1' } } });
    expect(del).not.toHaveBeenCalled();

    answer(done());
    // The answer is read again once the write has landed.
    await waitFor(() => expect(get).toHaveBeenCalledTimes(2));
    expect(screen.getByTestId('cave-watch').textContent).toContain('Watching');
  });

  it('stops watching through the delete', async () => {
    get.mockResolvedValueOnce(ok({ watching: true })).mockResolvedValue(ok({ watching: false }));
    del.mockResolvedValueOnce(done());
    draw();

    const button = await screen.findByTestId('cave-watch');
    expect(button.textContent).toContain('Watching');
    fireEvent.click(button);
    await waitFor(() => expect(screen.getByTestId('cave-watch').getAttribute('aria-pressed')).toBe('false'));
    expect(del).toHaveBeenCalledWith('/api/v1/caves/{caveId}/watch', { params: { path: { caveId: 'cave-1' } } });
    expect(put).not.toHaveBeenCalled();
  });

  it('goes back and says so when the server refuses', async () => {
    get.mockResolvedValue(ok({ watching: false }));
    put.mockResolvedValueOnce({
      error: { code: 'internal', detail: 'Failed.' },
      response: new Response(null, { status: 500 }),
    });
    draw();

    fireEvent.click(await screen.findByTestId('cave-watch'));
    expect(await screen.findByText('The watch could not be changed. Try again.')).toBeTruthy();
    await waitFor(() => expect(screen.getByTestId('cave-watch').getAttribute('aria-pressed')).toBe('false'));
    expect(screen.getByTestId('cave-watch').textContent).toContain('Watch');
  });

  it('is left out for a cave whose watch cannot be read', async () => {
    get.mockResolvedValue(refused());
    draw();
    await waitFor(() => expect(get).toHaveBeenCalled());
    // Settle the failed read before looking: nothing is drawn, and nothing stands in for it.
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(screen.queryByTestId('cave-watch')).toBeNull();
  });

  it('says what watching means in both languages', async () => {
    for (const language of ['en', 'ro']) {
      await i18n.changeLanguage(language);
      expect(i18n.t('caves.watch.help')).not.toBe('caves.watch.help');
      expect(i18n.t('caves.watch.on')).not.toBe(i18n.t('caves.watch.off'));
    }
  });

  it('answers to an id of its own where a second one is drawn on the page, as on the repositories card', async () => {
    get.mockResolvedValue(ok({ watching: true }));
    draw('cave-repositories-watch');
    const button = await screen.findByTestId('cave-repositories-watch');
    expect(button.getAttribute('aria-pressed')).toBe('true');
    expect(screen.queryByTestId('cave-watch')).toBeNull();
  });
});
