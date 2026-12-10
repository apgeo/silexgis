// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it, vi } from 'vitest';
import type { Controller, ControllerEvents, LoadedInfo, ReadyInfo } from './lochviewer';
import { partFromStation, stationPart } from './modelParts.ts';
import {
  createSecondViewerHost,
  focusOutcome,
  FORMATS_WITH_AGREED_NAMES,
  modelFacts,
  SECOND_VIEWER_DECLARED,
  SECOND_VIEWER_FEATURES,
  secondViewerFeatures,
  secondViewerMountOptions,
  secondViewerWindowOptions,
  stationFromInfo,
  stationFromPick,
} from './secondViewerHost.ts';
import { stationFromCaveView, type SurveyViewerSetup } from './surveyViewerHost.ts';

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
  ...SECOND_VIEWER_DECLARED,
  formats: {},
  languages: ['en', 'sk', 'fr', 'de', 'ro'],
  shadings: ['single', 'height'],
} as ReadyInfo;

const LOADED: LoadedInfo = {
  openId: 1,
  name: 'P8_Master.3d',
  format: '.3d',
  stations: 2,
  segments: 1,
  stationRefs: true,
  surveyTree: true,
  layers: [],
  bounds: { min: { x: 0, y: 0, z: 0 }, max: { x: 1, y: 1, z: 1 } },
};

const AGREED = new Set(['.3d', '.lox']);

/** What a call of the library fails with: an error carrying one of its codes. */
class Refused extends Error {
  readonly code: string;

  constructor(code: string) {
    super(code);
    this.code = code;
  }
}

/** A viewer as the library would answer it, whose events and answers the test decides. */
function fakeController() {
  const listeners = new Map<string, Set<(event: never) => void>>();
  const opens: { resolve(loaded: LoadedInfo): void; reject(error: unknown): void }[] = [];
  const controller = {
    on: vi.fn((type: string, listener: (event: never) => void) => {
      const set = listeners.get(type) ?? new Set();
      listeners.set(type, set);
      set.add(listener);
      return () => set.delete(listener);
    }),
    open: vi.fn(
      () =>
        new Promise<LoadedInfo>((resolve, reject) => {
          opens.push({ resolve, reject });
        }),
    ),
    getStations: vi.fn(() => [
      { ref: 'p8.entrance.1', path: ['p8', 'entrance', '1'], name: '1', x: 1, y: 2, z: 3 },
      { ref: 'p8.entrance.2', path: ['p8', 'entrance', '2'], name: '2', x: 4, y: 5, z: 6 },
    ]),
    focusStation: vi.fn(() => Promise.resolve({})),
    focusSurvey: vi.fn(() => Promise.resolve({})),
    markStation: vi.fn(() => true),
    clearMark: vi.fn(),
    getCamera: vi.fn((): unknown => null),
    setCamera: vi.fn(() => true),
    getOptions: vi.fn(() => ({ legs: true, splays: false, shading: 'height', projection: 'orthographic' })),
    whenDrawn: vi.fn(() => Promise.resolve({ openId: 1, ms: 5 })),
    setChrome: vi.fn(),
    setOptions: vi.fn(() => ({ ignored: [] })),
    setLanguage: vi.fn(),
    setTheme: vi.fn(),
    resize: vi.fn(),
    destroy: vi.fn(),
  };
  return {
    controller: controller as unknown as Controller,
    calls: controller,
    opens,
    listening: (type: string) => listeners.get(type)?.size ?? 0,
    raise<K extends keyof ControllerEvents>(type: K, event: ControllerEvents[K]) {
      [...(listeners.get(type) ?? [])].forEach((listener) => listener(event as never));
    },
  };
}

/** A host with a model on screen. */
async function hostWithModel(loaded: LoadedInfo = LOADED, agreed: ReadonlySet<string> = AGREED) {
  const fake = fakeController();
  const host = createSecondViewerHost(fake.controller, READY, agreed);
  const opened = host.open({ name: loaded.name, bytes: new ArrayBuffer(4) });
  fake.opens[0]!.resolve(loaded);
  await opened;
  return { ...fake, host };
}

