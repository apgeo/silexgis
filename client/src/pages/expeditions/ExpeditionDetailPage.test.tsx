// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import { noteVersionOfReading } from '../../api/readingVersion.ts';
import type { ExpeditionInfo, HistoryEvent, ResLinkMember } from '../../api/hooks.ts';
import type { ClientHistoryRestore } from '../../components/history/HistoryPanel.tsx';
import MemberChip from '../../components/reslinks/MemberChip.tsx';
import ExpeditionDetailPage from './ExpeditionDetailPage.tsx';

const CAMP = '77777777-8888-9999-aaaa-bbbbbbbbbbbb';

const { campSpy, accessSpy, deleteCamp, updateCamp, historySpy } = vi.hoisted(() => ({
  campSpy: vi.fn(),
  accessSpy: vi.fn(),
  deleteCamp: vi.fn(),
  updateCamp: vi.fn(),
  historySpy: vi.fn(),
}));

vi.mock('../../api/hooks.ts', () => ({
  useExpedition: () => campSpy(),
  useCavingGroups: () => ({ data: [{ id: 'club-1', name: 'Clubul Speo' }] }),
  useEffectiveAccess: () => accessSpy(),
  useDeleteExpedition: () => ({ mutateAsync: deleteCamp }),
  useUpdateExpedition: () => ({ mutateAsync: updateCamp }),
  useCan: () => false,
  parseAccessActions: (actions: string) => new Set(actions.split(',')),
}));

// Opened from here, exercised by its own tests: what this page owes it is a button and the camp.
vi.mock('../../components/permissions/PermissionsModal.tsx', () => ({
  default: ({ entityType, open }: { entityType: string; open: boolean }) =>
    open ? <div>permissions for {entityType}</div> : null,
}));

// The sections are mounted by name here, not exercised: each has its own tests, and each asks the
// server for something of its own that this page knows nothing about.
vi.mock('../../components/tags/TagChips.tsx', () => ({
  default: ({ entityType }: { entityType: string }) => <span>tags for {entityType}</span>,
}));
vi.mock('../../components/reslinks/LinksSection.tsx', () => ({
  default: ({ entityType }: { entityType: string }) => <div>links for {entityType}</div>,
}));
vi.mock('../../components/history/HistoryPanel.tsx', () => ({
  default: (props: { entityType: string; restore?: ClientHistoryRestore }) => {
    historySpy(props);
    return <div>history for {props.entityType}</div>;
  },
}));
vi.mock('./ExpeditionSharingModal.tsx', () => ({
  default: ({ open }: { open: boolean }) => (open ? <div>sharing the camp</div> : null),
}));
vi.mock('./ExpeditionFormModal.tsx', () => ({
  default: ({ open }: { open: boolean }) => (open ? <div>the camp form</div> : null),
}));
vi.mock('./ExpeditionStateControl.tsx', () => ({
  default: ({ canEdit }: { canEdit: boolean }) => (canEdit ? <div>the lifecycle control</div> : null),
}));
vi.mock('./ExpeditionTripsTab.tsx', () => ({
  default: () => <div>the trips gathered into the camp</div>,
}));
vi.mock('./ExpeditionWatchTab.tsx', () => ({
  default: ({ active }: { active: boolean }) =>
    active ? <div>who is underground on the camp's trips</div> : <div>the head count, unseen</div>,
}));
vi.mock('./ExpeditionFilesTab.tsx', () => ({
  default: () => <div>what is filed against the camp</div>,
}));
vi.mock('./ExpeditionRosterTab.tsx', () => ({
  default: () => <div>who was at the camp</div>,
}));
vi.mock('./ExpeditionPhotosTab.tsx', () => ({
  default: () => <div>the pictures of the camp</div>,
}));

function camp(overrides: Partial<ExpeditionInfo> = {}): ExpeditionInfo {
  return {
    id: CAMP,
    name: 'Bihor summer camp',
    description: null,
    startDate: '2026-07-18',
    endDate: '2026-08-01',
    geom: null,
    ownerUserId: 'owner-1',
    cavingGroupId: null,
    visibility: 'public',
    state: 'published',
    publishedAt: null,
    createdAt: '2026-07-01T00:00:00Z',
    updatedAt: '2026-07-01T00:00:00Z',
    ...overrides,
  } as ExpeditionInfo;
}

