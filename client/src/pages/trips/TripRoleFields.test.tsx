// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import type { ResLink } from '../../api/hooks.ts';

let items: ResLink[] = [];
/** What the read of the trip's links failed with, when a test makes it fail. */
let readFailure: unknown;
/** How many the server counted, when that is more than it sent. */
let counted: number | undefined;
/** What each read asked for, one entry per read of a mounted component. */
const asked: { type: string; id: string; params: { relation?: string[]; pageSize?: number } }[] = [];

vi.mock('../../api/hooks.ts', () => ({
  useResLinksForTarget: (type: string, id: string, params: { relation?: string[]; pageSize?: number }) => {
    asked.push({ type, id, params });
    return readFailure === undefined
      ? { data: { items, page: 1, pageSize: 200, totalItems: counted ?? items.length }, isError: false, error: null, refetch: vi.fn() }
      : { data: undefined, isError: true, error: readFailure, refetch: vi.fn() };
  },
}));

// The field itself is tested where it lives. What this file is about is which of the ten
// are on the page at all, and what each one is told to be.
vi.mock('../../components/reslinks/RoleField.tsx', () => ({
  default: ({ relationCode, label, showNotes, links }: Record<string, unknown>) => (
    <div
      data-testid={`field-${String(relationCode)}`}
      data-notes={String(Boolean(showNotes))}
      data-links={(links as ResLink[]).map((link) => link.id).join(' ')}
    >
      {String(label)}
    </div>
  ),
}));

const { TRIP_ROLE_CODES } = await import('../../components/reslinks/relations.ts');
const { default: TripRoleFields } = await import('./TripRoleFields.tsx');

function roleLink(code: string, id = code): ResLink {
  return {
    id,
    shortCode: 'Ab3xY9Zq',
    relationType: {
      id: 1,
      code,
      name: code,
      description: null,
      sortOrder: 10,
      directed: true,
      inverseName: null,
      seeded: true,
    },
    description: null,
    createdBy: null,
    mayEdit: true,
    createdAt: '2026-08-05T00:00:00Z',
    updatedAt: '2026-08-05T00:00:00Z',
    members: [],
  };
}

function show(canEdit: boolean) {
  return render(
    <MemoryRouter>
      <App>
        <TripRoleFields tripId="trip" tripTitle="Tura de sâmbătă" canEdit={canEdit} />
      </App>
    </MemoryRouter>,
  );
}

describe('TripRoleFields', () => {
  beforeEach(() => {
    items = [];
    readFailure = undefined;
    counted = undefined;
    asked.length = 0;
  });

  it('reads all ten roles in one request, and hands each field its own links', () => {
    items = [roleLink('trip-dug', 'd1'), roleLink('trip-visited', 'v1'), roleLink('trip-dug', 'd2')];
    show(true);

    // One question naming every role. Asked per field, a trip page sent one for each of them.
    expect(asked).toHaveLength(1);
    expect(asked[0]).toMatchObject({ type: 'tripLog', id: 'trip' });
    expect(asked[0].params.relation).toEqual([...TRIP_ROLE_CODES]);

    expect(screen.getByTestId('field-trip-dug').dataset.links).toBe('d1 d2');
    expect(screen.getByTestId('field-trip-visited').dataset.links).toBe('v1');
    expect(screen.getByTestId('field-trip-objective').dataset.links).toBe('');
  });

  it('says so when the server counted more role links than it returned, and not otherwise', () => {
    items = [roleLink('trip-visited')];
    show(false);
    expect(screen.queryByText(/Showing the first/)).not.toBeInTheDocument();

    cleanup();
    counted = 3;
    show(false);
    expect(screen.getByText(/Showing the first 1 of 3/)).toBeInTheDocument();
  });

  it('says the roles could not be read to a reader, rather than hiding the section as if none were recorded', () => {
    readFailure = new TypeError('Failed to fetch');
    show(false);

    expect(screen.getByTestId('trip-roles-load-failed')).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Retry' })).toBeTruthy();
  });

  afterEach(cleanup);

  it('opens on the two fields a trip report is expected to state, and no more', () => {
    // The complaint this answers is a wall of empty boxes: ten of them is the difference
    // between a report written and a report not written.
    show(true);

    expect(screen.getByTestId('field-trip-work-area')).toBeInTheDocument();
    expect(screen.getByTestId('field-trip-objective')).toBeInTheDocument();
    expect(screen.queryByTestId('field-trip-dug')).not.toBeInTheDocument();
    expect(screen.queryByTestId('field-trip-lead')).not.toBeInTheDocument();
  });

  it('shows a role that holds something without being asked to', () => {
    items = [roleLink('trip-dug')];
    show(true);

    expect(screen.getByTestId('field-trip-dug')).toBeInTheDocument();
  });

  it('opens any other role from one control rather than standing them all up empty', () => {
    show(true);
    fireEvent.click(screen.getByText('Record something else'));
    fireEvent.click(screen.getByText('Leads left'));

    expect(screen.getByTestId('field-trip-lead')).toBeInTheDocument();
  });

  it('reads the ten in report order: where it worked, what it did, what it left', () => {
    items = ['trip-visited', 'trip-lead', 'trip-follows-on-from'].map((code) => roleLink(code));
    show(true);

    const drawn = screen
      .getAllByTestId(/^field-/)
      .map((node) => node.dataset.testid?.replace('field-', ''));
    expect(drawn).toEqual([
      'trip-work-area',
      'trip-objective',
      'trip-visited',
      'trip-lead',
      'trip-follows-on-from',
    ]);
  });

  it('gives the lead field the note the others do not have', () => {
    items = [roleLink('trip-lead'), roleLink('trip-visited')];
    show(true);

    // A lead is a described continuation — the name of a cave alone would not tell the next
    // party where to go — while the rest name a thing and mean it.
    expect(screen.getByTestId('field-trip-lead').dataset.notes).toBe('true');
    expect(screen.getByTestId('field-trip-visited').dataset.notes).toBe('false');
  });

  it('shows a reader the roles that hold something and nothing else', () => {
    items = [roleLink('trip-surveyed')];
    show(false);

    // The two standing fields are an invitation to record; somebody who may not record has
    // no use for an invitation, and an empty labelled row tells them nothing.
    expect(screen.getByTestId('field-trip-surveyed')).toBeInTheDocument();
    expect(screen.queryByTestId('field-trip-work-area')).not.toBeInTheDocument();
    expect(screen.queryByText('Record something else')).not.toBeInTheDocument();
  });

  it('draws no section at all on a trip that recorded no role and a reader who may add none', () => {
    show(false);
    expect(screen.queryByText('What this trip did')).not.toBeInTheDocument();
  });
});