describe('secondViewerFeatures', () => {
  it('reads the release this application is written against as everything the viewing places use', () => {
    expect([...SECOND_VIEWER_FEATURES].sort()).toEqual(
      [
        'camera',
        'entrancePick',
        'focus',
        'fullscreen',
        'labelScale',
        'language',
        'legPick',
        'mark',
        'sections',
        'stationList',
        'stationPick',
        'surveyTree',
        'theme',
        'toolbar',
        'view',
        'fullView',
        'wholeInterface',
      ].sort(),
    );
  });

  it('claims the size of station names only for a build that honours the option', () => {
    const features = secondViewerFeatures({ capabilities: ['options'], options: ['legs'] });
    expect(features.has('labelScale')).toBe(false);
    expect(secondViewerFeatures({ capabilities: ['options'], options: ['stationLabelScale'] }).has('labelScale')).toBe(true);
    expect(secondViewerFeatures({ capabilities: [], options: ['stationLabelScale'] } as never).has('labelScale')).toBe(false);
  });

  it('claims the whole interface in a window only for a build that offers it, can show it and can be resumed in it', () => {
    const all = ['fullInterface', 'chrome.full', 'camera', 'options'];
    expect(secondViewerFeatures({ capabilities: all, options: [] }).has('fullView')).toBe(true);
    for (const missing of all) {
      const short = all.filter((name) => name !== missing);
      expect(secondViewerFeatures({ capabilities: short, options: [] }).has('fullView'), missing).toBe(false);
    }
  });

  it('claims comparing only for a build with every group comparing needs', () => {
    const most = ['multiFile', 'sectionBounds', 'camera'];
    expect(secondViewerFeatures({ capabilities: most, options: [] }).has('compare')).toBe(false);
    expect(secondViewerFeatures({ capabilities: [...most, 'sections'], options: [] }).has('compare')).toBe(true);
  });

  it('claims a feature the library names when the library comes to report it', () => {
    const later = { ...SECOND_VIEWER_DECLARED, capabilities: [...SECOND_VIEWER_DECLARED.capabilities, 'liveMarkers', 'trails'] };
    const features = secondViewerFeatures(later);
    expect(features.has('liveMarkers')).toBe(true);
    expect(features.has('trails')).toBe(true);
    expect(features.has('capture')).toBe(false);
  });

  it('ignores a capability it has no feature for', () => {
    expect(secondViewerFeatures({ capabilities: ['resolveRef', 'close', 'somethingNew'], options: [] }).size).toBe(0);
  });
});

describe('modelFacts', () => {
  it('lets names be stored only when the library names them and the format was shown to agree', () => {
    expect(modelFacts(LOADED, AGREED).names).toBe(true);
    expect(modelFacts(LOADED, new Set(['.lox'])).names).toBe(false);
    expect(modelFacts({ ...LOADED, stationRefs: false }, AGREED).names).toBe(false);
  });

  it('reads the format whatever case the library writes it in', () => {
    expect(modelFacts({ ...LOADED, format: '.LOX' }, AGREED)).toMatchObject({ format: '.lox', names: true });
  });

  it('believes no format until one has been measured', () => {
    // The list a mounted viewer is held to starts empty; a format is added by the change that
    // shows the two viewers name its stations alike.
    expect(modelFacts(LOADED).names).toBe(FORMATS_WITH_AGREED_NAMES.has('.3d'));
  });
});

