// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { theme } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../../i18n';
import i18n from '../../../i18n';
import type { PipelineCharts } from '../../../api/hooks.ts';
import { chartOption, formatSpan, sizeStep, spanStep, type ChartRow } from '../../statistics/buildChartOption.ts';

// The charts of builds over time: what is drawn from which figure, the table that says the same in
// words, and the period and the machine asked for.

const asked = { admin: [] as [number, string | null][], project: [] as [string, number][] };
const state = { charts: undefined as PipelineCharts | undefined, failed: false };

vi.mock('../../../api/hooks.ts', () => ({
  usePipelineAdminCharts: (days: number, machine: string | null) => {
    asked.admin.push([days, machine]);
    return {
      isPending: false,
      isError: state.failed,
      error: new Error('invented'),
      refetch: () => undefined,
      data: {
        charts: { ...state.charts!, unit: machine === null ? 'builds' : 'steps' },
        machines: [
          { name: 'therion-local', steps: 6, failed: 1, busySeconds: 7200, cpuSeconds: null, peakMemoryBytes: null },
          { name: 'invented-box', steps: 2, failed: 0, busySeconds: 30, cpuSeconds: 20, peakMemoryBytes: 1048576 },
        ],
      },
    };
  },
  usePipelineProjectCharts: (id: string, days: number) => {
    asked.project.push([id, days]);
    return { isPending: false, isError: false, data: state.charts };
  },
}));

const { default: BuildCharts } = await import('../../statistics/BuildCharts.tsx');
const { default: InstallationCharts } = await import('./InstallationCharts.tsx');
const { default: RepositoryCharts } = await import('./RepositoryCharts.tsx');

const row = (day: string, over: Partial<ChartRow> = {}): ChartRow => ({
  day,
  succeeded: 0,
  failed: 0,
  cancelled: 0,
  waitMedianSeconds: null,
  waitLongestSeconds: null,
  durationMedianSeconds: null,
  durationLongestSeconds: null,
  cpuSeconds: null,
  peakMemoryBytes: null,
  storedBytes: 0,
  ...over,
});

const charts = (over: Partial<PipelineCharts> = {}): PipelineCharts => ({
  unit: 'builds',
  from: '2026-12-01',
  to: '2026-12-03',
  oldestBuild: '2026-11-01T00:00:00Z',
  daysPerRow: 1,
  rows: [
    row('2026-12-01'),
    row('2026-12-02', {
      succeeded: 3,
      failed: 1,
      waitMedianSeconds: 12,
      waitLongestSeconds: 200,
      durationMedianSeconds: 60,
      durationLongestSeconds: 7200,
      cpuSeconds: 50,
      peakMemoryBytes: 2 * 1024 * 1024,
      storedBytes: 1024,
    }),
    row('2026-12-03'),
  ],
  ...over,
});

beforeEach(async () => {
  await i18n.changeLanguage('en');
  asked.admin = [];
  asked.project = [];
  state.charts = charts();
  state.failed = false;
});
afterEach(cleanup);

describe('BuildCharts', () => {
  it('says the figures in words beside the drawings, for a reader who cannot see them', () => {
    render(<BuildCharts charts={charts()} />);
    expect(screen.getByText('4 builds, 3 succeeded (75 %)')).toBeInTheDocument();
    for (const key of ['results', 'waiting', 'duration', 'cpu', 'memory', 'stored']) {
      expect(screen.getByTestId(`build-chart-${key}`)).toHaveAttribute('role', 'img');
    }
    const table = screen.getByTestId('build-charts-table');
    expect(table.parentElement).toHaveClass('visually-hidden');
    const rows = within(table).getAllByRole('row');
    expect(rows).toHaveLength(2);
    expect(within(rows[1]!).getAllByRole('cell').map((c) => c.textContent)).toEqual([
      '3', '1', '0', '12 s', '3.3 min', '1 min', '2 h', '50 s', '2 MB', '1 KB',
    ]);
  });

  it('shows the table in place of the drawings when asked', () => {
    render(<BuildCharts charts={charts()} />);
    fireEvent.click(screen.getByRole('switch', { name: 'Show as a table' }));
    expect(screen.queryByTestId('build-chart-results')).toBeNull();
    expect(screen.getByTestId('build-charts-table').parentElement).not.toHaveClass('visually-hidden');
  });

  it('says so when nothing ended, and when the builds of the first days are no longer kept', () => {
    const { rerender } = render(<BuildCharts charts={charts({ rows: [row('2026-12-01')] })} />);
    expect(screen.getByText('No build ended in this period.')).toBeInTheDocument();
    expect(screen.queryByTestId('build-charts')).toBeNull();

    rerender(<BuildCharts charts={charts()} />);
    expect(screen.queryByText(/The oldest build still kept/)).toBeNull();
    rerender(<BuildCharts charts={charts({ oldestBuild: '2026-12-02T09:00:00Z' })} />);
    expect(screen.getByText(/The oldest build still kept/)).toBeInTheDocument();
  });

  it('says that nothing was measured where a figure is missing throughout', () => {
    render(<BuildCharts charts={charts({ rows: [row('2026-12-02', { succeeded: 1, durationMedianSeconds: 5, durationLongestSeconds: 5 })] })} />);
    expect(screen.getAllByText('Nothing measured')).toHaveLength(4);
  });
});