function renderPage(entry = `/expeditions/${CAMP}`) {
  return render(
    <App>
      <MemoryRouter initialEntries={[entry]}>
        <Routes>
          <Route path="/expeditions/:id" element={<ExpeditionDetailPage />} />
        </Routes>
      </MemoryRouter>
    </App>,
  );
}

/** Opens the page's "More" menu and answers its items, in the order they are listed. */
async function openMore() {
  fireEvent.click(screen.getByTestId('expedition-more'));
  const menu = await screen.findByRole('menu');
  return Array.from(menu.querySelectorAll('[role="menuitem"]')) as HTMLElement[];
}

/** Deletes the camp through More and the confirmation, pressing the newest dialog's Delete. */
async function confirmDelete() {
  await openMore();
  fireEvent.click(screen.getByTestId('expedition-delete'));
  const dialogs = await screen.findAllByRole('dialog');
  fireEvent.click(within(dialogs.at(-1)!).getByRole('button', { name: 'Delete' }));
}

afterEach(cleanup);
beforeEach(() => {
  campSpy.mockReturnValue({ data: camp(), isPending: false, isError: false });
  accessSpy.mockReturnValue({ data: undefined });
  deleteCamp.mockReset().mockResolvedValue(undefined);
});

describe('the camp page', () => {
  it('gives the camp name a full-width line on a phone, with its buttons under it', () => {
    const desktopWidth = window.innerWidth;
    window.innerWidth = 390;
    try {
      renderPage();
      const line = screen.getByTestId('page-header-title-line');
      expect(within(line).getByTestId('expedition-name').textContent).toBe('Bihor summer camp');
      expect(line.style.flex).toBe('1 1 100%');
      expect(within(screen.getByTestId('page-header-actions')).getByTestId('expedition-open-report')).toBeTruthy();
      // An organiser's header too: the stage, Edit and More under the name, nothing beside it.
      cleanup();
      accessSpy.mockReturnValue({ data: { actions: 'read,write,delete,managePermissions' } });
      renderPage();
      expect(within(screen.getByTestId('page-header-actions')).getByTestId('expedition-more')).toBeTruthy();
    } finally {
      window.innerWidth = desktopWidth;
    }
  });

  it('names the camp and the days it ran', () => {
    renderPage();

    expect(screen.getByTestId('expedition-name').textContent).toBe('Bihor summer camp');
    // A camp that ran on past its first day reads as a range; the dates are rebuilt as local
    // days, never handed to a date constructor that would read them as UTC midnight.
    expect(screen.getByTestId('expedition-dates').textContent).toContain('–');
  });

  it('says one day when the camp did not run on past its first', () => {
    campSpy.mockReturnValue({
      data: camp({ endDate: null }),
      isPending: false,
      isError: false,
    });
    renderPage();

    // An absent end is "it did not run on past its first day", not "the end is unknown" — so a
    // one-day camp must never read as a range of itself.
    expect(screen.getByTestId('expedition-dates').textContent).not.toContain('–');
  });

  it('tells a reader the camp is not there, whether it is missing or merely not theirs', () => {
    // Both cases arrive as the same refusal on purpose: an address that answered differently for
    // the two would be an address anybody could probe for the existence of a camp they are not
    // admitted to. The page must therefore never claim to know which of the two it is.
    campSpy.mockReturnValue({
      data: undefined,
      isPending: false,
      isError: true,
      error: new ApiError(404, 'expedition.not_found'),
    });
    renderPage();

    expect(screen.getByText('No such camp')).toBeTruthy();
    expect(screen.queryByTestId('expedition-name')).toBeNull();
  });

  it('keeps a camp on screen when a later read fails without an answer, and says so', () => {
    campSpy.mockReturnValue({
      data: camp(),
      isPending: false,
      isError: true,
      error: new ApiError(503),
      refetch: vi.fn(),
    });
    renderPage();

    expect(screen.getByTestId('expedition-name')).toBeTruthy();
    expect(screen.queryByText('No such camp')).toBeNull();
    expect(screen.getByTestId('expedition-refresh-failed')).toBeTruthy();
  });

  it('says the camp could not be read, rather than that it is not there, when nothing answered', () => {
    const refetch = vi.fn();
    campSpy.mockReturnValue({
      data: undefined,
      isPending: false,
      isError: true,
      error: new TypeError('Failed to fetch'),
      refetch,
    });
    renderPage();

    expect(screen.queryByText('No such camp')).toBeNull();
    fireEvent.click(screen.getByTestId('read-failed-retry'));
    expect(refetch).toHaveBeenCalledTimes(1);
  });

  it('reaches every one of its sections on a phone from a picker, not only the ones that fit', async () => {
    // Eight tabs do not fit a phone: four showed, and the rest could be found only by swiping a
    // strip with nothing saying there was more of it.
    const desktopWidth = window.innerWidth;
    window.innerWidth = 390;
    try {
      renderPage();
      const picker = screen.getByRole('combobox', { name: 'Section of the camp' });
      fireEvent.mouseDown(picker);
      await screen.findAllByRole('option');
      const options = Array.from(document.querySelectorAll('.ant-select-item-option'));
      expect(options.map((option) => option.textContent)).toEqual([
        'Trips', 'Who is underground', 'Map', 'Leads', 'Who was there', 'Photographs', 'Files', 'History',
      ]);
      fireEvent.click(within(document.body).getAllByText('History').at(-1)!);
      expect(await screen.findByText('history for expedition')).toBeTruthy();
    } finally {
      window.innerWidth = desktopWidth;
    }
  });

  it('opens on its own tab, and reads the tab out of the address', () => {
    renderPage();
    expect(screen.getByText('the trips gathered into the camp')).toBeTruthy();

    cleanup();
    renderPage(`/expeditions/${CAMP}?tab=files`);
    expect(screen.getByText('what is filed against the camp')).toBeTruthy();

    cleanup();
    renderPage(`/expeditions/${CAMP}?tab=roster`);
    expect(screen.getByText('who was at the camp')).toBeTruthy();

    cleanup();
    renderPage(`/expeditions/${CAMP}?tab=photos`);
    expect(screen.getByText('the pictures of the camp')).toBeTruthy();
  });

  it('offers the head count directly after the trips, and tells it when it is the one shown', () => {
    renderPage(`/expeditions/${CAMP}?tab=watch`);

    // Told that it is on screen, which is what it asks the server by: a section that stays
    // mounted behind another must not go on reading a head count every half minute.
    expect(screen.getByText("who is underground on the camp's trips")).toBeTruthy();
    expect(screen.queryByText('the head count, unseen')).toBeNull();

    const tabs = screen.getAllByRole('tab').map((tab) => tab.textContent);
    expect(tabs.slice(0, 2)).toEqual(['Trips', 'Who is underground']);
  });

  it('tells the head count it has gone behind another section when the reader moves on', () => {
    renderPage(`/expeditions/${CAMP}?tab=watch`);
    fireEvent.click(screen.getByRole('tab', { name: 'Files' }));

    // Still mounted — the strip keeps a pane once it has been opened — and told so.
    expect(screen.getByText('the head count, unseen')).toBeTruthy();
    expect(screen.queryByText("who is underground on the camp's trips")).toBeNull();
  });

  it('falls back to its own tab when the address names one it does not have', () => {
    // antd draws nothing at all under the tab strip for an activeKey matching no pane, so an
    // address somebody edited by hand must not be able to produce a page with no content.
    renderPage(`/expeditions/${CAMP}?tab=quantumTunnel`);

    expect(screen.getByText('the trips gathered into the camp')).toBeTruthy();
  });

  it('mounts the shared sections against the camp itself', () => {
    renderPage();

    expect(screen.getByText('tags for expedition')).toBeTruthy();
    expect(screen.getByText('links for expedition')).toBeTruthy();
  });

  it('puts a field back from the history as an edit of the camp on screen', async () => {
    const shown = camp({ publicNote: 'For strangers', description: 'New words' });
    noteVersionOfReading(shown, new Response(null, { headers: { ETag: '"v7"' } }));
    campSpy.mockReturnValue({ data: shown, isPending: false, isError: false });
    accessSpy.mockReturnValue({ data: { actions: 'read,write' } });
    updateCamp.mockResolvedValue(undefined);
    renderPage(`/expeditions/${CAMP}?tab=history`);

    const restore = historySpy.mock.calls.at(-1)![0].restore as ClientHistoryRestore;
    expect(restore.entityType).toBe('Expedition');
    // Moved by its own control, so not offered back here.
    expect(restore.properties).not.toContain('State');
    await restore.onRestore(
      { changes: { Description: { old: 'Old words', new: 'New words' } } } as unknown as HistoryEvent,
      ['Description'],
    );

    // Whole, because the write replaces the camp: a note left out would be taken off it.
    expect(updateCamp).toHaveBeenCalledWith({
      id: CAMP,
      ifMatch: '"v7"',
      body: {
        name: 'Bihor summer camp',
        description: 'Old words',
        publicNote: 'For strangers',
        startDate: '2026-07-18',
        endDate: '2026-08-01',
        geom: null,
        cavingGroupId: null,
        visibility: 'public',
      },
    });
  });

  it('offers no restore to a reader who may not change the camp', () => {
    accessSpy.mockReturnValue({ data: { actions: 'read' } });
    renderPage(`/expeditions/${CAMP}?tab=history`);
    expect(historySpy.mock.calls.at(-1)![0].restore).toBeUndefined();
  });

  it('offers the write-up to anybody who may read the camp', () => {
    // Circulating a camp's write-up is not an act of editing it, so a plain reader gets the link.
    renderPage();
    expect(screen.getByTestId('expedition-open-report').closest('a')?.getAttribute('href')).toBe(
      `/expeditions/${CAMP}/report`,
    );
  });

  // The camp's header used to hold every action as a button of equal weight, Delete among them.
  // Edit stays in view; the rest go under one "More", and Delete is always its last item.
  it('keeps Edit in view and puts the rest under More, with Delete always last', async () => {
    accessSpy.mockReturnValue({ data: { actions: 'read,write,delete,managePermissions' } });
    renderPage();
    expect(screen.getByTestId('expedition-edit')).toBeVisible();
    expect(screen.queryByTestId('expedition-delete')).toBeNull();
    const items = await openMore();
    expect(items.map((item) => item.getAttribute('data-testid'))).toEqual([
      'expedition-open-report',
      'expedition-permissions',
      'expedition-share',
      'expedition-delete',
    ]);
  });

  it('offers the permissions dialog only to somebody who may manage them, over the camp itself', async () => {
    // Naming who may read a camp is its own right: a reader, and even an editor, is not shown
    // the door. The server refuses regardless; what is avoided is a dialog that always fails.
    accessSpy.mockReturnValue({ data: { actions: 'read,write' } });
    renderPage();
    expect(screen.queryByTestId('expedition-permissions')).toBeNull();

    cleanup();
    accessSpy.mockReturnValue({ data: { actions: 'read,write,managePermissions' } });
    renderPage();
    await openMore();
    fireEvent.click(screen.getByTestId('expedition-permissions'));
    expect(screen.getByText('permissions for expedition')).toBeTruthy();
    // Sharing takes the same right: the camp is where a person asks, each trip is what answers.
    await openMore();
    fireEvent.click(screen.getByTestId('expedition-share'));
    expect(screen.getByText('sharing the camp')).toBeTruthy();
  });

  it('draws the editing controls for the rights the caller holds, and none for a reader', () => {
    accessSpy.mockReturnValue({ data: { actions: 'read' } });
    renderPage();
    expect(screen.queryByTestId('expedition-edit')).toBeNull();
    expect(screen.queryByTestId('expedition-delete')).toBeNull();
    expect(screen.queryByText('the lifecycle control')).toBeNull();

    cleanup();
    // Write without delete: the camp can be changed and moved, not removed.
    accessSpy.mockReturnValue({ data: { actions: 'read,write' } });
    renderPage();
    expect(screen.getByText('the lifecycle control')).toBeTruthy();
    expect(screen.queryByTestId('expedition-delete')).toBeNull();
    fireEvent.click(screen.getByTestId('expedition-edit'));
    expect(screen.getByText('the camp form')).toBeTruthy();
  });

  it('tells somebody who could announce a draft camp that it has not been announced', () => {
    campSpy.mockReturnValue({ data: camp({ state: 'draft' }), isPending: false, isError: false });
    accessSpy.mockReturnValue({ data: { actions: 'read' } });
    renderPage();
    // A reader is shown the badge and not the sentence: it is addressed to whoever can act.
    expect(screen.queryByTestId('expedition-draft-notice')).toBeNull();

    cleanup();
    accessSpy.mockReturnValue({ data: { actions: 'read,write' } });
    renderPage();
    expect(screen.getByTestId('expedition-draft-notice')).toBeTruthy();
  });
});

