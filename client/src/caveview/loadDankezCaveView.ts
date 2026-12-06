// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ErrorCode, mount } from './lochviewer';
import { DANKEZ_CAVEVIEW_LIBRARY } from './secondViewerRelease.ts';
import type { CaveViewerFailure } from './viewerLifecycle.ts';

/**
 * dankez-caveview (LochViewer) as a library mounted in this application's own page, rather than as
 * a whole application in a frame.
 *
 * The library is a prebuilt folder under `public/`, named by its release, and it is loaded by its
 * address as a native module — never through this application's bundler. It carries its own React
 * and its own three.js inside it and lazily loads parts, workers and fonts from beside its own
 * file, so it has to stay one folder served as it was released: bundled into this application, its
 * relative addresses would point into this application's assets, its workers would not start, and
 * the React it mounts would be this application's, of another major version.
 *
 * The folder is served from this application's own origin, and has to be: the viewer starts its
 * readers as module workers, which come from no other origin, and the library refuses to mount
 * when its file was loaded from anywhere else.
 */
export { DANKEZ_CAVEVIEW_LIBRARY };

/** What this application uses of the library module. */
export interface DankezCaveViewLibrary {
  API_VERSION: number;
  mount: typeof mount;
}

/** The version of the library's interface this application is written against. */
const API_VERSION = 1;

/** The library's file could not be loaded, or what loaded was not the library this page expects. */
export class DankezCaveViewLibraryError extends Error {
  constructor(message: string, options?: { cause?: unknown }) {
    super(message, options);
    this.name = 'DankezCaveViewLibraryError';
  }
}

/**
 * A loader of the library that imports it at most once per page while that import succeeds.
 *
 * <b>The address is made absolute before it is imported.</b> In development the bundler rewrites a
 * dynamic import whose address it cannot read ahead, and appends `?import` to an address that
 * starts with `/` — which turns the request for a plain public file into a request for a module to
 * transform, and the library's file is then served rewritten rather than as it was released. An
 * address with its origin in front is left alone, and is the same request in a production build.
 *
 * <b>A failed import is retried under another address.</b> A browser keeps the outcome of a module
 * import for the life of the page, a failure included, so importing the same address again would
 * fail again without asking the server; a query of its own makes the next try a new request. The
 * library works its folder out from its own file, which a query does not change.
 */
export function createDankezCaveViewLoader(
  importModule: (url: string) => Promise<unknown>,
): () => Promise<DankezCaveViewLibrary> {
  let pending: Promise<DankezCaveViewLibrary> | null = null;
  let failures = 0;
  return () => {
    if (pending === null) {
      const address = new URL(DANKEZ_CAVEVIEW_LIBRARY, window.location.origin);
      if (failures > 0) {
        address.searchParams.set('retry', String(failures));
      }
      const attempt = importModule(address.href).then(
        (module) => {
          const library = module as Partial<DankezCaveViewLibrary> | null;
          if (typeof library?.mount !== 'function' || library.API_VERSION !== API_VERSION) {
            throw new DankezCaveViewLibraryError(
              `${DANKEZ_CAVEVIEW_LIBRARY} is not the viewer library of interface version ${API_VERSION}`,
            );
          }
          return library as DankezCaveViewLibrary;
        },
        (cause: unknown) => {
          throw new DankezCaveViewLibraryError(`failed to load ${DANKEZ_CAVEVIEW_LIBRARY}`, { cause });
        },
      );
      // Not kept when it failed: the next caller tries again rather than failing for the life of
      // the page.
      attempt.catch(() => {
        if (pending === attempt) {
          pending = null;
          failures += 1;
        }
      });
      pending = attempt;
    }
    return pending;
  };
}

/** The library, imported once for the page. */
export const loadDankezCaveView = createDankezCaveViewLoader((url) => import(/* @vite-ignore */ url));

/**
 * The language the viewer is asked to speak, from this application's.
 *
 * The viewer speaks the languages it lists when it is ready, and nothing else; asked for one it
 * does not have, it speaks English. Before it has said which it has, the application's own is
 * asked for, and the viewer makes that choice itself. Romanian is not among them yet, so a
 * Romanian reader sees the viewer's own controls in English until the viewer is given Romanian, at
 * which point it is used without a change here.
 */
export function dankezViewerLanguage(appLanguage: string | undefined, offered: readonly string[] | null): string {
  const base = (appLanguage ?? '').split('-')[0].toLowerCase() || 'en';
  if (offered === null) {
    return base;
  }
  return offered.includes(base) ? base : 'en';
}

/**
 * What a code the viewer failed with means to the reader, in the words this application already
 * has for a viewer that could not show a file — or null for a code that is no failure the reader
 * needs to hear of: an open replaced by a newer one, or one called off because the viewer was
 * being taken down.
 */
export function dankezViewerFailure(code: ErrorCode | string | undefined): CaveViewerFailure | null {
  switch (code) {
    case 'superseded':
    case 'cancelled':
    case 'destroyed':
      return null;
    // The file's fault: nothing about it can be shown.
    case 'unsupported_format':
    case 'unreadable':
    case 'empty_model':
      return { kind: 'unreadable' };
    // The viewer's fault, or the browser's: no reader worker, no drawing context, or anything else.
    default:
      return { kind: 'viewer' };
  }
}

/** The code a failed call of the viewer carries, if what it threw is one of its own errors. */
export function dankezErrorCode(error: unknown): string | undefined {
  if (typeof error === 'object' && error !== null && 'code' in error) {
    const code = (error as { code: unknown }).code;
    return typeof code === 'string' ? code : undefined;
  }
  return undefined;
}