describe('chartOption', () => {
  const token = theme.getDesignToken();
  const drawing = { token, label: (r: ChartRow) => r.day, format: (v: number) => String(v) };

  it('draws one bar a row on one axis from nought, with the longest as a dot over the usual', () => {
    const option = chartOption(
      charts().rows,
      [
        { name: 'median', color: '#111111', pick: (r) => r.waitMedianSeconds },
        { name: 'longest', color: '#222222', pick: (r) => r.waitLongestSeconds, dot: true },
      ],
      drawing,
    )!;
    expect(option.yAxis).toMatchObject({ min: 0 });
    expect(option.xAxis).toMatchObject({ data: ['2026-12-01', '2026-12-02', '2026-12-03'] });
    expect(option.series).toMatchObject([
      { type: 'bar', data: [null, 12, null] },
      { type: 'scatter', data: [null, 200, null] },
    ]);
    expect(option.legend).toBeDefined();
  });

  it('is nothing at all when there is no figure to draw', () => {
    expect(chartOption(charts().rows, [{ name: 'none', color: '#111111', pick: () => null }], drawing)).toBeNull();
    expect(chartOption([], [{ name: 'none', color: '#111111', pick: () => 1 }], drawing)).toBeNull();
  });

  it('puts the lines of an axis on whole seconds, minutes, hours and megabytes, five of them at most', () => {
    expect([0.4, 5, 50, 550, 1600, 7200, 86400, 1_000_000].map(spanStep)).toEqual([1, 1, 10, 120, 600, 1800, 5 * 3600, 3 * 86400]);
    expect([3, 900 * 2 ** 20, 5 * 2 ** 30].map(sizeStep)).toEqual([1, 256 * 2 ** 20, 2 ** 30]);
    const option = chartOption(
      charts().rows,
      [{ name: 'longest', color: '#222222', pick: (r) => r.waitLongestSeconds }],
      { ...drawing, step: spanStep },
    )!;
    expect(option.yAxis).toMatchObject({ min: 0, interval: 60, max: 240 });
  });

  it('writes a time in the unit a person would use', () => {
    expect([0.25, 9.96, 45, 60, 80, 1500, 3600, 5400, 86400].map((s) => formatSpan(s, 'en'))).toEqual([
      '0.3 s', '10 s', '45 s', '1 min', '1.3 min', '25 min', '1 h', '1.5 h', '24 h',
    ]);
    expect(formatSpan(9000, 'ro')).toBe('2,5 h');
  });
});

describe('the charts of the installation and of a repository', () => {
  it('asks for the period chosen, and for one machine by the name the server keeps', () => {
    render(<InstallationCharts />);
    expect(asked.admin.at(-1)).toEqual([30, null]);
    fireEvent.click(screen.getByText('A year'));
    expect(asked.admin.at(-1)).toEqual([364, null]);

    const machines = screen.getByTestId('build-charts-machines');
    expect(within(machines).getByText("This server's compiler")).toBeInTheDocument();
    expect(within(machines).getByText('invented-box')).toBeInTheDocument();

    fireEvent.mouseDown(screen.getByRole('combobox', { name: 'Where it ran' }));
    fireEvent.click(screen.getByTitle("This server's compiler"));
    expect(asked.admin.at(-1)).toEqual([364, 'therion-local']);
    expect(screen.getByText('4 steps, 3 succeeded (75 %)')).toBeInTheDocument();
  });

  it('says that the figures could not be read', () => {
    state.failed = true;
    render(<InstallationCharts />);
    expect(screen.getByText('The figures could not be read.')).toBeInTheDocument();
    expect(screen.queryByTestId('build-charts')).toBeNull();
  });

  it('draws one repository, and names no machine', () => {
    render(<RepositoryCharts projectId="p-1" />);
    expect(asked.project.at(-1)).toEqual(['p-1', 30]);
    expect(screen.getByTestId('build-charts')).toBeInTheDocument();
    expect(screen.queryByTestId('build-charts-machine')).toBeNull();
  });
});
