// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import type { EChartsOption } from 'echarts';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { KarstAnalyses, KarstAnalysis } from '../../api/hooks.ts';

const { listSpy, startSpy, deleteSpy } = vi.hoisted(() => ({ listSpy: vi.fn(), startSpy: vi.fn(), deleteSpy: vi.fn() }));

vi.mock('../../api/hooks.ts', () => ({
  karstAnalysisIsBusy: (a: { status: string }) => a.status === 'queued' || a.status === 'running',
  useKarstAnalyses: (...args: unknown[]) => listSpy(...args),
  useStartKarstAnalysis: () => ({ mutateAsync: startSpy, isPending: false }),
  useDeleteKarstAnalysis: () => ({ mutateAsync: deleteSpy }),
  useSurveyModelStationSearch: () => ({ data: undefined }),
}));

let drawn: EChartsOption | null = null;
vi.mock('./useECharts.ts', () => ({
  useECharts: (option: EChartsOption | null) => {
    drawn = option;
    return { current: null };
  },
}));

const { default: KarstAnalysesPanel } = await import('./KarstAnalysesPanel.tsx');

const kinds: KarstAnalyses['kinds'] = [
  { kind: 'fractal-dimension', defaults: { seed: 1, maxRadius: 10 }, estimatedSeconds: 5, tooLarge: false },
  { kind: 'random-walk-dimension', defaults: { seed: 1, walks: 5_000 }, estimatedSeconds: 7, tooLarge: false },
  { kind: 'conductance-exponent', defaults: { seed: 1, pairs: 10_000, conductance: 'length' }, estimatedSeconds: 900, tooLarge: true },
  { kind: 'equivalent-conductance', defaults: { conductance: 'length' }, estimatedSeconds: 1, tooLarge: false },
].map((entry) => ({ ...entry, defaults: { ...blank(), ...entry.defaults } }));

function blank(): KarstAnalysis['parameters'] {
  return { seed: null, maxRadius: null, walks: null, pairs: null, conductance: null, fromStation: null, toStation: null };
}

const ready: KarstAnalysis = {
  id: 'a-1',
  kind: 'fractal-dimension',
  parameters: { ...blank(), seed: 1, maxRadius: 10 },
  status: 'ready',
  failureCode: null,
  result: {
    value: 1.40014,
    low: 1.3,
    high: 1.5,
    confidence: 0.95,
    stations: 60,
    stationsUsed: 41,
    legsUsed: 40,
    pieces: 2,
    curve: {
      points: [
        { x: 10, y: 41 },
        { x: 20, y: 15 },
        { x: 40, y: 6 },
        { x: 80, y: 0 },
      ],
      fitFrom: 1,
      fitTo: 3,
      slope: -1.4,
      intercept: 3,
    },
    shortestWayM: null,
    straightLineM: null,
  },
  karstnetVersion: '2.0.2',
  mine: false,
  mayDelete: false,
  createdAt: '2026-12-24T10:00:00Z',
  computedAt: '2026-12-24T10:00:05Z',
};

const answer = (over: Partial<KarstAnalyses> = {}): KarstAnalyses => ({
  enabled: true,
  workerRunning: true,
  measured: true,
  mayRun: true,
  mayPickStations: true,
  surveyModelId: 'model-1',
  stations: 60,
  confirmAboveSeconds: 60,
  kinds,
  analyses: [ready],
  ...over,
});

const show = (data: KarstAnalyses | undefined) => {
  listSpy.mockReturnValue({ data, isError: false, refetch: vi.fn() });
  return render(
    <App>
      <KarstAnalysesPanel caveId="cave-1" />
    </App>,
  );
};

beforeEach(() => {
  startSpy.mockReset().mockResolvedValue({});
  deleteSpy.mockReset().mockResolvedValue(undefined);
});
afterEach(() => {
  cleanup();
  drawn = null;
});

