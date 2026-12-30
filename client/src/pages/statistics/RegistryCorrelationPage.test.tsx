// SPDX-License-Identifier: AGPL-3.0-or-later
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { App, ConfigProvider } from 'antd';
import { MemoryRouter } from 'react-router-dom';
import { ApiError } from '../../api/client.ts';
import { afterEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { lateRouter } from '../../testLateRouter.ts';
import en from '../../i18n/locales/en.json';

import type { RegistryCorrelation, RegistryCorrelationPairs } from '../../api/hooks.ts';

/**
 * The relationship page, checked on the two things it can most easily be wrong about.
 *
 * A slope is the figure a reader takes away, and on its own it is a claim with its evidence
 * removed: the goodness of the fit says whether the line describes the caves at all, and the
 * number of pairs says whether either figure is worth quoting. So both are asserted to be on the
 * screen beside it rather than left to review.
 *
 * The other is the unfittable answer. The registry returns a real count and four nulls when too
 * few caves recorded both measurements, and the failure mode is drawing that as a flat line, or
 * as an empty pair of axes with nothing said — either of which is a statement about the caves
 * that nobody made.
 */

const { correlationSpy, pairsSpy } = vi.hoisted(() => ({
  correlationSpy: vi.fn(),
  pairsSpy: vi.fn(),
}));

vi.mock('../../api/hooks.ts', () => ({
  useRegistryCorrelation: (params: unknown) => correlationSpy(params),
  useRegistryCorrelationPairs: (params: unknown) => pairsSpy(params),
  useCaveTypes: () => ({ data: [{ id: 1, name: 'Cave' }] }),
  useRockTypes: () => ({ data: [{ id: 2, name: 'Limestone' }] }),
  useRegistryFacets: () => ({ data: undefined }),
}));

// The area picker asks the search route, which is another screen's subject.
vi.mock('../../components/selector/ObjectSelector.tsx', () => ({ default: () => null }));

vi.mock('../../api/download.ts', () => ({
  downloadFile: vi.fn(() => Promise.resolve()),
  registryCorrelationExportUrl: (params: Record<string, unknown>) =>
    `/api/v1/stats/registry/correlation/export?x=${String(params.x)}`,
}));

const { default: RegistryCorrelationPage } = await import('./RegistryCorrelationPage.tsx');

function fit(overrides: Partial<RegistryCorrelation> = {}): RegistryCorrelation {
  return {
    x: 'surveyedLength',
    y: 'depth',
    count: 137,
    slope: 0.482,
    intercept: 1.2,
    rSquared: 0.613,
    correlation: 0.783,
    logarithmic: true,
    basis: 'Counted over the caves you may read.',
    basisKind: 'readable',
    ...overrides,
  };
}

/** The caves behind the fit, as their own route answers them, with the pair they belong to. */
function behind(overrides: Partial<RegistryCorrelationPairs> = {}): RegistryCorrelationPairs {
  return {
    x: 'surveyedLength',
    y: 'depth',
    logarithmic: true,
    count: 137,
    xMinimum: 10,
    xMaximum: 4000,
    truncated: false,
    pairs: [
      { caveId: '00000000-0000-0000-0000-000000000001', name: 'Invented one', x: 10, y: 3 },
      { caveId: '00000000-0000-0000-0000-000000000002', name: 'Invented two', x: 4000, y: 90 },
    ],
    basis: 'Counted over the caves you may read.',
    basisKind: 'readable',
    ...overrides,
  };
}

function renderPage() {
  return render(
    <ConfigProvider>
      <App>
        <MemoryRouter initialEntries={['/statistics/correlation']}>
          <RegistryCorrelationPage />
        </MemoryRouter>
      </App>
    </ConfigProvider>,
  );
}

afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

describe('the registry correlation page', () => {
  it('never shows a slope without the goodness and the count it rests on', async () => {
    correlationSpy.mockReturnValue({ data: fit(), isError: false, error: null });
    pairsSpy.mockReturnValue({ data: behind(), isError: false });

    renderPage();

    expect((await screen.findByTestId('registry-correlation-slope')).textContent).toBe('0.482');
    expect(screen.getByTestId('registry-correlation-r2').textContent).toBe('0.613');
    expect(screen.getByTestId('registry-correlation-count').textContent).toContain('137');
    // The server's own sentence about what it counted over, in its own words rather than ours.
    expect(screen.getByTestId('registry-correlation-basis').textContent).toBe(
      en.registryStats.basis.readable,
    );
    expect(screen.getByTestId('chart-registry-correlation')).toBeTruthy();
  });

  it('draws no line and says why when too few caves recorded both measurements', async () => {
    correlationSpy.mockReturnValue({
      data: fit({ count: 1, slope: null, intercept: null, rSquared: null, correlation: null }),
      isError: false,
      error: null,
    });
    pairsSpy.mockReturnValue({ data: behind(), isError: false });

    renderPage();

    const said = await screen.findByTestId('registry-correlation-absent');
    expect(said.textContent).toMatch(/line through one point/i);
    // Not a flat line, and not an empty pair of axes either.
    expect(screen.queryByTestId('chart-registry-correlation')).toBeNull();
    // The count is still true and still shown; only the fit is absent.
    expect(screen.getByTestId('registry-correlation-count').textContent).toContain('1');
    expect(screen.getByTestId('registry-correlation-slope').textContent).toBe('—');
  });

  /**
   * The caves behind the line are a second answer and can fail on their own. Neither of those is a
   * fact about the caves, so neither may be shown as "the horizontal measurement covers no range
   * in this set", which is one.
   */
  it('does not say the measurement covers no range while the caves are still on their way', async () => {
    correlationSpy.mockReturnValue({ data: fit(), isError: false, error: null });
    pairsSpy.mockReturnValue({ data: undefined, isError: false });

    renderPage();

    const said = await screen.findByTestId('registry-correlation-absent');
    expect(said.textContent).toMatch(/have not arrived yet/i);
    expect(said.textContent).not.toMatch(/covers no range/i);
    // The fit is in hand and every figure it carries is shown: only the drawing waits.
    expect(screen.getByTestId('registry-correlation-slope').textContent).toBe('0.482');
  });

  it('says the caves could not be read when the question asking for them failed', async () => {
    correlationSpy.mockReturnValue({ data: fit(), isError: false, error: null });
    pairsSpy.mockReturnValue({ data: undefined, isError: true });

    renderPage();

    const said = await screen.findByTestId('registry-correlation-absent');
    expect(said.textContent).toMatch(/could not be read/i);
    expect(screen.queryByTestId('chart-registry-correlation')).toBeNull();
  });

  /**
   * Both answers are kept while a new one loads, and they do not arrive together. Caves left over
   * from the pair that was on screen a moment ago, drawn under the new pair's axes, are another
   * relationship's points beneath this one's line.
   */
  it('draws no line over caves belonging to a different pair', async () => {
    correlationSpy.mockReturnValue({ data: fit(), isError: false, error: null });
    pairsSpy.mockReturnValue({ data: behind({ x: 'volume', y: 'area' }), isError: false });

    renderPage();

    await screen.findByTestId('registry-correlation-absent');
    expect(screen.queryByTestId('chart-registry-correlation')).toBeNull();
  });

  // The same measurements over a narrower set are the same names and other caves. Only the age of
  // the two answers tells them apart.
  it('draws no line over caves of the set that was on screen before', async () => {
    correlationSpy.mockReturnValue({ data: fit(), isError: false, error: null, isPlaceholderData: false });
    pairsSpy.mockReturnValue({ data: behind(), isError: false, isPlaceholderData: true });

    renderPage();

    await screen.findByTestId('registry-correlation-absent');
    expect(screen.queryByTestId('chart-registry-correlation')).toBeNull();
  });

  it('asks for the caves with the very question the fit was asked with', async () => {
    correlationSpy.mockReturnValue({ data: fit(), isError: false, error: null });
    pairsSpy.mockReturnValue({ data: behind(), isError: false });

    renderPage();
    await screen.findByTestId('chart-registry-correlation');

    expect(pairsSpy.mock.calls.at(-1)?.[0]).toEqual(correlationSpy.mock.calls.at(-1)?.[0]);
    expect(screen.queryByTestId('registry-correlation-cut')).toBeNull();
  });

  it('says how many caves are drawn where there are too many to draw', async () => {
    correlationSpy.mockReturnValue({ data: fit({ count: 9000 }), isError: false, error: null });
    pairsSpy.mockReturnValue({ data: behind({ count: 9000, truncated: true }), isError: false });

    renderPage();

    const said = await screen.findByTestId('registry-correlation-cut');
    expect(said.textContent).toContain('2 of the 9000');
  });

  // The labels name what was computed, not what is being asked for: while a new pair loads the
  // figures on screen are the previous pair's, and the answer carries the pair it was taken over.
  it('names the pair the answer was taken over rather than the pair now being asked for', async () => {
    correlationSpy.mockReturnValue({
      data: fit({ x: 'volume', y: 'area' }),
      isError: false,
      error: null,
    });
    pairsSpy.mockReturnValue({ data: behind({ x: 'volume', y: 'area' }), isError: false });

    renderPage();

    const card = await screen.findByTestId('registry-correlation-chart-card');
    expect(card.textContent).toContain('Area (m²) against Volume (m³)');
    expect(card.textContent).not.toContain('Surveyed length');
  });

  // The file is the answer on screen. While the screen is showing the previous one there is no
  // question both of them answer, so none is offered until they are the same again.
  it('offers no file while the figures on screen are the previous answer', async () => {
    correlationSpy.mockReturnValue({
      data: fit(),
      isError: false,
      error: null,
      isPlaceholderData: true,
    });
    pairsSpy.mockReturnValue({ data: behind(), isError: false });

    renderPage();

    expect(await screen.findByTestId('registry-correlation-export')).toHaveProperty(
      'disabled',
      true,
    );
    expect(screen.getByTestId('registry-correlation-stale')).toBeTruthy();
  });

  it('asks for the file with the same question the screen is showing', async () => {
    correlationSpy.mockReturnValue({ data: fit(), isError: false, error: null });
    pairsSpy.mockReturnValue({ data: behind(), isError: false });

    renderPage();
    await screen.findByTestId('registry-correlation-export');

    // The screen's own query object, unchanged, is what the export builder is handed: the two are
    // one answer rendered twice, and there is no second place here to narrow it differently.
    const asked = correlationSpy.mock.calls.at(-1)?.[0] as Record<string, unknown>;
    expect(asked.x).toBe('surveyedLength');
    expect(asked.y).toBe('depth');
  });
});

describe('a failed read of the registry figures', () => {
  it('offers to read again after a dropped connection, and not after a refusal that would only repeat', async () => {
    const refetch = vi.fn();
    pairsSpy.mockReturnValue({ data: behind(), isError: false });
    correlationSpy.mockReturnValue({ data: undefined, isError: true, error: new TypeError('Failed to fetch'), refetch });
    const first = renderPage();

    expect(await screen.findByText(i18n.t('registryStats.correlationFailed'))).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: i18n.t('common.retry') }));
    expect(refetch).toHaveBeenCalledTimes(1);
    first.unmount();

    correlationSpy.mockReturnValue({ data: undefined, isError: true, error: new ApiError(400, 'validation.failed', 'Invented reason.'), refetch });
    renderPage();

    expect(await screen.findByText('Invented reason.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: i18n.t('common.retry') })).toBeNull();
  });
});

