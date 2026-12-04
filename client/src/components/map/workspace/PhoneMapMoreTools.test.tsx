// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../../i18n';
import PhoneMapMoreTools from './PhoneMapMoreTools.tsx';

beforeEach(async () => {
  await i18n.changeLanguage('en');
});
afterEach(cleanup);

function show(onOpenHelp = vi.fn()) {
  render(
    <MemoryRouter initialEntries={['/map']}>
      <Routes>
        <Route path="/map" element={<PhoneMapMoreTools onOpenHelp={onOpenHelp} />} />
        <Route path="/map3d" element={<span data-testid="scene3d-page" />} />
      </Routes>
    </MemoryRouter>,
  );
  return onOpenHelp;
}

describe('the phone map’s More tools', () => {
  it('opens the 3D view as its own page, since a phone has no room for a pane beside the map', async () => {
    show();
    fireEvent.click(screen.getByRole('button', { name: 'More tools' }));
    fireEvent.click(await screen.findByText('Open the 3D view'));
    expect(screen.getByTestId('scene3d-page')).toBeInTheDocument();
  });

  it('opens the help', async () => {
    const onOpenHelp = show();
    fireEvent.click(screen.getByRole('button', { name: 'More tools' }));
    fireEvent.click(await screen.findByText('Keyboard shortcuts'));
    expect(onOpenHelp).toHaveBeenCalledTimes(1);
  });

  it('says it in Romanian too', async () => {
    await i18n.changeLanguage('ro');
    show();
    expect(screen.getByRole('button', { name: 'Mai multe unelte' })).toBeInTheDocument();
  });
});
