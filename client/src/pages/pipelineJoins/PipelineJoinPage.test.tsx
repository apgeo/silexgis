// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { App } from 'antd';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import {
  JOIN_ID,
  aCheck,
  aJoin,
  aReading,
  checked,
  joinServer,
  json,
  relativeRequest,
  type JoinServer,
} from '../../components/pipelines/joins/joinTestServer.ts';
import { withSimpleTie } from '../../components/pipelines/joins/joinRequest.ts';
import type { JoinRequest, PipelineJoin } from '../../api/hooks.ts';

vi.mock('../../auth/auth.tsx', async () => {
  const actual = await vi.importActual<typeof import('../../auth/auth.tsx')>('../../auth/auth.tsx');
  return { ...actual, userManager: { getUser: () => Promise.resolve(null) } };
});

const downloadFile = vi.fn();
vi.mock('../../api/download.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/download.ts')>('../../api/download.ts');
  return { ...actual, downloadFile: (url: string) => downloadFile(url) as Promise<void> };
});

// The page's own work is under test here; the models are tested with a viewer of their own.
vi.mock('../../caveview/webglAvailable.ts', () => ({ webglAvailable: () => false }));

vi.stubGlobal('Request', relativeRequest(globalThis.Request));

const { default: PipelineJoinPage } = await import('./PipelineJoinPage.tsx');
const { DownloadError } = await import('../../api/download.ts');

let server: JoinServer;

const TIE = { new: '0@branch', project: '12@north.system' };
const REQUEST = withSimpleTie(null, TIE);

function show(join: PipelineJoin) {
  server = joinServer(join);
  vi.stubGlobal('fetch', (input: Request) => server.fetch(input));
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <App>
        <MemoryRouter initialEntries={[`/pipelines/joins/${JOIN_ID}`]}>
          <Routes>
            <Route path="/pipelines/joins/:joinId" element={<PipelineJoinPage />} />
            <Route path="/caves/:id" element={<div>the cave</div>} />
          </Routes>
        </MemoryRouter>
      </App>
    </QueryClientProvider>,
  );
}

const field = (name: RegExp) => screen.findByRole('combobox', { name });
const NEW = /Station of the new survey/;
const PROJECT = /Same point in the project/;

/** Opens a station field, types, and takes the first row, all by keyboard. */
async function type(name: RegExp, text: string, row: string) {
  const input = await field(name);
  input.focus();
  fireEvent.change(input, { target: { value: text } });
  await screen.findByRole('option', { name: row });
  fireEvent.keyDown(input, { key: 'Enter', keyCode: 13 });
}

const saves = () => server.sent.filter((body) => typeof body === 'object' && body !== null && 'revision' in body) as { revision: number; request: JoinRequest }[];

beforeEach(async () => {
  await i18n.changeLanguage('en');
  sessionStorage.clear();
  downloadFile.mockReset().mockResolvedValue(undefined);
});
afterEach(cleanup);

