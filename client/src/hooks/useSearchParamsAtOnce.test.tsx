// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState, type ReactNode } from 'react';
import { act, cleanup, renderHook } from '@testing-library/react';
import { createPath, Router, type Navigator, type To } from 'react-router-dom';
import { afterEach, describe, expect, it } from 'vitest';
import { useSearchParamsAtOnce } from './useSearchParamsAtOnce.ts';

afterEach(cleanup);

/** The hook under a router that takes an address up only when told to, as a busy browser does. */
function late(start: string) {
  const written: string[] = [];
  let arrive = (_: string) => {};
  const go = (to: To) => void written.push(typeof to === 'string' ? to : createPath(to));
  const navigator: Navigator = { createHref: (to) => (typeof to === 'string' ? to : createPath(to)), go: () => {}, push: go, replace: go };
  function Late({ children }: { children: ReactNode }) {
    const [location, setLocation] = useState(start);
    arrive = setLocation;
    return (
      <Router location={location} navigator={navigator}>
        {children}
      </Router>
    );
  }
  const { result } = renderHook(() => useSearchParamsAtOnce(), { wrapper: Late });
  return {
    written,
    now: () => result.current[0].toString(),
    write: (next: string) => act(() => result.current[1](new URLSearchParams(next), { replace: true })),
    arrive: (address: string) => act(() => arrive(address)),
  };
}

describe("a page's search parameters, its own last write in force at once", () => {
  it('are what was written before the router says so, and the same after', () => {
    const page = late('/list?a=1');
    expect(page.now()).toBe('a=1');
    page.write('a=2');
    expect(page.now()).toBe('a=2');
    expect(page.written).toEqual(['/list?a=2']);
    page.arrive('/list?a=2');
    expect(page.now()).toBe('a=2');
  });

  it('are what the router says once it says anything else', () => {
    const page = late('/list?a=1');
    page.write('a=2');
    page.arrive('/list?b=9');
    expect(page.now()).toBe('b=9');
    // Back where the write was made from: the write is over, and does not stand again.
    page.arrive('/list?a=1');
    expect(page.now()).toBe('a=1');
  });

  it('are the later of two writes made before either arrived', () => {
    const page = late('/list');
    page.write('a=1');
    page.write(`${page.now()}&b=2`);
    expect(page.now()).toBe('a=1&b=2');
    expect(page.written.at(-1)).toBe('/list?a=1&b=2');
  });
});
