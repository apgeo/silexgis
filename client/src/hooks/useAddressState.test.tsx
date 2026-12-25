// SPDX-License-Identifier: AGPL-3.0-or-later
import { act, cleanup, renderHook } from '@testing-library/react';
import type { ReactNode } from 'react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, describe, expect, it } from 'vitest';
import { useAddressState } from './useAddressState.ts';

interface State {
  a?: string;
  b?: string;
}

const read = (params: URLSearchParams): State => ({
  a: params.get('a') ?? undefined,
  b: params.get('b') ?? undefined,
});
const write = (state: State) =>
  new URLSearchParams(Object.entries(state).filter((e): e is [string, string] => e[1] !== undefined));

const at = (address: string) =>
  renderHook(() => useAddressState(read, write), {
    wrapper: ({ children }: { children: ReactNode }) => (
      <MemoryRouter initialEntries={[address]}>{children}</MemoryRouter>
    ),
  });

afterEach(cleanup);

describe('state kept in the address', () => {
  it('is read from the address it arrives on', () => {
    expect(at('/?a=1').result.current[0]).toEqual({ a: '1' });
  });

  it('keeps both of two changes made in one tick', () => {
    const { result } = at('/');
    act(() => {
      result.current[1]({ a: '1' });
      result.current[1]({ b: '2' });
    });
    expect(result.current[0]).toEqual({ a: '1', b: '2' });
  });

  it('hands a change that depends on what is chosen the newest choice', () => {
    const { result } = at('/?a=1');
    act(() => {
      result.current[1]({ a: '2' });
      result.current[1]((now) => ({ b: `${now.a}!` }));
    });
    expect(result.current[0]).toEqual({ a: '2', b: '2!' });
  });

  it('changes the address through one function for the life of the page', () => {
    const { result } = at('/');
    const first = result.current[1];
    act(() => first({ a: '1' }));
    expect(result.current[1]).toBe(first);
  });
});
