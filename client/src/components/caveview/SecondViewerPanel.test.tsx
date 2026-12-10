// SPDX-License-Identifier: AGPL-3.0-or-later
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import type { SurveyModelInfo } from '../../api/hooks.ts';
import type { Controller, ControllerEvents, LoadedInfo, MountOptions, ReadyInfo } from '../../caveview/lochviewer';
import { SECOND_VIEWER_DECLARED } from '../../caveview/secondViewerRelease.ts';
import { forgetSurveyFiles } from '../../caveview/surveyFileDownload.ts';
import { useUiPrefsStore } from '../../stores/uiPrefsStore.ts';
import { afterRejectionsAreReported } from '../../testEventLoop.ts';
import type { CaveViewFocusRequest } from './CaveViewPanel.tsx';

// The library itself is mocked at the seam: what is tested here is what this panel does with it.
const loadDankezCaveView = vi.hoisted(() => vi.fn());
vi.mock('../../caveview/loadDankezCaveView.ts', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../caveview/loadDankezCaveView.ts')>()),
  loadDankezCaveView,
}));
// Which formats' names may be stored is the browser test's to decide; here `.3d` is agreed and
// `.plt` is not, whatever that list says today.
vi.mock('../../caveview/secondViewerRelease.ts', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../caveview/secondViewerRelease.ts')>()),
  FORMATS_WITH_AGREED_NAMES: new Set(['.3d']),
}));

import SecondViewerPanel, { type SecondViewerPanelProps } from './SecondViewerPanel.tsx';

const MODEL = {
  id: 'model-1',
  name: 'P8_Master',
  format: 'survex3d',
  modelUrl: 'http://files.local/files/model-1/content?token=secret',
} as unknown as SurveyModelInfo;

const READY: ReadyInfo = {
  api: 1,
  viewer: 'dankez-caveview',
  version: '2.5.15+test',
  build: {
    release: 'v2.5.15-slx.11',
    version: '2.5.15',
    commit: null,
    commitDate: null,
    repository: 'github.com/apgeo/CaveView.js',
    branch: 'modernized/component',
    upstream: { name: 'LochViewer', repository: 'github.com/dankez/CaveView.js', branch: 'main', version: '2.5.15', commit: '96601a9f', date: '2026-10-27' },
    origin: { name: 'CaveView.js', repository: 'github.com/aardgoose/CaveView.js' },
  },
  capabilities: SECOND_VIEWER_DECLARED.capabilities,
  options: SECOND_VIEWER_DECLARED.options,
  formats: {},
  languages: ['en', 'sk', 'fr', 'de', 'ro'],
  shadings: ['single', 'height'],
} as ReadyInfo;

const LOADED: LoadedInfo = {
  openId: 1,
  name: 'P8_Master.3d',
  format: '.3d',
  stations: 12,
  segments: 30,
  stationRefs: true,
  surveyTree: true,
  layers: [],
  bounds: { min: { x: 0, y: 0, z: 0 }, max: { x: 1, y: 1, z: 1 } },
};

/** What a call of the library fails with: an error carrying one of its codes. */
const refused = (code: string) => Object.assign(new Error(code), { code });

/** A viewer as the library would answer it, whose events and answers the test decides. */
function fakeViewer(ready: ReadyInfo = READY) {
  const listeners = new Map<string, Set<(event: unknown) => void>>();
  let answerOpen!: { resolve: (loaded: LoadedInfo) => void; reject: (error: unknown) => void };
  const controller = {
    on: vi.fn((type: string, listener: (event: unknown) => void) => {
      const set = listeners.get(type) ?? new Set();
      set.add(listener);
      listeners.set(type, set);
      return () => set.delete(listener);
    }),
    whenReady: vi.fn(async () => ready),
    open: vi.fn(
      (_file: { name: string; bytes: ArrayBuffer | Uint8Array }) =>
        new Promise<LoadedInfo>((resolve, reject) => {
          answerOpen = { resolve, reject };
        }),
    ),
    getStations: vi.fn(() => [
      { ref: 'p8.a.1', path: ['p8', 'a', '1'], name: '1', x: 1, y: 2, z: 3 },
      { ref: 'p8.a.2', path: ['p8', 'a', '2'], name: '2', x: 4, y: 5, z: 6 },
    ]),
    focusStation: vi.fn(async () => ({})),
    focusSurvey: vi.fn(async () => ({})),
    markStation: vi.fn(() => true),
    clearMark: vi.fn(),
    getCamera: vi.fn((): unknown => null),
    getOptions: vi.fn(() => ({ legs: true, shading: 'single' })),
    setChrome: vi.fn(),
    setOptions: vi.fn(() => ({ ignored: [] })),
    setLanguage: vi.fn(),
    setTheme: vi.fn(),
    resize: vi.fn(),
    destroy: vi.fn(() => listeners.clear()),
  };
  const mount = vi.fn((_element: HTMLElement, _options?: MountOptions) => controller as unknown as Controller);
  const emit = <K extends keyof ControllerEvents>(type: K, event: ControllerEvents[K]) =>
    act(() => {
      listeners.get(type)?.forEach((listener) => listener(event));
    });
  const answer = {
    loaded: (loaded: LoadedInfo = LOADED) => act(async () => answerOpen.resolve(loaded)),
    failed: (code: string) => act(async () => answerOpen.reject(refused(code))),
  };
  return { controller, mount, emit, answer };
}