describe('joining a survey to a project', () => {
  it('ties two stations typed into the fields, keeps them at the server and lets them be tried and taken', async () => {
    show(aJoin());
    expect(await screen.findByTestId('join-try')).toBeDisabled();
    expect(screen.getByTestId('join-download')).toBeDisabled();

    await type(NEW, '0@b', '0@branch');
    await waitFor(() => expect(screen.getByTestId('join-station-new-announced')).toHaveTextContent('0@branch'));
    expect(screen.getByTestId('join-choose-other')).toBeInTheDocument();
    // One station makes no tie, and the server would refuse to keep it.
    expect(saves()).toEqual([]);

    await type(PROJECT, '12', '12@north.system');
    await waitFor(() => expect(saves()).toHaveLength(1));
    expect(saves()[0]).toEqual({ revision: 0, request: REQUEST });

    await waitFor(() => expect(screen.getByTestId('join-try')).toBeEnabled());
    expect(screen.getByTestId('join-files')).toHaveTextContent('surveys/branch.th');
    expect(screen.getByTestId('join-read-from')).toHaveTextContent('north.system');
    expect(screen.getByTestId('join-download-state')).toHaveTextContent('Not tried');
    fireEvent.click(screen.getByTestId('join-download'));
    await waitFor(() => expect(downloadFile).toHaveBeenCalledWith(`/api/v1/pipeline-joins/${JOIN_ID}/download`));
  });

  it('keeps a half-chosen tie over a reload', async () => {
    const { unmount } = show(aJoin());
    await type(NEW, '0@b', '0@branch');
    await screen.findByTestId('join-choose-other');
    unmount();
    show(aJoin());
    expect(await screen.findByTestId('join-choose-other')).toBeInTheDocument();
    expect(screen.getByTestId('join-station-new')).toHaveTextContent('0@branch');
  });

  it('brings more stations when the last row is chosen by keyboard, and stays open', async () => {
    show(aJoin());
    const input = await field(NEW);
    input.focus();
    fireEvent.mouseDown(input);
    await screen.findByRole('option', { name: '0@branch' });
    fireEvent.keyDown(input, { key: 'ArrowUp', keyCode: 38 });
    fireEvent.keyDown(input, { key: 'Enter', keyCode: 13 });
    await waitFor(() => expect(server.asked.some((one) => one.includes('after=50'))).toBe(true));
    expect(saves()).toEqual([]);
    // The list closes itself a moment after a choice; this row is none.
    await new Promise((resolve) => setTimeout(resolve, 100));
    expect(input).toHaveAttribute('aria-expanded', 'true');
  });

  it('takes with a quick Enter only a station that has what was typed in its name', async () => {
    show(aJoin());
    const input = await field(NEW);
    input.focus();
    fireEvent.mouseDown(input);
    // The whole list stands open, its first row ready to be taken.
    await screen.findByRole('option', { name: '0@branch' });
    fireEvent.change(input, { target: { value: '1@b' } });
    fireEvent.keyDown(input, { key: 'Enter', keyCode: 13 });
    await waitFor(() => expect(screen.getByTestId('join-station-new-announced')).toHaveTextContent('1@branch'));
  });

  it('gives way to another window that was quicker, and says so', async () => {
    show(checked(REQUEST));
    await screen.findByTestId('join-try');
    const theirs = withSimpleTie(null, { ...TIE, project: '13@north.system' });
    server.join = checked(theirs, { revision: 5 });
    await type(NEW, '7@', '7@branch');
    expect(await screen.findByTestId('join-changed-elsewhere')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByTestId('join-station-project')).toHaveTextContent('13@north.system'));
    expect(screen.getByTestId('join-station-new')).toHaveTextContent('0@branch');
    expect(saves()).toHaveLength(1);
  });

  it('says why a change was not kept, does not send it again by itself, and lets nothing be tried meanwhile', async () => {
    show(checked(REQUEST));
    await screen.findByTestId('join-try');
    server.answer = (method) => (method === 'PUT' ? json({ code: 'pipeline_join.repository_changed' }, 409) : undefined);
    await type(NEW, '7@', '7@branch');
    expect(await screen.findByTestId('join-save-failed')).toHaveTextContent('address or branch');
    expect(screen.getByTestId('join-try')).toBeDisabled();
    expect(saves()).toHaveLength(1);
    expect(screen.getByTestId('join-station-new')).toHaveTextContent('7@branch');
  });

  it.each([
    ['the trial', 'POST', '/trial', 'join-try'],
    ['the lines', 'GET', '/diff', 'join-lines'],
    ['the download', '', '', 'join-download'],
  ])('says with the way out that the repository was changed, when %s is refused for it', async (_, method, path, button) => {
    show(checked(REQUEST));
    server.answer = (asked, at) =>
      path !== '' && asked === method && at.endsWith(path) ? json({ code: 'pipeline_join.repository_changed' }, 409) : undefined;
    downloadFile.mockRejectedValue(new DownloadError(409, { code: 'pipeline_join.repository_changed' }));
    fireEvent.click(await screen.findByTestId(button));
    const notice = await screen.findByTestId('join-repository-changed');
    expect(notice).toHaveTextContent('address or branch');
    expect(screen.getByTestId('join-try')).toBeDisabled();
    expect(screen.getByTestId('join-download')).toBeDisabled();
    fireEvent.click(within(notice).getByTestId('join-refresh'));
    await waitFor(() => expect(server.asked).toContain(`POST /api/v1/pipeline-joins/${JOIN_ID}/refresh`));
    await waitFor(() => expect(screen.queryByTestId('join-repository-changed')).toBeNull());
  });

  it('says that the repository was changed before anything is asked, and sends a refused change anew once it is read again', async () => {
    show(checked(REQUEST, { canTry: false, cannotTryCode: 'pipeline_join.repository_changed' }));
    expect(await screen.findByTestId('join-repository-changed')).toBeInTheDocument();
    server.answer = (method) => (method === 'PUT' ? json({ code: 'pipeline_join.repository_changed' }, 409) : undefined);
    await type(NEW, '7@', '7@branch');
    await screen.findByTestId('join-save-failed');
    expect(saves()).toHaveLength(1);
    server.answer = (method, path) => {
      if (method !== 'POST' || !path.endsWith('/refresh')) {
        return undefined;
      }
      server.join = checked(REQUEST, { refreshAfter: '2026-01-02T00:00:00Z' });
      return json(server.join);
    };
    fireEvent.click(screen.getByTestId('join-refresh'));
    await waitFor(() => expect(saves()).toHaveLength(2));
    expect(saves()[1]!.request.ties![0]!.stations![0]!.name).toBe('7@branch');
    await waitFor(() => expect(screen.queryByTestId('join-repository-changed')).toBeNull());
  });

  it('puts what stops the join at the stations and in the list, and holds the files back', async () => {
    show(checked(REQUEST, {}, [{ code: 'join.station_unknown', level: 'stops', field: 'ties[0]', name: '12@north.system', file: null }]));
    expect(await screen.findByTestId('join-ties-error')).toHaveTextContent('12@north.system');
    expect(screen.getByTestId('join-findings-stops')).toBeInTheDocument();
    expect(screen.getByTestId('join-try')).toBeDisabled();
    expect(screen.getByTestId('join-download')).toBeDisabled();
  });

  it('holds the files back while the project has several main surveys and no place is chosen', async () => {
    show(checked(REQUEST, {}, [{ code: 'join.several_roots', level: 'simpleStops', field: 'place', name: null, file: null }]));
    expect(await screen.findByTestId('join-finding-join.several_roots')).toBeInTheDocument();
    expect(screen.getByTestId('join-try')).toBeDisabled();
    expect(screen.getByTestId('join-download')).toBeDisabled();
  });

  it('warns before the download that the files place a cave', async () => {
    show(checked(REQUEST, { check: aCheck({ positionInFiles: true }) }));
    expect(await screen.findByTestId('join-download-position')).toHaveTextContent('exact position');
  });

  it.each([
    ['join.one_tie', 'One tie makes no loop'],
    ['join.no_new_loops', 'no figure here proves'],
    ['join.loops_unknown', 'Build the project first'],
  ])('says of a trial that ended well what its figures say, %s first, and the numbers side by side', async (unproven, said) => {
    show(
      checked(REQUEST, {
        trial: {
          runId: 'r-trial', status: 'succeeded', errorCode: null, current: true, createdAt: '2026-01-01T00:00:00Z',
          finishedAt: '2026-01-01T00:01:00Z', modelArtefactId: null, modelFileName: null,
        },
      }),
    );
    server.answer = (_, path) =>
      path.endsWith('/comparison')
        ? json({
            trialRunId: 'r-trial', trialStatus: 'succeeded', trialCurrent: true, beforeRunId: 'r-before', commit: null,
            figures: {
              project: { lengthM: 1200.5, depthM: 80, loops: 2, averageLoopErrorPercent: 1.25, pieces: 1 },
              newSurvey: { lengthM: 100, depthM: 9, loops: 0, averageLoopErrorPercent: null, pieces: 1 },
              joined: { lengthM: 1300.5, depthM: 84, loops: 2, averageLoopErrorPercent: 1.25, pieces: 1 },
              loopsBefore: [], loopsAfter: [{ errorPercent: 2.5, errorM: 0.5, lengthM: 20, stations: '1 - 2 - 1' }], newLoops: 0,
              remarks: [{ code: 'join.no_fixed_point' }, { code: unproven }],
            },
          })
        : undefined;
    const comparison = await screen.findByTestId('join-comparison');
    const alerts = within(comparison).getAllByRole('alert');
    expect(alerts[0]).toHaveTextContent(said);
    expect(within(comparison).getByText('1,300.5 m')).toBeInTheDocument();
    expect(within(comparison).getByText(/2\.5 % — 0\.5 m over 20 m/)).toBeInTheDocument();
    expect(screen.getByTestId('join-download-state')).toHaveTextContent('ended well');
  });

  it('offers to build the commit first when nothing was built of it', async () => {
    show(checked(REQUEST, { before: null }));
    server.answer = (method, path) => (method === 'POST' && path.endsWith('/builds') ? json({}, 202) : undefined);
    fireEvent.click(await screen.findByTestId('join-build-first'));
    await waitFor(() => expect(server.asked).toContain('POST /api/v1/pipeline-projects/p1/builds'));
  });

  it('says why a trial cannot be started here', async () => {
    show(checked(REQUEST, { canTry: false, cannotTryCode: 'pipeline_join.trial_needs_compiler' }));
    expect(await screen.findByTestId('join-cannot-try')).toHaveTextContent('still download');
    expect(screen.getByTestId('join-download')).toBeEnabled();
  });

  it('shows the lines only when asked', async () => {
    show(checked(REQUEST));
    const button = await screen.findByTestId('join-lines');
    expect(server.asked.some((one) => one.endsWith('/diff'))).toBe(false);
    fireEvent.click(button);
    expect(await screen.findByTestId('join-diff')).toHaveTextContent('+input ../surveys/branch');
  });

  it('says that it reads, why it could not, and reads again when asked', async () => {
    show(aJoin({ state: 'preparing', reading: null, commit: null }));
    expect(await screen.findByTestId('join-preparing')).toBeInTheDocument();
    cleanup();
    show(aJoin({ state: 'failed', errorCode: 'join.entry_missing', reading: null }));
    expect(await screen.findByTestId('join-failed')).toHaveTextContent('main file');
    fireEvent.click(screen.getByTestId('join-refresh'));
    await waitFor(() => expect(server.asked).toContain(`POST /api/v1/pipeline-joins/${JOIN_ID}/refresh`));
  });

  it('offers to read again after the application stopped once, and not after it stopped twice', async () => {
    show(aJoin({ state: 'failed', errorCode: 'join.interrupted' }));
    const failed = await screen.findByTestId('join-failed');
    expect(failed).toHaveTextContent('ordinary restart');
    expect(within(failed).getByTestId('join-refresh')).toBeEnabled();
    cleanup();
    show(aJoin({ state: 'failed', errorCode: 'join.interrupted_twice' }));
    expect(await screen.findByTestId('join-failed')).toHaveTextContent('unless something else is chosen');
    expect(screen.queryByTestId('join-refresh')).toBeNull();
    // Another choice is read again, so the choices stay; without them what is left is to remove it.
    expect(screen.getByTestId('join-station-new')).toBeInTheDocument();
    expect(screen.getByTestId('join-remove')).toBeEnabled();
    cleanup();
    show(aJoin({ state: 'failed', errorCode: 'join.interrupted_twice', reading: null, commit: null }));
    expect(await screen.findByTestId('join-failed')).toHaveTextContent('remove this join');
    expect(screen.queryByTestId('join-station-new')).toBeNull();
    expect(screen.getByTestId('join-remove')).toBeEnabled();
  });

  it.each(['join-lines', 'join-download'])('says why it checks again by itself when the cave was protected since, asked by %s, and keeps what was chosen', async (button) => {
    show(checked(REQUEST));
    const pressed = await screen.findByTestId(button);
    const before = server.join;
    server.join = { ...before, state: 'checking', canTry: false, cannotTryCode: 'pipeline_join.not_checked', canDownload: false };
    server.answer = (_, path) => (path.endsWith('/diff') ? json({ code: 'pipeline_join.not_checked' }, 409) : undefined);
    downloadFile.mockRejectedValue(new DownloadError(409, { code: 'pipeline_join.not_checked' }));
    fireEvent.click(pressed);
    expect(await screen.findByTestId('join-protected-since')).toHaveTextContent('protected after these files were made');
    expect(screen.getByTestId('join-download')).toBeDisabled();
    // A second tie is begun meanwhile; it is not whole, so it is only here.
    fireEvent.click(screen.getByTestId('join-more-options'));
    fireEvent.click(await screen.findByTestId('join-add-tie'));
    server.answer = () => undefined;
    server.join = { ...before, reading: aReading({ caveProtected: true }) };
    await waitFor(() => expect(screen.getByTestId('join-progress')).toHaveTextContent(/^$/), { timeout: 5000 });
    expect(screen.getByTestId('join-tie-1')).toBeInTheDocument();
    expect(screen.getByTestId('join-protected-since')).toBeInTheDocument();
    expect(saves()).toEqual([]);
  });

  it('says nothing of a protected cave while an ordinary change is being checked', async () => {
    show(checked(REQUEST, { state: 'checking', revision: 2, checkCurrent: false }));
    expect(await screen.findByTestId('join-progress')).toHaveTextContent('Checking');
    expect(screen.queryByTestId('join-protected-since')).toBeNull();
  });

  it('says that the branch moved, and from when it can be read again', async () => {
    show(checked(REQUEST, { moved: true, refreshAfter: new Date(Date.now() + 40_000).toISOString() }));
    expect(await screen.findByTestId('join-moved')).toBeInTheDocument();
    expect(screen.getByTestId('join-refresh')).toBeDisabled();
    expect(screen.getByTestId('join-refresh-after')).toBeInTheDocument();
    // The files of the commit that was read can still be taken.
    expect(screen.getByTestId('join-download')).toBeEnabled();
  });

  it('lets another main file be read when the project has several', async () => {
    show(aJoin({ reading: aReading({ targets: [{ id: 'main', thconfig: 'thconfig' }, { id: 'north', thconfig: 'north.thconfig' }] }) }));
    fireEvent.mouseDown(await screen.findByRole('combobox', { name: 'Main file' }));
    fireEvent.click(await screen.findByText('north (north.thconfig)'));
    await waitFor(() => expect(server.sent).toContainEqual({ targetId: 'north' }));
  });

  it("answers somebody else's, an expired and an invented join alike", async () => {
    show(aJoin());
    cleanup();
    show(aJoin({ id: 'another' }));
    expect(await screen.findByTestId('join-unavailable')).toHaveTextContent('does not exist, or it is not yours');
  });

  it('removes the join and goes back to the repositories', async () => {
    show(checked(REQUEST));
    fireEvent.click(await screen.findByTestId('join-remove'));
    fireEvent.click((await screen.findAllByRole('button', { name: 'Remove' })).at(-1)!);
    expect(await screen.findByText('the cave')).toBeInTheDocument();
    expect(server.asked).toContain(`DELETE /api/v1/pipeline-joins/${JOIN_ID}`);
  });

  it('goes on by the list where 3D cannot be shown, and says so', async () => {
    show(aJoin());
    expect(await screen.findByTestId('join-no-3d')).toHaveTextContent('Choose the stations in the list');
    expect(await field(NEW)).toBeEnabled();
  });
});