describe('a chip naming a camp', () => {
  function member(): ResLinkMember {
    return {
      id: 'member-1',
      targetType: 'expedition',
      targetId: CAMP,
      isMain: false,
      display: {
        title: 'Bihor summer camp',
        subtitle: null,
        path: null,
        thumbnailUrl: null,
        route: `/expeditions/${CAMP}`,
      },
    } as unknown as ResLinkMember;
  }

  it('takes the reader to the camp, and the camp renders', () => {
    // The defect this stands against: the resolver naming an address the application does not
    // answer, so every camp chip lands the reader on the router's error screen. Following the
    // chip to a *rendered* page is the only assertion that catches the two halves drifting apart.
    render(
      <MemoryRouter initialEntries={['/trip-logs/trip-1']}>
        <Routes>
          <Route path="/trip-logs/:id" element={<MemberChip member={member()} />} />
          <Route path="/expeditions/:id" element={<ExpeditionDetailPage />} />
        </Routes>
      </MemoryRouter>,
    );

    fireEvent.click(screen.getByText('Bihor summer camp'));

    expect(screen.getByTestId('expedition-name').textContent).toBe('Bihor summer camp');
  });
});

describe('a camp delete', () => {
  it('sends the version of the camp the page is showing', async () => {
    const shown = camp();
    noteVersionOfReading(shown, new Response(null, { headers: { ETag: '"41"' } }));
    campSpy.mockReturnValue({ data: shown, isPending: false, isError: false });
    accessSpy.mockReturnValue({ data: { actions: 'read,write,delete' } });
    renderPage();
    await confirmDelete();
    await vi.waitFor(() =>
      expect(deleteCamp).toHaveBeenCalledWith({ id: CAMP, ifMatch: '"41"' }),
    );
  });
});

