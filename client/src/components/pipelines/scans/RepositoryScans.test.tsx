// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../../i18n';
import { ApiError } from '../../../api/client.ts';
import type { PipelineScanSource, PipelineScans } from '../../../api/hooks/pipelineScans.ts';

/** The scans a repository names: the file's and people's, and adding one for who may change its settings. */

let data: PipelineScans;
const add = vi.fn();
const remove = vi.fn();

vi.mock('../../../api/hooks/pipelineScans.ts', () => ({
  usePipelineScans: () => ({ data }),
  useChangePipelineScans: () => ({ add: { mutateAsync: add, isPending: false }, remove: { mutateAsync: remove, isPending: false } }),
}));

const { default: RepositoryScans } = await import('./RepositoryScans.tsx');

const scan: PipelineScanSource = {
  caveFeatureId: 'c1',
  caveName: 'Invented cave',
  caveSurveyId: 's1',
  scanModelId: 'm1',
  title: 'Invented scan',
  scannedAt: null,
  addedAt: '2026-06-01T12:00:00Z',
};

function show() {
  return render(
    <App>
      <RepositoryScans projectId="p1" />
    </App>,
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  data = {
    named: [
      { id: 'a', name: 'old', targetId: 'main', warnOver: 0.5, fromFile: true, scan },
      { id: 'b', name: 'low', targetId: 'main', warnOver: null, fromFile: false, scan: null },
    ],
    mayEdit: true,
    available: [scan],
    targets: ['main'],
    mostWarnOver: 5,
  };
  add.mockReset().mockResolvedValue(data);
  remove.mockReset().mockResolvedValue(data);
});
afterEach(cleanup);

/** Opens the dialog and fills in all it asks for. */
async function fill() {
  fireEvent.click(screen.getByTestId('pipeline-scan-add-p1'));
  fireEvent.mouseDown(await screen.findByLabelText('Scan'));
  fireEvent.click(await screen.findByText(/^Invented scan · Invented cave · /, { selector: '.ant-select-item-option-content' }));
  fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'entrance' } });
  fireEvent.click(screen.getByTestId('pipeline-scan-save'));
}

describe("a repository's scans", () => {
  it("marks the file's own, which are not taken off here, and says one thing of a name that means no scan", async () => {
    show();
    const old = screen.getByTestId('pipeline-scan-old');
    expect(within(old).getByText('from the file')).toBeTruthy();
    expect(within(old).getByText('warns over 0.5 m')).toBeTruthy();
    expect(screen.queryByTestId('pipeline-scan-remove-old')).toBeNull();
    expect(screen.getByTestId('pipeline-scan-low').textContent).toContain("No such scan was found among this repository's caves.");

    fireEvent.click(screen.getByTestId('pipeline-scan-remove-low'));
    fireEvent.click(await screen.findByRole('button', { name: 'OK' }));
    await waitFor(() => expect(remove).toHaveBeenCalledWith('b'));
  });

  it('adds a chosen scan for the one target there is', async () => {
    show();
    await fill();
    expect(screen.getByTestId('pipeline-scan-dialog').textContent).toContain('At most 5 m, the distance within which scanned rock counts.');
    expect(screen.getByLabelText('Warn over (m)').getAttribute('aria-valuemax')).toBe('5');
    await waitFor(() => expect(add).toHaveBeenCalledWith({ caveSurveyId: 's1', name: 'entrance', targetId: 'main', warnOver: null }));
  });

  it('says why a scan was not added', async () => {
    add.mockRejectedValue(new ApiError(409, 'pipeline_scan.name_taken'));
    show();
    await fill();
    expect(await screen.findByText('Another scan of this repository has this name already.')).toBeTruthy();
  });

  it('says that a repository has to be built before a scan is added to it', () => {
    data = { ...data, named: [], targets: [] };
    show();
    fireEvent.click(screen.getByTestId('pipeline-scan-add-p1'));
    expect(screen.getByTestId('pipeline-scan-dialog').textContent).toContain('is known after its first build');
    expect((screen.getByTestId('pipeline-scan-save') as HTMLButtonElement).disabled).toBe(true);
  });

  it('offers nothing to who may not change the settings, and is not there with nothing named and nothing to add', () => {
    data = { ...data, mayEdit: false, available: [], targets: [] };
    show();
    expect(screen.queryByTestId('pipeline-scan-add-p1')).toBeNull();
    expect(screen.queryByTestId('pipeline-scan-remove-low')).toBeNull();
    cleanup();

    // Of a scan the reader does not see they are not told what somebody called it.
    data = { ...data, named: data.named.map((scan) => (scan.scan ? scan : { ...scan, name: null })) };
    show();
    expect(screen.getByTestId('pipeline-scan-b').textContent).toContain('A scan');
    cleanup();
    data = { ...data, named: [] };
    show();
    expect(screen.queryByTestId('pipeline-scans-p1')).toBeNull();
  });
});
