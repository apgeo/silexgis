// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';

import type { RegistryScope } from '../../components/statistics/registryStatisticsFilter.ts';

/**
 * The narrowing every registry screen shares. What can go wrong here is a control that applies
 * something other than what was chosen, and a number beside a choice that says something the
 * answer did not: a zero before the counts have arrived is a claim that no cave has that rock.
 */

const { facetsSpy } = vi.hoisted(() => ({ facetsSpy: vi.fn() }));

vi.mock('../../api/hooks.ts', () => ({
  useCaveTypes: () => ({ data: [{ id: 1, name: 'Cave' }, { id: 3, name: 'Shaft' }] }),
  useRockTypes: () => ({ data: [{ id: 2, name: 'Limestone' }, { id: 4, name: 'Dolomite' }] }),
  useRegistryFacets: (scope: unknown) => facetsSpy(scope),
}));

vi.mock('../../components/selector/ObjectSelector.tsx', () => ({
  default: ({ value, onChange, scopes }: {
    value: string | null;
    onChange: (value: string | null) => void;
    scopes: { id: string }[];
  }) => (
    <div data-testid="area" data-value={value ?? ''} data-scopes={scopes.map((s) => s.id).join()}>
      <button type="button" onClick={() => onChange('area-2')}>pick</button>
      <button type="button" onClick={() => onChange(null)}>clear</button>
    </div>
  ),
}));

const { default: RegistryScopeControls } = await import('./RegistryScopeControls.tsx');

const counts = {
  caveTypes: [{ id: 1, caveCount: 12 }],
  rockTypes: [{ id: 2, caveCount: 7 }],
  regions: [{ region: 'Apuseni', caveCount: 5 }, { region: 'Banat', caveCount: 2 }],
  basis: '',
  basisKind: 'placeable',
};

function show(scope: RegistryScope = {}) {
  const onChange = vi.fn();
  render(
    <App>
      <RegistryScopeControls scope={scope} onChange={onChange} testIdPrefix="here" />
    </App>,
  );
  return onChange;
}

const open = (testId: string) =>
  fireEvent.mouseDown(within(screen.getByTestId(testId)).getByRole('combobox'));

const offered = () =>
  Array.from(document.querySelectorAll('.ant-select-item-option')).map((row) => row.textContent);

afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

describe('the narrowing the registry screens share', () => {
  it('shows beside every type how many caves it would leave, and nought where none would be', () => {
    facetsSpy.mockReturnValue({ data: counts });
    show({ rockTypeId: 2 });

    // Asked with the narrowing in force, which is what the numbers are about.
    expect(facetsSpy).toHaveBeenCalledWith(expect.objectContaining({ rockTypeId: 2 }));
    open('here-cave-type');
    expect(offered()).toEqual(['Cave12', 'Shaft0']);
  });

  it('shows no number at all until the numbers are there', () => {
    facetsSpy.mockReturnValue({ data: undefined });
    show();

    open('here-rock-type');
    expect(offered()).toEqual(['Limestone', 'Dolomite']);
  });

  it('picks an area, and takes it off again', () => {
    facetsSpy.mockReturnValue({ data: counts });
    const onChange = show({ areaId: 'area-1' });

    // Areas only: counting the caves inside a spring is a question with no answer.
    expect(screen.getByTestId('area').dataset).toMatchObject({ value: 'area-1', scopes: 'areas' });
    fireEvent.click(screen.getByText('pick'));
    expect(onChange).toHaveBeenLastCalledWith({ areaId: 'area-2' });
    fireEvent.click(screen.getByText('clear'));
    expect(onChange).toHaveBeenLastCalledWith({ areaId: undefined });
  });

  it('asks for a region that was typed whole, also one that is not in the list', async () => {
    facetsSpy.mockReturnValue({ data: counts });
    const onChange = show();
    const box = screen.getByTestId('here-region');

    fireEvent.change(box, { target: { value: '  Somewhere else ' } });
    expect(onChange).not.toHaveBeenCalled();
    fireEvent.keyDown(box, { key: 'Enter', code: 'Enter', keyCode: 13 });
    await waitFor(() => expect(onChange).toHaveBeenCalledTimes(1));
    expect(onChange).toHaveBeenLastCalledWith({ region: 'Somewhere else' });
  });

  it('asks for the region that was picked and not for the words typed on the way to it', async () => {
    facetsSpy.mockReturnValue({ data: counts });
    const onChange = show();
    const box = screen.getByTestId('here-region');

    fireEvent.change(box, { target: { value: 'apu' } });
    expect(offered()).toEqual(['Apuseni5']);
    fireEvent.keyDown(box, { key: 'ArrowDown', code: 'ArrowDown', keyCode: 40 });
    fireEvent.keyDown(box, { key: 'Enter', code: 'Enter', keyCode: 13 });
    fireEvent.blur(box);
    // Past the moment in which the box would have spoken for itself.
    await Promise.resolve();
    expect(onChange.mock.calls.at(-1)).toEqual([{ region: 'Apuseni' }]);
    expect(onChange).not.toHaveBeenCalledWith({ region: 'apu' });
  });

  it('takes the region off when its box is emptied, and asks nothing when it was left as it was', () => {
    facetsSpy.mockReturnValue({ data: counts });
    const onChange = show({ region: 'Banat' });
    const box = screen.getByTestId('here-region');
    expect(box).toHaveValue('Banat');

    fireEvent.blur(box);
    expect(onChange).not.toHaveBeenCalled();
    fireEvent.change(box, { target: { value: '' } });
    fireEvent.blur(box);
    expect(onChange).toHaveBeenLastCalledWith({ region: undefined });
  });
});