describe('RegistryCorrelationPage while the router is late', () => {
  it('keeps the region asked for, and the words typed since, when another control is turned', async () => {
    correlationSpy.mockReturnValue({ data: fit(), isError: false, error: null });
    pairsSpy.mockReturnValue({ data: behind(), isError: false });
    const { LateRouter, written, arrive } = lateRouter('/statistics/correlation');
    render(
      <App>
        <LateRouter>
          <RegistryCorrelationPage />
        </LateRouter>
      </App>,
    );
    const region = () => screen.getByTestId('registry-correlation-region');

    fireEvent.change(region(), { target: { value: 'Apuseni' } });
    fireEvent.keyDown(region(), { key: 'Enter', code: 'Enter', keyCode: 13 });
    // The box answers Enter a moment later, once its list has had its say.
    await act(async () => {});
    expect(written).toEqual(['/statistics/correlation?region=Apuseni']);

    fireEvent.mouseDown(within(screen.getByTestId('registry-correlation-rock-type')).getByRole('combobox'));
    fireEvent.click(screen.getByTitle('Limestone'));

    expect(new URLSearchParams(written.at(-1)!.split('?')[1]).get('region')).toBe('Apuseni');
    expect(written.at(-1)).toContain('rockTypeId=2');

    fireEvent.change(region(), { target: { value: 'Apuseni, north' } });
    arrive();
    expect(region()).toHaveValue('Apuseni, north');
  });
});
