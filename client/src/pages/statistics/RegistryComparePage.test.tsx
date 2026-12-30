// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { App } from 'antd';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';

import { ApiError } from '../../api/client.ts';
import type { RegistryCaveComparison } from '../../api/hooks.ts';

/**
 * The caves side by side, checked on what a reader takes from the picture without being told: that
 * the diagrams are on one scale, that a dash is not a nought, and that a cave which did not come
 * back is said to be missing instead of quietly dropped.
 */

const { compareSpy } = vi.hoisted(() => ({ compareSpy: vi.fn() }));

vi.mock('../../api/hooks.ts', () => ({
  useRegistryCaveComparison: (caves: readonly string[]) => compareSpy(caves),
}));

vi.mock('../../components/selector/ObjectSelector.tsx', () => ({
  default: ({ value, onChange }: { value: string[]; onChange: (value: string[]) => void }) => (
    <button type="button" data-testid="picker" onClick={() => onChange([...value, `new-${value.length}`])}>
      {value.length}
    </button>
  ),
}));

const { default: RegistryComparePage } = await import('./RegistryComparePage.tsx');

/** A rose with everything in one sector and the rest in another, `share` of it in the first. */
const rose = (share: number, isApproximation = false) => ({
  isApproximation,
  segmentCount: 4,
  totalLengthM: 1234.4,
  meanAxisDegrees: 5,
  bins: Array.from({ length: 18 }, (_, i) => ({
    fromDegrees: i * 10,
    toDegrees: (i + 1) * 10,
    count: i < 2 ? 2 : 0,
    lengthM: 0,
    countFraction: i < 2 ? 0.5 : 0,
    lengthFraction: i === 0 ? share : i === 1 ? 1 - share : 0,
  })),
});

function answer(overrides: Partial<RegistryCaveComparison> = {}): RegistryCaveComparison {
  return {
    measures: ['surveyedLength', 'independentLoops', 'verticality'],
    maximumCaveCount: 12,
    caves: [
      { caveId: 'a', name: 'Invented long', values: [5230, 0, 0.0456], rose: rose(1) },
      { caveId: 'b', name: 'Invented closed', values: [120, 3, null], rose: null },
      { caveId: 'c', name: null, values: [null, null, null], rose: rose(0.5, true) },
    ],
    ...overrides,
  };
}

function Address() {
  return <output data-testid="address">{useLocation().search}</output>;
}

function show(search: string) {
  return render(
    <App>
      <MemoryRouter initialEntries={[`/statistics/compare${search}`]}>
        <RegistryComparePage />
        <Address />
      </MemoryRouter>
    </App>,
  );
}

const address = () => decodeURIComponent(screen.getByTestId('address').textContent ?? '');

afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

describe('the caves side by side', () => {
  it('asks for nothing and says what to do while no cave is chosen', () => {
    compareSpy.mockReturnValue({ data: undefined, isError: false });
    show('');

    expect(compareSpy).toHaveBeenLastCalledWith([]);
    expect(screen.getByTestId('registry-compare-none')).toBeInTheDocument();
  });

  it('shows every measurement of every cave, with a dash where there is none and a nought where it is nought', () => {
    compareSpy.mockReturnValue({ data: answer(), isError: false });
    show('?caves=a,b,c');

    const cells = (label: string) =>
      Array.from(within(screen.getByTestId('registry-compare-table')).getByText(label).closest('tr')!.cells)
        .slice(1)
        .map((cell) => cell.textContent);
    expect(cells('Surveyed length (m)')).toEqual(['5,230', '120', '—']);
    expect(cells('Independent loops')).toEqual(['0', '3', '—']);
    expect(cells('Verticality')).toEqual(['0.046', '—', '—']);
    // Under the heading that says where they come from.
    expect(screen.getByText('Measured from the survey')).toBeInTheDocument();
  });

  it('draws the roses against one set of rings, so their petals can be compared', () => {
    compareSpy.mockReturnValue({ data: answer(), isError: false });
    show('?caves=a,b,c');

    const drawn = screen.getAllByRole('img').filter((node) => node.querySelector('[data-petal]'));
    expect(drawn).toHaveLength(2);
    const radius = (node: Element) =>
      Number(/A\s*([\d.]+)/.exec(node.querySelector('[data-from="0"]')!.getAttribute('d')!)![1]);
    // All of one cave in one sector against half of the other's: half the reach.
    expect(radius(drawn[1]) / radius(drawn[0])).toBeCloseTo(0.5, 5);

    // One choice of weighting for all of them. By legs the two are alike.
    fireEvent.click(within(screen.getByTestId('registry-compare-weighting')).getByText('By count'));
    const byCount = screen.getAllByRole('img').filter((node) => node.querySelector('[data-petal]'));
    expect(radius(byCount[1])).toBeCloseTo(radius(byCount[0]), 5);

    const cards = screen.getAllByTestId('registry-compare-cave');
    expect(cards[1]).toHaveTextContent('No survey to draw, or none you may see.');
    expect(cards[2]).toHaveTextContent('Read off a drawn centerline');
    expect(cards[2]).toHaveTextContent('Unnamed cave');
  });

  it('says how many chosen caves did not come back, and not while the answer is still the previous one', () => {
    compareSpy.mockReturnValue({ data: answer(), isError: false, isPlaceholderData: false });
    const first = show('?caves=a,b,c,gone');
    expect(screen.getByTestId('registry-compare-absent')).toHaveTextContent('1 of the caves');
    first.unmount();

    compareSpy.mockReturnValue({ data: answer(), isError: false, isPlaceholderData: true });
    show('?caves=a,b,c,just-added');
    expect(screen.queryByTestId('registry-compare-absent')).toBeNull();
  });

  it('keeps the caves in the address, takes one out by its button, and stops at twelve', () => {
    compareSpy.mockReturnValue({ data: answer(), isError: false });
    show('?caves=a,b,c');

    fireEvent.click(screen.getByRole('button', { name: 'Take Invented closed out' }));
    expect(address()).toBe('?caves=a,c');
    expect(screen.queryByText('Invented closed')).toBeNull();

    for (let i = 0; i < 12; i += 1) fireEvent.click(screen.getByTestId('picker'));
    expect(address().split(',')).toHaveLength(12);
    expect(screen.getByText(/most caves one comparison holds/)).toBeInTheDocument();
  });

  it('shows the reason of a refusal', () => {
    compareSpy.mockReturnValue({
      data: undefined, isError: true, error: new ApiError(400, 'validation.failed', 'Invented reason.'),
    });
    show('?caves=not-a-cave');
    expect(screen.getByTestId('registry-compare-error')).toHaveTextContent('Invented reason.');
  });
});
