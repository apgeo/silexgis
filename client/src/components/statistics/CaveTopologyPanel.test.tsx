// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { CaveTopology } from '../../api/hooks.ts';

const { topologySpy, modelsSpy } = vi.hoisted(() => ({
  topologySpy: vi.fn(),
  modelsSpy: vi.fn(),
}));

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return {
    surveyModelReadableByViewer: actual.surveyModelReadableByViewer,
    useCaveTopology: (...args: unknown[]) => topologySpy(...args),
    useSurveyModels: (...args: unknown[]) => modelsSpy(...args),
  };
});

const { default: CaveTopologyPanel } = await import('./CaveTopologyPanel.tsx');

/** A branching cave: no loops, most stations strung along passages, plenty of dead ends. */
const branchwork: CaveTopology = {
  caveId: 'cave-1',
  surveyModelId: 'model-1',
  droppedShotCount: 0,
  mergedStationCount: 0,
  nodeCount: 41,
  edgeCount: 40,
  componentCount: 1,
  reducedNodeCount: 12,
  reducedEdgeCount: 11,
  reducedComponentCount: 1,
  cyclomaticNumber: 0,
  extremityCount: 7,
  junctionCount: 5,
  alpha: 0,
  beta: 0.92,
  gamma: 0.37,
  meanDegree: 1.83,
  degreeStandardDeviation: 0.94,
  degreeCoefficientOfVariation: 0.51,
  correlationOfVertexDegree: -0.33,
  branchCount: 11,
  loopingBranchCount: 0,
  meanBranchLengthM: 15.87,
  branchLengthCoefficientOfVariation: 1.04,
  minBranchLengthM: 2.5,
  maxBranchLengthM: 61.4,
  lengthEntropy: 0.618,
  orientationEntropy: 0.926,
  orientationEntropy3D: 0.871,
  meanTortuosity: 1.2066,
  averageShortestPathLength: 3.0151,
  centralPointDominance: 0.4744,
  averageClusteringCoefficient: 0,
  computedAt: '2026-09-03T09:00:00Z',
  karstnetConfirmation: null,
};

const readModel = {
  id: 'model-1',
  name: 'Corrected re-export, March',
  status: 'ready',
  format: 'survex3d',
};

/**
 * What the read failed with, when a test makes it fail. A refusal unless the test says otherwise:
 * that is what the server answers a reader who may not read the subject, and the one failure the
 * card must answer with nothing at all.
 */
let readError: unknown;
const readRefetch = vi.fn();
beforeEach(() => {
  readError = new ApiError(404, 'cave.not_found');
  readRefetch.mockReset();
});

function show(
  data: CaveTopology | undefined,
  { isError = false, isLoading = false, models = [readModel] }: {
    isError?: boolean;
    isLoading?: boolean;
    models?: unknown[];
  } = {},
) {
  // The route's answer wraps the figures; a cave never measured is answered with `topology: null`.
  const answer = isError ? undefined : { caveId: 'cave-1', topology: data ?? null };
  topologySpy.mockReturnValue({ data: answer, isLoading, isError, error: isError ? readError : null, refetch: readRefetch });
  modelsSpy.mockReturnValue({ data: models });
  return render(
    <App>
      <CaveTopologyPanel caveId="cave-1" />
    </App>,
  );
}

/** The text of the cell a named figure sits in, so a value and its gloss are read together. */
function cell(label: string) {
  return screen.getByText(label).closest('tr')?.textContent ?? '';
}

afterEach(cleanup);

