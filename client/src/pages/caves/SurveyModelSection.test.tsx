// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const navigate = vi.fn();
vi.mock('react-router-dom', async () => ({
  ...(await vi.importActual<typeof import('react-router-dom')>('react-router-dom')),
  useNavigate: () => navigate,
}));
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import { surveyModelPollInterval } from '../../api/hooks.ts';
import type { CaveSummary, SurveyModelInfo } from '../../api/hooks.ts';
import type { TrackingMovieDialogProps } from '../../components/caveview/movie/TrackingMovieDialog.tsx';

const uploadMutate = vi.fn();
const deleteMutate = vi.fn();
const makeCurrentMutate = vi.fn();
const readAgainMutate = vi.fn();
const placementMutate = vi.fn();
const estimatedMutate = vi.fn();

function model(overrides: Partial<SurveyModelInfo> = {}): SurveyModelInfo {
  return {
    id: 'm1',
    caveId: 'c1',
    name: 'Grind walls',
    format: 'stl',
    fileId: 'f1',
    description: null,
    surveyedAt: null,
    modelUrl: '/api/v1/files/f1/content?token=t',
    status: 'ready',
    processingError: null,
    meshUrl: '/api/v1/files/f2/content?token=t',
    anchorLongitude: 25.2,
    anchorLatitude: 45.5,
    anchorHeightM: 1100,
    triangleCount: 40120,
    meshSizeBytes: null,
    isCurrent: false,
    sourcePrecisionLost: false,
    sourceEpsg: null,
    placementOffByKm: null,
    suggestedSourceEpsg: null,
    suggestsLocalMetres: false,
    suggestedOffByKm: null,
    estimatePassages: false,
    estimatedPassageDiameterM: 1,
    estimatedPassageColor: '#e8833a',
    unsizedPassageM: null,
    unsizedLegCount: null,
    estimatedLegCount: null,
    readingAgain: false,
    readerVersion: null,
    readByOlderReader: false,
    createdAt: '2026-08-18T06:00:00Z',
    updatedAt: '2026-08-18T06:00:00Z',
    ...overrides,
  } as SurveyModelInfo;
}

/** The exact position the server is willing to hand this caller, or a deliberately blurred one. */
function summaryWith(exact: boolean): CaveSummary {
  return {
    entranceCount: 1,
    centerlineCount: 0,
    surveyModelCount: 1,
    attachmentCount: 0,
    tripLogCount: 0,
    mainEntrance: {
      id: 'e1',
      name: 'Main',
      geom: { type: 'Point', coordinates: [25.209_12, 45.519_44] },
      approximateLocation: !exact,
    },
    permissions: {
      canWrite: true,
      canDelete: true,
      canShare: true,
      canManagePermissions: true,
      canViewExactLocation: exact,
    },
  } as unknown as CaveSummary;
}

let models: SurveyModelInfo[] = [];
/** A read of the list that did not land, switched on by the test that needs it. */
const failedRead = vi.hoisted(() => ({ on: false, refetch: vi.fn() }));
const failedAnswer = () => ({ data: undefined, isError: true, isFetching: false, refetch: failedRead.refetch });
/** Undefined while the summary request is still in the air, which is a state of its own. */
let summary: CaveSummary | undefined = summaryWith(true);

// Which repository writes a thing, by `kind/id`, as the slot question answers it.
const writtenBy: Record<string, { projectName: string; lastRelease: number | null }> = {};

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return {
    // The polling rule itself is the real one: it is what the assertions below are about.
    surveyModelPollInterval: actual.surveyModelPollInterval,
    usePipelineSlotByEntity: (kind: string, id: string) => ({ data: writtenBy[`${kind}/${id}`] ?? null }),
    surveyModelUnsettled: actual.surveyModelUnsettled,
    surveyModelWorkOutstanding: actual.surveyModelWorkOutstanding,
    surveyModelReadableByViewer: actual.surveyModelReadableByViewer,
    useSurveyModels: () => (failedRead.on ? failedAnswer() : { data: models }),
    useCaveSummary: () => ({ data: summary }),
    useUploadSurveyModel: () => ({ mutateAsync: uploadMutate, isPending: false }),
    useDeleteSurveyModel: () => ({ mutateAsync: deleteMutate, isPending: false }),
    useMakeSurveyModelCurrent: () => ({ mutateAsync: makeCurrentMutate, isPending: false }),
    useReadSurveyModelAgain: () => ({ mutateAsync: readAgainMutate, isPending: false }),
    // The point-cloud dialog beside the model upload reads the installation's caps and sends
    // through the survey-upload protocol; nothing here opens it, but it mounts with the section.
    isPointCloudFileName: actual.isPointCloudFileName,
    POINT_CLOUD_EXTENSIONS: actual.POINT_CLOUD_EXTENSIONS,
    DEFAULT_RECORDING_CAPABILITIES: actual.DEFAULT_RECORDING_CAPABILITIES,
    recordingSelection: actual.recordingSelection,
    titleFromRecordingFolder: actual.titleFromRecordingFolder,
    useSurveyUploadCapabilities: () => ({ data: undefined }),
    useUploadPointCloud: () => ({ mutateAsync: vi.fn(), isPending: false }),
    useUploadRecording: () => ({ mutateAsync: vi.fn(), isPending: false }),
    // The dialog shows the room left in storage before an upload starts; no figures here.
    useStorageRoom: () => ({ data: undefined }),
    // The placement row on a point-cloud model; none of the models here is one.
    isPointCloudModel: actual.isPointCloudModel,
    usePlaceSurveyModel: () => ({ mutateAsync: vi.fn(), isPending: false }),
    usePlaceSurveyModelByControlPoints: () => ({ mutateAsync: vi.fn(), isPending: false }),
    useUnplaceSurveyModel: () => ({ mutateAsync: vi.fn(), isPending: false }),
    useChangeSurveyModelPlacement: () => ({ mutateAsync: placementMutate, isPending: false }),
    useChangeSurveyModelEstimatedPassages: () => ({ mutateAsync: estimatedMutate, isPending: false }),
    // The viewer opened from this section reads the model's links, to show over the model the
    // photographs somebody has hung on its stations. Nothing here is about those, so there are
    // none — but the mock lists what it answers, so a hook left out of it is a crash.
    useResLinksForTarget: () => ({ data: undefined }),
  };
});

