// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it, beforeEach, afterEach } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import i18n from '../i18n';
import FoldedHint from './FoldedHint.tsx';

beforeEach(async () => {
  await i18n.changeLanguage('en');
});
afterEach(cleanup);

describe('FoldedHint', () => {
  it('opens folded to one line, keeps the whole text in the page, and unfolds on More', () => {
    render(<FoldedHint data-testid="hint">A long explanation of what this section does and why.</FoldedHint>);

    const hint = screen.getByTestId('hint');
    expect(hint).toHaveTextContent('A long explanation of what this section does and why.');
    expect(hint.querySelector('[data-folded="true"]')).not.toBeNull();

    const more = screen.getByRole('button', { name: 'More' });
    expect(more).toHaveAttribute('aria-expanded', 'false');
    fireEvent.click(more);

    expect(hint.querySelector('[data-folded="true"]')).toBeNull();
    const less = screen.getByRole('button', { name: 'Less' });
    expect(less).toHaveAttribute('aria-expanded', 'true');
    fireEvent.click(less);
    expect(hint.querySelector('[data-folded="true"]')).not.toBeNull();
  });

  it('says More and Less in Romanian too', async () => {
    await i18n.changeLanguage('ro');
    render(<FoldedHint>Text</FoldedHint>);
    expect(screen.getByRole('button', { name: 'Mai mult' })).toBeInTheDocument();
  });
});
