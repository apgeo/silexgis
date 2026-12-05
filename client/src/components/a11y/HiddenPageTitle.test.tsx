// SPDX-License-Identifier: AGPL-3.0-or-later
import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import HiddenPageTitle from './HiddenPageTitle.tsx';

describe('HiddenPageTitle', () => {
  it('is a first-level heading a screen reader hears and the layout does not draw', () => {
    render(<HiddenPageTitle>Map</HiddenPageTitle>);
    const heading = screen.getByRole('heading', { level: 1, name: 'Map' });
    expect(heading).toHaveClass('visually-hidden');
  });
});
