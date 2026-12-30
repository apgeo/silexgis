// SPDX-License-Identifier: AGPL-3.0-or-later
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { act, cleanup, fireEvent, render, renderHook, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { SurveyModelComparison, SurveyModelInfo, SurveyModelSurveyLine } from '../../api/hooks.ts';
import en from '../../i18n/locales/en.json';
import ro from '../../i18n/locales/ro.json';
import { SURVEY_UPLOAD_REQUEST_ERROR_KEYS } from './surveyUploadProblems.ts';

let comparisons: SurveyModelComparison[] | undefined;
let stations: { name: string; distanceM: number }[] | undefined;
let compare: { isPending: boolean; error: unknown; variables?: { scanId: string; lineId: string }; mutate: ReturnType<typeof vi.fn> };
const listAsked = vi.fn((_enabled: boolean) => ({ data: comparisons }));
vi.mock('../../api/hooks.ts', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../api/hooks.ts')>()),
  useSurveyModelComparisons: (_scan: unknown, _lines: unknown, enabled: boolean) => listAsked(enabled),
  useSurveyModelComparisonStations: (comparison?: SurveyModelComparison) => ({
    data: comparison?.figures ? stations : undefined,
  }),
  useCompareScanWithSurvey: () => compare,
}));

const { comparisonPollInterval } = await import('../../api/hooks.ts');
const { COMPARISON_STEPS, NOT_SCANNED_COLOR, comparisonColor, legColors, useScanComparison } = await import(
  '../scene3d/scanComparison.ts'
);
const { default: ScanComparisonPanel, ScanCompareButton } = await import('./ScanComparisonPanel.tsx');
const { SCAN_COMPARISON_PROBLEM_KEYS } = await import('./scanComparisonProblems.ts');

type ScanSurvey = Parameters<typeof useScanComparison>[0];

const figures: NonNullable<SurveyModelComparison['figures']> = {
  cellM: 0.1,
  reachM: 5,
  stations: 9,
  covered: 5,
  halfM: 0.07,
  nineOfTenM: 0.24,
  worstM: 2.1,
  worstStation: 'far',
  legs: 6,
  legsThrough: 1,
  through: [{ from: 'far', to: 'near' }],
  fitted: [],
  heightShiftM: null,
};
function row(over: Partial<SurveyModelComparison> = {}): SurveyModelComparison {
  return {
    id: 'cmp',
    scanModelId: 'scan',
    lineModelId: 'line',
    lineName: 'the survey',
    status: 'done',
    errorCode: null,
    figures,
    age: 'current',
    requestedAt: '2026-01-01T10:00:00Z',
    finishedAt: '2026-01-01T10:01:00Z',
    ...over,
  };
}
const line: SurveyModelSurveyLine = {
  scanModelId: 'scan',
  lineModelId: 'line',
  lineName: 'the survey',
  fittedOnThisSurvey: false,
  fittedPairs: null,
  stations: ['far', 'near', 'close', 'mid', 'out'].map((name, i) => ({ name, x: i, y: 0, z: 0, entrance: false })),
  legs: [
    { from: 0, to: 1, surface: false, duplicate: false },
    { from: 1, to: 2, surface: false, duplicate: false },
    { from: 3, to: 4, surface: false, duplicate: false },
    { from: 1, to: 4, surface: true, duplicate: false },
  ],
  truncated: false,
};

let survey: ScanSurvey;
beforeEach(() => {
  comparisons = [row({ id: 'other', lineModelId: 'another' }), row()];
  stations = [
    { name: 'far', distanceM: 2.1 },
    { name: 'mid', distanceM: 0.3 },
    { name: 'near', distanceM: 0.12 },
    { name: 'close', distanceM: 0.04 },
    { name: 'beside', distanceM: 0.03 },
  ];
  compare = { isPending: false, error: null, mutate: vi.fn() };
  listAsked.mockClear();
  const model = (id: string) => ({ id }) as SurveyModelInfo;
  survey = {
    choice: { scan: model('scan'), lines: [model('line')], line: model('line'), obstacle: undefined },
    read: { data: line, isError: false },
    picked: undefined,
    canPlace: true,
  } as unknown as ScanSurvey;
});
afterEach(cleanup);