// The same viewer reads the model's links a second way, for the raster-map tabs beside the
// 3D pane. Nothing here is about maps either, and the real hook wants a QueryClient this
// harness deliberately does not provide.
vi.mock('../../rastermap/useRasterMapLinks.ts', () => ({
  useRasterMapLinks: () => ({ data: undefined }),
}));

// The movie dialog brings a viewer and the encoders with it. What this list owes it is which
// model it is opened on, and that no trip is chosen for it — so that is what the stand-in keeps.
let movieDialog: TrackingMovieDialogProps | undefined;
/** Read through a call: the stand-in assigns it from inside a render the compiler cannot follow. */
const shownDialog = (): TrackingMovieDialogProps | undefined => movieDialog;
vi.mock('../../components/caveview/movie/LazyTrackingMovieDialog.tsx', () => ({
  default: (props: TrackingMovieDialogProps) => {
    movieDialog = props;
    return props.surveyModelId === null ? null : (
      <button data-testid="fake-movie-dialog-close" onClick={props.onClose} />
    );
  },
}));

// The survey viewer brings a WebGL engine with it. What this list owes it is the model to show,
// as the list now has it — so the stand-in records the model it was last handed.
let viewerModel: SurveyModelInfo | null | undefined;
/** Read through a call, for the same reason as the movie dialog's. */
const viewerShows = (): SurveyModelInfo | null | undefined => viewerModel;
vi.mock('../../components/caveview/SurveyModelViewerModal.tsx', () => ({
  default: (props: { model: SurveyModelInfo | null; onClose: () => void }) => {
    viewerModel = props.model;
    return props.model === null ? null : (
      <button data-testid="fake-viewer-close" onClick={props.onClose} />
    );
  },
}));

const { default: SurveyModelSection } = await import('./SurveyModelSection.tsx');

/** Where the two new buttons send the reader, recorded rather than followed. */
let opened: Parameters<typeof window.open>[] = [];

// The section routes to the map when a model is opened beside it, so it needs a router around it.
function show(canEdit = true) {
  return render(
    <MemoryRouter>
      <App>
        <SurveyModelSection caveId="c1" canEdit={canEdit} />
      </App>
    </MemoryRouter>,
  );
}

/** Choose a file the way a person does: through the input the uploader renders. */
function chooseFile(name: string) {
  const input = document.querySelector('input[type="file"]') as HTMLInputElement;
  fireEvent.change(input, { target: { files: [new File(['x'], name, { type: 'model/stl' })] } });
}

// The dialog's own submit button reads the same as the button that opened it, now that the
// opener's icon is no longer part of its name, so the tests below find it inside the dialog.
async function openUpload(fileName: string) {
  fireEvent.click(screen.getByRole('button', { name: /Upload model/ }));
  await screen.findByText('Choose a file, or drop it here');
  chooseFile(fileName);
  await screen.findByText(fileName);
}

beforeEach(() => {
  uploadMutate.mockReset().mockResolvedValue(model());
  deleteMutate.mockReset().mockResolvedValue(undefined);
  makeCurrentMutate.mockReset().mockResolvedValue(model());
  readAgainMutate.mockReset().mockResolvedValue(model({ status: 'ready', readingAgain: true }));
  placementMutate.mockReset().mockResolvedValue(model({ status: 'pending' }));
  models = [];
  viewerModel = undefined;
  summary = summaryWith(true);
  navigate.mockClear();
  opened = [];
  // Recorded rather than opened: jsdom's window.open would otherwise be a no-op that swallows
  // both the address and the window name, and the window name is half of what is asserted.
  vi.spyOn(window, 'open').mockImplementation((...args) => {
    opened.push(args);
    return null;
  });
});

afterEach(cleanup);

