// SPDX-License-Identifier: AGPL-3.0-or-later
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import type { SurveyModelInfo } from '../../api/hooks.ts';
import type { Controller, ControllerEvents, LoadedInfo, MountOptions, ReadyInfo } from '../../caveview/lochviewer';
import { forgetSurveyFiles } from '../../caveview/surveyFileDownload.ts';
import { afterRejectionsAreReported } from '../../testEventLoop.ts';

// The library itself is mocked at the seam: what is tested here is what this page does with it.
const loadDankezCaveView = vi.hoisted(() => vi.fn());
vi.mock('../../caveview/loadDankezCaveView.ts', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../caveview/loadDankezCaveView.ts')>()),
  loadDankezCaveView,
}));

import DankezCaveViewPanel from './DankezCaveViewPanel.tsx';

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
  capabilities: ['open', 'chrome.full', 'chrome.none', 'language', 'stationPick'],
  formats: {},
  languages: ['sk', 'en', 'fr', 'de'],
  shadings: [],
  options: [],
};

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

/** A viewer as the library would answer it, whose events the test raises itself. */
function fakeViewer() {
  const listeners = new Map<string, Set<(event: unknown) => void>>();
  let answerOpen!: { resolve: (loaded: LoadedInfo) => void; reject: (error: unknown) => void };
  const controller = {
    on: vi.fn((type: string, listener: (event: unknown) => void) => {
      const set = listeners.get(type) ?? new Set();
      set.add(listener);
      listeners.set(type, set);
      return () => set.delete(listener);
    }),
    open: vi.fn(
      (_file: { name: string; bytes: ArrayBuffer | Uint8Array }) =>
        new Promise<LoadedInfo>((resolve, reject) => {
          answerOpen = { resolve, reject };
        }),
    ),
    setChrome: vi.fn(),
    setLanguage: vi.fn(),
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
    failed: (code: string) => act(async () => answerOpen.reject(Object.assign(new Error(code), { code }))),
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
  await i18n.changeLanguage('en');
});

function show(viewer = fakeViewer(), answer: () => Promise<Response> = async () => new Response(new Uint8Array([1, 2, 3, 4]))) {
  const fetchMock = vi.fn((_input: RequestInfo | URL, _init?: RequestInit) => answer());
  vi.stubGlobal('fetch', fetchMock);
  loadDankezCaveView.mockResolvedValue({ API_VERSION: 1, mount: viewer.mount });
  const view = render(
    <App>
      <DankezCaveViewPanel model={MODEL} height="300px" />
    </App>,
  );
  return { ...viewer, fetchMock, view };
}