describe('all the options of a join', () => {
  const more = async () => fireEvent.click(await screen.findByTestId('join-more-options'));

  it('opens by itself for a request the short form cannot show, and offers no way back until it can', async () => {
    show(checked({ ...REQUEST, comment: 'one line' }));
    expect(await screen.findByTestId('join-full-form')).toBeInTheDocument();
    expect(screen.getByTestId('join-more-options')).toBeDisabled();
    fireEvent.change(screen.getByTestId('join-comment'), { target: { value: '' } });
    await waitFor(() => expect(screen.getByTestId('join-more-options')).toBeEnabled());
    fireEvent.click(screen.getByTestId('join-more-options'));
    expect(screen.queryByTestId('join-full-form')).toBeNull();
    expect(screen.getByTestId('join-station-new')).toHaveTextContent('0@branch');
  });

  it('adds a tie, keeps it here until it is whole, and sends the whole request', async () => {
    show(checked(REQUEST));
    await more();
    fireEvent.click(screen.getByTestId('join-add-tie'));
    expect(screen.getByTestId('join-incomplete')).toBeInTheDocument();
    expect(screen.getByTestId('join-try')).toBeDisabled();
    const second = within(screen.getByTestId('join-tie-1'));
    for (const [name, text, row] of [[NEW, '4@', '4@branch'], [PROJECT, '1@s', '1@system']] as const) {
      const input = second.getByRole('combobox', { name });
      input.focus();
      fireEvent.change(input, { target: { value: text } });
      await screen.findByRole('option', { name: row });
      fireEvent.keyDown(input, { key: 'Enter', keyCode: 13 });
    }
    await waitFor(() => expect(saves()).toHaveLength(1));
    expect(saves()[0]!.request.ties).toHaveLength(2);
    expect(saves()[0]!.request.ties![1]!.stations!.map((station) => station.name)).toEqual(['4@branch', '1@system']);
  });

  it('writes ties in the order they are put in', async () => {
    const two = { ...REQUEST, ties: [...REQUEST.ties!, ...withSimpleTie(null, { new: '4@branch', project: '1@system' }).ties!] };
    show(checked(two));
    fireEvent.click(await screen.findByRole('button', { name: 'Move tie 2 up' }));
    await waitFor(() => expect(saves()).toHaveLength(1));
    expect(saves()[0]!.request.ties!.map((tie) => tie.stations![0]!.name)).toEqual(['4@branch', '0@branch']);
  });

  it('takes a fixed point, says which number is not one, and never keeps the numbers in the browser', async () => {
    show(checked(REQUEST));
    await more();
    const tie = within(screen.getByTestId('join-tie-0'));
    fireEvent.click(tie.getByText('Fixed point'));
    const typeInto = (axis: string, value: string) => fireEvent.change(screen.getByTestId(`join-tie-0-${axis}`), { target: { value } });
    fireEvent.change(tie.getByRole('combobox', { name: 'Coordinate system' }), { target: { value: 'UTM34N' } });
    typeInto('x', '500000,5');
    typeInto('y', '5100000');
    typeInto('z', '800');
    expect(screen.getByText(/A number with a decimal point/)).toBeInTheDocument();
    expect(Object.values({ ...sessionStorage }).join()).not.toMatch(/5100000/);
    expect(saves()).toEqual([]);
    typeInto('x', '500000.5');
    await waitFor(() => expect(saves()).toHaveLength(1), { timeout: 3000 });
    expect(saves()[0]!.request.ties).toEqual([
      { kind: 'fix', station: { side: 'new', name: '0@branch' }, cs: 'UTM34N', x: '500000.5', y: '5100000', z: '800' },
    ]);
  });

  it('offers the places with their reasons, and where SilexGIS put it', async () => {
    show(checked(REQUEST));
    await more();
    const places = await screen.findByTestId('join-places');
    expect(await within(places).findByRole('radio', { name: /system, in system\.th.*a survey above it/ })).toBeInTheDocument();
    expect(within(places).getByRole('radio', { name: /SilexGIS chooses; now: north\.system/ })).toBeChecked();
    fireEvent.click(within(places).getByRole('radio', { name: /a survey above it/ }));
    await waitFor(() => expect(saves()[0]?.request.place).toEqual({ file: 'system.th', survey: 'system' }));
  });

  it('asks for a system of its own points only while they are kept', async () => {
    show(checked(REQUEST, { reading: aReading({ newFixes: 2, newSystems: ['UTM34N'], caveProtected: true }) }));
    await more();
    expect(screen.getByText(/The survey has 2\./)).toHaveTextContent('kept hidden');
    expect(screen.queryByTestId('join-own-system')).toBeNull();
    fireEvent.click(screen.getByRole('radio', { name: 'Keep them' }));
    expect(screen.getByTestId('join-own-system')).toBeInTheDocument();
    await waitFor(() => expect(saves()[0]?.request.ownFixes).toBe('keep'));
    fireEvent.click(screen.getByRole('radio', { name: 'Take them out' }));
    await waitFor(() => expect(saves()[1]?.request).toMatchObject({ ownFixes: 'remove', coordinateSystem: null }));
  });

  it('shows the declination the upload was sent with and uses it only when told', async () => {
    show(checked(REQUEST, { reading: aReading({ uploadDeclination: 4.5 }) }));
    await more();
    expect(screen.getByTestId('join-declination')).toHaveValue('');
    fireEvent.click(screen.getByTestId('join-declination-use'));
    await waitFor(() => expect(saves()[0]?.request.declination).toBe('4.5'));
  });

  it('puts a finding at the field it is about', async () => {
    show(checked({ ...REQUEST, folder: 'surveys' }, {}, [{ code: 'join.file_exists', level: 'stops', field: 'folder', file: 'surveys/branch.th', name: null }]));
    const form = await screen.findByTestId('join-full-form');
    expect(within(form).getByText(/already has surveys\/branch\.th/)).toBeInTheDocument();
  });

  it('puts a map of the survey into one of the project', async () => {
    const map = (name: string, holdsScraps = false) => ({ name, file: 'maps.th', projection: 'plan', holdsScraps });
    show(checked(REQUEST, { reading: aReading({ newMaps: [map('branch-plan')], projectMaps: [map('all-plan@system'), map('north-plan@system', true)] }) }));
    await more();
    fireEvent.click(screen.getByTestId('join-add-map'));
    fireEvent.mouseDown(screen.getByRole('combobox', { name: 'goes into' }));
    // The name stands twice: in the list drawn and in the one read aloud.
    fireEvent.click((await screen.findAllByText('all-plan@system')).at(-1)!);
    await waitFor(() => expect(saves()[0]?.request.maps).toEqual([{ map: 'branch-plan', into: 'all-plan@system' }]));
  });
});