describe('the survey model list', () => {
  it('says a mesh is still being converted, and what its walls are made of once it is not', async () => {
    models = [model({ status: 'processing', meshUrl: null, triangleCount: null })];
    show();
    expect(await screen.findByText('In progress')).toBeInTheDocument();
    expect(screen.getByText(/updates itself when they are ready/)).toBeInTheDocument();

    cleanup();
    models = [model()];
    show();
    expect(await screen.findByText('Ready')).toBeInTheDocument();
    expect(screen.getByText('40120 triangles')).toBeInTheDocument();
  });

  it('says how big a converted mesh is, beside how many triangles it has', async () => {
    models = [model({ meshSizeBytes: 2_621_440 })];
    show();

    // Two elements rather than one sentence: the triangle count is what the scene's chrome
    // repeats, the bytes are what a viewer on a slow link wants before turning the walls on.
    expect(await screen.findByText('40120 triangles')).toBeInTheDocument();
    expect(screen.getByText('2.5 MB')).toBeInTheDocument();
  });

  it('says where the walls of a line plot came from, and says it of no uploaded mesh', async () => {
    models = [
      model({ id: 'plot', name: 'Grind plot', format: 'lox', triangleCount: 320 }),
      model({ id: 'mesh', name: 'Grind walls' }),
    ];
    show();

    // Both rows carry triangles. Only the plot's were built here, out of what the survey itself
    // holds, and only that row says so.
    expect(await screen.findByText('320 triangles')).toBeInTheDocument();
    expect(screen.getByText('40120 triangles')).toBeInTheDocument();
    expect(
      screen.getAllByText("Walls built from this survey's own scraps and passage dimensions"),
    ).toHaveLength(1);

    // A plot with nothing measured has no walls, and nothing is said about walls it does not have.
    cleanup();
    models = [model({ id: 'bare', format: 'survex3d', meshUrl: null, triangleCount: null })];
    show();
    expect(await screen.findByText('Ready')).toBeInTheDocument();
    expect(screen.queryByText(/Walls built from/)).not.toBeInTheDocument();
  });

  it('marks the model each kind is represented by, and lets a writer pick another', async () => {
    models = [
      model({ id: 'mesh', isCurrent: true }),
      model({ id: 'plot', format: 'lox', name: 'Grind plot', isCurrent: true }),
      model({ id: 'old', format: 'lox', name: 'Older plot', isCurrent: false }),
      // Still being read: it has no centerline to hand the map yet, so it cannot be chosen.
      model({ id: 'new', format: 'lox', name: 'Newest plot', isCurrent: false, status: 'processing' }),
    ];
    show();
    await screen.findByText('Older plot');

    // One mark per kind: the mesh and one plot carry it, the others do not — and only a finished
    // row without it is offered the action, since taking the mark from itself means nothing.
    expect(screen.getAllByText('Current')).toHaveLength(2);
    const offered = screen.getAllByText('Make current');
    expect(offered).toHaveLength(1);
    expect(screen.getByText(/stays current until you choose another/)).toBeInTheDocument();

    fireEvent.click(offered[0].closest('button')!);
    await waitFor(() =>
      expect(makeCurrentMutate).toHaveBeenCalledWith({ id: 'old', caveId: 'c1' }),
    );
  });

  it('says under a model which repository writes it', async () => {
    models = [model({ id: 'mesh', isCurrent: true }), model({ id: 'old', name: 'Older walls' })];
    writtenBy['survey-model/old'] = { projectName: 'Survey repository', lastRelease: 7 };
    try {
      show(false);
      await screen.findByText('Older walls');
      const lines = screen.getAllByTestId('written-by-repository');
      expect(lines).toHaveLength(1);
      expect(lines[0]!.textContent).toContain('Written by the repository Survey repository · release 7');
    } finally {
      delete writtenBy['survey-model/old'];
    }
  });

  it('shows everybody which model is current, and offers the choice only to a writer', async () => {
    models = [model({ id: 'mesh', isCurrent: true }), model({ id: 'old', name: 'Older walls' })];
    show(false);
    await screen.findByText('Older walls');

    expect(screen.getAllByText('Current')).toHaveLength(1);
    expect(screen.queryByText('Make current')).toBeNull();
  });

  it('offers a writer another reading of a model that is not being read, and asks first', async () => {
    models = [
      model({ id: 'done', format: 'lox', name: 'Read plot' }),
      model({ id: 'broken', format: 'lox', name: 'Unread plot', status: 'failed' }),
      // A reading of these two is queued or running: a second one would be refused.
      model({ id: 'queued', format: 'lox', name: 'Waiting plot', status: 'pending' }),
      model({ id: 'busy', format: 'lox', name: 'Busy plot', status: 'processing' }),
    ];
    show();
    await screen.findByText('Read plot');

    // The finished model and the one that could not be read — the retry a failed reading never
    // had — and neither of the two that are already on their way.
    expect(screen.getAllByRole('button', { name: 'Read again' })).toHaveLength(2);
    expect(screen.getByTestId('survey-model-read-again-done')).toBeInTheDocument();
    expect(screen.getByTestId('survey-model-read-again-broken')).toBeInTheDocument();
    expect(screen.queryByTestId('survey-model-read-again-queued')).toBeNull();
    expect(screen.queryByTestId('survey-model-read-again-busy')).toBeNull();

    // It replaces what the last reading produced, so pressing it is a question, not the act.
    fireEvent.click(screen.getByTestId('survey-model-read-again-broken'));
    expect(await screen.findByText('Read this file again?')).toBeInTheDocument();
    expect(screen.getByText(/Nothing has to be uploaded/)).toBeInTheDocument();
    expect(readAgainMutate).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole('button', { name: 'OK' }));
    await waitFor(() => expect(readAgainMutate).toHaveBeenCalledWith({ id: 'broken', caveId: 'c1' }));
    expect(await screen.findByText(/The reading is queued/)).toBeInTheDocument();
  });

  it('shows a model being read again as ready, says so, and does not offer a second reading', async () => {
    models = [
      model({ id: 'again', format: 'lox', name: 'Plot read again', readingAgain: true, triangleCount: null }),
      model({ id: 'walls', format: 'stl', name: 'Walls converted again', readingAgain: true }),
      model({ id: 'done', format: 'lox', name: 'Read plot', readingAgain: false, triangleCount: null }),
    ];
    show();
    await screen.findByText('Plot read again');

    // Ready all the same: what the last reading produced is in use until the next replaces it,
    // so nothing here says the model is waiting or holds nothing.
    expect(screen.getAllByText('Ready')).toHaveLength(3);
    expect(screen.queryByText('Waiting its turn')).toBeNull();
    expect(screen.queryByText('In progress')).toBeNull();
    expect(screen.getByTestId('survey-model-reading-again-again')).toHaveTextContent('Being read again');
    expect(screen.getByTestId('survey-model-reading-again-walls')).toHaveTextContent('Being converted again');
    expect(screen.queryByTestId('survey-model-reading-again-done')).toBeNull();

    // The server would refuse a reading behind the one already queued, so it is not offered.
    expect(screen.queryByTestId('survey-model-read-again-again')).toBeNull();
    expect(screen.queryByTestId('survey-model-read-again-walls')).toBeNull();
    expect(screen.getByTestId('survey-model-read-again-done')).toBeInTheDocument();
  });

  it('says a line plot was read by an earlier version until another reading is on its way', async () => {
    models = [
      model({ id: 'older', format: 'survex3d', name: 'Older plot', readerVersion: 0, readByOlderReader: true, triangleCount: null }),
      model({ id: 'queued', format: 'survex3d', name: 'Queued plot', readerVersion: 0, readByOlderReader: true, readingAgain: true, triangleCount: null }),
      model({ id: 'current', format: 'survex3d', name: 'Current plot', readerVersion: 1, triangleCount: null }),
    ];
    show();
    await screen.findByText('Older plot');

    expect(screen.getByTestId('survey-model-read-by-older-reader-older')).toHaveTextContent('Read by an earlier version');
    expect(screen.queryByTestId('survey-model-read-by-older-reader-queued')).toBeNull();
    expect(screen.queryByTestId('survey-model-read-by-older-reader-current')).toBeNull();
    // And reading it again is what is offered for it.
    expect(screen.getByTestId('survey-model-read-again-older')).toBeInTheDocument();
  });

  it('offers a scan neither another reading nor the current mark, and says it is tiled, not read', async () => {
    // A point cloud is tiled by its upload's run, and the server refuses a reading of it; and a
    // cave's current model is where its centreline comes from, which a scan cannot supply.
    models = [
      model({ id: 'scan', format: 'laz', name: 'Hall scan', status: 'processing' }),
      model({ id: 'scan-done', format: 'las', name: 'Hall scan done' }),
    ];
    show();
    await screen.findByText('Hall scan done');

    expect(screen.getByText(/The scan is being tiled for the 3D view/)).toBeInTheDocument();
    expect(screen.queryByTestId('survey-model-read-again-scan')).toBeNull();
    expect(screen.queryByTestId('survey-model-read-again-scan-done')).toBeNull();
    expect(screen.queryByText('Make current')).toBeNull();
  });

  it('offers another conversion of a wall mesh, converted or not', async () => {
    models = [
      model({ id: 'walls', format: 'stl', name: 'Converted walls' }),
      model({ id: 'broken', format: 'stl', name: 'Unconverted walls', status: 'failed', meshUrl: null }),
    ];
    show();
    await screen.findByText('Converted walls');

    expect(screen.getByTestId('survey-model-read-again-walls')).toBeInTheDocument();
    expect(screen.getByTestId('survey-model-read-again-broken')).toBeInTheDocument();
  });

  it('offers another reading to nobody who may not write the cave', async () => {
    models = [model({ id: 'done', format: 'lox', name: 'Read plot' })];
    show(false);
    await screen.findByText('Read plot');

    expect(screen.queryByRole('button', { name: 'Read again' })).toBeNull();

    // The same row for a writer carries it, so its absence above is the permission and not the row.
    cleanup();
    show(true);
    await screen.findByText('Read plot');
    expect(screen.getByRole('button', { name: 'Read again' })).toBeInTheDocument();
  });

  it.each([
    [
      new ApiError(409, 'survey_model.reading_in_progress', 'server wording'),
      /already being read/,
    ],
    [new ApiError(403, 'acl.forbidden', 'server wording'), /not allowed to change/],
    // A refusal nobody has worded is a failure of this act, not of an upload.
    [new ApiError(500, 'something.nobody.wrote'), /The reading could not be started/],
  ])('says why another reading was refused (%#)', async (refusal, expected) => {
    models = [model({ id: 'done', format: 'lox', name: 'Read plot' })];
    readAgainMutate.mockRejectedValue(refusal);
    show();
    await screen.findByText('Read plot');

    fireEvent.click(screen.getByTestId('survey-model-read-again-done'));
    fireEvent.click(await screen.findByRole('button', { name: 'OK' }));

    expect(await screen.findByText(expected)).toBeInTheDocument();
    expect(screen.queryByText(/The reading is queued/)).toBeNull();
  });

  it("shows a failed conversion in the server's own words, which are the only ones that fit", async () => {
    models = [
      model({
        status: 'failed',
        meshUrl: null,
        triangleCount: null,
        processingError: 'EPSG:31700 is not a coordinate system this installation can resolve.',
      }),
    ];
    show();
    expect(await screen.findByText('Could not be processed')).toBeInTheDocument();
    expect(screen.getByText(/EPSG:31700 is not a coordinate system/)).toBeInTheDocument();
  });

  it('warns that the source lost precision, because re-exporting is what fixes it', async () => {
    models = [model({ sourcePrecisionLost: true })];
    show();
    expect(await screen.findByText(/lost precision before it arrived/)).toBeInTheDocument();
  });

  it('does not offer the survey viewer a mesh it cannot read, and does offer it a line plot', async () => {
    models = [model({ id: 'mesh' }), model({ id: 'plot', format: 'lox', name: 'Grind plot' })];
    show();
    // One view button for two rows: the line plot's.
    const viewButtons = await screen.findAllByRole('button', { name: /View in 3D/ });
    expect(viewButtons).toHaveLength(1);
  });

  it('offers the same model in all three places, and only for a format the viewer reads', async () => {
    // A mesh is not openable in the survey viewer anywhere, so none of the three ways of opening
    // one may appear against it. Counting rather than asserting presence: the failure worth
    // catching is a new button that forgot the format gate the "View in 3D" one has.
    models = [model({ id: 'mesh' }), model({ id: 'plot', format: 'lox', name: 'Grind plot' })];
    show();
    await screen.findByText('Grind plot');

    // Queried by label rather than by role-with-name: computing an accessible name for every
    // button in the tree is slow enough in this environment that three such queries in one case
    // timed out under a full-suite run while passing on its own.
    expect(screen.getAllByLabelText('Open beside the map')).toHaveLength(1);
    expect(screen.getAllByLabelText('Open in another window')).toHaveLength(1);
  });

  it('hands the open viewer the address the list signed last, not the one it was opened with', async () => {
    // The list asks again every few minutes because the address it carries is signed for ten.
    // A viewer left open past that, whose second tab reads the file only when it is chosen, must
    // be holding the newest address — the one it was opened with has lapsed by then.
    models = [model({ id: 'plot', format: 'lox', name: 'Grind plot', modelUrl: '/f?token=first' })];
    const view = show();
    fireEvent.click(await screen.findByRole('button', { name: /View in 3D/ }));
    expect(viewerShows()?.modelUrl).toBe('/f?token=first');

    models = [model({ id: 'plot', format: 'lox', name: 'Grind plot', modelUrl: '/f?token=second' })];
    view.rerender(
      <MemoryRouter>
        <App>
          <SurveyModelSection caveId="c1" canEdit />
        </App>
      </MemoryRouter>,
    );
    expect(viewerShows()?.modelUrl).toBe('/f?token=second');

    // A model removed while it was open closes the viewer rather than showing what is gone.
    models = [];
    view.rerender(
      <MemoryRouter>
        <App>
          <SurveyModelSection caveId="c1" canEdit />
        </App>
      </MemoryRouter>,
    );
    expect(viewerShows()).toBeNull();
  });

  it('sends the map the model that was asked for, not the cave', async () => {
    models = [model({ id: 'plot', format: 'lox', name: 'Grind plot' })];
    show();

    await screen.findByText('Grind plot');
    fireEvent.click(screen.getByLabelText('Open beside the map'));

    // The id travels, because the map has no way to guess which of a cave's models was meant —
    // and guessing "the first readable one" is exactly the behaviour this button exists to fix.
    expect(navigate).toHaveBeenCalledWith('/map?model=plot');
  });

  it('opens a window per model rather than reusing one', async () => {
    // A shared window name would make asking for a second model replace the first, which is right
    // for the map's "show whatever is selected" pop-out and wrong for a model chosen by name.
    models = [
      model({ id: 'plot', format: 'lox', name: 'Grind plot' }),
      model({ id: 'other', format: 'lox', name: 'Other plot' }),
    ];
    show();

    await screen.findByText('Grind plot');
    const buttons = screen.getAllByLabelText('Open in another window');
    fireEvent.click(buttons[0]);
    fireEvent.click(buttons[1]);

    expect(opened.map((call) => call[1])).toEqual([
      'silexgis-viewer3d-plot',
      'silexgis-viewer3d-other',
    ]);
    expect(opened[0][0]).toBe('/panel/viewer3d?model=plot');
  });

  it('makes a movie of the model asked for, with no trip chosen for the reader', async () => {
    movieDialog = undefined;
    models = [
      model({ id: 'mesh' }),
      model({ id: 'plot', format: 'lox', name: 'Grind plot' }),
      model({ id: 'other', format: 'survex3d', name: 'Other plot' }),
    ];
    show();
    await screen.findByText('Grind plot');

    // Behind the same format gate as every other way of opening a model: a mesh has no stations
    // for anybody to stand at.
    const buttons = screen.getAllByLabelText('Make a movie');
    expect(buttons).toHaveLength(2);
    expect(screen.queryByTestId('survey-model-movie-mesh')).toBeNull();
    expect(shownDialog()?.surveyModelId).toBeNull();

    fireEvent.click(screen.getByTestId('survey-model-movie-other'));

    expect(shownDialog()?.surveyModelId).toBe('other');
    // Nothing on a cave page says which trip is meant, so none is ticked for the reader.
    expect(shownDialog()?.initialTripIds ?? []).toEqual([]);

    fireEvent.click(screen.getByTestId('fake-movie-dialog-close'));
    expect(shownDialog()?.surveyModelId).toBeNull();
  });

  it('offers the grid a reading found for a survey declared as local, and reads it again with it', async () => {
    models = [
      model({
        format: 'lox',
        status: 'failed',
        processingError: 'far too large to be metres from one point',
        suggestedSourceEpsg: 32635,
        suggestedOffByKm: 0.21,
        anchorHeightM: 1922,
      }),
    ];
    show();

    expect(await screen.findByText('Read as EPSG:32635, it lands 0.2 km from the cave.')).toBeInTheDocument();
    fireEvent.click(screen.getByTestId('survey-model-use-suggestion-m1'));

    // Filled in with the suggestion and the altitude already given, and sent only when confirmed.
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(/Filled in with the suggested placement/)).toBeInTheDocument();
    expect(within(dialog).getByLabelText('EPSG code')).toHaveValue('32635');
    expect(within(dialog).getByLabelText(/Altitude of the file's zero level/)).toHaveValue('1922');
    expect(placementMutate).not.toHaveBeenCalled();

    fireEvent.click(within(dialog).getByRole('button', { name: 'Read again with this placement' }));
    await waitFor(() =>
      expect(placementMutate).toHaveBeenCalledWith({
        id: 'm1',
        caveId: 'c1',
        placement: {
          sourceEpsg: 32635,
          originLongitude: null,
          originLatitude: null,
          originHeightM: 1922,
        },
      }),
    );
  });

  it('says how far a survey read in the wrong grid landed, though it was read', async () => {
    models = [
      model({ format: 'lox', sourceEpsg: 32635, placementOffByKm: 469.3, suggestedSourceEpsg: 32634, suggestedOffByKm: 0.48 }),
    ];
    show();

    expect(await screen.findByText('Ready')).toBeInTheDocument();
    expect(screen.getByText('Placed as declared, this survey lands 469 km from its cave.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Use EPSG:32634/ })).toBeInTheDocument();
  });

  it('offers local metres about the true entrance for small numbers declared on a grid', async () => {
    models = [model({ format: 'lox', sourceEpsg: 32635, placementOffByKm: 4000, suggestsLocalMetres: true })];
    show();

    fireEvent.click(await screen.findByRole('button', { name: /Use metres from a point/ }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByLabelText('Longitude of the origin')).toHaveValue('25.20912');
    expect(within(dialog).getByLabelText('Latitude of the origin')).toHaveValue('45.51944');
  });

  it("lets a writer change any model's placement, starting from what it was declared with", async () => {
    models = [model({ format: 'lox', sourceEpsg: 31700, anchorHeightM: 640 })];
    show();

    fireEvent.click(await screen.findByTestId('survey-model-change-placement-m1'));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByLabelText('EPSG code')).toHaveValue('31700');
    expect(within(dialog).queryByText(/Filled in with the suggested placement/)).not.toBeInTheDocument();

    cleanup();
    show(false);
    expect(await screen.findByText('Ready')).toBeInTheDocument();
    expect(screen.queryByTestId('survey-model-change-placement-m1')).not.toBeInTheDocument();
  });

  it('offers a suggestion to nobody who may not write the cave, but still says what was found', async () => {
    models = [model({ format: 'lox', status: 'failed', suggestedSourceEpsg: 32635, suggestedOffByKm: 0.2 })];
    show(false);

    expect(await screen.findByText(/Read as EPSG:32635/)).toBeInTheDocument();
    expect(screen.queryByTestId('survey-model-use-suggestion-m1')).not.toBeInTheDocument();
  });

  it('says how much passage has no measured size, and offers to draw it at an estimated one', async () => {
    models = [model({ format: 'lox', unsizedPassageM: 2853, unsizedLegCount: 412, estimatedLegCount: 0 })];
    show();

    expect(
      await screen.findByText(/^2\.9 km of passage \(legs: 412\) has no measured size/),
    ).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /Draw at an estimated size/ }));

    // The warning comes first and is not optional reading.
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByTestId('survey-model-estimated-warning').textContent).toMatch(
      /These passage sizes are not real/,
    );
    expect(within(dialog).getByRole('switch')).toBeChecked();
    expect(within(dialog).getByLabelText('Diameter')).toHaveValue('1.0');

    fireEvent.click(within(dialog).getByRole('button', { name: 'Read again with these settings' }));
    await waitFor(() =>
      expect(estimatedMutate).toHaveBeenCalledWith({
        id: 'm1',
        caveId: 'c1',
        estimated: { enabled: true, diameterM: 1, color: '#e8833a' },
      }),
    );
  });

  it('warns on the row that passages drawn at an estimated size were not measured', async () => {
    models = [
      model({
        format: 'lox',
        estimatePassages: true,
        estimatedPassageDiameterM: 1.5,
        unsizedPassageM: 2853,
        unsizedLegCount: 412,
        estimatedLegCount: 412,
      }),
    ];
    show();

    expect(
      await screen.findByText(/^Not measured: 412 legs are drawn at an estimated size of 1\.5 m/),
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Estimated passages/ })).toBeInTheDocument();
  });

  it('says nothing about estimates for a survey whose every passage has a size, or to a reader', async () => {
    models = [model({ format: 'lox', unsizedPassageM: 0, unsizedLegCount: 0, estimatedLegCount: 0 })];
    show();
    expect(await screen.findByText('Ready')).toBeInTheDocument();
    expect(screen.queryByTestId('survey-model-estimated-note-m1')).not.toBeInTheDocument();

    cleanup();
    models = [model({ format: 'lox', unsizedPassageM: 90, unsizedLegCount: 1, estimatedLegCount: 0 })];
    show(false);
    expect(await screen.findByText(/^90 m of passage/)).toBeInTheDocument();
    expect(screen.queryByTestId('survey-model-estimate-m1')).not.toBeInTheDocument();
  });

  it('stops asking once nothing is left to wait for', () => {
    // A conversion in flight is watched closely; a settled list falls back to the slow refresh
    // that keeps the signed URLs on it alive, and never to the fast one.
    expect(surveyModelPollInterval([model({ status: 'pending' })])).toBe(2000);
    expect(surveyModelPollInterval([model({ status: 'processing' })])).toBe(2000);
    expect(surveyModelPollInterval([model({ status: 'ready' })])).toBe(8 * 60_000);
    expect(surveyModelPollInterval([model({ status: 'failed' })])).toBe(8 * 60_000);
    // A model being read again stays ready, and its row is still about to change by itself.
    expect(surveyModelPollInterval([model({ status: 'ready', readingAgain: true })])).toBe(2000);
    expect(surveyModelPollInterval([model({ status: 'ready', readingAgain: false })])).toBe(8 * 60_000);
    expect(surveyModelPollInterval([model({ status: 'ready' }), model({ status: 'processing' })]))
      .toBe(2000);
    expect(surveyModelPollInterval(undefined)).toBe(8 * 60_000);
  });
});

