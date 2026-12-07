// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import { labelledCells } from './stackedOnPhone.ts';

describe('labelledCells', () => {
  it('names each cell after its column, keeps a column’s own cell attributes, and leaves unnamed columns alone', () => {
    const [named, own, unnamed] = labelledCells<{ id: string }>([
      { title: 'When', dataIndex: 'at' },
      { title: 'Who', onCell: () => ({ className: 'kept' }) },
      { dataIndex: 'id' },
    ]);
    expect(named!.onCell!({ id: '1' }, 0)).toEqual({ 'data-label': 'When' });
    expect(own!.onCell!({ id: '1' }, 0)).toEqual({ className: 'kept', 'data-label': 'Who' });
    expect(unnamed!.onCell).toBeUndefined();
  });
});