let resized: (() => void) | null = null;

beforeEach(() => {
  resized = null;
  vi.stubGlobal(
    'ResizeObserver',
    class {
      constructor(callback: () => void) {
        resized = callback;
      }
      observe() {}
      disconnect() {}
    },
  );
});

afterEach(async () => {
  cleanup();
  forgetSurveyFiles();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  loadDankezCaveView.mockReset();
  useUiPrefsStore.setState({ modelLabelScale: undefined });
  await i18n.changeLanguage('en');
});

function show(
  props: Partial<SecondViewerPanelProps> = {},
  viewer = fakeViewer(),
  answer: () => Promise<Response> = async () => new Response(new Uint8Array([1, 2, 3, 4])),
) {
  const fetchMock = vi.fn((_input: RequestInfo | URL, _init?: RequestInit) => answer());
  vi.stubGlobal('fetch', fetchMock);
  loadDankezCaveView.mockResolvedValue({ API_VERSION: 1, mount: viewer.mount });
  const all: SecondViewerPanelProps = {
    model: MODEL,
    height: '300px',
    place: 'modelWindow',
    onUnusable: vi.fn(),
    ...props,
  };
  const view = render(
    <App>
      <SecondViewerPanel {...all} />
    </App>,
  );
  return { ...viewer, fetchMock, view, props: all };
}

const status = () => screen.getByTestId('second-viewer');