describe('one station, one name, from either viewer', () => {
  it('maps what the library reports and what the embedded viewer hands over to the same reference', () => {
    const fromLibrary = stationFromPick({ ref: 'p8.christmas_aven.25c', path: ['p8', 'christmas_aven', '25c'], name: '25c' });
    const fromEmbedded = stationFromCaveView({ name: () => 'p8.christmas_aven.25c' });
    expect(fromLibrary?.ref).toBe('p8.christmas_aven.25c');
    expect(fromEmbedded?.ref).toBe(fromLibrary?.ref);
    expect(fromEmbedded?.name).toBe(fromLibrary?.name);
    // And so the member a link is made of is the same one.
    expect(stationPart(fromLibrary!.ref)).toEqual(partFromStation({ name: () => 'p8.christmas_aven.25c' }));
  });

  it('keeps the reference whole when a name inside it holds a full stop', () => {
    // The stored string is the same from both; only the library knows where the names divide.
    const fromLibrary = stationFromInfo({ ref: 'cave.a.1', path: ['cave', 'a.1'], name: 'a.1' });
    const fromEmbedded = stationFromCaveView({ getPath: () => 'cave.a.1' });
    expect(fromLibrary.ref).toBe(fromEmbedded?.ref);
    expect(fromLibrary.path).toEqual(['cave', 'a.1']);
    expect(fromEmbedded?.path).toBeNull();
  });

  it('names nothing for a click the library could not name', () => {
    expect(stationFromPick({ ref: null, path: null, name: 'P12' })).toBeNull();
    expect(stationFromPick({ ref: '', path: [], name: '' })).toBeNull();
    expect(stationFromCaveView({})).toBeNull();
  });
});

describe('focusOutcome', () => {
  it('says the model does not hold what was named only for the codes that mean it', () => {
    expect(focusOutcome('not_found')).toBe('missing');
    expect(focusOutcome('no_model')).toBe('missing');
    expect(focusOutcome('unsupported')).toBe('missing');
  });

  it('passes every other ending in silence, a code it has never seen included', () => {
    for (const code of ['superseded', 'cancelled', 'destroyed', 'internal', 'reworded_later', undefined]) {
      expect(focusOutcome(code), String(code)).toBe('abandoned');
    }
  });
});

describe('secondViewerMountOptions', () => {
  const setup: SurveyViewerSetup = {
    toolbar: { placement: 'bottom' },
    language: 'ro-RO',
    theme: 'light',
    labelScale: 0.6,
    stationCard: true,
  };

  it('asks for the strip of controls, the page\'s language, look and size of names', () => {
    expect(secondViewerMountOptions(setup)).toEqual({
      chrome: 'compact',
      toolbarPlacement: 'bottom',
      language: 'ro',
      fileControls: false,
      fullscreen: 'host',
      stationPopup: true,
      theme: 'light',
      view: { stationLabelScale: 0.6 },
    });
  });

  it('asks for the 3D view alone where the place wants no controls over the model', () => {
    expect(secondViewerMountOptions({ ...setup, toolbar: null })).toMatchObject({ chrome: 'none' });
    expect(secondViewerMountOptions({ ...setup, toolbar: null })).not.toHaveProperty('toolbarPlacement');
  });

  it('asks a build for nothing it cannot do', () => {
    const bare = secondViewerMountOptions(setup, new Set(['view']));
    expect(bare).toEqual({ chrome: 'none', language: 'ro', fileControls: false, fullscreen: 'host', stationPopup: true });
    expect(secondViewerMountOptions({ ...setup, fullView: true }, new Set(['view', 'toolbar']))).not.toHaveProperty('fullInterface');
  });

  it('puts the control for the whole interface on the strip only where the place asks for it and opens the window itself', () => {
    expect(secondViewerMountOptions(setup)).not.toHaveProperty('fullInterface');
    expect(secondViewerMountOptions({ ...setup, fullView: true })).toMatchObject({ chrome: 'compact', fullInterface: 'host' });
    // No strip, no control on it: a place without one draws a button of its own.
    expect(secondViewerMountOptions({ ...setup, toolbar: null, fullView: true })).not.toHaveProperty('fullInterface');
  });
});

describe('secondViewerWindowOptions', () => {
  it('asks for the whole interface, filling its own window, in the page\'s language and look', () => {
    expect(secondViewerWindowOptions({ language: 'ro-RO', theme: 'light' })).toEqual({
      chrome: 'full',
      fullscreen: 'self',
      fileControls: false,
      language: 'ro',
      theme: 'light',
      stationPopup: true,
    });
  });
});