describe('DankezCaveViewPanel', () => {
  it('mounts the viewer as the 3D view alone in its own element, and hands it the bytes it read', async () => {
    const { mount, controller, fetchMock } = show();

    await waitFor(() => expect(controller.open).toHaveBeenCalled());
    const [element, options] = mount.mock.calls[0];
    expect(element).toBe(screen.getByTestId('dankez-caveview-library'));
    expect(element.style.height).toBe('300px');
    expect(options).toEqual({ chrome: 'none', language: 'en', fileControls: false });

    // Read here, by the signed address; the viewer is handed a name and bytes, never the address.
    expect(fetchMock.mock.calls[0][0]).toBe(MODEL.modelUrl);
    const [file] = controller.open.mock.calls[0];
    expect(file.name).toBe('P8_Master.3d');
    expect(file.bytes.byteLength).toBe(4);
    expect(JSON.stringify(options)).not.toContain('secret');
    expect(element.outerHTML).not.toContain('secret');
    expect(screen.getByTestId('dankez-caveview-status')).toHaveAttribute('data-status', 'loading');
  });

  it('says what was loaded, and which station was picked', async () => {
    const { controller, answer, emit } = show();
    await waitFor(() => expect(controller.open).toHaveBeenCalled());

    await answer.loaded();
    expect(screen.getByTestId('dankez-caveview-status')).toHaveTextContent('Stations loaded: 12');
    expect(screen.getByTestId('dankez-caveview-status')).toHaveAttribute('data-status', 'loaded');

    emit('station', { ref: 'p8.a.1', path: ['p8', 'a', '1'], name: '1', qualifiedName: '1@a.p8', x: 0, y: 0, z: 0, pointer: 'mouse' });
    expect(screen.getByTestId('dankez-caveview-station')).toHaveTextContent('1@a.p8');
    // A format that keeps no surveys has the short name only.
    emit('station', { ref: null, path: null, name: 'A7', x: 0, y: 0, z: 0, pointer: 'touch' });
    expect(screen.getByTestId('dankez-caveview-station')).toHaveTextContent('A7');
  });

  it('words a file the viewer could not read, and a viewer that broke afterwards, in its own sentences', async () => {
    const { controller, answer, emit } = show();
    await waitFor(() => expect(controller.open).toHaveBeenCalled());

    await answer.failed('unreadable');
    const status = screen.getByTestId('dankez-caveview-status');
    expect(status).toHaveTextContent(i18n.t('caveview.loadFailed.unreadable'));
    expect(status).toHaveAttribute('data-error-code', 'unreadable');

    emit('error', { code: 'context_lost' });
    expect(status).toHaveTextContent(i18n.t('caveview.loadFailed.viewer'));
    expect(status).toHaveAttribute('data-error-code', 'context_lost');
  });

  it('says nothing of an open that a newer one replaced', async () => {
    const { controller, answer } = show();
    await waitFor(() => expect(controller.open).toHaveBeenCalled());

    await answer.failed('superseded');
    await afterRejectionsAreReported();
    expect(screen.getByTestId('dankez-caveview-status')).toHaveAttribute('data-status', 'loading');
  });

  it('says the viewer could not be loaded, and loads it again when asked to try again', async () => {
    const viewer = fakeViewer();
    const { mount } = viewer;
    vi.stubGlobal('fetch', vi.fn(async () => new Response(new Uint8Array([1]))));
    loadDankezCaveView.mockRejectedValueOnce(new Error('failed to load')).mockResolvedValue({ API_VERSION: 1, mount });
    render(
      <App>
        <DankezCaveViewPanel model={MODEL} height="300px" />
      </App>,
    );

    const status = await screen.findByText(i18n.t('caveview.loadFailed.viewer'));
    expect(status).toHaveAttribute('data-status', 'failed');
    expect(mount).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole('button', { name: i18n.t('caveview.tryAgain') }));
    await waitFor(() => expect(viewer.controller.open).toHaveBeenCalled());
    expect(mount).toHaveBeenCalledTimes(1);
  });

  it('says why the file could not be read, and does not open anything', async () => {
    const { controller } = show(fakeViewer(), async () => new Response('gone', { status: 404 }));

    expect(await screen.findByText(i18n.t('caveview.loadFailed.missing'))).toBeInTheDocument();
    expect(controller.open).not.toHaveBeenCalled();
  });

  it('ends the viewer when the panel goes, and hears nothing from it afterwards', async () => {
    const { controller, answer, view } = show();
    await waitFor(() => expect(controller.open).toHaveBeenCalled());

    view.unmount();
    expect(controller.destroy).toHaveBeenCalledTimes(1);
    // An answer that was on its way when the panel went changes nothing and throws nothing.
    await answer.loaded();
    await afterRejectionsAreReported();
  });

  it('ends a viewer that was still loading its library without ever mounting it', async () => {
    const viewer = fakeViewer();
    let release!: (library: unknown) => void;
    vi.stubGlobal('fetch', vi.fn(async () => new Response(new Uint8Array([1]))));
    loadDankezCaveView.mockReturnValue(new Promise((resolve) => (release = resolve)));
    const view = render(
      <App>
        <DankezCaveViewPanel model={MODEL} height="300px" />
      </App>,
    );
    view.unmount();
    await act(async () => release({ API_VERSION: 1, mount: viewer.mount }));
    expect(viewer.mount).not.toHaveBeenCalled();
  });

  it('asks for the reader\'s language, English where the viewer has none for it, and follows a switch', async () => {
    await i18n.changeLanguage('ro');
    const { mount, controller, emit } = show();
    await waitFor(() => expect(controller.open).toHaveBeenCalled());
    expect(mount.mock.calls[0][1]?.language).toBe('ro');

    // Romanian is not among the viewer's languages yet: once it says so, it is asked for English.
    emit('ready', READY);
    expect(controller.setLanguage).toHaveBeenLastCalledWith('en');

    await act(() => i18n.changeLanguage('en'));
    expect(controller.setLanguage).toHaveBeenLastCalledWith('en');
    await act(() => i18n.changeLanguage('ro'));
    expect(controller.setLanguage).toHaveBeenLastCalledWith('en');
    // The page's own words follow the switch.
    expect(screen.getByText(i18n.t('caveview.dankezCaveView.inPageNotice'))).toBeInTheDocument();
  });

  it('tells the viewer when its element changes size', async () => {
    const { controller } = show();
    await waitFor(() => expect(controller.open).toHaveBeenCalled());

    expect(resized).not.toBeNull();
    resized!();
    expect(controller.resize).toHaveBeenCalledTimes(1);
  });
});