describe('uploading a survey model', () => {
  it("offers the cave's entrance as the origin when the position held is the true one", async () => {
    show();
    await openUpload('walls.stl');

    expect(screen.getByLabelText('Longitude of the origin')).toHaveValue('25.20912');
    expect(screen.getByLabelText('Latitude of the origin')).toHaveValue('45.51944');
    expect(screen.getByText(/Filled in from this cave's main entrance/)).toBeInTheDocument();
  });

  it('offers nothing when the position it holds is deliberately blurred, and says why', async () => {
    // The cave is protected and this account was never granted exact location: what the list
    // carries is an obfuscated point, and seeding the form with it would anchor the walls at a
    // position nobody chose while looking like a successful upload.
    summary = summaryWith(false);
    show();
    await openUpload('walls.stl');

    expect(screen.getByLabelText('Longitude of the origin')).toHaveValue('');
    expect(screen.getByLabelText('Latitude of the origin')).toHaveValue('');
    expect(screen.getByText(/deliberately approximate/)).toBeInTheDocument();
  });

  it('says a cave has no entrance position rather than accusing it of being blurred', async () => {
    // The account can see exact locations and the cave is not protected: there is simply no
    // entrance geometry on record yet. Telling this uploader their own cave is being obfuscated
    // from them would be false, and would send them asking about a rule that is not in force.
    summary = { ...summaryWith(true), mainEntrance: null } as unknown as CaveSummary;
    show();
    await openUpload('walls.stl');

    expect(screen.getByText(/No entrance position is recorded/)).toBeInTheDocument();
    expect(screen.queryByText(/deliberately approximate/)).not.toBeInTheDocument();
  });

  it('says the same to an account that would be shown a blurred one, where there is none to blur', async () => {
    summary = { ...summaryWith(false), mainEntrance: null } as unknown as CaveSummary;
    show();
    await openUpload('walls.stl');

    expect(screen.getByText(/No entrance position is recorded/)).toBeInTheDocument();
    expect(screen.queryByText(/deliberately approximate/)).not.toBeInTheDocument();
  });

  it('claims nothing about the position while the cave summary is still on its way', async () => {
    summary = undefined;
    show();
    await openUpload('walls.stl');

    // Neither statement is true yet, and one of them is an accusation.
    expect(screen.queryByText(/deliberately approximate/)).not.toBeInTheDocument();
    expect(screen.queryByText(/No entrance position is recorded/)).not.toBeInTheDocument();
    expect(screen.queryByText(/Filled in from this cave's main entrance/)).not.toBeInTheDocument();
  });

  it('fills the origin in when the cave summary answers after the form is already up', async () => {
    // Initial values are read once, when the form mounts. A summary that lands afterwards used to
    // leave the note saying the fields were filled in over two empty required ones.
    summary = undefined;
    const view = show();
    await openUpload('walls.stl');
    expect(screen.getByLabelText('Longitude of the origin')).toHaveValue('');

    summary = summaryWith(true);
    view.rerender(
      <MemoryRouter>
        <App>
          <SurveyModelSection caveId="c1" canEdit />
        </App>
      </MemoryRouter>,
    );

    await waitFor(() =>
      expect(screen.getByLabelText('Longitude of the origin')).toHaveValue('25.20912'),
    );
    expect(screen.getByText(/Filled in from this cave's main entrance/)).toBeInTheDocument();
  });

  it('offers to make a new line plot the current one only where another line plot is current', async () => {
    // The cave's walls are current and no line plot is: a .3d arrives as the current line plot on
    // its own, so there is nothing to ask.
    models = [model({ id: 'walls', name: 'Grind walls', format: 'stl', isCurrent: true })];
    const view = show();
    await openUpload('cave.3d');
    expect(screen.queryByTestId('survey-model-take-over')).not.toBeInTheDocument();
    view.unmount();

    models = [
      model({ id: 'walls', name: 'Grind walls', format: 'stl', isCurrent: true }),
      model({ id: 'plot', name: 'Grind 2024', format: 'survex3d', isCurrent: true, meshUrl: null }),
    ];
    show();
    await openUpload('cave.3d');
    expect(screen.getByText(/the current line plot once it has been read, instead of “Grind 2024”/)).toBeInTheDocument();
    expect(screen.getByTestId('survey-model-take-over')).not.toBeChecked();
  });

  it('does not ask a new line plot to take over unless that was ticked', async () => {
    models = [model({ id: 'plot', name: 'Grind 2024', format: 'survex3d', isCurrent: true, meshUrl: null })];
    show();
    await openUpload('cave.3d');

    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: /^Upload model$/ }));
    await waitFor(() => expect(uploadMutate).toHaveBeenCalledTimes(1));
    expect(uploadMutate.mock.calls[0][0].makeCurrent).toBe(false);
    expect(await screen.findByText('Model uploaded')).toBeInTheDocument();
  });

  it('asks a new line plot to take over when that was ticked, and says when it will', async () => {
    models = [model({ id: 'plot', name: 'Grind 2024', format: 'survex3d', isCurrent: true, meshUrl: null })];
    show();
    await openUpload('cave-corrected.3d');

    fireEvent.click(screen.getByTestId('survey-model-take-over'));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: /^Upload model$/ }));
    await waitFor(() => expect(uploadMutate).toHaveBeenCalledTimes(1));
    expect(uploadMutate.mock.calls[0][0].makeCurrent).toBe(true);
    expect(await screen.findByText(/It becomes the current one once it has been read/)).toBeInTheDocument();
  });

  it('forgets the tick when another file is chosen, so walls are never taken over by a tick given for a plot', async () => {
    models = [
      model({ id: 'walls', name: 'Grind walls', format: 'stl', isCurrent: true }),
      model({ id: 'plot', name: 'Grind 2024', format: 'survex3d', isCurrent: true, meshUrl: null }),
    ];
    show();
    await openUpload('cave.3d');
    fireEvent.click(screen.getByTestId('survey-model-take-over'));
    expect(screen.getByTestId('survey-model-take-over')).toBeChecked();

    chooseFile('walls-corrected.stl');
    await screen.findByText('walls-corrected.stl');
    expect(screen.getByText(/the current walls once they have been converted, instead of “Grind walls”/)).toBeInTheDocument();
    expect(screen.getByTestId('survey-model-take-over')).not.toBeChecked();
  });

  it('asks a Therion plot where it sits, because that format never says so itself', async () => {
    // The plot is now read into stations and shots rather than only drawn, and a .lox has no field
    // for a coordinate system anywhere in it. Uploaded without a position it is not placed
    // approximately — it fails, and no screen afterwards can supply what was never asked for.
    show();
    await openUpload('cave.lox');

    expect(screen.getByText('Where this survey sits in the world')).toBeInTheDocument();
    expect(screen.getByLabelText('Longitude of the origin')).toHaveValue('25.20912');

    fireEvent.change(screen.getByLabelText("Altitude of the file's zero level (m)"), {
      target: { value: '1200' },
    });
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: /^Upload model$/ }));
    await waitFor(() => expect(uploadMutate).toHaveBeenCalled());
    expect(uploadMutate.mock.calls[0][0].declaration).toEqual({
      originHeightM: 1200,
      originLongitude: 25.209_12,
      originLatitude: 45.519_44,
    });
  });

  it('will not send a Therion plot with nothing to place it by', async () => {
    summary = { ...summaryWith(true), mainEntrance: null } as unknown as CaveSummary;
    show();
    await openUpload('cave.lox');

    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: /^Upload model$/ }));

    // Both halves of the position are named, because both are missing.
    expect(await screen.findAllByText(/needs the position its zero point sits at/)).toHaveLength(2);
    expect(uploadMutate).not.toHaveBeenCalled();
  });

  it('nudges for the zero level altitude of a Survex plot given none, without demanding it', async () => {
    // Accepted without it, but then its heights are relative to its own zero point and the
    // analyses that compare them with sea level refuse, so the form says so while it is empty.
    show();
    await openUpload('cave.3d');

    expect(screen.getByText(/overburden, spring levels and the vertical gap/)).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText("Altitude of the file's zero level (m)"), {
      target: { value: '1200' },
    });
    await waitFor(() =>
      expect(screen.queryByText(/overburden, spring levels and the vertical gap/)).toBeNull(),
    );
  });

  it('offers a Survex plot the same questions and demands none of them', async () => {
    // A .3d states its own coordinate system only when the survey was compiled with one, and which
    // it is cannot be told from out here. So the fields are there for the export that says nothing,
    // and an upload is never refused for failing to repeat what the file already states.
    summary = { ...summaryWith(true), mainEntrance: null } as unknown as CaveSummary;
    show();
    await openUpload('cave.3d');

    expect(screen.getByText('Where this survey sits in the world')).toBeInTheDocument();
    expect(screen.getByLabelText('Longitude of the origin')).toHaveValue('');

    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: /^Upload model$/ }));
    await waitFor(() => expect(uploadMutate).toHaveBeenCalled());
    expect(uploadMutate.mock.calls[0][0]).toMatchObject({ caveId: 'c1' });
  });

  it('sends the declaration a mesh needs, and only the half that was answered', async () => {
    show();
    await openUpload('walls.stl');
    fireEvent.change(screen.getByLabelText("Altitude of the file's zero level (m)"), {
      target: { value: '1100' },
    });

    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: /^Upload model$/ }));
    await waitFor(() => expect(uploadMutate).toHaveBeenCalled());
    expect(uploadMutate.mock.calls[0][0].declaration).toEqual({
      originHeightM: 1100,
      originLongitude: 25.209_12,
      originLatitude: 45.519_44,
    });
  });

  it('sends a projected file its code and no position, which the file itself already answers', async () => {
    show();
    await openUpload('walls.stl');
    fireEvent.click(screen.getByRole('radio', { name: /A projected coordinate system/ }));
    fireEvent.change(await screen.findByLabelText('EPSG code'), { target: { value: '32635' } });
    fireEvent.change(screen.getByLabelText("Altitude of the file's zero level (m)"), {
      target: { value: '1100' },
    });

    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: /^Upload model$/ }));
    await waitFor(() => expect(uploadMutate).toHaveBeenCalled());
    expect(uploadMutate.mock.calls[0][0].declaration).toEqual({
      originHeightM: 1100,
      sourceEpsg: 32635,
    });
  });

  it('will not send a mesh with nothing to place it by', async () => {
    show();
    await openUpload('walls.stl');
    // Every field the server needs, minus the altitude nothing in the file can supply.
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: /^Upload model$/ }));

    expect(
      await screen.findByText(/Give the altitude, in metres, that the file's zero level sits at/),
    ).toBeInTheDocument();
    expect(uploadMutate).not.toHaveBeenCalled();
  });

  it.each([
    ['survey_model.format_unsupported', /Upload a Therion .lox/],
    ['survey_model.size_invalid', /larger than 100 MB/],
    ['survey_model.crs_invalid', /as an EPSG code/],
    ['survey_model.height_invalid', /Give the altitude, in metres/],
    ['survey_model.origin_invalid', /needs the position its zero point sits at/],
    ['survey_model.not_found', /survey model no longer exists/],
    ['cave.not_found', /cave no longer exists/],
    ['acl.forbidden', /not allowed to change/],
  ])('turns %s into a sentence somebody can act on', async (code, expected) => {
    // A .3d, because these are about what the server's refusals are turned into and the upload has
    // to reach the server to be refused. It is the one format this screen demands nothing of.
    uploadMutate.mockRejectedValue(new ApiError(400, code, 'server wording'));
    show();
    await openUpload('cave.3d');

    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: /^Upload model$/ }));
    expect(await screen.findByText(expected)).toBeInTheDocument();
  });

  /**
   * A refusal that has to carry a way out of itself.
   *
   * Deleting a survey a party is being followed on is refused, rightly — the watch would stay
   * armed over a drawing that is gone. But "close that watch" is an instruction only to somebody
   * who can find the watch, and an armed watch stays armed until a person ends it, so this
   * refusal is routinely about a trip nobody is thinking about any more. Told which trip, the
   * person deleting goes and closes it; told nothing, they are holding a survey that cannot be
   * deleted and an instruction they cannot carry out.
   */
  it('names the trip whose watch is in the way of a delete, where the server named it', async () => {
    models = [model()];
    deleteMutate.mockRejectedValue(
      new ApiError(409, 'survey_model.tracking_armed', 'server wording', {
        code: 'survey_model.tracking_armed',
        armedTrips: 'Digging weekend',
      }),
    );
    show();
    await screen.findByText('Grind walls');

    fireEvent.click(screen.getByRole('button', { name: 'Delete' }));
    fireEvent.click(await screen.findByRole('button', { name: 'OK' }));

    expect(await screen.findByText(/Digging weekend/)).toBeInTheDocument();
  });

  it('says who can end a watch on a trip this account cannot read', async () => {
    // The other situation, and a different sentence rather than a different phrasing: naming the
    // trip would tell somebody who may write this cave's surveys which trips exist, so what is
    // said instead is who can end it — and a full administrator reads every trip, which is what
    // keeps the survey deletable at all.
    models = [model()];
    deleteMutate.mockRejectedValue(
      new ApiError(409, 'survey_model.tracking_armed', 'server wording', {
        code: 'survey_model.tracking_armed',
        armedTrips: '',
      }),
    );
    show();
    await screen.findByText('Grind walls');

    fireEvent.click(screen.getByRole('button', { name: 'Delete' }));
    fireEvent.click(await screen.findByRole('button', { name: 'OK' }));

    expect(await screen.findByText(/administrator, who can read every trip/)).toBeInTheDocument();
  });

  it('falls back to a general failure for a refusal nobody has wording for', async () => {
    // A paraphrase of an unknown code would be a guess presented as an explanation.
    uploadMutate.mockRejectedValue(new ApiError(500, 'something.nobody.wrote'));
    show();
    await openUpload('cave.3d');

    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: /^Upload model$/ }));
    expect(await screen.findByText('Upload failed')).toBeInTheDocument();
  });
});

describe('a read of the list that did not land', () => {
  afterEach(() => {
    failedRead.on = false;
    failedRead.refetch.mockReset();
  });

  it('says the read failed and offers Retry, rather than saying there is nothing', () => {
    failedRead.on = true;
    show();
    expect(screen.getByTestId('survey-models-load-failed')).toBeTruthy();
    expect(screen.queryByText(i18n.t('surveyModels.empty'))).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: i18n.t('common.retry') }));
    expect(failedRead.refetch).toHaveBeenCalledTimes(1);
  });

  it('offers no upload under a list that was never read', () => {
    failedRead.on = true;
    show(true);
    expect(screen.queryByText(i18n.t('surveyModels.upload'))).toBeNull();
  });
});
