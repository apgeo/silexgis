// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';

vi.mock('../../api/hooks.ts', () => ({
  useCavers: () => ({
    data: [
      { id: 'first-ion', name: 'Ion Popescu', cavingGroups: [] },
      { id: 'second-ion', name: 'Ion Popescu', cavingGroups: [] },
    ],
  }),
}));

const { default: InvitationsPanel } = await import('./InvitationsPanel.tsx');

function show() {
  const onInvite = vi.fn().mockResolvedValue(true);
  render(
    <App>
      <InvitationsPanel
        data={{ maxParticipants: null, attendingCount: 0, waitingCount: 0, invitations: [] }}
        canEdit
        keys="trips.invitations"
        idPrefix="trip"
        onInvite={onInvite}
        onAnswer={vi.fn()}
        onSelect={vi.fn()}
        onRemove={vi.fn()}
        onUnknownInvitee={vi.fn()}
      />
    </App>,
  );
  return onInvite;
}

describe('InvitationsPanel, two people recorded under one name', () => {
  afterEach(cleanup);

  it.each([
    [0, 'first-ion'],
    [1, 'second-ion'],
  ])('asks the person whose row was pressed (row %i)', async (row, caverId) => {
    const onInvite = show();
    const box = screen.getByTestId('trip-invite-name');
    fireEvent.change(box, { target: { value: 'Ion' } });
    const rows = document.querySelectorAll('.ant-select-item-option');
    expect(rows).toHaveLength(2);
    fireEvent.click(rows[row]);

    // The box reads the name, never the identifier the choice is known by.
    expect(box).toHaveValue('Ion Popescu');
    fireEvent.click(screen.getByTestId('trip-invite'));
    await vi.waitFor(() => expect(onInvite).toHaveBeenCalled());
    expect(onInvite.mock.calls[0][0]).toBe(caverId);
  });
});
