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
  stationFromInfo,
  stationFromPick,
} from './secondViewerHost.ts';
import { stationFromCaveView, type SurveyViewerSetup } from './surveyViewerHost.ts';

const READY: ReadyInfo = {
  api: 1,
  viewer: 'dankez-caveview',
  version: '2.5.15+test',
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
    getCamera: vi.fn(() => null),
    setCamera: vi.fn(() => true),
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
      ].sort(),
    );
  });

  it('claims the size of station names only for a build that honours the option', () => {
    const features = secondViewerFeatures({ capabilities: ['options'], options: ['legs'] });
    expect(features.has('labelScale')).toBe(false);
    expect(secondViewerFeatures({ capabilities: ['options'], options: ['stationLabelScale'] }).has('labelScale')).toBe(true);
    expect(secondViewerFeatures({ capabilities: [], options: ['stationLabelScale'] } as never).has('labelScale')).toBe(false);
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
    host.setToolbarShown(false);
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
    for (const type of ['station', 'leg', 'entrance', 'closed', 'error', 'fullscreen']) {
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
});