describe('the analyses of a passage network', () => {
  it('shows a result with its interval and says when only a part of the network was measured', () => {
    show(answer({ mayRun: false }));
    const row = screen.getByTestId('karst-analysis-fractal-dimension');
    expect(within(row).getByTestId('karst-analysis-value')).toHaveTextContent('1.4');
    expect(row).toHaveTextContent('1.3 to 1.5, with 95% confidence');
    expect(row).toHaveTextContent('2 pieces');
    expect(row).toHaveTextContent('41 stations');
    expect(row).toHaveTextContent('karstnet 2.0.2');
    expect(screen.queryByTestId('karst-analysis-new')).not.toBeInTheDocument();
    expect(within(row).queryByText('Delete')).not.toBeInTheDocument();
  });

  it('is not there where nothing can be asked and nothing was', () => {
    const nothing = [answer({ measured: false }), answer({ mayRun: false, analyses: [] }), undefined];
    for (const data of nothing) {
      show(data);
      expect(screen.queryByTestId('karst-analyses')).not.toBeInTheDocument();
      cleanup();
    }
  });

  it('draws the points on logarithmic axes and the line only where it was fitted', () => {
    show(answer());
    fireEvent.click(screen.getByText('Show the curve'));
    const option = drawn as unknown as {
      xAxis: { type: string };
      yAxis: { type: string };
      series: { data: unknown[] }[];
    };
    expect(option.xAxis.type).toBe('log');
    expect(option.yAxis.type).toBe('log');
    // The point at nought has no place on the axis.
    expect(option.series[0]!.data).toHaveLength(3);
    const line = option.series[1]!.data as number[][];
    expect(line.map(([x]) => x)).toEqual([20, 40]);
    expect(line[0]![1]).toBeCloseTo(10 ** (3 - 1.4 * Math.log10(20)), 6);
  });

  it('says why there is no result, and keeps an unknown reason general', () => {
    const failed = { ...ready, status: 'failed' as const, result: null };
    show(
      answer({
        analyses: [
          { ...failed, id: 'f-1', failureCode: 'karstnet.too_few_points' },
          { ...failed, id: 'f-2', failureCode: 'karstnet.something_new' },
        ],
      }),
    );
    expect(screen.getByText('The network is too small for this figure.')).toBeInTheDocument();
    expect(screen.getByText('The analysis failed.')).toBeInTheDocument();
  });

  it('starts an analysis with its own parameters', async () => {
    show(answer({ analyses: [] }));
    fireEvent.click(screen.getByTestId('karst-analysis-new'));
    fireEvent.click(await screen.findByTestId('karst-analysis-start'));
    await waitFor(() =>
      expect(startSpy).toHaveBeenCalledWith({
        kind: 'fractal-dimension',
        parameters: { seed: 1, maxRadius: 10 },
        confirmed: false,
      }),
    );
  });

  it('starts another analysis than the first with that one\'s own values, whatever was typed before', async () => {
    show(answer({ analyses: [] }));
    fireEvent.click(screen.getByTestId('karst-analysis-new'));
    fireEvent.change(await screen.findByLabelText('Seed'), { target: { value: '7' } });
    expect(screen.queryByText(/^Takes roughly/)).not.toBeInTheDocument();
    fireEvent.mouseDown(screen.getByRole('combobox', { name: 'Analysis' }));
    fireEvent.click((await screen.findAllByText('Random-walk dimension')).at(-1)!);
    expect(await screen.findByLabelText('Walks')).toHaveValue('5000');
    expect(screen.getByText('Takes roughly 7 s.')).toBeInTheDocument();
    fireEvent.click(screen.getByTestId('karst-analysis-start'));
    await waitFor(() =>
      expect(startSpy).toHaveBeenCalledWith({
        kind: 'random-walk-dimension',
        parameters: { seed: 1, walks: 5_000 },
        confirmed: false,
      }),
    );
  });

  it('writes a small conductance out and says what it amounts to, by the reading it was asked with', () => {
    const between = (conductance: string, value: number): KarstAnalysis => ({
      ...ready,
      id: conductance,
      kind: 'equivalent-conductance',
      parameters: { ...blank(), conductance, fromStation: 'a', toStation: 'b' },
      result: { ...ready.result!, value, low: null, high: null, confidence: null, curve: null, shortestWayM: 300, straightLineM: 200 },
    });
    show(answer({ analyses: [between('length', 0.0005), between('equal', 0.25)] }));
    const [byLength, equal] = screen.getAllByTestId('karst-analysis-equivalent-conductance');
    expect(within(byLength!).getByTestId('karst-analysis-value')).toHaveTextContent('0.0005');
    expect(byLength).toHaveTextContent('like one passage 2,000 m long');
    expect(equal).toHaveTextContent('like 4 legs in a row');
  });

  it('gives a lower end alone where the points set no upper one', () => {
    show(answer({ analyses: [{ ...ready, result: { ...ready.result!, high: null } }] }));
    expect(screen.getByTestId('karst-analysis-fractal-dimension')).toHaveTextContent('at least 1.3, with 95% confidence');
  });

  it('says that the worker is away, and only then', () => {
    show(answer({ workerRunning: false }));
    expect(screen.getByTestId('karst-analyses-away')).toBeInTheDocument();
    cleanup();
    show(answer());
    expect(screen.queryByTestId('karst-analyses-away')).not.toBeInTheDocument();
  });

  it('asks a second time before a long run, and only then says it was confirmed', async () => {
    startSpy.mockRejectedValueOnce(
      new ApiError(409, 'karst_analysis.confirm_long_run', undefined, { estimatedSeconds: 600 }),
    );
    show(answer({ analyses: [] }));
    fireEvent.click(screen.getByTestId('karst-analysis-new'));
    fireEvent.click(await screen.findByTestId('karst-analysis-start'));
    expect(await screen.findByTestId('karst-analysis-long')).toHaveTextContent('10 min');
    fireEvent.click(screen.getByTestId('karst-analysis-start'));
    await waitFor(() => expect(startSpy).toHaveBeenCalledTimes(2));
    expect(startSpy.mock.calls.map(([body]) => (body as { confirmed: boolean }).confirmed)).toEqual([false, true]);
  });

  it('offers no choice of stations to a reader who may not see where the cave is', async () => {
    show(answer({ mayPickStations: false, surveyModelId: null }));
    fireEvent.click(screen.getByTestId('karst-analysis-new'));
    fireEvent.mouseDown(await screen.findByRole('combobox', { name: 'Analysis' }));
    expect((await screen.findAllByText('Conductance exponent')).length).toBeGreaterThan(0);
    expect(screen.queryByText('Conductance between two stations')).not.toBeInTheDocument();
  });

  it('calls off a run that has not finished', async () => {
    show(answer({ analyses: [{ ...ready, status: 'running', result: null, mayDelete: true }] }));
    fireEvent.click(screen.getByText('Call off'));
    fireEvent.click((await screen.findAllByRole('button', { name: 'Call off' })).at(-1)!);
    await waitFor(() => expect(deleteSpy).toHaveBeenCalledWith('a-1'));
  });
});
