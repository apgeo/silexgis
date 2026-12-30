// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../../i18n';
import type { PipelineReleaseScan } from '../../../api/hooks/pipelineScans.ts';

/** A release beside the scans its repository names: the figures in words, and what is to be done where there are none. */

let lines: PipelineReleaseScan[] = [];
const compare = vi.fn();

vi.mock('../../../api/hooks/pipelineScans.ts', () => ({
  useReleaseScans: () => ({ data: lines, isError: false }),
  useCompareReleaseScan: () => ({ mutate: compare, isPending: false }),
}));

const { default: ReleaseScansModal } = await import('./ReleaseScansModal.tsx');

const figures: NonNullable<PipelineReleaseScan['figures']> = {
  cellM: 0.1,
  stations: 40,
  covered: 31,
  nineOfTenM: 0.82,
  worstM: 1.4,
  worstStation: 'made.up.7',
  legs: 39,
  legsThrough: 2,
  placedOnStations: 5,
  fittedStations: 3,
  heightShiftM: null,
};

function line(over: Partial<PipelineReleaseScan> = {}): PipelineReleaseScan {
  return {
    name: 'old',
    targetId: 'main',
    warnOver: 0.5,
    fromFile: true,
    scan: {
      caveFeatureId: 'c1',
      caveName: 'Invented cave',
      caveSurveyId: 's1',
      scanModelId: 'm1',
      title: 'Invented scan',
      scannedAt: '2026-05-02',
      addedAt: '2026-06-01T00:00:00Z',
    },
    status: 'done',
    errorCode: null,
    figures,
    age: 'current',
    warned: true,
    mayCompare: true,
    finishedAt: '2026-06-02T00:00:00Z',
    ...over,
  };
}

function show() {
  return render(
    <App>
      <ReleaseScansModal projectId="p1" number={5} onClose={vi.fn()} />
    </App>,
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  lines = [line()];
  compare.mockReset();
});
afterEach(cleanup);

describe("a release's scans", () => {
  it('says how many stations have rock near them, then how far they are, and marks what is over the limit', () => {
    show();
    const said = screen.getByTestId('release-scan-figures-old').textContent!;
    expect(said).toContain('Stations with scanned rock near them: 31 of 40.');
    expect(said).toContain('Nine of ten are within 0.82 m of scanned rock; the worst is 1.40 m, at made.up.7.');
    expect(said).toContain('Legs that pass through scanned rock: 2 of 39');
    expect(said).toContain('Stations the scan was placed on: 5. Found in this survey by name and place, and left out of the figures: 3.');
    expect(screen.getByTestId('release-scan-warned-old').textContent).toBe('Over 0.5 m');
    expect(screen.queryByTestId('release-scan-compare-old')).toBeNull();
  });

  it('names a scan that is not prepared, with the way to prepare it for who may and whom to ask for who may not', () => {
    lines = [line({ status: 'refused', errorCode: 'scan_comparison.outline_missing', figures: null, warned: false })];
    show();
    expect(screen.getByTestId('release-scan-unprepared-old').textContent).toContain('The scan is not prepared for comparing.');
    fireEvent.click(screen.getByRole('button', { name: 'Prepare the scan' }));
    expect(compare.mock.calls[0]![0]).toEqual({ scanModelId: 'm1', target: 'main' });
    cleanup();

    lines = [{ ...lines[0]!, mayCompare: false }];
    show();
    expect(screen.queryByTestId('release-scan-compare-old')).toBeNull();
    expect(screen.getByTestId('release-scan-unprepared-old').textContent).toContain('Somebody who may edit the cave');
  });

  it('offers to measure again what is out of date or was never measured, and waits quietly while it runs', () => {
    lines = [line({ age: 'scanMoved' }), line({ name: 'low', status: null, figures: null }), line({ name: 'new', status: 'running', figures: null })];
    show();
    expect(screen.getByText('Made before the scan was moved.')).toBeTruthy();
    expect(screen.getByTestId('release-scan-compare-old').textContent).toBe('Compare again');
    expect(screen.getByTestId('release-scan-compare-low').textContent).toBe('Measure');
    expect(screen.queryByTestId('release-scan-compare-new')).toBeNull();
    expect(screen.getByRole('status')).toBeTruthy();
  });

  it('says of a refusal that it may no longer hold once the scan was changed, and of a scan prepared since only that nobody measured', () => {
    lines = [
      line({ status: 'refused', errorCode: 'scan_comparison.not_placed', figures: null, warned: false, age: 'scanMoved' }),
      line({ name: 'low', status: 'refused', errorCode: 'scan_comparison.outline_missing', figures: null, warned: false, age: 'scanReplaced' }),
    ];
    show();
    expect(screen.getByTestId('release-scan-problem-old').textContent).toContain('The scan is not placed');
    expect(screen.getByTestId('release-scan-outdated-old').textContent).toContain('may no longer hold');
    expect(screen.getByTestId('release-scan-low').textContent).toContain('Not measured yet.');
    expect(screen.queryByTestId('release-scan-problem-low')).toBeNull();
    expect(screen.queryByTestId('release-scan-unprepared-low')).toBeNull();
    expect(screen.getByTestId('release-scan-compare-low').textContent).toBe('Measure');
  });

  it('says why a survey could not be measured', () => {
    lines = [line({ status: 'refused', errorCode: 'scan_comparison.survey_not_placed', figures: null, warned: false })];
    show();
    expect(screen.getByTestId('release-scan-problem-old').textContent).toContain('names no coordinate system');
  });

  it('says one thing of a name that means no scan here, and offers nothing', () => {
    lines = [line({ scan: null, status: null, figures: null, warned: false, mayCompare: false })];
    show();
    expect(screen.getByTestId('release-scan-old').textContent).toBe("oldNo such scan was found among this repository's caves.");
    cleanup();

    // Its name is not told to every reader either.
    lines = [{ ...lines[0]!, name: null, fromFile: false }];
    show();
    expect(screen.getByTestId('release-scan-unnamed').textContent).toBe("A scanNo such scan was found among this repository's caves.");
  });
});
