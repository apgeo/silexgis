// SPDX-License-Identifier: AGPL-3.0-or-later
import { act, cleanup, fireEvent, render, renderHook, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { SurveyModelInfo, SurveyModelSurveyLine } from '../../api/hooks.ts';

let models: SurveyModelInfo[] | undefined;
let mayWrite = true;
let read: { data?: SurveyModelSurveyLine; isError: boolean; error?: unknown };
const lineAsked = vi.fn((_scan: string | undefined, _line: string | undefined, _enabled: boolean) => read);
vi.mock('../../api/hooks.ts', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../api/hooks.ts')>()),
  useSurveyModels: () => ({ data: models }),
  useCaveSummary: () => ({ data: { permissions: { canWrite: mayWrite, canViewExactLocation: true } } }),
  useSurveyModelSurveyLine: (scan?: { id: string }, line?: { id: string }, enabled?: boolean) =>
    lineAsked(scan?.id, line?.id, enabled === true),
}));

// Placing a scan is tested on its own; here only whether it is offered.
vi.mock('../../pages/caves/ScanPlacementControl.tsx', () => ({
  default: ({ model }: { model: { id: string } }) => <div data-testid="placing" data-model={model.id} />,
}));

const { scanSurveyChoice, useScanSurvey } = await import('../scene3d/scanSurvey.ts');
const { default: ScanSurveyControls } = await import('./ScanSurveyControls.tsx');

function model(id: string, over: Partial<SurveyModelInfo> = {}): SurveyModelInfo {
  return {
    id,
    name: `survey ${id}`,
    format: 'lox',
    status: 'ready',
    isCurrent: false,
    altitudesRelative: false,
    anchorLongitude: null,
    anchorLatitude: null,
    placementControlPoints: null,
    ...over,
  } as SurveyModelInfo;
}
const placed = { format: 'laz', anchorLongitude: 25.4, anchorLatitude: 45.5 } as const;
const answer: SurveyModelSurveyLine = {
  scanModelId: 'scan',
  lineModelId: 'new',
  lineName: 'survey new',
  fittedOnThisSurvey: false,
  fittedPairs: null,
  stations: [
    { name: 'a', x: 0, y: 0, z: 0, entrance: true },
    { name: 'b', x: 1, y: 2, z: 3, entrance: false },
  ],
  legs: [{ from: 0, to: 1, surface: false, duplicate: false }],
  truncated: false,
};

beforeEach(() => {
  mayWrite = true;
  read = { data: answer, isError: false };
  lineAsked.mockClear();
  models = [model('old'), model('new', { isCurrent: true }), model('scan', placed)];
});
afterEach(cleanup);

describe('which survey can be drawn in a scan', () => {
  it('is the current one, and another when it is chosen', () => {
    expect(scanSurveyChoice(models, 'scan', undefined)).toMatchObject({ line: { id: 'new' }, obstacle: undefined });
    expect(scanSurveyChoice(models, 'scan', undefined)!.lines.map((line) => line.id)).toEqual(['new', 'old']);
    expect(scanSurveyChoice(models, 'scan', 'old')!.line!.id).toBe('old');
    // One that was removed meanwhile is no choice any more.
    expect(scanSurveyChoice(models, 'scan', 'gone')!.line!.id).toBe('new');
  });

  it('is none while a survey is being read, and a wall mesh is not one', () => {
    models = [model('scan', placed), model('mesh', { format: 'stl' }), model('read', { status: 'processing' })];
    expect(scanSurveyChoice(models, 'scan', undefined)).toMatchObject({ line: undefined, obstacle: 'noLinePlot' });
  });

  it('is not said to somebody the list is withheld from', () => {
    expect(scanSurveyChoice([], 'scan', undefined)).toBeUndefined();
    expect(scanSurveyChoice(undefined, 'scan', undefined)).toBeUndefined();
  });

  it('needs heights that mean the same in both, which a scan placed on this very survey has', () => {
    const relative = model('new', { isCurrent: true, altitudesRelative: true });
    const fittedOn = (linePlotId: string) =>
      model('scan', { ...placed, placementControlPoints: { linePlotId } as SurveyModelInfo['placementControlPoints'] });
    expect(scanSurveyChoice([relative, model('scan', placed)], 'scan', undefined)!.obstacle).toBe('heightsRelative');
    expect(scanSurveyChoice([relative, fittedOn('old')], 'scan', undefined)!.obstacle).toBe('heightsRelative');
    expect(scanSurveyChoice([relative, fittedOn('new')], 'scan', undefined)!.obstacle).toBeUndefined();
  });

  it('is none but its own in a scan placed on a survey that counts its heights from a zero of its own', () => {
    const scan = model('scan', {
      ...placed,
      placementControlPoints: { linePlotId: 'new', linePlotHeightsRelative: true } as SurveyModelInfo['placementControlPoints'],
    });
    // Whatever the survey says of its heights now: the scan was given them then.
    const list = [model('old'), model('new', { isCurrent: true }), scan];
    expect(scanSurveyChoice(list, 'scan', 'old')!.obstacle).toBe('heightsRelative');
    expect(scanSurveyChoice(list, 'scan', 'new')!.obstacle).toBeUndefined();
  });
});

