// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import '../../i18n';
import type { HistoryEvent } from '../../api/hooks.ts';

let events: HistoryEvent[] = [
  {
    id: 2,
    at: '2026-07-14T10:00:00Z',
    userId: null,
    userName: 'Ana',
    action: 'updated',
    entityType: 'Cave',
    entityId: 'c1',
    changes: { Description: { old: 'Old note', new: 'New note' } } as unknown as HistoryEvent['changes'],
    redactedProperties: [],
    source: null,
    changeSetId: null,
    importBatchId: null,
  },
  {
    id: 1,
    at: '2026-07-14T09:00:00Z',
    userId: null,
    userName: 'Ana',
    action: 'updated',
    entityType: 'CaveEntrance',
    entityId: 'e1',
    changes: null,
    redactedProperties: ['Geom', 'Altitude'],
    source: null,
    changeSetId: null,
    importBatchId: null,
  },
];

const restoreOnServer = vi.fn();
// Null answers with the events above; a test sets another answer (a failure, a cut-off page).
let historyAnswer: () => unknown = () => null;

vi.mock('../../api/hooks.ts', () => ({
  useHistory: () => historyAnswer() ?? { data: { items: events, totalItems: events.length }, isLoading: false },
  useRestoreFromHistory: () => ({ mutateAsync: restoreOnServer }),
}));

// Imported after the mock so HistoryPanel binds to the mocked useHistory.
const { default: HistoryPanel } = await import('./HistoryPanel.tsx');