const visited = vi.fn();
function Viewer() {
  const comparison = useScanComparison(survey);
  return (
    <>
      <ScanCompareButton comparison={comparison} />
      <ScanComparisonPanel comparison={comparison} onVisit={visited} />
    </>
  );
}
const drawn = () => renderHook(() => useScanComparison(survey)).result.current;

describe('the colours of a compared survey', () => {
  it('go by the distance, brighter the further', () => {
    expect([0, 0.09, 0.1, 0.24, 0.25, 0.49, 0.5, 0.99, 1, 40].map(comparisonColor)).toEqual(
      [0, 0, 1, 1, 2, 2, 3, 3, 4, 4].map((step) => COMPARISON_STEPS[step].color),
    );
  });

  it('are those of the worse station of a leg, grey where the scan has no rock, and none above ground', () => {
    const { legs } = drawn().drawn!;
    expect(legs.map((leg) => leg.color)).toEqual([
      COMPARISON_STEPS[4].color,
      COMPARISON_STEPS[1].color,
      NOT_SCANNED_COLOR,
      undefined,
    ]);
  });

  it('are not grey where the answer holds only the furthest stations of a large survey', () => {
    const colors = legColors(row({ figures: { ...figures, covered: 400 } }), stations!);
    expect(colors('mid', 'out')).toBeUndefined();
    expect(colors('far', 'near')).toBe(COMPARISON_STEPS[4].color);
  });

  it('are left out once the scan or the survey has changed: they are not of this picture', () => {
    comparisons = [row({ age: 'scanMoved' })];
    expect(drawn().drawn!.legs.map((leg) => leg.color)).toEqual([undefined, undefined, undefined, undefined]);
  });

  it('are left out while there is no comparison, and the survey is drawn all the same', () => {
    comparisons = undefined;
    expect(drawn().drawn!.legs).toHaveLength(4);
    expect(drawn().labels).toEqual([]);
  });
});

describe('what is written in the scene', () => {
  it('is the ten worst names and the station that was clicked, those the scan was placed on left out', () => {
    stations = Array.from({ length: 30 }, (_, i) => ({ name: `s${i}`, distanceM: 3 - i / 10 }));
    comparisons = [row({ figures: { ...figures, fitted: [{ name: 's0', distanceM: 3, residualM: 0.02 }] } })];
    survey = { ...survey, picked: 's25' };
    const { labels, worst } = drawn();
    expect(labels).toEqual([...Array.from({ length: 10 }, (_, i) => `s${i + 1}`), 's25']);
    expect(worst).toHaveLength(20);
  });
});

