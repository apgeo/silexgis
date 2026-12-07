// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import type { SpeleolocPoint } from '../../api/hooks.ts';
import SpeleolocPointTable from './SpeleolocPointTable.tsx';

// An invented scan: placeholder place, no real cave, station or person.
function scan(pointId: string): SpeleolocPoint {
  return {
    pointId,
    scannedAt: '2026-01-10T10:00:00Z',
    placeTitle: 'Sample marker',
    placeDepthM: null,
    proposal: null,
    problem: null,
    caverIds: [],
    notes: null,
  } as unknown as SpeleolocPoint;
}

afterEach(cleanup);

function show(props: Partial<Parameters<typeof SpeleolocPointTable>[0]> = {}) {
  const onDecision = vi.fn();
  const onBulkDecision = vi.fn();
  render(
    <SpeleolocPointTable
      items={[scan('p1')]}
      decisions={{}}
      onDecision={onDecision}
      isTaken={() => true}
      canTake={() => true}
      selectablePointIds={['p1', 'p2', 'p3']}
      takenPointIds={['p1', 'p3']}
      onBulkDecision={onBulkDecision}
      nameOf={() => 'Ion A.'}
      page={1}
      pageSize={25}
      total={3}
      onPageChange={vi.fn()}
      {...props}
    />,
  );
  return { onDecision, onBulkDecision };
}

describe('the SpeleoLoc scan review', () => {
  // A tick, as in the other import reviews; recording or setting aside follows it.
  it('records a scan by its tick, and sets it aside when the tick is cleared', () => {
    const { onDecision } = show();
    const tick = screen.getByRole('checkbox', { name: /Take this scan/ });
    expect(tick).toBeChecked();
    fireEvent.click(tick);
    expect(onDecision).toHaveBeenCalledWith('p1', { action: 'skip' });
  });

  it('chooses every scan, none, or the other ones at once, over the whole recording', () => {
    const { onBulkDecision } = show();
    fireEvent.click(screen.getByRole('button', { name: 'All' }));
    expect(onBulkDecision).toHaveBeenLastCalledWith(['p1', 'p2', 'p3'], 'record');
    fireEvent.click(screen.getByRole('button', { name: 'None' }));
    expect(onBulkDecision).toHaveBeenLastCalledWith(['p1', 'p2', 'p3'], 'skip');

    onBulkDecision.mockClear();
    fireEvent.click(screen.getByRole('button', { name: 'Invert' }));
    expect(onBulkDecision).toHaveBeenCalledWith(['p2'], 'record');
    expect(onBulkDecision).toHaveBeenCalledWith(['p1', 'p3'], 'skip');
  });
});
