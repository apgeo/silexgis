// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../../i18n';
import type { SurveyStation } from '../../../api/hooks/pipelineData.ts';

/**
 * Moving an entrance to the survey's place: both places read before anything is sent, a far one
 * asked about twice, and the places read again when the server says they changed. Every name, id and
 * coordinate is invented.
 */

const get = vi.fn();
const put = vi.fn();
vi.mock('../../../api/client.ts', async (original) => ({
  ...(await original<typeof import('../../../api/client.ts')>()),
  api: { GET: (...args: unknown[]) => get(...args), PUT: (...args: unknown[]) => put(...args) },
}));

const { default: EntranceMoveDialog } = await import('./EntranceMoveDialog.tsx');

const station = { id: 's1', stationName: 'ent.1', bound: { id: 'e1', name: 'Invented entrance' } } as SurveyStation;

function ok(data: unknown = {}) {
  return { data, response: new Response(null, { status: 200 }) };
}

function refused(status: number, code: string) {
  return { error: { status, code }, response: new Response(null, { status }) };
}

function move(extra: Record<string, unknown> = {}) {
  return {
    from: { longitude: 25.4321, latitude: 45.4321, altitudeM: null },
    to: { longitude: 25.4321, latitude: 45.4331, altitudeM: 1000 },
    distanceM: 111.2,
    epsg: 32635,
    isMain: true,
    far: false,
    seen: 'seen-1',
    ...extra,
  };
}

const onClose = vi.fn();
function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <App>
        <EntranceMoveDialog projectId="link-1" station={station} onClose={onClose} />
      </App>
    </QueryClientProvider>,
  );
}

beforeEach(async () => {
  get.mockReset();
  put.mockReset();
  onClose.mockReset();
  await i18n.changeLanguage('en');
});
afterEach(cleanup);

describe("moving an entrance to the survey's position", () => {
  it('shows both places, the distance and the coordinate system, and sends what was seen', async () => {
    get.mockResolvedValue(ok(move()));
    put.mockResolvedValue(ok());
    show();

    const shown = await screen.findByTestId('pipeline-data-move');
    expect(shown.textContent).toContain('In the survey (station ent.1)');
    expect(shown.textContent).toContain('111 m');
    expect(shown.textContent).toContain('EPSG:32635');
    expect(shown.textContent).toContain('no altitude');
    expect(shown.textContent).toContain('1000.0 m altitude');
    expect(shown.textContent).toContain("the cave's own point moves with it");
    expect(put).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Move the entrance' }));

    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    const [path, init] = put.mock.calls[0] as [string, { params: { path: unknown }; body: unknown }];
    expect(path).toBe('/api/v1/pipeline-projects/{id}/data/stations/{bindingId}/move');
    expect(init.params.path).toEqual({ id: 'link-1', bindingId: 's1' });
    expect(init.body).toEqual({ seen: 'seen-1', confirmFar: false });
  });

  it('asks a second time when the two places are far apart, and sends nothing on a no', async () => {
    get.mockResolvedValue(ok(move({ far: true, distanceM: 5560, isMain: false })));
    put.mockResolvedValue(ok());
    show();

    const shown = await screen.findByTestId('pipeline-data-move');
    expect(shown.textContent).toContain('5.6 km');
    expect(shown.textContent).toContain('The two positions are far apart.');
    expect(shown.textContent).not.toContain("the cave's own point");
    fireEvent.click(screen.getByRole('button', { name: 'Move the entrance' }));
    const asked = (await screen.findByText(/The entrance would move 5.6 km/)).closest('[role="dialog"]') as HTMLElement;
    fireEvent.click(within(asked).getByRole('button', { name: 'Cancel' }));
    // Its answer reaches the dialog behind it, which sends nothing and can be asked again.
    await waitFor(() => expect(asked.closest('.ant-modal-root')?.querySelector('.ant-zoom-leave')).toBeTruthy());
    expect(put).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Move the entrance' }));
    await waitFor(() => expect(screen.getAllByRole('button', { name: 'Move it anyway' })).toHaveLength(2));
    fireEvent.click(screen.getAllByRole('button', { name: 'Move it anyway' })[1]);
    await waitFor(() => expect(put).toHaveBeenCalledTimes(1));
    expect((put.mock.calls[0] as [string, { body: unknown }])[1].body).toEqual({ seen: 'seen-1', confirmFar: true });
  });

  it('stays open and reads the places again when they changed since they were shown', async () => {
    get.mockResolvedValueOnce(ok(move())).mockResolvedValue(ok(move({ seen: 'seen-2', distanceM: 55 })));
    put.mockResolvedValueOnce(refused(409, 'pipeline_data.state_changed')).mockResolvedValue(ok());
    show();

    await screen.findByTestId('pipeline-data-move');
    fireEvent.click(screen.getByRole('button', { name: 'Move the entrance' }));
    await waitFor(() => expect(screen.getByTestId('pipeline-data-move').textContent).toContain('55 m'));
    expect(onClose).not.toHaveBeenCalled();
    await waitFor(() => expect(screen.getByRole('button', { name: /Move the entrance/ }).className).not.toContain('loading'));
    fireEvent.click(screen.getByRole('button', { name: 'Move the entrance' }));

    await waitFor(() => expect(put).toHaveBeenCalledTimes(2));
    expect((put.mock.calls[1] as [string, { body: { seen: string } }])[1].body.seen).toBe('seen-2');
  });

  it('says the refusal and offers no move when the places may not be read', async () => {
    get.mockResolvedValue(refused(409, 'pipeline_data.not_georeferenced'));
    show();

    expect(await screen.findByRole('alert')).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Move the entrance' }).hasAttribute('disabled')).toBe(true);
  });
});