describe('the comparison in the viewer', () => {
  it('is offered by a button until there is one, and asks for the survey that is drawn', () => {
    comparisons = [row({ id: 'other', lineModelId: 'another' })];
    render(<Viewer />);
    expect(screen.queryByTestId('scan-comparison')).toBeNull();
    fireEvent.click(screen.getByTestId('scan-compare'));
    expect(compare.mutate).toHaveBeenCalledWith({ scanId: 'scan', lineId: 'line' });
  });

  it('is not offered before it is known whether there is one, nor to somebody who may not write the cave', () => {
    comparisons = undefined;
    render(<Viewer />);
    expect(screen.queryByTestId('scan-compare')).toBeNull();
    cleanup();
    comparisons = [];
    survey = { ...survey, canPlace: false };
    render(<Viewer />);
    expect(screen.queryByTestId('scan-compare')).toBeNull();
  });

  it('is not asked about where the survey cannot be drawn in the scan', () => {
    survey = { ...survey, choice: { ...survey.choice!, obstacle: 'notPlaced' }, read: { isError: false } as ScanSurvey['read'] };
    render(<Viewer />);
    expect(listAsked).toHaveBeenLastCalledWith(false);
    expect(screen.queryByTestId('scan-comparison')).toBeNull();
    expect(screen.queryByTestId('scan-compare')).toBeNull();
  });

  it('says the figures with what they are of, and what they cannot show', () => {
    render(<Viewer />);
    const words = screen.getByTestId('scan-comparison-figures');
    // How many stations it is about comes before any distance.
    expect(words).toHaveTextContent(
      /^Stations with scanned rock within 5 m: 5 of 9\. The others are in no other figure: nothing is known of them\.Of those, half are within 0\.07 m of scanned rock and nine of ten within 0\.24 m; the worst is 2\.10 m, at far\./,
    );
    expect(words).toHaveTextContent('Legs that pass through scanned rock: 1 of 6 that have some beside them.');
    expect(words).toHaveTextContent('at a shallow angle may go unnoticed');
    expect(words).toHaveTextContent('the true gap can be larger');
    expect(words).toHaveTextContent('a detail of 10 cm');
    expect(screen.getByTestId('scan-comparison-legend')).toHaveTextContent('over 1 m');
    expect(screen.getByTestId('scan-comparison-legend')).toHaveTextContent('no scanned rock near');
    expect(screen.queryByTestId('scan-comparison-height')).toBeNull();
    expect(screen.queryByTestId('scan-comparison-fitted')).toBeNull();
    // Nothing has changed, so there is nothing to make again.
    expect(screen.queryByTestId('scan-compare-again')).toBeNull();
  });

  it('speaks of the stations with no rock near only when there are some', () => {
    comparisons = [row({ figures: { ...figures, stations: 5 } })];
    render(<Viewer />);
    const words = screen.getByTestId('scan-comparison-figures');
    expect(words).toHaveTextContent('Stations with scanned rock within 5 m: 5 of 5.');
    expect(words).not.toHaveTextContent('The others');
  });

  it('gives no share of a handful of stations, and says that they are too few', () => {
    const one = { ...figures, stations: 200, covered: 1, halfM: null, nineOfTenM: null, worstM: 0.04, worstStation: 'near' };
    comparisons = [row({ figures: one })];
    render(<Viewer />);
    const words = screen.getByTestId('scan-comparison-figures');
    expect(words).toHaveTextContent('within 5 m: 1 of 200.');
    expect(words).toHaveTextContent('too few to say how the survey as a whole fits; the worst is 0.04 m, at near.');
    expect(words).not.toHaveTextContent('nine of ten');
  });

  it('says so when only stations the scan was placed on were found', () => {
    const none = { ...figures, covered: 0, halfM: null, nineOfTenM: null, worstM: null, worstStation: null };
    const fitted = [{ name: 'near', distanceM: 0.12, residualM: 0.03 }];
    for (const stations of [0, 6]) {
      comparisons = [row({ figures: { ...none, stations, fitted } })];
      render(<Viewer />);
      expect(screen.getByTestId('scan-comparison-figures')).toHaveTextContent('this does not say how well the two agree');
      cleanup();
    }
    comparisons = [row({ figures: { ...none, fitted: [{ ...fitted[0], distanceM: null }] } })];
    render(<Viewer />);
    expect(screen.getByTestId('scan-comparison-figures')).not.toHaveTextContent('Only stations');
  });

  it('says nothing of legs none of which has scanned rock beside it, and why they were not looked at', () => {
    comparisons = [row({ figures: { ...figures, legs: 0, legsThrough: 0, through: [] } })];
    render(<Viewer />);
    expect(screen.getByTestId('scan-comparison-figures')).not.toHaveTextContent('Legs that pass');
    cleanup();
    comparisons = [row({ figures: { ...figures, cellM: 0.4, legs: 0, legsThrough: null, through: [] } })];
    render(<Viewer />);
    expect(screen.getByTestId('scan-comparison-figures')).toHaveTextContent('was not looked at');
    expect(screen.getByTestId('scan-comparison-figures')).toHaveTextContent('a detail of 40 cm, too coarse to tell');
  });

  it('says that a scan stands where its own file puts it, while the figures are of that place', () => {
    const scan = { id: 'scan', placementSource: 'fileCrs' } as SurveyModelInfo;
    render(<Viewer />);
    expect(screen.queryByTestId('scan-comparison-placed-by-file')).toBeNull();
    cleanup();
    survey = { ...survey, choice: { ...survey.choice!, scan } };
    render(<Viewer />);
    expect(screen.getByTestId('scan-comparison-placed-by-file')).toHaveTextContent('the coordinates in its own file');
    cleanup();
    comparisons = [row({ age: 'scanMoved' })];
    render(<Viewer />);
    expect(screen.queryByTestId('scan-comparison-placed-by-file')).toBeNull();
  });

  it('leads to the stations and to the legs that go through rock', () => {
    render(<Viewer />);
    fireEvent.click(within(screen.getByTestId('scan-comparison-worst')).getByRole('button', { name: 'mid' }));
    expect(visited).toHaveBeenLastCalledWith('mid');
    fireEvent.click(within(screen.getByTestId('scan-comparison-through')).getByRole('button', { name: 'far – near' }));
    expect(visited).toHaveBeenLastCalledWith('far');
  });

  it('keeps the stations the scan was placed on apart, and says why they are near', () => {
    comparisons = [
      row({
        figures: {
          ...figures,
          covered: 3,
          fitted: [
            { name: 'near', distanceM: 0.12, residualM: 0.03 },
            { name: 'lost', distanceM: null, residualM: 0.5 },
          ],
        },
      }),
    ];
    render(<Viewer />);
    const fitted = screen.getByTestId('scan-comparison-fitted');
    expect(fitted).toHaveTextContent('near by construction');
    expect(within(fitted).getByRole('row', { name: 'near 0.12 m 0.03 m' })).toBeInTheDocument();
    expect(within(fitted).getByRole('row', { name: 'lost no scanned rock near 0.50 m' })).toBeInTheDocument();
    expect(within(screen.getByTestId('scan-comparison-worst')).queryByText('near')).toBeNull();
  });

  it('says nothing of the nearest rock when no station has any, and hints at two kinds of height', () => {
    comparisons = [
      row({
        figures: { ...figures, covered: 0, halfM: null, nineOfTenM: null, worstM: null, worstStation: null, heightShiftM: 41, through: [], legsThrough: 0 },
      }),
    ];
    stations = [];
    render(<Viewer />);
    expect(screen.getByTestId('scan-comparison-height')).toHaveTextContent('Most stations lie about 41 m lower than the scan');
    expect(screen.getByTestId('scan-comparison-figures')).not.toHaveTextContent('half are within');
    cleanup();
    comparisons = [row({ figures: { ...figures, heightShiftM: -41 } })];
    render(<Viewer />);
    expect(screen.getByTestId('scan-comparison-height')).toHaveTextContent('about 41 m higher than the scan');
  });

  it.each([
    ['scanReplaced', 'Made with an earlier version of the scan.'],
    ['scanMoved', 'Made before the scan was moved.'],
    ['lineChanged', 'Made with an earlier version of the survey.'],
  ] as const)('says that it is out of date (%s), keeps the figures and offers to make it again', (age, sentence) => {
    comparisons = [row({ age })];
    render(<Viewer />);
    expect(screen.getByTestId('scan-comparison-age')).toHaveTextContent(sentence);
    expect(screen.getByTestId('scan-comparison-figures')).toBeInTheDocument();
    expect(screen.queryByTestId('scan-comparison-legend')).toBeNull();
    fireEvent.click(screen.getByTestId('scan-compare-again'));
    expect(compare.mutate).toHaveBeenCalledWith({ scanId: 'scan', lineId: 'line' });
  });

  it('offers a reader the figures and not the making again', () => {
    comparisons = [row({ age: 'scanMoved' })];
    survey = { ...survey, canPlace: false };
    render(<Viewer />);
    expect(screen.getByTestId('scan-comparison-figures')).toBeInTheDocument();
    expect(screen.queryByTestId('scan-compare-again')).toBeNull();
  });

  it('waits, and says why there are no figures when it ends without', () => {
    comparisons = [row({ status: 'pending', figures: null })];
    render(<Viewer />);
    expect(screen.getByTestId('scan-comparison-waiting')).toHaveTextContent('can take some minutes');
    expect(screen.queryByTestId('scan-compare-again')).toBeNull();
    cleanup();
    comparisons = [row({ status: 'refused', errorCode: 'scan_comparison.far_apart', figures: null })];
    render(<Viewer />);
    expect(screen.getByTestId('scan-comparison-problem')).toHaveTextContent('They do not lie in the same place.');
    expect(screen.getByTestId('scan-comparison-problem')).not.toHaveTextContent('from before');
    expect(screen.getByTestId('scan-compare-again')).toBeInTheDocument();
    cleanup();
    comparisons = [row({ status: 'failed', errorCode: 'scan_comparison.failed' })];
    render(<Viewer />);
    expect(screen.getByTestId('scan-comparison-problem')).toHaveTextContent('These are the figures from before.');
    expect(screen.getByTestId('scan-comparison-figures')).toBeInTheDocument();
  });

  it('says why the asking was refused, and no longer once another survey is drawn', () => {
    comparisons = [];
    compare.error = new ApiError(409, 'scan_comparison.worker_unavailable');
    compare.variables = { scanId: 'scan', lineId: 'line' };
    const { rerender } = render(<Viewer />);
    expect(screen.getByRole('alert')).toHaveTextContent('no processing worker that can do it is running');
    compare.error = new ApiError(409, 'survey_upload.run_in_progress');
    rerender(<Viewer />);
    expect(screen.getByRole('alert')).toHaveTextContent('already waiting or running');
    act(() => {
      compare.variables = { scanId: 'scan', lineId: 'another' };
    });
    rerender(<Viewer />);
    expect(screen.queryByRole('alert')).toBeNull();
  });
});