describe('createSecondViewerHost', () => {
  it('can do what its build can do until a file says otherwise', () => {
    const { controller } = fakeController();
    const host = createSecondViewerHost(controller, READY, AGREED);
    expect([...host.features()].sort()).toEqual([...SECOND_VIEWER_FEATURES].sort());
    expect(host.model()).toBeNull();
    expect(host.stations()).toEqual([]);
  });

  it('hands the library the bytes and answers with what the file is', async () => {
    const fake = fakeController();
    const host = createSecondViewerHost(fake.controller, READY, AGREED);
    const bytes = new ArrayBuffer(8);
    const opened = host.open({ name: 'P8_Master.3d', bytes });
    expect(fake.calls.open).toHaveBeenCalledWith({ name: 'P8_Master.3d', bytes });
    fake.opens[0]!.resolve(LOADED);
    expect(await opened).toEqual({
      ok: true,
      model: { name: 'P8_Master.3d', format: '.3d', stations: 2, names: true, tree: true },
    });
    expect(host.model()?.names).toBe(true);
  });

  it('shows a file of a format not shown to agree, and names nothing in it', async () => {
    const { host, raise, calls } = await hostWithModel(LOADED, new Set());
    expect(host.features().has('view')).toBe(true);
    for (const feature of ['stationPick', 'legPick', 'stationList', 'focus', 'mark', 'sections', 'surveyTree'] as const) {
      expect(host.features().has(feature), feature).toBe(false);
    }
    const picked = vi.fn();
    const legs = vi.fn();
    host.on('station', picked);
    host.on('leg', legs);
    raise('station', { ref: 'p8.entrance.1', path: ['p8', 'entrance', '1'], name: '1', x: 0, y: 0, z: 0, pointer: 'mouse' });
    raise('leg', { from: 'a.1', to: 'a.2', fromPath: ['a', '1'], toPath: ['a', '2'], survey: 'a', surveyPath: ['a'], pointer: 'mouse' } as never);
    expect(picked).toHaveBeenCalledWith({ station: null });
    expect(legs).not.toHaveBeenCalled();
    expect(host.stations()).toEqual([]);
    expect(calls.getStations).not.toHaveBeenCalled();
    expect(await host.focus({ kind: 'station', ref: 'p8.entrance.1' })).toBe('missing');
    expect(calls.focusStation).not.toHaveBeenCalled();
    expect(host.mark('p8.entrance.1')).toBe(false);
  });

  it('reports a clicked station, a clicked leg and a clicked entrance by name', async () => {
    const { host, raise } = await hostWithModel();
    const picked = vi.fn();
    const legs = vi.fn();
    const entrances = vi.fn();
    host.on('station', picked);
    host.on('leg', legs);
    host.on('entrance', entrances);
    raise('station', { ref: 'p8.entrance.1', path: ['p8', 'entrance', '1'], name: '1', x: 0, y: 0, z: 0, pointer: 'touch' });
    raise('leg', { from: 'a.1', to: 'a.b.2', fromPath: ['a', '1'], toPath: ['a', 'b.2'], survey: 'a', surveyPath: ['a'], pointer: 'mouse' } as never);
    raise('entrance', { ref: 'p8.entrance.1', path: ['p8', 'entrance', '1'], label: 'P8', x: 0, y: 0, z: 0, pointer: 'mouse' });
    expect(picked).toHaveBeenCalledWith({ station: { ref: 'p8.entrance.1', path: ['p8', 'entrance', '1'], name: '1' } });
    expect(legs).toHaveBeenCalledWith({
      from: { ref: 'a.1', path: ['a', '1'], name: '1' },
      to: { ref: 'a.b.2', path: ['a', 'b.2'], name: 'b.2' },
    });
    expect(entrances).toHaveBeenCalledWith({ label: 'P8' });
  });

  it('stops telling a listener that unsubscribed', async () => {
    const { host, raise } = await hostWithModel();
    const entrances = vi.fn();
    const stop = host.on('entrance', entrances);
    stop();
    raise('entrance', { ref: 'a', path: ['a'], label: 'P8', x: 0, y: 0, z: 0, pointer: 'mouse' });
    expect(entrances).not.toHaveBeenCalled();
  });

  it('lists the stations once per model', async () => {
    const { host, calls, raise, opens } = await hostWithModel();
    expect(host.stations().map((station) => station.ref)).toEqual(['p8.entrance.1', 'p8.entrance.2']);
    host.stations();
    expect(calls.getStations).toHaveBeenCalledTimes(1);

    // Another file: the list is that file's.
    raise('closed', {});
    expect(host.model()).toBeNull();
    const opened = host.open({ name: 'other.3d', bytes: new ArrayBuffer(1) });
    opens[1]!.resolve({ ...LOADED, openId: 2, name: 'other.3d' });
    await opened;
    host.stations();
    expect(calls.getStations).toHaveBeenCalledTimes(2);
  });

  it('words a file it could not read, and says nothing of an open that was replaced', async () => {
    const fake = fakeController();
    const host = createSecondViewerHost(fake.controller, READY, AGREED);
    const failed = vi.fn();
    host.on('failed', failed);

    const first = host.open({ name: 'a.3d', bytes: new ArrayBuffer(1) });
    const second = host.open({ name: 'b.3d', bytes: new ArrayBuffer(1) });
    fake.opens[0]!.reject(new Refused('superseded'));
    // The library also raises a failure of an open as an event; the open's own answer carries it.
    fake.raise('error', { code: 'unreadable', openId: 2 });
    fake.opens[1]!.reject(new Refused('unreadable'));
    expect(await first).toEqual({ ok: false, failure: null });
    expect(await second).toEqual({ ok: false, failure: { kind: 'unreadable' } });
    expect(failed).not.toHaveBeenCalled();
    expect(host.model()).toBeNull();
  });

  it('says so when the viewer loses the model it was showing', async () => {
    const { host, raise } = await hostWithModel();
    const failed = vi.fn();
    host.on('failed', failed);
    raise('error', { code: 'context_lost' });
    expect(failed).toHaveBeenCalledWith({ failure: { kind: 'viewer' } });
    expect(host.model()).toBeNull();
  });

  it('flies to a station with its mark, frames a survey, and tells a missing name from a move given up', async () => {
    const { host, calls } = await hostWithModel();
    expect(await host.focus({ kind: 'station', ref: 'p8.entrance.1' })).toBe('shown');
    expect(calls.focusStation).toHaveBeenLastCalledWith('p8.entrance.1', { mark: true });
    expect(await host.focus({ kind: 'station', ref: 'p8.entrance.1' }, { mark: false })).toBe('shown');
    expect(calls.focusStation).toHaveBeenLastCalledWith('p8.entrance.1', { mark: false });
    expect(await host.focus({ kind: 'survey', ref: 'p8.entrance' })).toBe('shown');
    expect(calls.focusSurvey).toHaveBeenCalledWith('p8.entrance');

    calls.focusStation.mockRejectedValueOnce(new Refused('not_found'));
    expect(await host.focus({ kind: 'station', ref: 'p8.nowhere.9' })).toBe('missing');
    calls.focusStation.mockRejectedValueOnce(new Refused('superseded'));
    expect(await host.focus({ kind: 'station', ref: 'p8.entrance.2' })).toBe('abandoned');
  });

  it('marks a station and takes the mark off', async () => {
    const { host, calls } = await hostWithModel();
    expect(host.mark('p8.entrance.1')).toBe(true);
    expect(calls.markStation).toHaveBeenCalledWith('p8.entrance.1');
    calls.markStation.mockReturnValueOnce(false);
    expect(host.mark('p8.nowhere.9')).toBe(false);
    expect(host.mark(null)).toBe(true);
    expect(calls.clearMark).toHaveBeenCalledTimes(1);
  });

  it('passes on the strip, the size of names, the language the viewer has and the look', async () => {
    const { host, calls } = await hostWithModel();
    host.setControls('none');
    host.setLabelScale(0.8);
    host.setLanguage('ro');
    host.setLanguage('hu');
    host.setLanguage('de-AT');
    host.setTheme('dark');
    host.resize();
    expect(calls.setChrome).toHaveBeenCalledWith('none');
    expect(calls.setOptions).toHaveBeenCalledWith({ stationLabelScale: 0.8 });
    // A language the viewer does not list is asked for as English, never as itself.
    expect(calls.setLanguage.mock.calls).toEqual([['ro'], ['en'], ['de']]);
    expect(calls.setTheme).toHaveBeenCalledWith('dark');
    expect(calls.resize).toHaveBeenCalledTimes(1);
  });

  it('switches what is over the model between nothing, the strip and the whole interface on the viewer as it stands', async () => {
    const { host, calls } = await hostWithModel();
    host.setControls('whole');
    host.setControls('toolbar');
    host.setControls('none');
    expect(calls.setChrome.mock.calls).toEqual([['full'], ['compact'], ['none']]);
    // Nothing is opened again: the model on screen is the one the reader was looking at.
    expect(host.model()).not.toBeNull();
  });

  it('asks no level of a build that does not report it', async () => {
    const fake = fakeController();
    const bare = {
      ...READY,
      capabilities: READY.capabilities.filter((name) => name !== 'chrome.full' && name !== 'chrome.compact'),
    } as ReadyInfo;
    const host = createSecondViewerHost(fake.controller, bare, AGREED);
    expect(host.features().has('wholeInterface')).toBe(false);
    host.setControls('whole');
    host.setControls('toolbar');
    expect(fake.calls.setChrome).not.toHaveBeenCalled();
    host.setControls('none');
    expect(fake.calls.setChrome).toHaveBeenCalledWith('none');
  });

  it('asks the page for the whole screen only when the reader pressed the viewer\'s control', async () => {
    const { host, raise } = await hostWithModel();
    const asked = vi.fn();
    host.on('fullscreen', asked);
    raise('fullscreen', { on: true });
    expect(asked).not.toHaveBeenCalled();
    raise('fullscreen', { on: true, requested: true });
    expect(asked).toHaveBeenCalledWith({ on: true });
  });

  it('never throws at a place for a call the viewer refuses', async () => {
    const { host, calls } = await hostWithModel();
    calls.getStations.mockImplementationOnce(() => {
      throw new Refused('internal');
    });
    calls.setOptions.mockImplementationOnce(() => {
      throw new Refused('invalid_argument');
    });
    calls.getCamera.mockImplementationOnce(() => {
      throw new Refused('internal');
    });
    expect(host.stations()).toEqual([]);
    expect(() => host.setLabelScale(99)).not.toThrow();
    expect(host.camera()).toBeNull();
  });

  it('ends the viewer once, stops listening to it and answers nothing afterwards', async () => {
    const { host, calls, raise, listening } = await hostWithModel();
    const picked = vi.fn();
    host.on('station', picked);
    host.destroy();
    host.destroy();
    expect(calls.destroy).toHaveBeenCalledTimes(1);
    for (const type of ['station', 'leg', 'entrance', 'closed', 'error', 'fullscreen', 'fullInterface', 'loaded']) {
      expect(listening(type), type).toBe(0);
    }
    raise('station', { ref: 'p8.entrance.1', path: ['p8', 'entrance', '1'], name: '1', x: 0, y: 0, z: 0, pointer: 'mouse' });
    expect(picked).not.toHaveBeenCalled();
    expect(host.model()).toBeNull();
    expect(await host.open({ name: 'a.3d', bytes: new ArrayBuffer(1) })).toEqual({ ok: false, failure: null });
    expect(await host.focus({ kind: 'station', ref: 'p8.entrance.1' })).toBe('abandoned');
    expect(host.stations()).toEqual([]);
    expect(calls.open).toHaveBeenCalledTimes(1);
  });

  it('hands on a press of the strip\'s control for the whole interface as where the reader is, inside the press', async () => {
    const { host, raise } = await hostWithModel();
    const asked = vi.fn();
    host.on('fullView', asked);
    const camera = { azimuth: 0.5, polar: 1, zoom: 2, target: { x: 1, y: 2, z: 3 }, projection: 'perspective' as const };
    const options = { legs: true, shading: 'survey' } as never;
    raise('fullInterface', { camera, mark: 'p8.entrance.1', options, shading: 'survey' });
    expect(asked).toHaveBeenCalledTimes(1);
    expect(asked).toHaveBeenCalledWith({ resume: { camera, mark: 'p8.entrance.1', options } });
  });

  it('says where the reader is for a place that opens the whole interface itself: the view, the options and the station it marked', async () => {
    const { host, calls } = await hostWithModel();
    const camera = { azimuth: 0.5, polar: 1, zoom: 2, target: { x: 1, y: 2, z: 3 }, projection: 'orthographic' };
    calls.getCamera.mockReturnValue(camera);
    expect(host.resumeState()).toEqual({ camera, mark: null, options: calls.getOptions() });
    host.mark('p8.entrance.1');
    expect(host.resumeState()?.mark).toBe('p8.entrance.1');
    calls.markStation.mockReturnValueOnce(false);
    host.mark('p8.nowhere.9');
    expect(host.resumeState()?.mark, 'a name the model lacks marks nothing').toBe('p8.entrance.1');
    host.mark(null);
    expect(host.resumeState()?.mark).toBeNull();
    await host.focus({ kind: 'station', ref: 'p8.entrance.2' });
    expect(host.resumeState()?.mark).toBe('p8.entrance.2');
    await host.focus({ kind: 'station', ref: 'p8.entrance.1' }, { mark: false });
    expect(host.resumeState()?.mark, 'a flight without a mark leaves the mark where it was').toBe('p8.entrance.2');
  });

  it('says nothing of where the reader is without a model, and forgets the mark with the model', async () => {
    const fake = fakeController();
    const host = createSecondViewerHost(fake.controller, READY, AGREED);
    expect(host.resumeState()).toBeNull();
    const { host: shown, raise } = await hostWithModel();
    shown.mark('p8.entrance.1');
    raise('closed', { openId: 1 } as never);
    expect(shown.resumeState()).toBeNull();
  });

  it('continues from where another viewer left off: options and mark as the model comes in, the view once it is drawn', async () => {
    const fake = fakeController();
    const host = createSecondViewerHost(fake.controller, READY, AGREED);
    const camera = { azimuth: 0.5, polar: 1, zoom: 2, target: { x: 1, y: 2, z: 3 }, projection: 'perspective' as const };
    const options = { legs: false, shading: 'survey' };
    const opened = host.open({ name: 'P8_Master.3d', bytes: new ArrayBuffer(4) }, { camera, mark: 'p8.entrance.1', options });
    // The library raises `loaded` before its open answers: the options and the mark go on then.
    fake.raise('loaded', LOADED);
    expect(fake.calls.setOptions).toHaveBeenCalledWith(options);
    expect(fake.calls.markStation).toHaveBeenCalledWith('p8.entrance.1');
    expect(fake.calls.setCamera).not.toHaveBeenCalled();
    fake.opens[0]!.resolve(LOADED);
    expect((await opened).ok).toBe(true);
    expect(fake.calls.whenDrawn).toHaveBeenCalled();
    expect(fake.calls.setCamera).toHaveBeenCalledWith(camera);
    expect(host.resumeState()?.mark).toBe('p8.entrance.1');
  });

  it('opens at the model\'s own view when there is nothing to continue from', async () => {
    const fake = fakeController();
    const host = createSecondViewerHost(fake.controller, READY, AGREED);
    const opened = host.open({ name: 'P8_Master.3d', bytes: new ArrayBuffer(4) });
    fake.raise('loaded', LOADED);
    fake.opens[0]!.resolve(LOADED);
    await opened;
    expect(fake.calls.setOptions).not.toHaveBeenCalled();
    expect(fake.calls.markStation).not.toHaveBeenCalled();
    expect(fake.calls.setCamera).not.toHaveBeenCalled();
  });
});
