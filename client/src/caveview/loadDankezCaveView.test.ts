// SPDX-License-Identifier: AGPL-3.0-or-later
import { createHash } from 'node:crypto';
import { readFileSync, readdirSync } from 'node:fs';
import path from 'node:path';
import { describe, expect, it, vi } from 'vitest';
import {
  DANKEZ_CAVEVIEW_LIBRARY,
  DankezCaveViewLibraryError,
  createDankezCaveViewLoader,
  dankezErrorCode,
  dankezViewerFailure,
  dankezViewerLanguage,
} from './loadDankezCaveView.ts';

const library = { API_VERSION: 1, mount: () => ({}) };

describe('loading the dankez-caveview library', () => {
  it('imports it once per page, by an absolute address on this origin', async () => {
    const importModule = vi.fn(async () => library);
    const load = createDankezCaveViewLoader(importModule);

    const [first, second] = await Promise.all([load(), load()]);
    expect(await load()).toBe(first);
    expect(second).toBe(first);
    expect(importModule).toHaveBeenCalledTimes(1);
    // The origin in front keeps the development server from rewriting the request into a module
    // to transform; a bare `/…` address would be.
    expect(importModule).toHaveBeenCalledWith(`${window.location.origin}${DANKEZ_CAVEVIEW_LIBRARY}`);
  });

  it('fails with an error of its own when the file cannot be loaded, and tries again on the next call', async () => {
    const importModule = vi
      .fn<(url: string) => Promise<unknown>>()
      .mockRejectedValueOnce(new TypeError('Failed to fetch dynamically imported module'))
      .mockResolvedValueOnce(library);
    const load = createDankezCaveViewLoader(importModule);

    await expect(load()).rejects.toBeInstanceOf(DankezCaveViewLibraryError);
    await expect(load()).resolves.toBe(library);
    expect(importModule).toHaveBeenCalledTimes(2);
    // The browser keeps a failed import's outcome for the page's life, so the second try asks
    // under an address of its own.
    expect(new URL(importModule.mock.calls[1][0]).searchParams.get('retry')).toBe('1');
    expect(new URL(importModule.mock.calls[1][0]).pathname).toBe(DANKEZ_CAVEVIEW_LIBRARY);
  });

  it('refuses a module that is not the library of the interface version this page is written for', async () => {
    for (const module of [{}, null, { API_VERSION: 2, mount: () => ({}) }, { API_VERSION: 1, mount: 'no' }]) {
      const load = createDankezCaveViewLoader(async () => module);
      await expect(load()).rejects.toBeInstanceOf(DankezCaveViewLibraryError);
    }
  });

  it('names a release that is vendored under the public folder whole and unchanged', () => {
    const folder = path.resolve(process.cwd(), 'public', path.dirname(DANKEZ_CAVEVIEW_LIBRARY).slice(1));
    // The release's own checksums, kept beside its folder: every file it lists is there, as it was
    // released, and the folder holds nothing it does not list.
    const sums = readFileSync(path.join(folder, '..', `${path.basename(folder)}.SHA256SUMS`), 'utf8')
      .trim()
      .split('\n')
      .map((line) => line.split(/\s+/) as [string, string]);
    expect(sums.map(([, file]) => file)).toContain('./lochviewer.js');
    for (const [sum, file] of sums) {
      expect(createHash('sha256').update(readFileSync(path.join(folder, file))).digest('hex'), file).toBe(sum);
    }
    const onDisk = readdirSync(folder, { recursive: true, withFileTypes: true })
      .filter((entry) => entry.isFile())
      .map((entry) => `./${path.relative(folder, path.join(entry.parentPath, entry.name)).split(path.sep).join('/')}`);
    expect(onDisk.sort()).toEqual(sums.map(([, file]) => file).sort());
    // Its declarations are what this application types the library with, copied as they are.
    const vendored = readFileSync(path.join(folder, 'lochviewer.d.ts'), 'utf8');
    const copied = readFileSync(path.resolve(process.cwd(), 'src/caveview/lochviewer.d.ts'), 'utf8');
    expect(copied.endsWith(`\n\n${vendored}`)).toBe(true);
  });
});

describe('the language the viewer is asked to speak', () => {
  it('is the application\'s own until the viewer says which it has', () => {
    expect(dankezViewerLanguage('ro', null)).toBe('ro');
    expect(dankezViewerLanguage('en-GB', null)).toBe('en');
    expect(dankezViewerLanguage(undefined, null)).toBe('en');
  });

  it('is English where the viewer has no catalogue for the reader\'s, and the reader\'s once it has', () => {
    expect(dankezViewerLanguage('ro', ['sk', 'en', 'fr', 'de'])).toBe('en');
    expect(dankezViewerLanguage('ro', ['sk', 'en', 'fr', 'de', 'ro'])).toBe('ro');
    expect(dankezViewerLanguage('en', ['sk', 'en'])).toBe('en');
  });
});

describe('what a code the viewer failed with means to the reader', () => {
  it('blames the file for the codes about the file, and the viewer for the rest', () => {
    for (const code of ['unsupported_format', 'unreadable', 'empty_model']) {
      expect(dankezViewerFailure(code)).toEqual({ kind: 'unreadable' });
    }
    for (const code of ['worker_failed', 'webgl_unavailable', 'context_lost', 'internal', 'invalid_argument', undefined]) {
      expect(dankezViewerFailure(code)).toEqual({ kind: 'viewer' });
    }
  });

  it('says nothing of an open replaced or called off, or of a viewer already taken down', () => {
    for (const code of ['superseded', 'cancelled', 'destroyed']) {
      expect(dankezViewerFailure(code)).toBeNull();
    }
  });

  it('reads the code off what the viewer threw, and nothing off anything else', () => {
    expect(dankezErrorCode(Object.assign(new Error('x'), { code: 'unreadable' }))).toBe('unreadable');
    expect(dankezErrorCode(new Error('x'))).toBeUndefined();
    expect(dankezErrorCode('unreadable')).toBeUndefined();
    expect(dankezErrorCode({ code: 7 })).toBeUndefined();
  });
});