describe('a camp delete that was not carried out', () => {
  async function deleteTheCamp() {
    accessSpy.mockReturnValue({ data: { actions: 'read,write,delete' } });
    renderPage();
    await confirmDelete();
    await vi.waitFor(() =>
      expect(deleteCamp).toHaveBeenCalledWith(expect.objectContaining({ id: CAMP })),
    );
  }

  it('says the caller may not delete the camp when the server refuses them', async () => {
    deleteCamp.mockRejectedValue(new ApiError(403, 'acl.forbidden'));
    await deleteTheCamp();

    expect(await screen.findByText(i18n.t('expeditions.problems.forbidden'))).toBeTruthy();
    expect(screen.queryByText(i18n.t('common.saveFailed'))).toBeNull();
  });

  it('leaves a stale version to the one conflict warning, with no second message of its own', async () => {
    deleteCamp.mockRejectedValue(new ApiError(412, 'concurrency.version_mismatch'));
    await deleteTheCamp();

    // Messages are drawn in the order they were asked for, so a second refusal in words of its own
    // is the witness: once its sentence is on screen, one the stale refusal had asked for would be
    // too — whatever words it would have used. No waiting on the clock.
    deleteCamp.mockRejectedValue(new ApiError(403, 'acl.forbidden'));
    await confirmDelete();
    await screen.findByText(i18n.t('expeditions.problems.forbidden'));
    expect(document.querySelectorAll('.ant-message-notice')).toHaveLength(1);
    expect(screen.queryByText(i18n.t('common.saveFailed'))).toBeNull();
    expect(screen.queryByText(i18n.t('common.deleteFailed'))).toBeNull();
  });

  it('says the delete failed, not a save, when the server gave no reason it has words for', async () => {
    deleteCamp.mockRejectedValue(new Error('connection lost'));
    await deleteTheCamp();

    expect(await screen.findByText(i18n.t('common.deleteFailed'))).toBeTruthy();
  });
});
