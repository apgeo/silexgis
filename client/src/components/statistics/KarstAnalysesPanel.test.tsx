// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import type { EChartsOption } from 'echarts';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { MemoryRouter } from 'react-router-dom';
import '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { KarstAnalyses, KarstAnalysis } from '../../api/hooks.ts';
import { karstDrawingPalette } from '../../map/markerPalette.ts';
import { getKarstDrawing, setKarstDrawing } from '../../workspace/karstDrawing.ts';

const { listSpy, startSpy, deleteSpy, detailsSpy, navigateSpy } = vi.hoisted(() => ({
  listSpy: vi.fn(),
  startSpy: vi.fn(),
  deleteSpy: vi.fn(),
  detailsSpy: vi.fn(),
  navigateSpy: vi.fn(),
}));

vi.mock('react-router-dom', async (original) => ({
  ...(await original<typeof import('react-router-dom')>()),
  useNavigate: () => navigateSpy,
}));

vi.mock('../../api/hooks.ts', () => ({
  karstAnalysisIsBusy: (a: { status: string }) => a.status === 'queued' || a.status === 'running',
  useSurveyModels: () => ({ data: [{ id: 'm-1', name: 'Deep', format: 'survex3d', modelUrl: '/deep.3d' }], isPending: false }),
  surveyModelReadableByViewer: () => true,
  useKarstAnalyses: (...args: unknown[]) => listSpy(...args),
  useStartKarstAnalysis: () => ({ mutateAsync: startSpy, isPending: false }),
  useDeleteKarstAnalysis: () => ({ mutateAsync: deleteSpy }),
  useSurveyModelStationSearch: () => ({ data: undefined }),
  fetchKarstAnalysisDetails: (...args: unknown[]) => detailsSpy(...args),
  useKarstAnalysisDetails: () => ({ data: detailsSpy(), isError: false }),
}));

let drawn: EChartsOption | null = null;
vi.mock('./useECharts.ts', () => ({
  useECharts: (option: EChartsOption | null) => {
    drawn = option;
    return { current: null };
  },
}));

const { panelSpy } = vi.hoisted(() => ({ panelSpy: vi.fn() }));
vi.mock('../caveview/CaveViewPanel.tsx', () => ({
  default: (props: unknown) => {
    panelSpy(props);
    return null;
  },
}));

const { default: KarstAnalysesPanel } = await import('./KarstAnalysesPanel.tsx');

const kinds: KarstAnalyses['kinds'] = [
  { kind: 'fractal-dimension', defaults: { seed: 1, maxRadius: 10 }, estimatedSeconds: 5, tooLarge: false },
  { kind: 'random-walk-dimension', defaults: { seed: 1, walks: 5_000 }, estimatedSeconds: 7, tooLarge: false },
  { kind: 'conductance-exponent', defaults: { seed: 1, pairs: 10_000, conductance: 'length' }, estimatedSeconds: 900, tooLarge: true },
  { kind: 'equivalent-conductance', defaults: { conductance: 'length' }, estimatedSeconds: 1, tooLarge: false },
  { kind: 'flow', defaults: { conductance: 'length' }, estimatedSeconds: 1, tooLarge: false },
  { kind: 'sectors', defaults: { seed: 1, conductance: 'length', sectors: 6 }, estimatedSeconds: 1, tooLarge: false },
].map((entry) => ({ ...entry, defaults: { ...blank(), ...entry.defaults } }));

function blank(): KarstAnalysis['parameters'] {
  return { seed: null, maxRadius: null, walks: null, pairs: null, conductance: null, fromStation: null, toStation: null, sectors: null, joinWithinM: null };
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
  hasDetails: false,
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
      <MemoryRouter>
        <KarstAnalysesPanel caveId="cave-1" caveName="Deep Cave" />
      </MemoryRouter>
    </App>,
  );
};