describe('asking again', () => {
  it('goes on while one is waited for and stops when none is', () => {
    expect(comparisonPollInterval([row(), row({ status: 'running' })])).toBeGreaterThan(0);
    expect(comparisonPollInterval([row({ status: 'pending' })])).toBeGreaterThan(0);
    expect(comparisonPollInterval([row(), row({ status: 'refused' }), row({ status: 'failed' })])).toBe(false);
    expect(comparisonPollInterval(undefined)).toBe(false);
  });
});

describe('the wording for a comparison that was not made', () => {
  it('has a sentence in both languages for every code the server ends one with or refuses it by', () => {
    const server = path.resolve(process.cwd(), '../server/src');
    const codes = [
      'SilexGis.Domain/Scans/ScanComparison.cs',
      'SilexGis.Infrastructure/Jobs/ScanComparisonHandler.cs',
      'SilexGis.Api/Common/ScanComparisonRequests.cs',
      'SilexGis.Api/Features/Caves/SurveyModelComparisonEndpoints.cs',
    ].flatMap((file) =>
      [...readFileSync(path.join(server, file), 'utf8').matchAll(/"((?:scan_comparison|survey_upload)\.[a-z_]+)"/g)].map(
        (match) => match[1],
      ),
    );
    expect(new Set(codes).size).toBeGreaterThan(9);
    const keys = { ...SURVEY_UPLOAD_REQUEST_ERROR_KEYS, ...SCAN_COMPARISON_PROBLEM_KEYS };
    expect(codes.filter((code) => !(code in keys))).toEqual([]);
    const lookup = (tree: unknown, key: string) =>
      key.split('.').reduce<unknown>((node, part) => (node as Record<string, unknown> | undefined)?.[part], tree);
    for (const key of Object.values(SCAN_COMPARISON_PROBLEM_KEYS)) {
      expect(typeof lookup(en, key), `en ${key}`).toBe('string');
      expect(typeof lookup(ro, key), `ro ${key}`).toBe('string');
    }
  });
});
