// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, describe, expect, it } from 'vitest';
import '../../i18n';
import DroppedWindowNotice from './DroppedWindowNotice.tsx';

const show = (address: string) =>
  render(
    <MemoryRouter initialEntries={[address]}>
      <DroppedWindowNotice />
    </MemoryRouter>,
  );

afterEach(cleanup);

describe('a link whose days are the wrong way round', () => {
  it('says the days were left out, since the trips shown are more than the link asked for', () => {
    show('/trip-logs?from=2026-06-02&to=2026-06-01');
    expect(screen.getByTestId('trip-window-dropped')).toBeTruthy();
  });

  it('says nothing about a link whose days stand in order', () => {
    show('/trip-logs?from=2026-06-01&to=2026-06-02');
    expect(screen.queryByTestId('trip-window-dropped')).toBeNull();
  });
});