describe('HistoryPanel', () => {
  it('renders diffs, redacted rows and a working restore for matching updated rows', () => {
    const onRestore = vi.fn(() => Promise.resolve());
    render(
      <App>
        <HistoryPanel entityType="cave" entityId="c1" restore={{ entityType: 'Cave', onRestore }} />
      </App>,
    );

    // Diff row for the cave update.
    expect(screen.getByText('Old note')).toBeInTheDocument();
    expect(screen.getByText('New note')).toBeInTheDocument();

    // The entrance row's protected coordinates render as "hidden", not values.
    expect(screen.getAllByText(/Value hidden \(protected location\)/).length).toBe(2);

    // Restore is offered for the Cave update (matching restore.entityType) and calls back.
    const restoreButtons = screen.getAllByLabelText('Restore this value');
    expect(restoreButtons).toHaveLength(1); // only the Cave row; the entrance rows are redacted + wrong type
    fireEvent.click(restoreButtons[0]);
    expect(onRestore).toHaveBeenCalledWith(events[0], ['Description']);
  });

  it('says to which build worker a cave’s survey was sent and who answered for it, and calls nobody "System" for it', () => {
    const own = events;
    const sent: HistoryEvent = {
      ...own[0]!,
      id: 31,
      userName: null,
      action: 'exported',
      entityType: 'PipelineWorkerDownload',
      changes: null,
      source: 'web',
      sentTo: { machine: 'invented-workstation', answersForIt: 'Ion A.' },
    };
    events = [sent, { ...sent, id: 32, sentTo: { machine: 'invented-laptop', answersForIt: null } }];
    try {
      render(
        <App>
          <HistoryPanel entityType="cave" entityId="c1" />
        </App>,
      );
      const lines = screen.getAllByTestId('history-sent-to').map((line) => line.textContent);
      expect(lines).toEqual([
        'To “invented-workstation”, for which Ion A. answered.',
        'To “invented-laptop”; the account that answered for it is gone.',
      ]);
      expect(screen.getAllByText('Sent to a build worker')).toHaveLength(2);
      expect(screen.getAllByText('Survey files')).toHaveLength(2);
      // Nothing was edited, in the browser or elsewhere.
      expect(screen.queryByTestId('history-source')).toBeNull();
      expect(screen.queryByText(/System/)).toBeNull();
    } finally {
      events = own;
    }
  });

  it('draws an answer whose earlier value was withheld without inventing one, and hides the writer it was not told', () => {
    const before = events;
    events = [
      {
        ...before[0],
        id: 5,
        entityType: 'TripInvitation',
        changes: { Response: { new: 'yes' } } as unknown as HistoryEvent['changes'],
        redactedProperties: ['Note'],
      },
      {
        ...before[0],
        id: 4,
        userName: null,
        entityType: 'TripInvitation',
        changes: null,
        redactedProperties: ['CaverId'],
      },
    ];
    try {
      const { container } = render(
        <App>
          <HistoryPanel entityType="tripLog" entityId="t1" />
        </App>,
      );
      expect(screen.getByText('yes')).toBeInTheDocument();
      // No arrow from an empty value: that would say there was nothing before.
      expect(container.textContent).not.toContain('→');
      expect(screen.queryByText(/protected location/)).toBeNull();
      expect(container.textContent).not.toContain('System');
      expect(screen.getAllByText(/Not shown to you/).length).toBeGreaterThanOrEqual(3);
    } finally {
      events = before;
    }
  });

  it('offers back only the properties a host says its write can set', () => {
    const before = events;
    events = [
      {
        ...before[0],
        entityType: 'Expedition',
        changes: {
          Name: { old: 'Old name', new: 'New name' },
          State: { old: 'draft', new: 'planned' },
        } as unknown as HistoryEvent['changes'],
      },
    ];
    try {
      const onRestore = vi.fn(() => Promise.resolve());
      render(
        <App>
          <HistoryPanel
            entityType="expedition"
            entityId="x1"
            restore={{ entityType: 'Expedition', properties: ['Name'], onRestore }}
          />
        </App>,
      );
      const buttons = screen.getAllByLabelText('Restore this value');
      expect(buttons).toHaveLength(1);
      fireEvent.click(buttons[0]);
      expect(onRestore).toHaveBeenCalledWith(events[0], ['Name']);
    } finally {
      events = before;
    }
  });

  it('words the entry for roster times taken from the tracking log, instead of printing its keys', () => {
    // That entry is the record of an act, not of fields that changed: it has no earlier
    // values, and its members are the act's facts. Drawn as a table of changes it read
    // "Roster times — → fromTracking", "People — → 2", which says nothing to anybody.
    const before = events;
    events = [
      {
        id: 3,
        at: '2026-07-14T11:00:00Z',
        userId: null,
        userName: 'Ana',
        action: 'updated',
        entityType: 'TripLog',
        entityId: 't1',
        changes: {
          RosterTimes: { new: 'fromTracking' },
          TimeZone: { new: 'Europe/Bucharest' },
          People: { new: 2 },
          Rows: { new: 3 },
        } as unknown as HistoryEvent['changes'],
        redactedProperties: [],
        source: null,
        changeSetId: null,
        importBatchId: null,
      },
    ];
    try {
      render(
        <App>
          <HistoryPanel entityType="tripLog" entityId="t1" restore={{ entityType: 'TripLog', onRestore: vi.fn() }} />
        </App>,
      );

      const line = screen.getByTestId('history-roster-times');
      expect(line).toHaveTextContent(
        'Entry and exit times on the roster were taken from the tracking log.',
      );
      expect(line).toHaveTextContent('People: 2');
      expect(line).toHaveTextContent('Roster rows: 3');
      expect(line).toHaveTextContent('Read on the clocks of Europe/Bucharest.');
      // Nothing of the raw record is left on screen, and nothing offers to put a value
      // back: there is no earlier value to put back.
      expect(screen.queryByText(/fromTracking/)).not.toBeInTheDocument();
      expect(screen.queryByText('Roster times')).not.toBeInTheDocument();
      expect(screen.queryByText('Time zone')).not.toBeInTheDocument();
      expect(screen.queryByLabelText('Restore this value')).not.toBeInTheDocument();
    } finally {
      events = before;
    }
  });

  it('says how large a geometry was when the trail recorded only a summary of it', () => {
    const before = events;
    const summary = (sha256: string, points: number) => ({
      geometryType: 'MultiLineString',
      points,
      sha256,
      omitted: true,
    });
    events = [
      {
        id: 4,
        at: '2026-07-14T12:00:00Z',
        userId: null,
        userName: 'Ana',
        action: 'updated',
        entityType: 'Centerline',
        entityId: 'l1',
        changes: { Geom: { old: summary('aa', 48211), new: summary('bb', 48230) } } as unknown as HistoryEvent['changes'],
        redactedProperties: [],
        source: null,
        changeSetId: null,
        importBatchId: null,
      },
    ];
    try {
      render(
        <App>
          <HistoryPanel entityType="centerline" entityId="l1" restore={{ entityType: 'Centerline', onRestore: vi.fn() }} />
        </App>,
      );

      expect(screen.getByText('Geometry of 48211 points (too large to record in full)')).toBeInTheDocument();
      expect(screen.getByText('Geometry of 48230 points (too large to record in full)')).toBeInTheDocument();
      expect(screen.queryByText(/sha256/)).not.toBeInTheDocument();
      expect(screen.queryByLabelText('Restore this value')).not.toBeInTheDocument();
    } finally {
      events = before;
    }
  });
  describe('with the changes of a phone upload', () => {
    const upload = {
      source: 'deviceSync' as const,
      changeSetId: '0192a0a0-0000-7000-8000-000000000001',
      importBatchId: '0192a0a0-0000-7000-8000-0000000000b1',
    };
    const base = {
      at: '2026-07-14T10:00:00Z',
      userId: null,
      userName: 'Ana',
      action: 'updated',
      redactedProperties: [] as string[],
    };

    const withEvents = async (items: HistoryEvent[], run: () => Promise<void> | void) => {
      const before = events;
      events = items;
      try {
        await run();
      } finally {
        events = before;
      }
    };

    it('names the source once for a change set, links its import and lists each part under it', async () => {
      await withEvents(
        [
          {
            ...base,
            ...upload,
            id: 12,
            entityType: 'Feature:CaveEntrance',
            entityId: 'e1',
            changes: { Altitude: { old: 100, new: 110 } } as unknown as HistoryEvent['changes'],
          },
          {
            ...base,
            ...upload,
            id: 11,
            entityType: 'Feature:Cave',
            entityId: 'c1',
            changes: { Description: { old: 'Old note', new: 'New note' } } as unknown as HistoryEvent['changes'],
          },
          { ...base, id: 10, source: 'web', changeSetId: null, importBatchId: null, entityType: 'Feature:Cave', entityId: 'c1',
            changes: { Name: { old: 'A', new: 'B' } } as unknown as HistoryEvent['changes'] },
        ],
        () => {
          render(
            <MemoryRouter>
              <App>
                <HistoryPanel entityType="feature" entityId="c1" />
              </App>
            </MemoryRouter>,
          );

          const set = screen.getByTestId('history-change-set');
          // Who, when and from where once, then the two changes.
          expect(within(set).getByTestId('history-source')).toHaveTextContent('Phone upload');
          expect(within(set).getAllByTestId('history-source')).toHaveLength(1);
          expect(within(set).getByText('2 changes')).toBeInTheDocument();
          expect(within(set).getByText('Entrance')).toBeInTheDocument();
          expect(within(set).getByText('Cave')).toBeInTheDocument();
          expect(within(set).getByTestId('history-batch-link')).toHaveAttribute(
            'href',
            `/geodata?tab=batches&batch=${upload.importBatchId}`,
          );

          // The browser edit stands alone, named as such, with no link.
          expect(screen.getAllByTestId('history-source')).toHaveLength(2);
          expect(screen.getByText('Edited in the browser')).toBeInTheDocument();
          expect(screen.getAllByTestId('history-batch-link')).toHaveLength(1);
        },
      );
    });

    it('restores through the server and says each field it left, with the reason', async () => {
      restoreOnServer.mockResolvedValueOnce({
        applied: ['Description'],
        skipped: [{ field: 'Geom', reason: 'no_pre_image' }],
      });
      const onRestored = vi.fn();
      const summary = { omitted: true, geometryType: 'LineString', points: 900, sha256: 'ab' };
      await withEvents(
        [
          {
            ...base,
            ...upload,
            id: 21,
            entityType: 'Feature:Generic',
            entityId: 'f1',
            changes: {
              Description: { old: 'Old note', new: 'New note' },
              Geom: { old: summary, new: { ...summary, sha256: 'cd' } },
            } as unknown as HistoryEvent['changes'],
          },
        ],
        async () => {
          render(
            <MemoryRouter>
              <App>
                <HistoryPanel
                  entityType="feature"
                  entityId="f1"
                  restore={{ entityType: 'Feature:Generic', onRestored }}
                />
              </App>
            </MemoryRouter>,
          );

          // The server holds the full shape beside a summary, so even the summarised geometry offers it.
          expect(screen.getAllByLabelText('Restore this value')).toHaveLength(2);
          fireEvent.click(screen.getByText('Restore all values from before this change'));
          // Several values at once are put back only once the count was said and agreed to.
          expect(await screen.findByText('Put back 2 values from before this change?')).toBeTruthy();
          expect(restoreOnServer).not.toHaveBeenCalled();
          fireEvent.click(screen.getByTestId('history-restore-all-confirm'));

          await waitFor(() =>
            expect(restoreOnServer).toHaveBeenCalledWith({
              entityType: 'feature',
              entityId: 'f1',
              auditEntryId: 21,
              fields: ['Description', 'Geom'],
            }),
          );
          const outcome = await screen.findByTestId('history-restore-outcome');
          expect(outcome).toHaveTextContent('1 value was put back');
          expect(outcome).toHaveTextContent('Location');
          expect(outcome).toHaveTextContent('the earlier shape was not kept');
          expect(onRestored).toHaveBeenCalledTimes(1);
        },
      );
    });
  });
  it('says the history could not be loaded, and retries, instead of calling it empty', () => {
    const refetch = vi.fn();
    historyAnswer = () => ({ data: undefined, isLoading: false, isError: true, refetch });
    try {
      render(
        <App>
          <HistoryPanel entityType="cave" entityId="c1" />
        </App>,
      );
      expect(screen.getByText('The history could not be loaded.')).toBeInTheDocument();
      expect(screen.queryByText('No changes recorded yet.')).not.toBeInTheDocument();
      fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
      expect(refetch).toHaveBeenCalledTimes(1);
    } finally {
      historyAnswer = () => null;
    }
  });

  it('says when only the latest part of a long history is shown', () => {
    historyAnswer = () => ({ data: { items: events, totalItems: 250 }, isLoading: false });
    try {
      render(
        <MemoryRouter>
          <App>
            <HistoryPanel entityType="cave" entityId="c1" />
          </App>
        </MemoryRouter>,
      );
      expect(screen.getByText(`Showing the latest ${events.length} of 250 changes.`)).toBeInTheDocument();
    } finally {
      historyAnswer = () => null;
    }
  });

  it('reads the older changes when asked, instead of only saying they exist', () => {
    const loadMore = vi.fn();
    historyAnswer = () => ({ data: { items: events, totalItems: 250 }, isLoading: false, hasMore: true, loadMore });
    try {
      render(
        <MemoryRouter>
          <App>
            <HistoryPanel entityType="cave" entityId="c1" />
          </App>
        </MemoryRouter>,
      );
      fireEvent.click(screen.getByRole('button', { name: 'Show older changes' }));
      expect(loadMore).toHaveBeenCalledTimes(1);
    } finally {
      historyAnswer = () => null;
    }
  });

  it('keeps the changes it shows when the older ones fail, says so and offers them again', () => {
    const loadMore = vi.fn();
    historyAnswer = () => ({
      data: { items: events, totalItems: 250 },
      isLoading: false,
      isError: false,
      hasMore: true,
      moreFailed: true,
      loadMore,
    });
    try {
      render(
        <MemoryRouter>
          <App>
            <HistoryPanel entityType="cave" entityId="c1" />
          </App>
        </MemoryRouter>,
      );
      expect(screen.getByText('Old note')).toBeInTheDocument();
      expect(screen.getByText('The older changes could not be loaded.')).toBeInTheDocument();
      fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
      expect(loadMore).toHaveBeenCalledTimes(1);
    } finally {
      historyAnswer = () => null;
    }
  });
});
