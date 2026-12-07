// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { App as AntApp } from 'antd';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18next from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { HeldBatch, HeldFeature, HeldLine } from '../../api/hooks.ts';

const spies = vi.hoisted(() => ({
  detail: vi.fn(),
  me: vi.fn(),
  can: vi.fn(),
  feature: vi.fn(),
  acceptItem: vi.fn(),
  rejectItem: vi.fn(),
  acceptBatch: vi.fn(),
  rejectBatch: vi.fn(),
  preview: vi.fn(),
}));

vi.mock('../../api/hooks.ts', async () => {
  const real = await vi.importActual<typeof import('../../api/hooks/review.ts')>('../../api/hooks/review.ts');
  return {
    changedSinceIds: real.changedSinceIds,
    REVIEW_NOT_PENDING: real.REVIEW_NOT_PENDING,
    useReviewBatch: () => spies.detail(),
    useMe: () => spies.me(),
    useCan: () => spies.can(),
    // Present only so a read of a feature through its ordinary route would be seen: the page must make none.
    useFeature: (id: string | undefined) => spies.feature(id),
    useHeldPreview: (reviewId: string, size: number, enabled: boolean) => spies.preview(reviewId, size, enabled),
    useAcceptReviewItem: () => ({ mutateAsync: spies.acceptItem }),
    useRejectReviewItem: () => ({ mutateAsync: spies.rejectItem }),
    useAcceptReviewBatch: () => ({ mutateAsync: spies.acceptBatch }),
    useRejectReviewBatch: () => ({ mutateAsync: spies.rejectBatch }),
  };
});

const phone = vi.hoisted(() => ({ on: false }));
vi.mock('../../hooks/useIsMobile.ts', () => ({ useIsMobile: () => phone.on }));

const { default: ReviewBatchPage } = await import('./ReviewBatchPage.tsx');

function line(id: string, overrides: Partial<HeldLine>): HeldLine {
  return {
    reviewId: id,
    section: 'rows',
    rowId: null,
    action: 'create',
    decision: 'pending',
    dependsOnReviewIds: [],
    acceptedFields: null,
    acceptableFields: [],
    note: null,
    decidedAt: null,
    decidedByUserId: null,
    failureCode: null,
    failureDetail: null,
    changedSince: false,
    proposal: null,
    ...overrides,
  } as HeldLine;
}

const cave = line('L1', {
  rowId: 'c1',
  proposal: { act: 'create', row: { id: 'c1', kind: 'cave', name: 'Invented Cave' } },
});
const entrance = line('L2', {
  rowId: 'e1',
  dependsOnReviewIds: ['L1'],
  proposal: { act: 'create', row: { id: 'e1', kind: 'caveEntrance', parentId: 'c1', name: 'Invented Entrance' } },
});
const edit = line('L3', {
  action: 'attach',
  rowId: 'f1',
  changedSince: true,
  acceptableFields: ['name', 'description', 'properties', 'position'],
  // The server's comparison: the proposal carries no position, so none is compared.
  fields: [
    { field: 'name', current: 'Old name', proposed: 'New name', differs: true, currentWithheld: false },
    { field: 'description', current: 'Same text', proposed: 'Same text', differs: false, currentWithheld: false },
    { field: 'properties', current: {}, proposed: {}, differs: false, currentWithheld: false },
  ],
  proposal: {
    act: 'update',
    row: { id: 'f1', parentId: 'c1', name: 'New name', description: 'Same text', properties: {} },
  },
});

function batch(overrides: Partial<HeldBatch> = {}): HeldBatch {
  return {
    id: 'B1',
    source: 'deviceSync',
    uploaderId: 'uploader',
    uploaderName: 'Invented Uploader',
    reviewState: 'pending',
    heldAt: '2026-10-20T10:00:00Z',
    decidedAt: null,
    decidedByUserId: null,
    reviewNote: null,
    pendingCount: 3,
    lineCount: 3,
    heldBytes: 0,
    sections: { rows: 3 },
    ...overrides,
  } as HeldBatch;
}

function show(lines: HeldLine[], b: HeldBatch = batch(), features: HeldFeature[] = []) {
  spies.detail.mockReturnValue({ data: { batch: b, lines, features }, isLoading: false, error: null });
  return render(
    <AntApp>
      <MemoryRouter initialEntries={['/review/batches/B1']}>
        <Routes>
          <Route path="/review/batches/:id" element={<ReviewBatchPage />} />
        </Routes>
      </MemoryRouter>
    </AntApp>,
  );
}

