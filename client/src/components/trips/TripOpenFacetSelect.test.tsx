// SPDX-License-Identifier: AGPL-3.0-or-later
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import type { TripFacetValue } from '../../api/hooks.ts';

const { searchSpy } = vi.hoisted(() => ({ searchSpy: vi.fn() }));

vi.mock('../../api/hooks.ts', () => ({
  useTripFacetSearch: (...args: unknown[]) => searchSpy(...args),
}));

const { default: TripOpenFacetSelect } = await import('./TripOpenFacetSelect.tsx');

const value = (id: string, label: string, count: number): TripFacetValue => ({
  value: id,
  label,
  count,
});

const onChange = vi.fn();
const Narrowings = { types: '3' };

function show(chosen: string[] = []) {
  return render(
    <TripOpenFacetSelect
      facet="participant"
      offered={[value('p1', 'Ion A.', 9)]}
      chosen={chosen}
      narrowings={Narrowings}
      onChange={onChange}
      label="Who"
      testId="who"
    />,
  );
}

const box = () => screen.getByRole('combobox');
const options = () =>
  Array.from(document.querySelectorAll('.ant-select-item-option-content')).map((o) => o.textContent);

function type(word: string) {
  fireEvent.mouseDown(box());
  fireEvent.change(box(), { target: { value: word } });
}

const settle = () => act(() => vi.advanceTimersByTime(1000));

beforeEach(() => {
  vi.useFakeTimers();
  vi.clearAllMocks();
  searchSpy.mockImplementation((_facet: string, word: string) => ({
    data: word === 'zam' ? { values: [value('p77', 'Zamfir B.', 1)], more: true } : undefined,
    isFetching: false,
  }));
});
afterEach(() => {
  cleanup();
  vi.useRealTimers();
});

describe('a filter whose values are found by name', () => {
  it('opens on the counted values and asks the server nothing', () => {
    show();
    fireEvent.mouseDown(box());

    expect(options()).toEqual(['Ion A. (9)']);
    expect(searchSpy.mock.calls.every(([, word]) => word === '')).toBe(true);
  });

  it('asks once the typing stops, under the narrowings in force, and offers what was found', () => {
    show();
    type('zam');
    // Between the word and its answer nothing is offered: the counted values do not match it.
    expect(options()).toEqual([]);
    expect(searchSpy.mock.calls.some(([, word]) => word === 'zam')).toBe(false);

    settle();
    expect(searchSpy).toHaveBeenLastCalledWith('participant', 'zam', Narrowings);
    expect(options()).toEqual(['Zamfir B. (1)']);
    expect(screen.getByText(/More match than are listed here/)).toBeTruthy();
  });

  it('adds what was found to what was chosen', () => {
    show(['p1']);
    type('zam');
    settle();
    fireEvent.click(document.querySelector('.ant-select-item-option')!);
    expect(onChange).toHaveBeenCalledWith(['p1', 'p77']);
  });
});
