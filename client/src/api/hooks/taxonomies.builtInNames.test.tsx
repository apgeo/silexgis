// SPDX-License-Identifier: AGPL-3.0-or-later
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';

const get = vi.hoisted(() => vi.fn());
vi.mock('../client.ts', async () => {
  const real = await vi.importActual<typeof import('../client.ts')>('../client.ts');
  return { ...real, api: { GET: get } };
});

const { useCaveTypes, useEntranceTypes, useRockTypes, useFeatureTypes, useGenericFeatureTypes } = await import(
  './taxonomies.ts'
);

function wrapper({ children }: { children: ReactNode }) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return <QueryClientProvider client={client}>{children}</QueryClientProvider>;
}

const row = (id: number, code: string, name: string) => ({ id, code, name, description: null, sortOrder: id });

beforeEach(async () => {
  await i18n.changeLanguage('ro');
  get.mockImplementation((path: string) =>
    Promise.resolve({
      data:
        path === '/api/v1/feature-types'
          ? [
              { ...row(1, 'bivouac', 'Bivouac'), category: 'surface', boundKind: 'generic' },
              { ...row(2, 'peak', 'Our summit'), category: 'surface', boundKind: 'generic' },
            ]
          : [row(1, path.includes('cave') ? 'pit' : path.includes('entrance') ? 'natural' : 'limestone',
              path.includes('cave') ? 'Pit / Aven' : path.includes('entrance') ? 'Natural' : 'Limestone')],
      response: new Response(null, { status: 200 }),
    }),
  );
});

afterEach(async () => {
  await i18n.changeLanguage('en');
});

describe('the built-in lists, as screens receive them', () => {
  // Every screen that lists cave, entrance or rock types or feature kinds reads them through these
  // hooks, so a built-in entry reads in the reader's language everywhere at once.
  it('hands built-in entries over in the reader’s language', async () => {
    const caves = renderHook(() => useCaveTypes(), { wrapper });
    await waitFor(() => expect(caves.result.current.data?.[0].name).toBe('Aven / Puț'));
    const entrances = renderHook(() => useEntranceTypes(), { wrapper });
    await waitFor(() => expect(entrances.result.current.data?.[0].name).toBe('Naturală'));
    const rocks = renderHook(() => useRockTypes(), { wrapper });
    await waitFor(() => expect(rocks.result.current.data?.[0].name).toBe('Calcar'));
    const kinds = renderHook(() => useGenericFeatureTypes(), { wrapper });
    await waitFor(() => expect(kinds.result.current.data?.map((k) => k.name)).toEqual(['Bivuac', 'Our summit']));
  });

  // The administrator's own editor shows what is stored: editing a translation would turn it into
  // a rename nobody asked for.
  it('hands the administrator’s editor the names as stored', async () => {
    const kinds = renderHook(() => useFeatureTypes({ asStored: true }), { wrapper });
    await waitFor(() => expect(kinds.result.current.data?.map((k) => k.name)).toEqual(['Bivouac', 'Our summit']));
    const shown = renderHook(() => useFeatureTypes(), { wrapper });
    await waitFor(() => expect(shown.result.current.data?.map((k) => k.name)).toEqual(['Bivuac', 'Our summit']));
  });
});