beforeEach(() => {
  startSpy.mockReset().mockResolvedValue({});
  deleteSpy.mockReset().mockResolvedValue(undefined);
  detailsSpy.mockReset();
  navigateSpy.mockReset();
  setKarstDrawing(null);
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
    expect(screen.queryByText('Flow between two stations')).not.toBeInTheDocument();
  });

  const flow: KarstAnalysis = {
    ...ready,
    id: 'flow-1',
    kind: 'flow',
    hasDetails: true,
    parameters: { ...blank(), conductance: 'length', fromStation: 'a', toStation: 'b' },
    result: { ...ready.result!, value: 0.01, low: null, high: null, confidence: null, curve: null, legsCarrying: 12, carryingM: 140 },
  };

  it('takes an analysis to the map leg by leg, under the name of its cave', async () => {
    detailsSpy.mockResolvedValue({
      legs: [
        { line: [[25, 45], [25.001, 45]], value: 0.25 },
        { line: [[25.001, 45], [25.002, 45.001]], value: null },
      ],
    });
    show(answer({ analyses: [flow] }));
    expect(screen.getByTestId('karst-analysis-flow')).toHaveTextContent('Legs that carry some of it: 12 of 40, 140 m together.');
    fireEvent.click(screen.getByTestId('karst-analysis-on-map'));
    await waitFor(() => expect(navigateSpy).toHaveBeenCalled());
    // No map has been on screen yet, so the address says where to open it.
    expect(navigateSpy.mock.calls[0]![0]).toMatch(/^\/map#1[4-7]\.\d+\/45\.00050\/25\.00100$/);
    expect(getKarstDrawing()).toMatchObject({ caveName: 'Deep Cave', kind: 'flow', top: 1 });
    expect(getKarstDrawing()!.legs.map((leg) => leg.value)).toEqual([0.25, null]);
  });

  it('leaves somebody alone who went elsewhere before the details were there', async () => {
    let arrive = (_: unknown) => {};
    detailsSpy.mockReturnValue(new Promise((resolve) => (arrive = resolve)));
    const { unmount } = show(answer({ analyses: [flow] }));
    fireEvent.click(screen.getByTestId('karst-analysis-on-map'));
    unmount();
    arrive({ legs: [{ line: [[25, 45], [25.001, 45]], value: 1 }] });
    await new Promise((resolve) => setTimeout(resolve));
    expect(navigateSpy).not.toHaveBeenCalled();
    expect(getKarstDrawing()).toBeNull();
  });

  it('says why there are more sectors than were asked for', () => {
    const sector = { stations: 10, lengthM: 50 };
    const divided = (sectors: number) => ({
      ...flow,
      kind: 'sectors',
      parameters: { ...blank(), sectors },
      result: { ...flow.result!, value: 3, legsCarrying: null, sectors: [sector, sector, sector] },
    });
    show(answer({ analyses: [divided(2)] }));
    expect(screen.getByTestId('karst-analysis-sectors')).toHaveTextContent('There are more than were asked for');
    cleanup();
    show(answer({ analyses: [divided(3)] }));
    expect(screen.getByTestId('karst-analysis-sectors')).not.toHaveTextContent('There are more than were asked for');
  });

  it('never shows an estimated size without saying so, how far off it may be and what it rests on', async () => {
    const estimate = (typicalErrorPercent: number) => ({
      typicalErrorPercent,
      plainErrorPercent: 28,
      variogram: { points: [{ x: 10, y: 0.02 }, { x: 40, y: 0.05 }], nugget: 0.01, sill: 0.05, rangeM: 60 },
    });
    const estimated = (error: number, high = 12): KarstAnalysis => ({
      ...flow,
      kind: 'passage-size-estimate',
      parameters: { ...blank(), seed: 1 },
      result: {
        ...flow.result!, legsCarrying: null, shortestWayM: null, straightLineM: null, value: 3.2, medianHeightM: 1.8, stationsUsed: 60,
        estimated: 35, outOfReach: 5, coverage: 0.8, widthEstimate: estimate(error), heightEstimate: estimate(high),
      },
    });
    detailsSpy.mockResolvedValue({ legs: [{ line: [[25, 45], [25.001, 45]], value: 2.4, low: 1.5, high: 3.9 }] });
    show(answer({ analyses: [estimated(9)] }));
    expect(screen.getByTestId('karst-analysis-value')).toHaveTextContent('estimated: about 3.2 m wide, 1.8 m high');
    const row = screen.getByTestId('karst-analysis-passage-size-estimate');
    expect(row).toHaveTextContent('Estimated at 35 stations from 60 measured ones.');
    expect(row).toHaveTextContent('less than 9% off in width and 12% in height');
    expect(row).not.toHaveTextContent('no better than');
    fireEvent.click(screen.getByText('Show the curve'));
    expect(screen.getByTestId('karst-variogram')).toBeInTheDocument();
    const line = (drawn!.series as { type: string; data: number[][] }[]).find((s) => s.type === 'line')!.data;
    expect(line[0]).toEqual([0, 0.01]);
    expect(line.at(-1)![1]).toBeCloseTo(0.01 + 0.05 * (1 - Math.exp(-2)), 9);

    fireEvent.click(screen.getByTestId('karst-analysis-on-map'));
    await waitFor(() => expect(getKarstDrawing()).toMatchObject({ kind: 'passage-size-estimate', legs: [{ value: 2.4, low: 1.5, high: 3.9 }] }));
    // Either side alone is enough to warn: what is drawn is made of both.
    for (const poor of [estimated(30), estimated(9, 30)]) {
      cleanup();
      show(answer({ analyses: [poor] }));
      expect(screen.getByTestId('karst-analysis-passage-size-estimate')).toHaveTextContent("no better than the cave's middle one");
    }
  });

  it('colours the legs of the 3D model by the stations at their ends, brighter for more', async () => {
    detailsSpy.mockResolvedValue({
      legs: [
        { line: [[25, 45], [25.001, 45]], from: 'c.1', to: 'c.2', value: 1 },
        { line: [[25.001, 45], [25.002, 45]], from: 'c.2', to: 'c.3', value: 0.01 },
        { line: [[25.002, 45], [25.003, 45]], from: 'c.3', to: 'c.4', value: 0 },
      ],
    });
    show(answer({ analyses: [flow], surveyModelId: 'm-1' }));
    fireEvent.click(screen.getByTestId('karst-analysis-in-3d'));
    // The window is fetched on the first press.
    await waitFor(() => expect(panelSpy).toHaveBeenCalled(), { timeout: 15_000 });
    // The leg that carries nothing is left to the viewer.
    expect(panelSpy.mock.lastCall![0]).toMatchObject({
      fileUrl: '/deep.3d',
      legColours: {
        dashed: false,
        legs: [
          { from: 'c.1', to: 'c.2', color: karstDrawingPalette.rampOnBlack.at(-1) },
          { from: 'c.2', to: 'c.3', color: karstDrawingPalette.rampOnBlack[0] },
        ],
      },
    });
    expect(navigateSpy).not.toHaveBeenCalled();
    expect(getKarstDrawing()).toBeNull();
    // A model that knows none of the stations is all grey, which the key would read as "carries none".
    expect(screen.queryByTestId('karst-model-unmatched')).not.toBeInTheDocument();
    act(() => panelSpy.mock.lastCall![0].onLegsColoured(0));
    expect(screen.getByTestId('karst-model-unmatched')).toBeInTheDocument();
    cleanup();
    show(answer({ analyses: [flow], surveyModelId: null }));
    expect(screen.queryByTestId('karst-analysis-in-3d')).not.toBeInTheDocument();
  });

  it('offers no map to a reader who is told of no details', () => {
    show(answer({ analyses: [{ ...flow, hasDetails: false }] }));
    expect(screen.queryByTestId('karst-analysis-on-map')).not.toBeInTheDocument();
  });

  it('names the places a clean-up points at, and says when they are not all', async () => {
    detailsSpy.mockReturnValue({
      legs: [],
      wallShots: [],
      joints: [{ from: 'a.7', to: 'b.1', distanceM: 1.5 }],
      loops: [],
    });
    show(
      answer({
        analyses: [
          {
            ...flow,
            kind: 'clean-up',
            parameters: { ...blank(), joinWithinM: 15 },
            result: { ...flow.result!, value: 3, likelyWallShots: 0, missingJoints: 3, possibleLoops: 0 },
          },
        ],
      }),
    );
    fireEvent.click(screen.getByText('Show the places'));
    const joints = await screen.findByTestId('karst-clean-up-joints');
    expect(joints).toHaveTextContent('a.7');
    expect(joints).toHaveTextContent('The first 1 of 3.');
    expect(screen.queryByTestId('karst-clean-up-loops')).not.toBeInTheDocument();
  });

  it('opens the 3D model at a place to check with both its stations marked, for a reader told of the survey', async () => {
    detailsSpy.mockReturnValue({
      legs: [],
      wallShots: [{ from: 'a.1', to: 'a.2', distanceM: null }],
      joints: [],
      loops: [{ from: 'a.7', to: 'a.90', distanceM: 1.5 }],
    });
    const cleanUp: KarstAnalysis = {
      ...flow,
      kind: 'clean-up',
      parameters: { ...blank(), joinWithinM: 15 },
      result: { ...flow.result!, value: 2, likelyWallShots: 1, missingJoints: 0, possibleLoops: 1 },
    };
    show(answer({ analyses: [cleanUp], surveyModelId: 'm-1' }));
    fireEvent.click(screen.getByText('Show the places'));
    panelSpy.mockClear();
    fireEvent.click(within(await screen.findByTestId('karst-clean-up-loops')).getByTestId('karst-place-in-3d'));
    await waitFor(() => expect(panelSpy).toHaveBeenCalled(), { timeout: 15_000 });
    expect(panelSpy.mock.lastCall![0]).toMatchObject({
      fileUrl: '/deep.3d',
      focusRequest: { kind: 'station', ref: 'a.7', span: 20 },
      stationMarks: [
        { station: 'a.7', label: 'a.7' },
        { station: 'a.90', label: 'a.90' },
      ],
    });
    expect(screen.getByRole('dialog')).toHaveTextContent('Loops that may close — a.7, a.90');
    expect(screen.getByRole('dialog')).toHaveTextContent('They are 1.5 m apart.');

    // A wall shot has no distance to state.
    cleanup();
    show(answer({ analyses: [cleanUp], surveyModelId: 'm-1' }));
    fireEvent.click(screen.getByText('Show the places'));
    fireEvent.click(within(await screen.findByTestId('karst-clean-up-wallShots')).getByTestId('karst-place-in-3d'));
    expect(await screen.findByRole('dialog')).not.toHaveTextContent('apart');

    cleanup();
    show(answer({ analyses: [cleanUp], surveyModelId: null }));
    fireEvent.click(screen.getByText('Show the places'));
    expect(await screen.findByTestId('karst-clean-up-loops')).toBeInTheDocument();
    expect(screen.queryByTestId('karst-place-in-3d')).not.toBeInTheDocument();
  });

  it('calls off a run that has not finished', async () => {
    show(answer({ analyses: [{ ...ready, status: 'running', result: null, mayDelete: true }] }));
    fireEvent.click(screen.getByText('Call off'));
    fireEvent.click((await screen.findAllByRole('button', { name: 'Call off' })).at(-1)!);
    await waitFor(() => expect(deleteSpy).toHaveBeenCalledWith('a-1'));
  });
});
