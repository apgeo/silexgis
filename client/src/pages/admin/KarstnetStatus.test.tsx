// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import type { components } from '../../api/schema';
import KarstnetStatus from './KarstnetStatus.tsx';

type Status = components['schemas']['KarstnetStatusDto'];

const { statusSpy } = vi.hoisted(() => ({ statusSpy: vi.fn() }));

vi.mock('../../api/hooks/maintenance.ts', async (original) => ({
  ...(await original<typeof import('../../api/hooks/maintenance.ts')>()),
  useKarstnetStatus: (...args: unknown[]) => statusSpy(...args),
}));

const healthy: Status = {
  enabled: true,
  workerRunning: true,
  workerSeenAt: '2026-12-24T10:00:00Z',
  karstnetVersion: '2.0.0',
  waiting: 0,
  measured: 12,
  agree: 12,
  differ: 0,
  failed: 0,
  unchecked: 0,
  surveys: [],
  hiddenSurveys: 0,
};

function show(status: Partial<Status> = {}, isError = false) {
  statusSpy.mockReturnValue({ isError, data: isError ? undefined : { ...healthy, ...status } });
  return render(
    <MemoryRouter>
      <KarstnetStatus enabled />
    </MemoryRouter>,
  );
}

afterEach(cleanup);

describe('how the karstnet checks stand', () => {
  it('says the worker runs and what it confirmed, and warns of nothing', () => {
    show();
    expect(screen.getByTestId('karstnet-worker')).toHaveTextContent('running (karstnet 2.0.0)');
    expect(screen.getByTestId('karstnet-counts')).toHaveTextContent('Confirmed by karstnet: 12; different: 0');
    expect(screen.queryByRole('alert')).toBeNull();
    expect(screen.queryByText(/Checks waiting/)).toBeNull();
  });

  it('warns when the worker stopped, and when none was ever seen', () => {
    show({ workerRunning: false });
    expect(screen.getByRole('alert')).toHaveTextContent('it was last seen');
    cleanup();
    show({ workerRunning: false, workerSeenAt: null, karstnetVersion: null });
    expect(screen.getByRole('alert')).toHaveTextContent('No karstnet worker has been seen');
  });

  it('names each survey that differs, the figure in the words of the cave page, and both values', () => {
    show({
      agree: 10,
      differ: 1,
      failed: 1,
      hiddenSurveys: 3,
      surveys: [
        {
          surveyModelId: 'm1',
          surveyModelName: 'Survey one',
          caveId: 'c1',
          caveName: 'Cave one',
          karstnetVersion: '2.0.0',
          checkedAt: '2026-12-24T09:00:00Z',
          failureCode: null,
          differences: [
            { figure: 'metrics.meanTortuosity', ours: 1.25, karstnet: null },
            { figure: 'a.newOne', ours: 1, karstnet: 2 },
          ],
        },
        {
          surveyModelId: 'm2',
          surveyModelName: 'Survey two',
          caveId: 'c2',
          caveName: 'Cave two',
          karstnetVersion: '2.0.0',
          checkedAt: '2026-12-24T09:00:00Z',
          failureCode: 'karstnet.time_limit',
          differences: [],
        },
      ],
    });
    const first = screen.getByTestId('karstnet-survey-m1');
    expect(first).toHaveTextContent('Wandering: SilexGIS 1.25, karstnet undefined');
    expect(first).toHaveTextContent('a.newOne: SilexGIS 1, karstnet 2');
    expect(screen.getByRole('link', { name: 'Cave one' })).toHaveAttribute('href', '/caves/c1');
    expect(screen.getByTestId('karstnet-survey-m2')).toHaveTextContent('ran past the time one check is allowed');
    expect(screen.getByTestId('karstnet-hidden')).toHaveTextContent('3');
  });

  it('draws nothing where the installation runs no worker, and says so when the read failed', () => {
    const { container } = show({ enabled: false });
    expect(container).toBeEmptyDOMElement();
    cleanup();
    show({}, true);
    expect(screen.getByText('How the karstnet checks stand could not be read just now.')).toBeInTheDocument();
  });
});