const lineEl = (id: string) => document.querySelector(`[data-review-id="${id}"]`) as HTMLElement;

afterEach(cleanup);
beforeEach(() => {
  for (const spy of Object.values(spies)) {
    spy.mockReset();
  }
  spies.me.mockReturnValue({ data: { id: 'reviewer' } });
  spies.can.mockReturnValue(true);
  // What the ordinary route would answer a reader who may not read the row.
  spies.feature.mockReturnValue({ isLoading: false, data: undefined });
  spies.preview.mockImplementation((reviewId: string, size: number, enabled: boolean) => ({
    url: enabled ? `blob:held/${reviewId}/${size}` : undefined,
    loading: false,
    failed: false,
  }));
  spies.acceptItem.mockResolvedValue({ decided: [], batches: [] });
  spies.rejectItem.mockResolvedValue({ decided: [], batches: [] });
  spies.acceptBatch.mockResolvedValue({ decided: [], batches: [] });
  spies.rejectBatch.mockResolvedValue({ decided: [], batches: [] });
});

describe('the batch view', () => {
  it('draws an edit’s comparison as a card per field on a phone, with the value now and the one proposed named', () => {
    phone.on = true;
    try {
      show([cave, entrance, edit]);
      fireEvent.click(within(lineEl('L3')).getByTestId('review-line-toggle'));
      const table = within(lineEl('L3')).getByTestId('review-field-diff');
      const proposed = within(table).getByText('New name');
      expect(proposed.closest('.table-stacked-on-phone')).not.toBeNull();
      expect(within(table).getByText('Old name').closest('td')).toHaveAttribute('data-label', 'Now');
      expect(proposed.closest('td')).toHaveAttribute('data-label', 'Proposed');
    } finally {
      phone.on = false;
    }
    cleanup();
    show([cave, entrance, edit]);
    fireEvent.click(within(lineEl('L3')).getByTestId('review-line-toggle'));
    const table = within(lineEl('L3')).getByTestId('review-field-diff');
    expect(within(table).getByText('New name').closest('.table-stacked-on-phone')).toBeNull();
  });

  it('wraps a long cave name in a group header rather than cutting it at the card edge', () => {
    show([cave, entrance, edit]);
    const head = screen.getAllByTestId('review-group')[0].querySelector('.ant-card-head-title') as HTMLElement;
    expect(head.style.whiteSpace).toBe('normal');
    expect(head).toHaveTextContent('Invented Cave');
  });

  it('heads the page with the shared header, its title on a line of its own on a phone', () => {
    const desktopWidth = window.innerWidth;
    window.innerWidth = 390;
    try {
      show([cave, entrance, edit]);
      const line = screen.getByTestId('page-header-title-line');
      expect(line.style.flex).toBe('1 1 100%');
      expect(within(line).getByRole('heading', { level: 1 })).toBeInTheDocument();
    } finally {
      window.innerWidth = desktopWidth;
    }
  });

  it('says no line has been decided yet when asked to show decided lines and none is', () => {
    show([cave, entrance, edit]);
    expect(screen.queryByTestId('review-none-decided')).toBeNull();
    fireEvent.click(screen.getByTestId('review-show-decided'));
    expect(screen.getByTestId('review-none-decided')).toHaveTextContent('No line decided yet.');
  });

  it('names who sent it and lists the lines under the cave they belong to', () => {
    show([cave, entrance, edit]);
    expect(screen.getByTestId('review-batch-facts').textContent).toContain('Invented Uploader');
    const groups = screen.getAllByTestId('review-group');
    expect(groups).toHaveLength(1);
    expect(groups[0].textContent).toContain('Invented Cave');
    expect(within(groups[0]).getAllByTestId('review-line')).toHaveLength(3);
    expect(within(lineEl('L2')).getByTestId('review-needs').textContent).toContain('Invented Cave');
  });

  it('tells a reviewer that waiting changes are shown in full, and not the uploader reading their own', () => {
    show([cave]);
    expect(screen.getByTestId('review-whole-view').textContent).toContain('exact positions of protected caves');
    cleanup();
    spies.me.mockReturnValue({ data: { id: 'uploader' } });
    show([cave]);
    expect(screen.queryByTestId('review-whole-view')).toBeNull();
  });

  it('folds the fields an edit leaves as they are under one count, and shows them when asked', () => {
    show([cave, edit]);
    fireEvent.click(within(lineEl('L3')).getByTestId('review-line-toggle'));
    const table = within(lineEl('L3')).getByTestId('review-field-diff');
    // Only what the edit changes is compared at first; a row of "-" beside "-" says nothing.
    expect(within(table).getByTestId('review-field-name')).toBeTruthy();
    expect(within(table).queryByTestId('review-field-description')).toBeNull();
    expect(within(table).queryByTestId('review-field-properties')).toBeNull();
    const toggle = within(table).getByTestId('review-unchanged-toggle');
    expect(toggle.textContent).toBe('2 fields unchanged');
    fireEvent.click(toggle);
    expect((within(table).getByTestId('review-field-description') as HTMLInputElement).checked).toBe(false);
    expect(within(table).getByTestId('review-field-properties')).toBeTruthy();
  });

  it('marks an edit whose row changed since the phone read it', () => {
    show([cave, edit]);
    expect(within(lineEl('L3')).getByTestId('review-changed-since')).toBeTruthy();
    expect(within(lineEl('L1')).queryByTestId('review-changed-since')).toBeNull();
  });

  it('shows an edit field by field as the server compared it, current beside proposed, ticking only what differs', () => {
    show([cave, edit]);
    fireEvent.click(within(lineEl('L3')).getByTestId('review-line-toggle'));
    const table = within(lineEl('L3')).getByTestId('review-field-diff');
    expect(table.textContent).toContain('Old name');
    expect(table.textContent).toContain('New name');
    expect((within(table).getByTestId('review-field-name') as HTMLInputElement).checked).toBe(true);
    fireEvent.click(within(table).getByTestId('review-unchanged-toggle'));
    expect((within(table).getByTestId('review-field-description') as HTMLInputElement).checked).toBe(false);
    expect(spies.feature).not.toHaveBeenCalled();
  });

  it('shows where a row is now, from the server, and names existing caves and rows from the batch alone', () => {
    const moved = line('M1', {
      action: 'attach',
      rowId: 'e5',
      acceptableFields: ['name', 'description', 'properties', 'position'],
      fields: [
        { field: 'name', current: 'Invented Entrance', proposed: 'Invented Entrance', differs: false, currentWithheld: false },
        {
          field: 'position',
          current: { geometry: { type: 'Point', coordinates: [22.5, 45.6] }, altitude: 640, positionQuality: 'gps', isMain: true },
          proposed: { geometry: { type: 'Point', coordinates: [22.7, 45.8] }, altitude: 650, positionQuality: 'gps', isMain: true },
          differs: true,
          currentWithheld: false,
        },
      ],
      proposal: { act: 'update', row: { id: 'e5', parentId: 'c5', name: 'Invented Entrance', geometry: { type: 'Point', coordinates: [22.7, 45.8] } } },
    });
    const removal = line('R1', {
      action: 'attach',
      rowId: 'p5',
      proposal: { act: 'delete', row: { id: 'p5', parentId: 'c5', kind: 'generic', deleted: true } },
    });
    show([moved, removal], batch(), [
      { id: 'c5', name: 'Invented Existing Cave', kind: 'cave' },
      { id: 'e5', name: 'Invented Entrance', kind: 'caveEntrance' },
      { id: 'p5', name: 'Invented Place', kind: 'generic' },
    ]);
    expect(screen.getAllByTestId('review-group')[0].textContent).toContain('Invented Existing Cave');
    fireEvent.click(within(lineEl('M1')).getByTestId('review-line-toggle'));
    const table = within(lineEl('M1')).getByTestId('review-field-diff');
    expect(table.textContent).toContain('45.60000, 22.50000');
    expect(table.textContent).toContain('640 m');
    expect(table.textContent).toContain('45.80000, 22.70000');
    expect((within(table).getByTestId('review-field-position') as HTMLInputElement).checked).toBe(true);
    fireEvent.click(within(lineEl('R1')).getByTestId('review-line-toggle'));
    expect(within(lineEl('R1')).getByTestId('review-removal').textContent).toContain('Invented Place');
    expect(spies.feature).not.toHaveBeenCalled();
  });

  it('titles a cave the server does not name as one this reader may not see, and says a withheld position is not compared', () => {
    const hidden = line('H1', {
      action: 'attach',
      rowId: 'e6',
      acceptableFields: ['name', 'description', 'properties', 'position'],
      fields: [
        { field: 'name', current: 'Invented Old', proposed: 'Invented New', differs: true, currentWithheld: false },
        { field: 'position', current: null, proposed: null, differs: true, currentWithheld: true },
      ],
      proposal: { act: 'update', row: { id: 'e6', parentId: 'c6', name: 'Invented New' } },
    });
    show([hidden]);
    expect(screen.getAllByTestId('review-group')[0].textContent).toContain('A cave you may not see');
    fireEvent.click(within(lineEl('H1')).getByTestId('review-line-toggle'));
    const detail = within(lineEl('H1')).getByTestId('review-field-diff');
    expect(detail.textContent).toContain('withheld from you');
    expect(detail.textContent).toContain('Not shown to you');
    expect(spies.feature).not.toHaveBeenCalled();
  });

  it('accepts one field of an edit and sends just that field', async () => {
    show([cave, edit]);
    fireEvent.click(within(lineEl('L3')).getByTestId('review-line-toggle'));
    // Untouched boxes mean the default; touching one states the choice.
    fireEvent.click(within(lineEl('L3')).getByTestId('review-unchanged-toggle'));
    fireEvent.click(within(lineEl('L3')).getByTestId('review-field-description'));
    fireEvent.click(within(lineEl('L3')).getByTestId('review-field-name'));
    fireEvent.click(within(lineEl('L3')).getByTestId('review-line-accept'));
    await waitFor(() => expect(spies.acceptItem).toHaveBeenCalledTimes(1));
    expect(spies.acceptItem.mock.calls[0][0]).toMatchObject({ reviewId: 'L3', fields: ['description'], overCurrent: false });
  });

  it('sends exactly the ticked fields of an opened edit even when no box was touched', async () => {
    show([cave, edit]);
    fireEvent.click(within(lineEl('L3')).getByTestId('review-line-toggle'));
    fireEvent.click(within(lineEl('L3')).getByTestId('review-line-accept'));
    await waitFor(() => expect(spies.acceptItem).toHaveBeenCalledTimes(1));
    // The position was never shown (the proposal carries none), so it is not written.
    expect(spies.acceptItem.mock.calls[0][0]).toMatchObject({ reviewId: 'L3', fields: ['name'] });
  });

  it('asks again for a second changed line instead of writing it over unseen', async () => {
    const edit2 = line('L4', {
      action: 'attach',
      rowId: 'f2',
      changedSince: true,
      acceptableFields: ['name'],
      proposal: { act: 'update', row: { id: 'f2', parentId: 'c1', name: 'Other name' } },
    });
    spies.acceptItem
      .mockRejectedValueOnce(new ApiError(409, 'review.changed_since', 'moved', { reviewIds: ['L3'] }))
      .mockResolvedValueOnce({ decided: [], batches: [] })
      .mockRejectedValueOnce(new ApiError(409, 'review.changed_since', 'moved', { reviewIds: ['L4'] }))
      .mockResolvedValue({ decided: [], batches: [] });
    show([edit, edit2]);
    fireEvent.click(screen.getByTestId('review-group-select'));
    fireEvent.click(screen.getByTestId('review-accept-selected'));
    await screen.findByTestId('review-conflict');
    fireEvent.click(screen.getByTestId('review-conflict-over'));
    // L3 is written over; L4 is sent plainly, refused, and put to the reviewer in its own right.
    await waitFor(() => expect(spies.acceptItem).toHaveBeenCalledTimes(2));
    expect(spies.acceptItem.mock.calls[0][0]).toMatchObject({ reviewId: 'L3', overCurrent: false });
    expect(spies.acceptItem.mock.calls[1][0]).toMatchObject({ reviewId: 'L3', overCurrent: true });
    await waitFor(() => expect(spies.acceptItem).toHaveBeenCalledTimes(3));
    expect(spies.acceptItem.mock.calls[2][0]).toMatchObject({ reviewId: 'L4', overCurrent: false });
    expect((await screen.findByTestId('review-conflict')).textContent).toContain('Other name');
  });

  it('says a line also depends on a line of another upload and tells so when accepting', async () => {
    const orphan = line('L9', {
      rowId: 'e9',
      dependsOnReviewIds: ['elsewhere'],
      proposal: { act: 'create', row: { id: 'e9', kind: 'caveEntrance', parentId: 'c9', name: 'Lone Entrance' } },
    });
    show([orphan]);
    expect(within(lineEl('L9')).getByTestId('review-needs-other').textContent).toContain('another upload');
    fireEvent.click(within(lineEl('L9')).getByTestId('review-line-accept'));
    expect((await screen.findByTestId('review-reach-other')).textContent).toContain('other uploads');
    expect(spies.acceptItem).not.toHaveBeenCalled();
  });

  it('will not accept an edit with every field unticked', () => {
    show([cave, edit]);
    fireEvent.click(within(lineEl('L3')).getByTestId('review-line-toggle'));
    fireEvent.click(within(lineEl('L3')).getByTestId('review-field-name'));
    expect((within(lineEl('L3')).getByTestId('review-line-accept') as HTMLButtonElement).disabled).toBe(true);
  });

  it('says which waiting lines accepting a line pulls in, and accepts only after the reviewer agrees', async () => {
    show([cave, entrance]);
    fireEvent.click(within(lineEl('L2')).getByTestId('review-line-accept'));
    const list = await screen.findByTestId('review-pullIn');
    expect(list.textContent).toContain('Invented Cave');
    expect(spies.acceptItem).not.toHaveBeenCalled();
    fireEvent.click(screen.getAllByRole('button', { name: 'Accept' }).at(-1)!);
    await waitFor(() => expect(spies.acceptItem).toHaveBeenCalledTimes(1));
    expect(spies.acceptItem.mock.calls[0][0]).toMatchObject({ reviewId: 'L2' });
  });

  it('turns a changed-since refusal into a choice and writes over the current rows on request', async () => {
    spies.acceptItem
      .mockRejectedValueOnce(new ApiError(409, 'review.changed_since', 'moved', { reviewIds: ['L3'] }))
      .mockResolvedValue({ decided: [{ reviewId: 'L3' }], batches: [] });
    show([edit]);
    fireEvent.click(within(lineEl('L3')).getByTestId('review-line-accept'));
    const dialog = await screen.findByTestId('review-conflict');
    expect(dialog.textContent).toContain('New name');
    fireEvent.click(screen.getByTestId('review-conflict-over'));
    await waitFor(() => expect(spies.acceptItem).toHaveBeenCalledTimes(2));
    expect(spies.acceptItem.mock.calls[0][0].overCurrent).toBe(false);
    expect(spies.acceptItem.mock.calls[1][0]).toMatchObject({ reviewId: 'L3', overCurrent: true });
  });

  it('offers rejecting the changed lines instead', async () => {
    spies.acceptBatch.mockRejectedValueOnce(new ApiError(409, 'review.changed_since', 'moved', { reviewIds: ['L3'] }));
    show([edit]);
    fireEvent.click(screen.getByTestId('review-accept-all'));
    await screen.findByTestId('review-conflict');
    fireEvent.click(screen.getByTestId('review-conflict-reject'));
    await waitFor(() => expect(spies.rejectItem).toHaveBeenCalledTimes(1));
    expect(spies.rejectItem.mock.calls[0][0]).toMatchObject({ reviewId: 'L3' });
  });

  it('sends the note to the uploader with accept all', async () => {
    show([cave]);
    fireEvent.change(screen.getByTestId('review-note'), { target: { value: 'Thanks, looks right' } });
    fireEvent.click(screen.getByTestId('review-accept-all'));
    await waitFor(() => expect(spies.acceptBatch).toHaveBeenCalledTimes(1));
    expect(spies.acceptBatch.mock.calls[0][0]).toMatchObject({ id: 'B1', note: 'Thanks, looks right' });
  });

  it('rejects everything after a confirmation, with the note', async () => {
    show([cave]);
    fireEvent.change(screen.getByTestId('review-note'), { target: { value: 'Not these' } });
    fireEvent.click(screen.getByTestId('review-reject-all'));
    fireEvent.click((await screen.findAllByRole('button', { name: 'Reject all' })).at(-1)!);
    await waitFor(() => expect(spies.rejectBatch).toHaveBeenCalledTimes(1));
    expect(spies.rejectBatch.mock.calls[0][0]).toMatchObject({ id: 'B1', note: 'Not these' });
  });

  it('decides the selected lines one after another, skipping one a dependency already decided', async () => {
    spies.acceptItem.mockResolvedValueOnce({ decided: [{ reviewId: 'L1' }, { reviewId: 'L2' }], batches: [] });
    show([cave, entrance]);
    fireEvent.click(screen.getByTestId('review-group-select'));
    fireEvent.click(screen.getByTestId('review-accept-selected'));
    await waitFor(() => expect(spies.acceptItem).toHaveBeenCalledTimes(1));
    // The cave was first (it needs nothing), and its decision reached the entrance too.
    expect(spies.acceptItem.mock.calls[0][0].reviewId).toBe('L1');
  });

  it('asks before rejecting more than one line, showing the count and the note, and sends the note as edited there', async () => {
    show([cave, entrance]);
    fireEvent.change(screen.getByTestId('review-note'), { target: { value: 'Draft' } });
    fireEvent.click(screen.getByTestId('review-group-select'));
    fireEvent.click(screen.getByTestId('review-reject-selected'));
    const question = await screen.findByTestId('review-reject-confirm');
    expect(spies.rejectItem).not.toHaveBeenCalled();
    expect(question.textContent).toContain('2');
    const note = screen.getByTestId('review-reject-note') as HTMLTextAreaElement;
    expect(note.value).toBe('Draft');
    fireEvent.change(note, { target: { value: 'Duplicates of last week' } });
    fireEvent.click(screen.getByTestId('review-reject-confirm-ok'));
    await waitFor(() => expect(spies.rejectItem).toHaveBeenCalledTimes(2));
    expect(spies.rejectItem.mock.calls[0][0]).toMatchObject({ reviewId: 'L1', note: 'Duplicates of last week' });
  });

  it('rejects nothing when the reviewer declines the question about several lines', async () => {
    show([cave, entrance]);
    fireEvent.click(screen.getByTestId('review-group-select'));
    fireEvent.click(screen.getByTestId('review-reject-selected'));
    await screen.findByTestId('review-reject-confirm');
    fireEvent.click((await screen.findAllByRole('button', { name: 'Cancel' })).at(-1)!);
    // The selection survives the declined question, so the reviewer can still act on it.
    expect(screen.getByTestId('review-reject-selected').textContent).toContain('2');
    expect(spies.rejectItem).not.toHaveBeenCalled();
  });

  it('rejects a single line without a question', async () => {
    show([edit]);
    fireEvent.click(screen.getByTestId('review-line-reject'));
    await waitFor(() => expect(spies.rejectItem).toHaveBeenCalledTimes(1));
    expect(screen.queryByTestId('review-reject-confirm')).toBeNull();
  });

  it('says why accepting the whole upload was refused, in the words for its code, and not that it was decided', async () => {
    spies.acceptBatch.mockRejectedValueOnce(
      new ApiError(403, 'review.own_batch', 'Uploads are decided by somebody else.'),
    );
    show([cave]);
    fireEvent.click(screen.getByTestId('review-accept-all'));
    expect(
      await screen.findByText('Uploads are decided by somebody other than the account that sent them.'),
    ).toBeTruthy();
    expect(screen.queryByText(i18next.t('review.decided'))).toBeNull();
  });

  it('says why rejecting the whole upload was refused, in the words for its code', async () => {
    spies.rejectBatch.mockRejectedValueOnce(
      new ApiError(404, 'review.batch_not_found', 'Not found.'),
    );
    show([cave]);
    fireEvent.click(screen.getByTestId('review-reject-all'));
    fireEvent.click((await screen.findAllByRole('button', { name: 'Reject all' })).at(-1)!);
    expect(await screen.findByText('This upload is not waiting for review, or you may not see it.')).toBeTruthy();
    expect(screen.queryByText(i18next.t('review.decided'))).toBeNull();
  });

  it("says a refused single line in the server's own words when there are none of ours for its code", async () => {
    spies.rejectItem.mockRejectedValueOnce(new ApiError(422, 'review.some_new_rule', 'The server says no to this line.'));
    show([edit]);
    fireEvent.click(screen.getByTestId('review-line-reject'));
    expect(await screen.findByText('The server says no to this line.')).toBeTruthy();
  });

  it('keeps the selection when a decision fails', async () => {
    spies.acceptItem.mockRejectedValueOnce(new ApiError(500, undefined, 'down'));
    show([cave, entrance]);
    fireEvent.click(screen.getByTestId('review-group-select'));
    expect(screen.getByTestId('review-accept-selected').textContent).toContain('2');
    fireEvent.click(screen.getByTestId('review-accept-selected'));
    await waitFor(() => expect(spies.acceptItem).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(screen.getByTestId('review-accept-selected')).not.toBeDisabled());
    expect(screen.getByTestId('review-accept-selected').textContent).toContain('2');
  });

  it('offers to take a rejection back, and shows the reason a line could not be written', () => {
    show([
      { ...cave, decision: 'rejected' } as HeldLine,
      { ...entrance, decision: 'failed', failureDetail: 'The uploader may no longer add rows.' } as HeldLine,
    ]);
    expect(within(lineEl('L1')).getByTestId('review-line-reopen')).toBeTruthy();
    expect(within(lineEl('L2')).getByTestId('review-failure').textContent).toContain('may no longer add rows');
  });

  it('shows no controls to the uploader of the batch, and says why', () => {
    spies.me.mockReturnValue({ data: { id: 'uploader' } });
    show([cave, entrance]);
    expect(screen.getByTestId('review-own')).toBeTruthy();
    expect(screen.queryByTestId('review-accept-all')).toBeNull();
    expect(screen.queryByTestId('review-line-accept')).toBeNull();
  });

  it('shows no controls to a reader without the decide right, and says why', () => {
    spies.can.mockReturnValue(false);
    show([cave]);
    expect(screen.getByTestId('review-readonly')).toBeTruthy();
    expect(screen.queryByTestId('review-accept-all')).toBeNull();
  });

  it('shows a line whose content is held back from this reader as hidden, not as an error', () => {
    show([line('H1', { rowId: null, proposal: null })]);
    fireEvent.click(within(lineEl('H1')).getByTestId('review-line-toggle'));
    expect(within(lineEl('H1')).getByTestId('review-line-detail').textContent).toContain('not shown');
  });

  it('shows a pin without its place when the server left it off', () => {
    show([
      line('P1', {
        section: 'rasterPins',
        proposal: { act: 'create', pin: { id: 'p', rasterMapId: 'm' } },
      }),
    ]);
    fireEvent.click(within(lineEl('P1')).getByTestId('review-line-toggle'));
    expect(within(lineEl('P1')).getByTestId('review-line-detail').textContent).toContain('not shown');
  });

  it("shows a place's station and splay, and only a sentence when the server left them off", () => {
    show([
      line('S1', {
        section: 'placeStations',
        proposal: { act: 'create', mapping: { id: 's1', placeId: 'p', surveyModelId: 'm', station: 'A.12', splay: [1.5, -2, 0.25] } },
      }),
      line('S2', {
        section: 'placeStations',
        proposal: { act: 'create', mapping: { id: 's2', placeId: 'p', surveyModelId: 'm' } },
      }),
    ]);
    fireEvent.click(within(lineEl('S1')).getByTestId('review-line-toggle'));
    const detail = within(lineEl('S1')).getByTestId('review-line-detail').textContent;
    expect(detail).toContain('A.12');
    expect(detail).toContain('1.5, -2, 0.25');
    fireEvent.click(within(lineEl('S2')).getByTestId('review-line-toggle'));
    expect(within(lineEl('S2')).getByTestId('review-line-detail').textContent).toContain('not shown');
  });

  it('shows the picture a held photo keeps, and only a sentence for a file the server has no picture of', () => {
    show([
      line('D1', {
        section: 'documents',
        rowId: 'd1',
        hasPreview: true,
        proposal: { act: 'create', row: { id: 'd1', title: 'Invented photo', fileName: 'IMG_1.jpg' } },
      }),
      line('D2', {
        section: 'documents',
        rowId: 'd2',
        hasPreview: false,
        proposal: { act: 'create', row: { id: 'd2', title: 'Invented notes', fileName: 'notes.txt' } },
      }),
    ]);
    fireEvent.click(within(lineEl('D1')).getByTestId('review-line-toggle'));
    expect(within(lineEl('D1')).getByTestId('review-picture')).toBeTruthy();
    const picture = within(lineEl('D1')).getByAltText('Picture of Invented photo') as HTMLImageElement;
    expect(picture.getAttribute('src')).toBe('blob:held/D1/480');
    expect(spies.preview).toHaveBeenCalledWith('D1', 480, true);
    // The larger rendering is asked for only once the picture is opened.
    expect(spies.preview).toHaveBeenCalledWith('D1', 1200, false);
    expect(within(lineEl('D1')).getByTestId('review-line-detail').textContent).not.toContain('kept on the server');

    fireEvent.click(within(lineEl('D2')).getByTestId('review-line-toggle'));
    expect(within(lineEl('D2')).queryByTestId('review-picture')).toBeNull();
    expect(within(lineEl('D2')).getByTestId('review-line-detail').textContent).toContain('kept on the server');
    expect(spies.preview).not.toHaveBeenCalledWith('D2', expect.anything(), expect.anything());
  });

  const photoEdit = line('E1', {
    section: 'documents',
    action: 'attach',
    rowId: 'd5',
    hasPreview: true,
    acceptableFields: ['title', 'description', 'file'],
    fields: [
      { field: 'title', current: 'Old photo title', proposed: 'New photo title', differs: true, currentWithheld: false },
      { field: 'description', current: 'Same caption', proposed: 'Same caption', differs: false, currentWithheld: false },
      {
        field: 'file',
        current: { fileName: 'old.jpg', sizeBytes: 2048 },
        proposed: { fileName: 'new.jpg', sizeBytes: 4096 },
        differs: true,
        currentWithheld: false,
      },
    ],
    proposal: { act: 'supersede', row: { id: 'd5', title: 'New photo title', description: 'Same caption', fileName: 'new.jpg' } },
  });

  it('shows a photo edit field by field as the server compared it, with its new picture, ticking what differs', () => {
    show([photoEdit]);
    fireEvent.click(within(lineEl('E1')).getByTestId('review-line-toggle'));
    const table = within(lineEl('E1')).getByTestId('review-field-diff');
    expect(table.textContent).toContain('Old photo title');
    expect(table.textContent).toContain('New photo title');
    expect(table.textContent).toContain('new.jpg');
    expect((within(table).getByTestId('review-field-title') as HTMLInputElement).checked).toBe(true);
    fireEvent.click(within(table).getByTestId('review-unchanged-toggle'));
    expect((within(table).getByTestId('review-field-description') as HTMLInputElement).checked).toBe(false);
    expect((within(table).getByTestId('review-field-file') as HTMLInputElement).checked).toBe(true);
    expect(within(lineEl('E1')).getByTestId('review-picture')).toBeTruthy();
  });

  it('sends exactly the ticked fields of an opened photo edit, and the whole of one never opened', async () => {
    const other = { ...photoEdit, reviewId: 'E2', rowId: 'd6' } as HeldLine;
    show([photoEdit, other]);
    fireEvent.click(within(lineEl('E1')).getByTestId('review-line-toggle'));
    fireEvent.click(within(lineEl('E1')).getByTestId('review-field-file'));
    fireEvent.click(within(lineEl('E1')).getByTestId('review-line-accept'));
    await waitFor(() => expect(spies.acceptItem).toHaveBeenCalledTimes(1));
    expect(spies.acceptItem.mock.calls[0][0]).toMatchObject({ reviewId: 'E1', fields: ['title'] });

    fireEvent.click(within(lineEl('E2')).getByTestId('review-line-accept'));
    await waitFor(() => expect(spies.acceptItem).toHaveBeenCalledTimes(2));
    expect(spies.acceptItem.mock.calls[1][0].reviewId).toBe('E2');
    expect(spies.acceptItem.mock.calls[1][0].fields).toBeUndefined();
  });

  it('will not accept a compared edit with every field unticked', () => {
    show([photoEdit]);
    fireEvent.click(within(lineEl('E1')).getByTestId('review-line-toggle'));
    fireEvent.click(within(lineEl('E1')).getByTestId('review-field-title'));
    fireEvent.click(within(lineEl('E1')).getByTestId('review-field-file'));
    expect((within(lineEl('E1')).getByTestId('review-line-accept') as HTMLButtonElement).disabled).toBe(true);
  });

  it('shows a scan edit by notes, place and time, and an earlier place the server left out as not shown', () => {
    show([
      line('S1', {
        section: 'tripPoints',
        action: 'attach',
        rowId: 's1',
        acceptableFields: ['notes', 'place', 'time'],
        fields: [
          { field: 'notes', current: 'first note', proposed: 'second note', differs: true, currentWithheld: false },
          { field: 'place', current: null, proposed: 'f9', differs: true, currentWithheld: true },
          { field: 'time', current: '2026-09-12T08:10:00Z', proposed: '2026-09-12T08:10:00Z', differs: false, currentWithheld: false },
        ],
        proposal: { act: 'update', point: { id: 's1', recordingId: 'r1', placeId: 'f9', notes: 'second note' } },
      }),
    ], batch(), [{ id: 'f9', name: 'Invented Place', kind: 'generic' }]);
    fireEvent.click(within(lineEl('S1')).getByTestId('review-line-toggle'));
    const table = within(lineEl('S1')).getByTestId('review-field-diff');
    expect(table.textContent).toContain('second note');
    expect(table.textContent).toContain('Not shown to you');
    // The new place is named by the batch, not read through the feature's own route.
    expect(table.textContent).toContain('Invented Place');
    expect(spies.feature).not.toHaveBeenCalled();
    fireEvent.click(within(table).getByTestId('review-unchanged-toggle'));
    expect((within(table).getByTestId('review-field-time') as HTMLInputElement).checked).toBe(false);
  });
});
