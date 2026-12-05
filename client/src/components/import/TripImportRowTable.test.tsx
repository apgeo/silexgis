// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import type { TripImportRow } from '../../api/hooks.ts';
import TripImportRowTable from './TripImportRowTable.tsx';

// An invented line of a sheet: placeholder names, nothing from a real roster or register.
function line(extra: Partial<TripImportRow> = {}): TripImportRow {
  return {
    line: 2,
    title: 'Sample trip with a title long enough to need a second line in a review table',
    startDate: '2026-01-10',
    startDateText: null,
    endDate: null,
    tripType: null,
    warnings: [],
    decision: null,
    resolution: {
      tripType: null,
      locationNote: null,
      caves: [
        { source: 'pestera 1', name: 'pestera 1', state: 'matched', willCreate: false },
        { source: 'pestera 2', name: 'pestera 2', state: 'new', willCreate: true },
      ],
      proposers: [],
      participants: [{ source: 'Ion A.', name: 'Ion A.', state: 'matched', willCreate: false }],
    },
    ...extra,
  } as unknown as TripImportRow;
}

afterEach(cleanup);

describe('the trip import review table', () => {
  it('fits its places and people by wrapping them, and pins the take switch and the warnings at the edges', () => {
    render(
      <TripImportRowTable
        items={[line()]}
        decisions={{}}
        onDecision={vi.fn()}
        selectableLines={[2]}
        onBulkDecision={vi.fn()}
        page={1}
        pageSize={25}
        total={1}
        onPageChange={vi.fn()}
      />,
    );

    const headers = screen.getAllByRole('columnheader');
    expect(headers[0].className).toContain('ant-table-cell-fix');
    expect(headers.at(-1)!.className).toContain('ant-table-cell-fix');
    const places = within(screen.getByTestId('trip-import-rows')).getByText('pestera 2').parentElement!;
    expect(places.className).toContain('ant-flex-wrap-wrap');
  });

  // The four import reviews chose rows four ways. Here it is a tick, and the decision the server
  // already takes — create the row or set it aside — follows the tick.
  it('takes a row by its tick, and sets it aside when the tick is cleared', () => {
    const onDecision = vi.fn();
    render(
      <TripImportRowTable
        items={[line()]}
        decisions={{}}
        onDecision={onDecision}
        selectableLines={[2]}
        onBulkDecision={vi.fn()}
        page={1}
        pageSize={25}
        total={1}
        onPageChange={vi.fn()}
      />,
    );
    const tick = screen.getByRole('checkbox', { name: /Take line 2/ });
    expect(tick).toBeChecked();
    fireEvent.click(tick);
    expect(onDecision).toHaveBeenCalledWith(2, { action: 'skip' });
  });

  it('chooses every row, none, or the other ones at once, over the whole sheet', () => {
    const onBulkDecision = vi.fn();
    render(
      <TripImportRowTable
        items={[line()]}
        decisions={{ '3': { action: 'skip' } }}
        onDecision={vi.fn()}
        selectableLines={[4, 2, 3]}
        onBulkDecision={onBulkDecision}
        page={1}
        pageSize={25}
        total={3}
        onPageChange={vi.fn()}
      />,
    );
    fireEvent.click(screen.getByRole('button', { name: 'All' }));
    expect(onBulkDecision).toHaveBeenLastCalledWith([2, 3, 4], 'create');
    fireEvent.click(screen.getByRole('button', { name: 'None' }));
    expect(onBulkDecision).toHaveBeenLastCalledWith([2, 3, 4], 'skip');

    onBulkDecision.mockClear();
    fireEvent.click(screen.getByRole('button', { name: 'Invert' }));
    // Line 3 was set aside and is taken; 2 and 4 were taken and are set aside.
    expect(onBulkDecision).toHaveBeenCalledWith([3], 'create');
    expect(onBulkDecision).toHaveBeenCalledWith([2, 4], 'skip');
  });
});