function Bar() {
  const survey = useScanSurvey('c1', 'scan');
  return (
    <>
      <ScanSurveyControls survey={survey} caveId="c1" />
      <button onClick={() => survey.pick('b')}>click on b</button>
    </>
  );
}

describe('the survey in the scan viewer’s bar', () => {
  it('is drawn from the start, and names the station that was clicked', () => {
    render(<Bar />);
    expect(lineAsked).toHaveBeenLastCalledWith('scan', 'new', true);
    expect(screen.getByTestId('scan-survey-show')).toBeChecked();
    expect(screen.queryByTestId('scan-survey-station')).toBeNull();
    fireEvent.click(screen.getByText('click on b'));
    expect(screen.getByTestId('scan-survey-station')).toHaveTextContent('Station b');
  });

  it('forgets the station when another survey is chosen, and shows the survey to go to one', () => {
    const { result } = renderHook(() => useScanSurvey('c1', 'scan'));
    act(() => result.current.setShown(false));
    act(() => result.current.visit('b'));
    expect(result.current).toMatchObject({ shown: true, picked: 'b', goTo: { station: 'b' } });
    act(() => result.current.choose('old'));
    expect(result.current.picked).toBeUndefined();
    expect(result.current.goTo).toBeUndefined();
    expect(lineAsked).toHaveBeenLastCalledWith('scan', 'old', true);
  });

  it('says why there is none, and asks the server for nothing it would refuse', () => {
    models = [model('new', { isCurrent: true }), model('scan', { format: 'laz' })];
    render(<Bar />);
    expect(screen.getByTestId('scan-survey-obstacle')).toHaveTextContent(
      'Place the scan first, then its survey can be drawn in it.',
    );
    expect(screen.queryByTestId('scan-survey-show')).toBeNull();
    expect(screen.getByTestId('placing')).toHaveAttribute('data-model', 'scan');
    expect(lineAsked).toHaveBeenLastCalledWith('scan', 'new', false);
  });

  it('offers the placing only to somebody who may write the cave', () => {
    mayWrite = false;
    models = [model('new', { isCurrent: true }), model('scan', { format: 'laz' })];
    render(<Bar />);
    expect(screen.getByTestId('scan-survey-obstacle')).toBeInTheDocument();
    expect(screen.queryByTestId('placing')).toBeNull();
  });

  it('says when the survey is not whole, and when it could not be read', () => {
    read = { data: { ...answer, truncated: true }, isError: false };
    render(<Bar />);
    expect(screen.getByTestId('scan-survey-truncated')).toBeInTheDocument();
    cleanup();
    read = { isError: true };
    render(<Bar />);
    expect(screen.getByTestId('scan-survey-failed')).toBeInTheDocument();
  });

  it('says what the server alone knows: that the scan was placed on the survey as it was before', () => {
    read = { isError: true, error: new ApiError(409, 'survey_model.line_heights_relative') };
    render(<Bar />);
    expect(screen.getByTestId('scan-survey-obstacle')).toHaveTextContent('counted from a zero of their own');
    expect(screen.queryByTestId('scan-survey-failed')).toBeNull();
    expect(screen.queryByTestId('scan-survey-show')).toBeNull();
  });

  it('is empty where nothing may be said of a survey', () => {
    models = [];
    render(<Bar />);
    expect(screen.queryByTestId('scan-survey')).toBeNull();
  });
});
