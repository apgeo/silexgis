// SPDX-License-Identifier: AGPL-3.0-or-later
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  FULL_VIEWER_LISTENING,
  FULL_VIEWER_RESUME,
  fullSurveyViewerPath,
  openFullSurveyViewer,
  parseResume,
  resumeFromOpener,
} from './fullSurveyViewer.ts';
import type { SurveyViewerResume } from './surveyViewerHost.ts';

const RESUME: SurveyViewerResume = {
  camera: { azimuth: 0.5, polar: 1, zoom: 2, target: { x: 1, y: 2, z: 3 }, projection: 'perspective' },
  mark: 'p8.entrance.1',
  options: { legs: true, shading: 'survey' },
};

/** A second window of this origin, as `window.open` answers one: a frame's window stands in for it. */
function otherWindow(): Window {
  const frame = document.createElement('iframe');
  document.body.appendChild(frame);
  return frame.contentWindow!;
}

/** A message as the browser delivers one to this window. */
function deliver(data: unknown, source: Window | null, origin = window.location.origin) {
  window.dispatchEvent(new MessageEvent('message', { data, source, origin }));
}

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  document.body.innerHTML = '';
  Reflect.deleteProperty(window, 'opener');
});

describe('fullSurveyViewerPath', () => {
  it('names the survey model or the upload by the id other addresses already carry, and nothing else', () => {
    expect(fullSurveyViewerPath({ kind: 'model', id: 'a/b c' })).toBe('/survey-viewer/model/a%2Fb%20c');
    expect(fullSurveyViewerPath({ kind: 'upload', id: 'u-1' })).toBe('/survey-viewer/upload/u-1');
  });

  it('opens a public link\'s window as a page of that link, and keeps its token out of the window\'s name', () => {
    expect(fullSurveyViewerPath({ kind: 'publicUpload', id: 't/k' })).toBe('/p/survey/t%2Fk/full');
    const open = vi.spyOn(window, 'open').mockReturnValue(null);
    expect(openFullSurveyViewer({ kind: 'publicUpload', id: 'secret-token' }, null)).toBe(false);
    const [address, name] = open.mock.calls[0]!;
    expect(address).toBe('/p/survey/secret-token/full');
    expect(name).toBe('silexgis-survey-viewer-public');
  });
});

describe('openFullSurveyViewer', () => {
  it('opens the window at once, inside the press, and hands where the reader is only to that window once it listens', () => {
    const win = otherWindow();
    const posted = vi.spyOn(win, 'postMessage').mockImplementation(() => {});
    const open = vi.spyOn(window, 'open').mockReturnValue(win);

    expect(openFullSurveyViewer({ kind: 'model', id: 'm-1' }, RESUME)).toBe(true);
    expect(open).toHaveBeenCalledTimes(1);
    const [address, name, features] = open.mock.calls[0]!;
    expect(address).toBe('/survey-viewer/model/m-1');
    expect(name).toBe('silexgis-survey-viewer-model-m-1');
    expect(features).toMatch(/^popup/);
    // Where the reader is never travels in the address: no pose, no station.
    expect(String(address)).not.toMatch(/p8|0\.5|azimuth/);
    expect(posted).not.toHaveBeenCalled();

    // Another window, or this window's message from another origin, is not answered.
    deliver({ type: FULL_VIEWER_LISTENING }, otherWindow());
    deliver({ type: FULL_VIEWER_LISTENING }, win, 'https://elsewhere.example');
    deliver({ type: 'something else' }, win);
    expect(posted).not.toHaveBeenCalled();

    deliver({ type: FULL_VIEWER_LISTENING }, win);
    expect(posted).toHaveBeenCalledTimes(1);
    expect(posted).toHaveBeenCalledWith({ type: FULL_VIEWER_RESUME, resume: RESUME }, window.location.origin);

    // Handed over once: the window reloaded asks again and opens at the model's own view.
    deliver({ type: FULL_VIEWER_LISTENING }, win);
    expect(posted).toHaveBeenCalledTimes(1);
  });

  it('stops waiting for a window that never listens', () => {
    const win = otherWindow();
    const posted = vi.spyOn(win, 'postMessage').mockImplementation(() => {});
    vi.spyOn(window, 'open').mockReturnValue(win);
    openFullSurveyViewer({ kind: 'upload', id: 'u-1' }, RESUME);
    vi.advanceTimersByTime(120_000);
    deliver({ type: FULL_VIEWER_LISTENING }, win);
    expect(posted).not.toHaveBeenCalled();
  });

  it('hands a window opened again only the latest state', () => {
    const win = otherWindow();
    const posted = vi.spyOn(win, 'postMessage').mockImplementation(() => {});
    vi.spyOn(window, 'open').mockReturnValue(win);
    openFullSurveyViewer({ kind: 'model', id: 'm-1' }, RESUME);
    const later = { ...RESUME, mark: 'p8.entrance.2' };
    openFullSurveyViewer({ kind: 'model', id: 'm-1' }, later);
    deliver({ type: FULL_VIEWER_LISTENING }, win);
    expect(posted).toHaveBeenCalledTimes(1);
    expect(posted).toHaveBeenCalledWith({ type: FULL_VIEWER_RESUME, resume: later }, window.location.origin);
  });

  it('answers false when the browser opened no window, and opens one with nothing to hand over', () => {
    vi.spyOn(window, 'open').mockReturnValue(null);
    expect(openFullSurveyViewer({ kind: 'model', id: 'm-1' }, RESUME)).toBe(false);
    const win = otherWindow();
    const posted = vi.spyOn(win, 'postMessage').mockImplementation(() => {});
    vi.spyOn(window, 'open').mockReturnValue(win);
    expect(openFullSurveyViewer({ kind: 'model', id: 'm-2' }, null)).toBe(true);
    deliver({ type: FULL_VIEWER_LISTENING }, win);
    expect(posted).not.toHaveBeenCalled();
  });
});