describe('SecondViewerPanel', () => {
  it('mounts the viewer in its own element as the place asks, and hands it the bytes it read', async () => {
    const { mount, controller, fetchMock } = show({ toolbar: true, stationCard: true });

    await waitFor(() => expect(controller.open).toHaveBeenCalled());
    const [element, options] = mount.mock.calls[0];
    expect(element).toBe(screen.getByTestId('second-viewer-library'));
    expect(element.style.height).toBe('300px');
    expect(options).toMatchObject({
      chrome: 'compact',
      toolbarPlacement: 'top',
      fileControls: false,
      fullscreen: 'host',
      stationPopup: true,
      theme: 'light',
    });

    // Read here, by the signed address; the viewer is handed a name and bytes, never the address.
    expect(fetchMock.mock.calls[0][0]).toBe(MODEL.modelUrl);
    const [file] = controller.open.mock.calls[0];
    expect(file.name).toBe('P8_Master.3d');
    expect(file.bytes.byteLength).toBe(4);
    expect(JSON.stringify(options)).not.toContain('secret');
    expect(element.outerHTML).not.toContain('secret');
    expect(status()).toHaveAttribute('data-status', 'loading');
  });

  it('shows the 3D view alone without a toolbar, and no station card unless asked', async () => {
    const { mount, controller } = show({ place: 'mapPane' });
    await waitFor(() => expect(controller.open).toHaveBeenCalled());
    expect(mount.mock.calls[0][1]).toMatchObject({ chrome: 'none', stationPopup: false });
  });

  it('gives a viewer that cannot do what the place cannot do without straight back, and tells the place', async () => {
    const lacking = { ...READY, capabilities: READY.capabilities.filter((name) => name !== 'focus') };
    const { controller, props } = show({ place: 'modelWindow' }, fakeViewer(lacking));

    await waitFor(() => expect(props.onUnusable).toHaveBeenCalledTimes(1));
    expect(controller.destroy).toHaveBeenCalledTimes(1);
    expect(controller.open).not.toHaveBeenCalled();
  });

  it('lists the stations of the loaded file, and takes the list back as another load starts and as it goes', async () => {
    const onStationsLoaded = vi.fn();
    const { controller, answer, view } = show({ onStationsLoaded });
    await waitFor(() => expect(controller.open).toHaveBeenCalled());
    expect(onStationsLoaded).toHaveBeenLastCalledWith([]);

    await answer.loaded();
    expect(status()).toHaveAttribute('data-status', 'loaded');
    expect(status()).toHaveAttribute('data-stations', '12');
    expect(onStationsLoaded).toHaveBeenLastCalledWith(['p8.a.1', 'p8.a.2']);

    view.unmount();
    expect(onStationsLoaded).toHaveBeenLastCalledWith([]);
    expect(controller.destroy).toHaveBeenCalledTimes(1);
  });

  it('turns a click on a station, a leg and an entrance into what the place asked to be told', async () => {
    const onPartPick = vi.fn();
    const onEntrancePick = vi.fn();
    const { controller, answer, emit } = show({ place: 'popOutWindow', onPartPick, onEntrancePick });
    await waitFor(() => expect(controller.open).toHaveBeenCalled());
    await answer.loaded();

    emit('station', { ref: 'p8.a.1', path: ['p8', 'a', '1'], name: '1', x: 0, y: 0, z: 0, pointer: 'mouse' });
    expect(onPartPick).toHaveBeenLastCalledWith({ anchorKind: 'modelStation', anchor: { station: 'p8.a.1' }, label: 'p8.a.1' });
    emit('leg', { from: 'p8.a.1', to: 'p8.a.2', fromPath: ['p8', 'a', '1'], toPath: ['p8', 'a', '2'], survey: 'p8.a', surveyPath: ['p8', 'a'], pointer: 'mouse' });
    expect(onPartPick).toHaveBeenLastCalledWith({
      anchorKind: 'modelStationRange',
      anchor: { fromStation: 'p8.a.1', toStation: 'p8.a.2' },
      label: '1 → 2',
    });
    emit('entrance', { ref: 'p8.a.1', path: ['p8', 'a', '1'], label: 'Main entrance', x: 0, y: 0, z: 0, pointer: 'mouse' });
    expect(onEntrancePick).toHaveBeenLastCalledWith('Main entrance');
  });

  it('shows a file whose names cannot be stored, picks nothing in it, and says what the place does without', async () => {
    const onPartPick = vi.fn();
    const onLostChange = vi.fn();
    const onStationsLoaded = vi.fn();
    const { controller, answer, emit } = show({ onPartPick, onLostChange, onStationsLoaded });
    await waitFor(() => expect(controller.open).toHaveBeenCalled());
    await answer.loaded({ ...LOADED, name: 'cave.plt', format: '.plt' });

    expect(status()).toHaveAttribute('data-status', 'loaded');
    expect(onLostChange).toHaveBeenLastCalledWith(expect.arrayContaining(['stationPick', 'focus', 'stationList']));
    expect(onStationsLoaded).toHaveBeenLastCalledWith([]);
    emit('station', { ref: 'p8.a.1', path: ['p8', 'a', '1'], name: '1', x: 0, y: 0, z: 0, pointer: 'mouse' });
    expect(onPartPick).not.toHaveBeenCalled();
  });

  it('names the station last clicked under the model where the place asks it to', async () => {
    const { controller, answer, emit } = show({ place: 'uploadResult', reportStation: true });
    await waitFor(() => expect(controller.open).toHaveBeenCalled());
    expect(screen.getByTestId('second-viewer-status')).toHaveTextContent(i18n.t('caveview.viewer.sending'));
    await answer.loaded();
    expect(screen.getByTestId('second-viewer-status')).toHaveTextContent('Stations loaded: 12');
    emit('station', { ref: 'p8.a.1', path: ['p8', 'a', '1'], name: '1', x: 0, y: 0, z: 0, pointer: 'mouse' });
    expect(screen.getByTestId('second-viewer-status')).toHaveTextContent('Station clicked: 1');
  });

  it('words a file the viewer could not read, and a viewer that broke afterwards, in its own sentences', async () => {
    const { controller, answer, emit } = show();
    await waitFor(() => expect(controller.open).toHaveBeenCalled());

    await answer.failed('unreadable');
    expect(status()).toHaveAttribute('data-status', 'failed');
    expect(screen.getByTestId('second-viewer-error')).toHaveTextContent(i18n.t('caveview.loadFailed.unreadable'));

    // Tried again: a new viewer, which loads; then loses its drawing context.
    const next = fakeViewer();
    loadDankezCaveView.mockResolvedValue({ API_VERSION: 1, mount: next.mount });
    fireEvent.click(screen.getByTestId('second-viewer-retry'));
    await waitFor(() => expect(next.controller.open).toHaveBeenCalled());
    await next.answer.loaded();
    expect(status()).toHaveAttribute('data-status', 'loaded');
    await next.emit('error', { code: 'context_lost' });
    expect(status()).toHaveAttribute('data-status', 'failed');
    expect(screen.getByTestId('second-viewer-error')).toHaveTextContent(i18n.t('caveview.loadFailed.viewer'));
    void emit;
  });

  it('says nothing of an open that a newer one replaced', async () => {
    const { controller, answer } = show();
    await waitFor(() => expect(controller.open).toHaveBeenCalled());

    await answer.failed('superseded');
    await afterRejectionsAreReported();
    expect(status()).toHaveAttribute('data-status', 'loading');
  });

  it('says the viewer could not be loaded, and loads it again when asked to try again', async () => {
    const viewer = fakeViewer();
    vi.stubGlobal('fetch', vi.fn(async () => new Response(new Uint8Array([1]))));
    loadDankezCaveView.mockRejectedValueOnce(new Error('failed to load')).mockResolvedValue({ API_VERSION: 1, mount: viewer.mount });
    render(
      <App>
        <SecondViewerPanel model={MODEL} height="300px" place="uploadResult" onUnusable={vi.fn()} />
      </App>,
    );

    expect(await screen.findByText(i18n.t('caveview.loadFailed.viewer'))).toBeInTheDocument();
    expect(viewer.mount).not.toHaveBeenCalled();
    fireEvent.click(screen.getByTestId('second-viewer-retry'));
    await waitFor(() => expect(viewer.controller.open).toHaveBeenCalled());
    expect(viewer.mount).toHaveBeenCalledTimes(1);
  });

  it('ends a viewer that was still starting without ever opening anything in it', async () => {
    const viewer = fakeViewer();
    let start!: (ready: ReadyInfo) => void;
    viewer.controller.whenReady.mockReturnValue(new Promise((resolve) => (start = resolve)));
    const { view } = show({}, viewer);
    await waitFor(() => expect(viewer.mount).toHaveBeenCalled());
    view.unmount();
    expect(viewer.controller.destroy).toHaveBeenCalledTimes(1);
    await act(async () => start(READY));
    expect(viewer.controller.open).not.toHaveBeenCalled();
  });

  it('follows the reader\'s language, the application\'s light or dark, and the size of station names', async () => {
    const { controller, answer, mount } = show({ toolbar: true });
    await waitFor(() => expect(controller.open).toHaveBeenCalled());
    await answer.loaded();
    expect(mount.mock.calls[0][1]?.view).toEqual({ stationLabelScale: 1 });

    await act(() => i18n.changeLanguage('ro'));
    expect(controller.setLanguage).toHaveBeenLastCalledWith('ro');
    await act(async () => useUiPrefsStore.setState({ appearance: { ...useUiPrefsStore.getState().appearance, theme: 'dark' } }));
    expect(controller.setTheme).toHaveBeenLastCalledWith('dark');
    await act(async () => useUiPrefsStore.getState().setModelLabelScale(1.5));
    expect(controller.setOptions).toHaveBeenLastCalledWith({ stationLabelScale: 1.5 });
    expect(screen.getByTestId('caveview-label-scale')).toBeInTheDocument();
    await act(async () => useUiPrefsStore.setState({ appearance: { ...useUiPrefsStore.getState().appearance, theme: 'light' } }));
  });

  it('flies to a part a place asks for, once per request, and says when the model does not hold it', async () => {
    const onSettled = vi.fn();
    const viewer = fakeViewer();
    const { rerender } = show({}, viewer).view;
    await waitFor(() => expect(viewer.controller.open).toHaveBeenCalled());
    await viewer.answer.loaded();

    const request: CaveViewFocusRequest = { kind: 'station', ref: 'p8.a.1', onSettled };
    const props = { model: MODEL, height: '300px', place: 'modelWindow' as const, onUnusable: vi.fn() };
    rerender(
      <App>
        <SecondViewerPanel {...props} focusRequest={request} />
      </App>,
    );
    await waitFor(() => expect(onSettled).toHaveBeenCalledWith(true));
    expect(viewer.controller.focusStation).toHaveBeenCalledWith('p8.a.1', { mark: true });

    viewer.controller.focusStation.mockRejectedValueOnce(refused('not_found'));
    rerender(
      <App>
        <SecondViewerPanel {...props} focusRequest={{ kind: 'station', ref: 'p8.nowhere', onSettled }} />
      </App>,
    );
    await waitFor(() => expect(onSettled).toHaveBeenLastCalledWith(false));
    expect(screen.getByTestId('caveview-missing-part')).toHaveTextContent(i18n.t('caveview.notInThisModel'));
    expect(viewer.controller.focusStation).toHaveBeenCalledTimes(2);
  });

  it('asks the page for the whole screen inside the reader\'s press, for the element holding the viewer', async () => {
    const { controller, answer, emit } = show({ toolbar: true });
    await waitFor(() => expect(controller.open).toHaveBeenCalled());
    await answer.loaded();
    const wrapper = status();
    const requestFullscreen = vi.fn(async () => {});
    Object.assign(wrapper, { requestFullscreen });

    // Asked for without `requested`, the state is the screen's own news, not a request.
    await emit('fullscreen', { on: true });
    expect(requestFullscreen).not.toHaveBeenCalled();
    await emit('fullscreen', { on: true, requested: true });
    expect(requestFullscreen).toHaveBeenCalledTimes(1);
  });

  it('tells the viewer when its element changes size', async () => {
    const { controller, answer } = show();
    await waitFor(() => expect(controller.open).toHaveBeenCalled());
    await answer.loaded();
    resized!();
    expect(controller.resize).toHaveBeenCalledTimes(1);
  });

  it('hears nothing from a viewer after the panel went', async () => {
    const onStationsLoaded = vi.fn();
    const { controller, answer, view } = show({ onStationsLoaded });
    await waitFor(() => expect(controller.open).toHaveBeenCalled());
    view.unmount();
    expect(controller.destroy).toHaveBeenCalledTimes(1);
    await answer.loaded();
    await afterRejectionsAreReported();
    expect(onStationsLoaded).not.toHaveBeenCalledWith(['p8.a.1', 'p8.a.2']);
  });

  it('puts the control for the whole interface on the strip where the place opens the window, and opens it inside the press', async () => {
    const open = vi.spyOn(window, 'open').mockReturnValue(null);
    const { mount, controller, answer, emit } = show({ toolbar: true, fullView: { source: { kind: 'model', id: 'model-1' } } });
    await waitFor(() => expect(controller.open).toHaveBeenCalled());
    expect(mount.mock.calls[0][1]).toMatchObject({ chrome: 'compact', fullInterface: 'host' });
    await answer.loaded();

    const camera = { azimuth: 0.5, polar: 1, zoom: 2, target: { x: 1, y: 2, z: 3 }, projection: 'perspective' as const };
    // Nothing awaited between the press and the window: a browser opens one only inside the press.
    void emit('fullInterface', { camera, mark: null, options: { legs: true } as never, shading: 'single' });
    expect(open).toHaveBeenCalledTimes(1);
    expect(open.mock.calls[0][0]).toBe('/survey-viewer/model/model-1');
  });

  it('offers no window where the place does not ask for one', async () => {
    const open = vi.spyOn(window, 'open').mockReturnValue(null);
    const { mount, controller, answer, emit } = show({ toolbar: true });
    await waitFor(() => expect(controller.open).toHaveBeenCalled());
    expect(mount.mock.calls[0][1]).not.toHaveProperty('fullInterface');
    await answer.loaded();
    void emit('fullInterface', { camera: null, mark: null, options: {} as never, shading: 'single' });
    expect(open).not.toHaveBeenCalled();
  });

  it('hands a place without a strip a way to open the window from where the reader is, and takes it back as the viewer goes', async () => {
    const open = vi.spyOn(window, 'open').mockReturnValue(null);
    const onOffer = vi.fn();
    const { mount, controller, answer, view } = show({
      place: 'mapPane',
      fullView: { source: { kind: 'model', id: 'model-1' }, onOffer },
    });
    await waitFor(() => expect(controller.open).toHaveBeenCalled());
    expect(mount.mock.calls[0][1]).not.toHaveProperty('fullInterface');
    expect(onOffer).not.toHaveBeenCalledWith(expect.objectContaining({ open: expect.any(Function) }));
    await answer.loaded();
    await waitFor(() => expect(onOffer).toHaveBeenLastCalledWith(expect.objectContaining({ open: expect.any(Function) })));

    const offer = onOffer.mock.lastCall![0] as { open(): void };
    controller.getCamera.mockReturnValue({ azimuth: 0.5, polar: 1, zoom: 2, target: { x: 1, y: 2, z: 3 }, projection: 'perspective' });
    offer.open();
    expect(open).toHaveBeenCalledTimes(1);
    expect(open.mock.calls[0][0]).toBe('/survey-viewer/model/model-1');
    expect(controller.getCamera).toHaveBeenCalled();
    expect(controller.getOptions).toHaveBeenCalled();

    view.unmount();
    expect(onOffer).toHaveBeenLastCalledWith(null);
  });
});

