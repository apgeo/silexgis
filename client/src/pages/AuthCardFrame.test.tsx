// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import i18n from '../i18n';
import { chosenHere } from '../i18n/languageStorage.ts';
import AuthCardFrame from './AuthCardFrame.tsx';

afterEach(async () => {
  cleanup();
  try {
    window.localStorage.clear();
  } catch {
    // a browser without storage has nothing to clear
  }
  await i18n.changeLanguage('en');
});

describe('AuthCardFrame', () => {
  it('offers English and Romanian before anybody has signed in, and remembers the choice here', async () => {
    await i18n.changeLanguage('en');
    render(
      <AuthCardFrame>
        <p>{i18n.t('auth.signIn')}</p>
      </AuthCardFrame>,
    );
    const switcher = screen.getByTestId('auth-language');
    expect(switcher).toBeInTheDocument();
    fireEvent.click(screen.getByText('RO'));
    expect(i18n.resolvedLanguage).toBe('ro');
    expect(chosenHere()).toBe(true);
    fireEvent.click(screen.getByText('EN'));
    expect(i18n.resolvedLanguage).toBe('en');
  });
});
