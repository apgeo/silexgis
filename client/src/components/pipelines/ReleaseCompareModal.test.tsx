// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import type { PipelineRelease, PipelineReleaseComparison } from '../../api/hooks.ts';

/** Two releases side by side: each output's state, a download of either side, and the figures' difference. */

let comparison: { data?: PipelineReleaseComparison; isError: boolean; isPending: boolean };
const compared = vi.fn();
const downloadFile = vi.fn();

vi.mock('../../api/download.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/download.ts')>('../../api/download.ts');
  return { ...actual, downloadFile: (url: string) => downloadFile(url) };
});

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return {
    ...actual,
    usePipelineReleaseComparison: (projectId: string, number: number, other: number | null) => {
      compared(projectId, number, other);
      return comparison;
    },
  };
});

const measured = (nineOfTenM: number | null, age = 'current', covered = 31) => [
  { name: 'old', targetId: 'main', fromFile: true, age, figures: nineOfTenM === null ? null : { nineOfTenM, covered, stations: 40 } },
];
let scans: Record<number, unknown[]> = {};

vi.mock('../../api/hooks/pipelineScans.ts', () => ({
  useReleaseScans: (_projectId: string, number: number | null) => ({ data: number === null ? undefined : scans[number] }),
}));

const { default: ReleaseCompareModal } = await import('./ReleaseCompareModal.tsx');

const release = (number: number) => ({ number }) as PipelineRelease;

beforeEach(async () => {
  await i18n.changeLanguage('en');
  compared.mockReset();
  scans = {};
  downloadFile.mockReset().mockResolvedValue(undefined);
  comparison = {
    isError: false,
    isPending: false,
    data: {
      number: 5,
      with: 3,
      outputs: [
        { targetId: 'main', outputId: 'lox', state: 'different', sizeBytes: 2048, withSizeBytes: 1024 },
        { targetId: 'main', outputId: 'plan-pdf', state: 'onlyHere', sizeBytes: 4096, withSizeBytes: null },
        { targetId: 'main', outputId: 'kml', state: 'onlyThere', sizeBytes: null, withSizeBytes: 512 },
      ],
      targets: [
        { targetId: 'main', figures: { targetId: 'main', lengthM: 1250, depthM: 90, georeferenced: true }, withFigures: { targetId: 'main', lengthM: 1200, depthM: 90, georeferenced: true }, lengthChangeM: 50, depthChangeM: null },
      ],
    },
  };
});
afterEach(cleanup);

function show() {
  return render(
    <App>
      <ReleaseCompareModal projectId="p1" release={release(5)} releases={[release(5), release(3), release(2)]} onClose={vi.fn()} />
    </App>,
  );
}

describe('the comparison of two releases', () => {
  it('compares with the next release listed, and says what each output is on either side', () => {
    show();
    expect(compared).toHaveBeenLastCalledWith('p1', 5, 3);
    expect(screen.getByTestId('compare-state-main-lox').textContent).toBe('Different');
    expect(screen.getByTestId('compare-state-main-plan-pdf').textContent).toBe('Only in release 5');
    expect(screen.getByTestId('compare-state-main-kml').textContent).toBe('Only in release 3');
  });

  it('downloads either side of an output', async () => {
    show();
    fireEvent.click(screen.getByTestId('compare-download-3-main-kml'));
    await waitFor(() => expect(downloadFile).toHaveBeenCalledWith('/api/v1/pipeline-projects/p1/releases/3/outputs/kml?target=main'));
    expect(screen.queryByTestId('compare-download-5-main-kml')).toBeNull();
  });

  it("shows the figures' difference, and a dash where a figure did not change or is not known", () => {
    show();
    const difference = screen.getByTestId('compare-difference-main').textContent ?? '';
    expect(difference).toContain('50');
    expect(difference).toContain('—');
  });

  it('puts the distances from a scan side by side, and only where both releases have one', () => {
    scans = { 5: measured(0.42), 3: measured(1.1, 'current', 12) };
    show();
    expect(screen.getByTestId('compare-scan-old').textContent).toBe(
      'Scan: nine of ten stations within (old): 0.42 m (31 of 40 stations have scanned rock near them) · 1.1 m (12 of 40 stations have scanned rock near them)',
    );
    cleanup();
    scans = { 5: measured(0.42), 3: measured(null) };
    show();
    expect(screen.queryByTestId('compare-scan-old')).toBeNull();
  });

  it('puts no figure beside another when one is of the scan as it was before, and says whose is', () => {
    scans = { 5: measured(0.3), 3: measured(2.1, 'scanMoved') };
    show();
    expect(screen.getByTestId('compare-scan-old').textContent).toBe(
      'Scan: nine of ten stations within (old): not set side by side, because the scan was changed since the figure was made: Release 3. Measure it again first.',
    );
    cleanup();
    scans = { 5: measured(0.3, 'scanReplaced'), 3: measured(2.1, 'scanMoved') };
    show();
    expect(screen.getByTestId('compare-scan-old').textContent).toContain('Release 5, Release 3');
  });

  it('says when the comparison could not be read', () => {
    comparison = { isError: true, isPending: false };
    show();
    expect(screen.getByText(i18n.t('pipelines.releases.compareFailed'))).toBeTruthy();
  });
});
