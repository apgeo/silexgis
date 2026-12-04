// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import i18n from '../i18n';

// The scene and the panel are proven by their own tests; this page only frames them.
vi.mock('../components/scene3d/Scene3DView.tsx', () => ({ default: () => null }));
vi.mock('../components/map/SelectionPanel.tsx', () => ({ default: () => null }));

const { default: Scene3DPage } = await import('./Scene3DPage.tsx');

afterEach(async () => {
  cleanup();
  await i18n.changeLanguage('en');
});

describe('Scene3DPage', () => {
  it('names the panel beside the scene "Selection", as the flat map names the same panel', async () => {
    await i18n.changeLanguage('en');
    render(<Scene3DPage />);
    expect(screen.getByRole('complementary', { name: 'Selection' })).toBeTruthy();
    expect(screen.getByText('Selection')).toBeTruthy();
    expect(screen.queryByText('Details')).toBeNull();
  });

  it('says the same in Romanian', async () => {
    await i18n.changeLanguage('ro');
    render(<Scene3DPage />);
    expect(screen.getByRole('complementary', { name: i18n.t('map.tabSelection') })).toBeTruthy();
  });
});
