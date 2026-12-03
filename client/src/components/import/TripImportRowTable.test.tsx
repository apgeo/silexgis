// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, render, screen, within } from '@testing-library/react';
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
});