describe('resumeFromOpener', () => {
  it('has nothing to continue from in a window nobody opened', async () => {
    await expect(resumeFromOpener(window)).resolves.toBeNull();
  });

  it('says it listens to the window that opened it, and takes only that window\'s answer, from this origin', async () => {
    const opener = otherWindow();
    const posted = vi.spyOn(opener, 'postMessage').mockImplementation(() => {});
    Object.defineProperty(window, 'opener', { value: opener, configurable: true });

    const resumed = resumeFromOpener(window);
    expect(posted).toHaveBeenCalledWith({ type: FULL_VIEWER_LISTENING }, window.location.origin);
    deliver({ type: FULL_VIEWER_RESUME, resume: { ...RESUME, mark: 'from.elsewhere' } }, otherWindow());
    deliver({ type: FULL_VIEWER_RESUME, resume: { ...RESUME, mark: 'from.elsewhere' } }, opener, 'https://elsewhere.example');
    deliver({ type: FULL_VIEWER_RESUME, resume: RESUME }, opener);
    await expect(resumed).resolves.toEqual(RESUME);
  });

  it('opens at the model\'s own view when the opener does not answer in time', async () => {
    const opener = otherWindow();
    vi.spyOn(opener, 'postMessage').mockImplementation(() => {});
    Object.defineProperty(window, 'opener', { value: opener, configurable: true });
    const resumed = resumeFromOpener(window, 2_000);
    vi.advanceTimersByTime(2_000);
    await expect(resumed).resolves.toBeNull();
  });
});

describe('parseResume', () => {
  it('takes the state a viewer handed over', () => {
    expect(parseResume(RESUME)).toEqual(RESUME);
    expect(parseResume({ camera: null, mark: null, options: {} })).toEqual({ camera: null, mark: null, options: {} });
  });

  it('refuses anything else whole, rather than half of it', () => {
    for (const bad of [
      null,
      'x',
      { ...RESUME, camera: { ...RESUME.camera, zoom: '2' } },
      { ...RESUME, camera: { ...RESUME.camera, target: { x: 1, y: 2 } } },
      { ...RESUME, camera: { ...RESUME.camera, projection: 'fisheye' } },
      { ...RESUME, camera: { ...RESUME.camera, polar: Number.NaN } },
      { ...RESUME, mark: 7 },
      { ...RESUME, options: [] },
      { ...RESUME, options: null },
    ]) {
      expect(parseResume(bad), JSON.stringify(bad)).toBeNull();
    }
  });
});
