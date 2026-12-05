// SPDX-License-Identifier: AGPL-3.0-or-later
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import i18n from '../../i18n';

let phone = false;
vi.mock('../../hooks/useIsMobile.ts', () => ({ useIsMobile: () => phone }));

const { default: PhoneFilterFold } = await import('./PhoneFilterFold.tsx');

function show(count: number) {
  return render(
    <PhoneFilterFold count={count} data-testid="fold">
      <input aria-label="Cave type" />
    </PhoneFilterFold>,
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
});
afterEach(() => {
  cleanup();
  phone = false;
});

describe('PhoneFilterFold', () => {
  it('leaves the filters in place on a wide screen, with no extra button', () => {
    show(2);
    expect(screen.getByRole('textbox', { name: 'Cave type' })).toBeVisible();
    expect(screen.queryByRole('button', { name: /Filters/ })).toBeNull();
  });

  it('folds the filters behind one button on a phone that says how many are on', () => {
    phone = true;
    show(2);

    const button = screen.getByRole('button', { name: 'Filters (2)' });
    expect(button).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByRole('textbox', { name: 'Cave type' })).toBeNull();

    fireEvent.click(button);
    expect(button).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByRole('textbox', { name: 'Cave type' })).toBeVisible();
  });

  it('says Filters without a number when none is on, in Romanian too', async () => {
    phone = true;
    await i18n.changeLanguage('ro');
    show(0);
    expect(screen.getByRole('button', { name: 'Filtre' })).toBeInTheDocument();
  });
});
