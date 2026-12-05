// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import { ApiError } from '../client.ts';
import { isMaintenanceSweepKind, sweepInProgressJobId } from './maintenance.ts';

describe('a refused sweep start', () => {
  it('names the run under way when one of its kind is queued or running', () => {
    const refusal = new ApiError(409, 'job.sweep_in_progress', 'words', { code: 'job.sweep_in_progress', jobId: 12 });
    expect(sweepInProgressJobId(refusal)).toBe(12);
  });

  it('is no run under way for any other failure', () => {
    expect(sweepInProgressJobId(new ApiError(403, 'access.forbidden'))).toBeUndefined();
    expect(sweepInProgressJobId(new ApiError(409, 'job.sweep_in_progress', 'words', { jobId: 'x' }))).toBeUndefined();
    expect(sweepInProgressJobId(new Error('offline'))).toBeUndefined();
  });
});

describe('the sweeps the page knows', () => {
  it('are the operator sweeps and nothing else', () => {
    expect(isMaintenanceSweepKind('survey-leg-dates-backfill')).toBe(true);
    expect(isMaintenanceSweepKind('survey-graph')).toBe(false);
  });
});
