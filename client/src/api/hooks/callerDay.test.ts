// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../client.ts';
import { withCallerDay } from './callerDay.ts';

const refusal = (code: string) => new ApiError(400, code);

describe('asking about the reader’s own day', () => {
  it('names the day once when the server takes it', async () => {
    const ask = vi.fn().mockResolvedValue('rows');
    await expect(withCallerDay({ today: '2026-05-01', page: 2 }, ask)).resolves.toBe('rows');
    expect(ask.mock.calls).toEqual([[{ today: '2026-05-01', page: 2 }]]);
  });

  it('asks again without it where the device’s date is not one the server can take', async () => {
    const ask = vi.fn().mockRejectedValueOnce(refusal('caller_day.out_of_range')).mockResolvedValue('rows');
    await expect(withCallerDay({ today: '2006-05-01', page: 2 }, ask)).resolves.toBe('rows');
    expect(ask.mock.calls[1]).toEqual([{ today: undefined, page: 2 }]);
  });

  it('leaves every other refusal as it is', async () => {
    const ask = vi.fn().mockRejectedValue(refusal('date_window.inverted'));
    await expect(withCallerDay({ today: '2026-05-01' }, ask)).rejects.toMatchObject({ code: 'date_window.inverted' });
    expect(ask).toHaveBeenCalledTimes(1);
  });
});