describe('CaveTopologyPanel', () => {
  it('shows the network figures with the counts and ratios they were measured as', () => {
    show(branchwork);

    expect(cell('Independent loops')).toContain('0');
    expect(cell('Junctions')).toContain('5');
    expect(cell('Dead ends')).toContain('7');
    expect(cell('Junctions and dead ends')).toContain('12');
    expect(cell('Connections per junction (beta)')).toContain('0.92');
    expect(cell('Wandering')).toContain('1.21');
    expect(cell('Average branch length')).toContain('15.9 m');
  });

  it('says when the figures were computed', () => {
    show(branchwork);
    expect(screen.getByTestId('cave-topology-computed').textContent).toMatch(/^Computed on .*2026/);
  });

  it('says in words what each figure means, because the terms are out of a literature the reader has not read', () => {
    // The whole point of the panel. A caver told "cyclomatic number: 0" learns nothing; a caver
    // told what it counts learns what kind of cave they are looking at. A regression that dropped
    // the glosses would leave a grid of plausible numbers and pass every assertion above.
    show(branchwork);

    expect(cell('Independent loops')).toContain('genuinely different ways round the network');
    expect(cell('Passages at an average junction or dead end')).toContain('Below two is a branching cave');
    expect(cell('Evenness of passage bearings')).toContain('joints in the rock');
  });

  it('reports a figure the network was too small to define as a dash rather than as nought', () => {
    // Null is not zero here: a network of two junctions has no connectivity ratio and a single
    // branch has no spread of lengths. Printing 0.00 would state something about the cave that
    // was never measured, and it would look exactly like a measurement.
    show({
      ...branchwork,
      alpha: null,
      gamma: null,
      branchLengthCoefficientOfVariation: null,
      meanTortuosity: null,
    });

    expect(cell('Loopiness (alpha)')).toContain('—');
    expect(cell('Connectedness (gamma)')).toContain('—');
    expect(cell('Spread of branch lengths')).toContain('—');
    expect(cell('Wandering')).toContain('—');
  });

  it('says the figures cover the whole file when the reading lost nothing', () => {
    show(branchwork);

    expect(screen.getByTestId('cave-topology-completeness').textContent).toContain(
      'The figures above cover the whole of it',
    );
  });

  it('says what the reading dropped and merged when it lost something', () => {
    // A network that silently lost legs still produces entirely reasonable-looking numbers, and
    // this sentence is the only thing on the page that says they were computed over less than the
    // file contained. Nothing lost and not known are different claims and are worded differently.
    show({ ...branchwork, droppedShotCount: 12, mergedStationCount: 3 });

    const note = screen.getByTestId('cave-topology-completeness').textContent ?? '';
    expect(note).toContain('12');
    expect(note).toContain('3');
    expect(note).toContain('computed over what remained');
  });

  it('admits when it is not recorded what the reading left out', () => {
    show({ ...branchwork, droppedShotCount: null, mergedStationCount: null });

    expect(screen.getByTestId('cave-topology-completeness').textContent).toContain(
      'not recorded what the reading of this survey may have left out',
    );
  });

  it("names which of the cave's uploaded surveys was measured", () => {
    show(branchwork);

    expect(screen.getByText(/Corrected re-export, March/)).toBeTruthy();
  });

  it('draws nothing at all when the figures are refused or were never measured', () => {
    // Two answers arrive here as nothing: a refusal (a cave the caller may not read) and an answer
    // with no figures (a network never measured). A panel of dashes would be a claim about the
    // cave rather than about what is known.
    const { container } = show(undefined, { isError: true });
    expect(container.textContent).toBe('');

    cleanup();
    const notMeasured = show(undefined);
    expect(notMeasured.container.textContent).toBe('');
  });

  it('asks about every cave, because a reader kept from its position is shown no uploads', () => {
    // The figures carry no position, so they are answered to anyone who may read the cave. Such a
    // reader's list of uploads is empty, so the list cannot decide whether to ask; and a cave with
    // nothing measured is answered with no figures rather than refused, so asking costs no error.
    show(undefined, { models: [] });
    expect(topologySpy).toHaveBeenLastCalledWith('cave-1');

    cleanup();
    show(branchwork, { models: [] });
    expect(cell('Independent loops')).toContain('0');
  });

  it('shows the spread over every direction in space beside the flat one', () => {
    show(branchwork);
    expect(cell('Evenness of passage directions in space')).toContain('0.87');
    expect(cell('Evenness of passage bearings')).toContain('0.93');

    cleanup();
    // Read before the figure existed: a dash, never a nought.
    show({ ...branchwork, orientationEntropy3D: null });
    expect(cell('Evenness of passage directions in space')).toContain('—');
  });

  it('says that karstnet confirmed the figures only where it did', () => {
    show({ ...branchwork, karstnetConfirmation: { karstnetVersion: '2.0.0', checkedAt: '2026-12-24T09:00:00Z' } });
    expect(screen.getByTestId('cave-topology-confirmed').textContent).toContain('also computed by karstnet 2.0.0');

    cleanup();
    // Not asked, or asked and different: the reader is told neither.
    show({ ...branchwork, karstnetConfirmation: null });
    expect(screen.queryByTestId('cave-topology-confirmed')).toBeNull();
    expect(screen.queryByText(/karstnet/)).toBeNull();
  });

  it('names no upload to a reader who is shown none', () => {
    show(branchwork, { models: [] });
    expect(screen.queryByText(/model-1/)).toBeNull();
  });

  it('separates a maze from a branchwork on the figures a reader can see', () => {
    // The claim the whole feature rests on: these numbers mean something. A maze and a branching
    // cave must not read alike on the page, and the three figures that separate them are the ones
    // a reader is being asked to interpret.
    show(branchwork);
    const branchingLoops = cell('Independent loops');
    const branchingDegree = cell('Passages at an average junction or dead end');
    const branchingAlpha = cell('Loopiness (alpha)');
    cleanup();

    show({
      ...branchwork,
      cyclomaticNumber: 34,
      meanDegree: 3.52,
      alpha: 0.68,
      extremityCount: 2,
      junctionCount: 30,
    });

    expect(cell('Independent loops')).not.toBe(branchingLoops);
    expect(cell('Passages at an average junction or dead end')).not.toBe(branchingDegree);
    expect(cell('Loopiness (alpha)')).not.toBe(branchingAlpha);
    expect(cell('Independent loops')).toContain('34');
    expect(cell('Passages at an average junction or dead end')).toContain('3.52');
  });
});

describe('CaveTopologyPanel when its read fails for a reason other than a refusal', () => {
  it('names the failed read with a way to ask again instead of vanishing from the page', () => {
    // A dropped connection or a server error says nothing about the subject, so the card does not
    // get to disappear: a page missing a card reads as complete.
    readError = new TypeError('Failed to fetch');
    show(undefined, { isError: true });

    const failed = screen.getByTestId('cave-topology-read-failed');
    expect(failed.textContent).toContain('These figures could not be read just now');
    fireEvent.click(within(failed).getByRole('button', { name: 'Retry' }));
    expect(readRefetch).toHaveBeenCalledTimes(1);
  });

  it('still draws nothing when the server refuses', () => {
    show(undefined, { isError: true });
    expect(screen.queryByTestId('cave-topology-read-failed')).toBeNull();
  });
});
