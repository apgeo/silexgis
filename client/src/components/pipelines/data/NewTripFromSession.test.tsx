// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../../i18n';
import type { SurveySession } from '../../../api/hooks/pipelineData.ts';
import type { TripDraft } from '../../../pages/trips/TripFormModal.tsx';

/**
 * A new trip from a survey session: the sessions of the same day offered together, the trip form
 * given what the server said and nothing the reader may not see, every ticked session bound once
 * the form has saved, and nothing sent when it is closed. Every name and id is invented.
 */

const get = vi.fn();
const put = vi.fn();
vi.mock('../../../api/client.ts', async (original) => ({
  ...(await original<typeof import('../../../api/client.ts')>()),
  api: { GET: (...args: unknown[]) => get(...args), PUT: (...args: unknown[]) => put(...args) },
}));

// The form itself has its own tests; here it says what it was given and saves or closes on request.
const given = vi.fn();
vi.mock('../../../pages/trips/TripFormModal.tsx', () => ({
  default: ({ draft, onClose }: { draft: TripDraft; onClose: (savedId?: string) => void }) => {
    given(draft);
    return (
      <div>
        {draft.note}
        <button onClick={() => onClose('trip-1')}>save the form</button>
        <button onClick={() => onClose()}>close the form</button>
      </div>
    );
  },
}));

const { default: NewTripFromSession } = await import('./NewTripFromSession.tsx');

const upper = {
  id: 's1',
  surveyPath: 'invented.upper',
  surveyTitle: 'Upper series',
  title: null,
  lengthM: 15.5,
  people: [{ id: 'c1', label: 'Invented Caver' }],
  notFilledIn: [],
};
const lower = {
  id: 's2',
  surveyPath: 'invented.lower',
  surveyTitle: 'Lower series',
  title: null,
  lengthM: 4,
  people: [{ id: 'c1', label: 'Invented Caver' }],
  notFilledIn: ['Dan A.'],
};

function draft(extra: Record<string, unknown> = {}) {
  return {
    data: {
      date: '2024-08-03',
      cave: { id: 'cave-1', name: 'Invented cave' },
      titleMayNameCave: true,
      tripsThatDay: 0,
      sessions: [upper],
      ...extra,
    },
    response: new Response(null, { status: 200 }),
  };
}

const onClose = vi.fn();
function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <App>
        <NewTripFromSession projectId="link-1" session={{ id: 's1' } as SurveySession} onClose={onClose} />
      </App>
    </QueryClientProvider>,
  );
}

beforeEach(async () => {
  for (const mock of [get, put, given, onClose]) mock.mockReset();
  put.mockResolvedValue({ data: {}, response: new Response(null, { status: 200 }) });
  await i18n.changeLanguage('en');
});
afterEach(cleanup);

describe('a new trip from a survey session', () => {
  it('opens the form at once for one session, and binds it when the form has saved', async () => {
    get.mockResolvedValue(draft());
    show();

    fireEvent.click(await screen.findByRole('button', { name: 'save the form' }));

    expect(given.mock.calls[0][0]).toMatchObject({
      title: 'Surveying Invented cave',
      date: '2024-08-03',
      caveId: 'cave-1',
      people: [{ id: 'c1', label: 'Invented Caver' }],
    });
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(put).toHaveBeenCalledTimes(1);
    expect(put.mock.calls[0][1]).toMatchObject({
      params: { path: { id: 'link-1', sessionId: 's1' } },
      body: { action: 'bind', tripLogId: 'trip-1' },
    });
  });

  it('sends nothing when the form is closed without saving', async () => {
    get.mockResolvedValue(draft());
    show();

    fireEvent.click(await screen.findByRole('button', { name: 'close the form' }));

    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(put).not.toHaveBeenCalled();
  });

  it('offers the sessions of the day together, and says which names were not filled in', async () => {
    get.mockResolvedValue(draft({ sessions: [upper, lower] }));
    show();

    expect(await screen.findByRole('checkbox', { name: /Upper series · 15.5 m/ })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: /Lower series · 4.0 m/ })).toBeChecked();
    fireEvent.click(screen.getByRole('button', { name: 'Fill in the trip' }));
    const note = await screen.findByTestId('new-trip-from-survey');
    expect(note.textContent).toContain('Filled in from 2 survey sessions');
    expect(note.textContent).toContain('not filled in: Dan A.');

    // Somebody in both teams is on the trip once.
    expect((given.mock.calls[0][0] as TripDraft).people).toHaveLength(1);
    fireEvent.click(screen.getByRole('button', { name: 'save the form' }));
    await waitFor(() => expect(put).toHaveBeenCalledTimes(2));
  });

  it('leaves a session that was unticked alone', async () => {
    get.mockResolvedValue(draft({ sessions: [upper, lower] }));
    show();

    fireEvent.click(await screen.findByRole('checkbox', { name: /Lower series/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Fill in the trip' }));
    fireEvent.click(await screen.findByRole('button', { name: 'save the form' }));

    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(put).toHaveBeenCalledTimes(1);
  });

  it('says that a trip of that day lists the cave already before anything is filled in', async () => {
    get.mockResolvedValue(draft({ tripsThatDay: 1 }));
    show();

    expect(await screen.findByText(/1 trip of that day already lists this cave/)).toBeInTheDocument();
    expect(given).not.toHaveBeenCalled();
  });

  it('keeps the name of a cave whose place is protected out of the title', async () => {
    get.mockResolvedValue(draft({ titleMayNameCave: false }));
    show();

    await screen.findByRole('button', { name: 'save the form' });
    expect((given.mock.calls[0][0] as TripDraft).title).toBe('Survey trip');
  });

  it('says that the trip stays saved when a session could not be tied to it', async () => {
    get.mockResolvedValue(draft());
    put.mockResolvedValue({ error: { status: 409, code: 'pipeline_data.state_changed' }, response: new Response(null, { status: 409 }) });
    show();

    fireEvent.click(await screen.findByRole('button', { name: 'save the form' }));

    expect(await screen.findByText(/The trip was saved, but 1 session could not be tied to it/)).toBeInTheDocument();
    expect(onClose).toHaveBeenCalled();
  });

  it("says the server's refusal in the reader's words", async () => {
    get.mockResolvedValue({ error: { status: 409, code: 'pipeline_data.state_changed' }, response: new Response(null, { status: 409 }) });
    show();

    expect(await screen.findByText(i18n.t('pipelineData.codes.state_changed'))).toBeInTheDocument();
  });
});
