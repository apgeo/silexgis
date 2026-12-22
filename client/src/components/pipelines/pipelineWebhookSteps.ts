// SPDX-License-Identifier: AGPL-3.0-or-later

/** The two lists of outside addresses a definition names: told after every build, after every publication. */
export interface EndpointLists {
  afterBuild: string[];
  afterPublish: string[];
}

const AFTER_BUILD = 'after-build';
const AFTER_PUBLISH = 'after-publish';

type Definition = Record<string, unknown>;

function keysOf(steps: unknown): string[] {
  if (!Array.isArray(steps)) return [];
  return steps.flatMap((step) => {
    const endpoint = (step as { uses?: unknown; with?: { endpoint?: unknown } } | null)?.with?.endpoint;
    return (step as { uses?: unknown } | null)?.uses === 'webhook' && typeof endpoint === 'string' ? [endpoint] : [];
  });
}

/** The addresses a definition names, in its order; none where it names none. */
export function readEndpointLists(definition: Definition | null | undefined): EndpointLists {
  return { afterBuild: keysOf(definition?.[AFTER_BUILD]), afterPublish: keysOf(definition?.[AFTER_PUBLISH]) };
}

/**
 * The definition with its two lists replaced, as steps of the one kind this version has. An empty
 * list leaves its key out, so a definition that tells nobody is written as it was before.
 */
export function writeEndpointLists<T extends Definition>(definition: T, lists: EndpointLists): T {
  const next: Definition = { ...definition };
  for (const [key, keys] of [
    [AFTER_BUILD, lists.afterBuild],
    [AFTER_PUBLISH, lists.afterPublish],
  ] as const) {
    if (keys.length === 0) {
      delete next[key];
    } else {
      next[key] = keys.map((endpoint) => ({ uses: 'webhook', with: { endpoint } }));
    }
  }
  return next as T;
}
