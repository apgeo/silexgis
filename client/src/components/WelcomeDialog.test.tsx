// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../i18n';

const NOW = new Date('2026-12-04T12:00:00Z');
let me: Record<string, unknown> | undefined;
/** What the caller may do: no caving group and no administrator role unless a test says so. */
let capabilities: Record<string, unknown> | undefined;
const noGroups = () => ({ domains: {}, isFullAdmin: false, createInCavingGroups: { trips: [] }, testDataGenerator: false });

vi.mock('../api/hooks.ts', () => ({
  useMe: () => ({ data: me }),
  useCapabilities: () => ({ data: capabilities }),
}));

const { default: WelcomeDialog } = await import('./WelcomeDialog.tsx');
const t = i18n.getFixedT('en');

function Where() {
  return <div data-testid="where">{useLocation().pathname}</div>;
}

function show() {
  return render(
    <App>
      <MemoryRouter initialEntries={['/map']}>
        <WelcomeDialog now={NOW} />
        <Where />
      </MemoryRouter>
    </App>,
  );
}

const account = (over: Record<string, unknown> = {}) => ({
  id: 'a1',
  email: 'new.member@example.org',
  emailConfirmed: false,
  createdAt: '2026-12-03T09:00:00Z',
  ...over,
});

beforeEach(() => {
  capabilities = noGroups();
});

afterEach(async () => {
  cleanup();
  try {
    window.localStorage.clear();
  } catch {
    // nothing kept
  }
  await i18n.changeLanguage('en');
});

describe('WelcomeDialog', () => {
  it('greets a new account once, says where it stands, and offers the ways in', async () => {
    await i18n.changeLanguage('en');
    me = account();
    const first = show();
    expect(await screen.findByText(t('welcome.title'))).toBeInTheDocument();
    expect(screen.getByText(t('welcome.seeNow'))).toBeInTheDocument();
    expect(screen.getByText(t('welcome.joinGroup'))).toBeInTheDocument();
    expect(screen.getByText(t('welcome.confirmEmail', { email: 'new.member@example.org' }))).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: t('welcome.toCaves') }));
    expect(screen.getByTestId('where').textContent).toBe('/caves');
    first.unmount();

    // Seen once is seen: the same account is not greeted again in this browser.
    show();
    expect(screen.queryByText(t('welcome.title'))).toBeNull();
  });

  it('leaves out the email line once the address is confirmed', async () => {
    me = account({ emailConfirmed: true });
    show();
    expect(await screen.findByText(t('welcome.title'))).toBeInTheDocument();
    expect(screen.queryByText(/Confirm your email/)).toBeNull();
  });

  it('does not greet an account that has been here for weeks', () => {
    me = account({ createdAt: '2026-10-01T09:00:00Z' });
    show();
    expect(screen.queryByText(t('welcome.title'))).toBeNull();
  });

  // The installation's first administrator is a new account too, and sees everything already.
  it('does not greet an administrator', () => {
    me = account();
    capabilities = { ...noGroups(), isFullAdmin: true };
    show();
    expect(screen.queryByText(t('welcome.title'))).toBeNull();
  });

  // An account an administrator created and put in a caving group is not told it sees only what
  // every account sees, nor sent to ask for a place it already has.
  it('does not send an account already in a caving group to ask for one', async () => {
    me = account();
    capabilities = { ...noGroups(), createInCavingGroups: { trips: [{ id: 'g1', name: 'Club' }] } };
    show();
    expect(await screen.findByText(t('welcome.title'))).toBeInTheDocument();
    expect(screen.queryByText(t('welcome.seeNow'))).toBeNull();
    expect(screen.queryByText(t('welcome.joinGroup'))).toBeNull();
    expect(screen.getByText(t('welcome.inGroup'))).toBeInTheDocument();
  });

  // Until the caller's rights are known nothing is said about them, rather than the wrong thing.
  it('waits for the caller\'s rights before greeting', () => {
    me = account();
    capabilities = undefined;
    show();
    expect(screen.queryByText(t('welcome.title'))).toBeNull();
  });

  it('is written in Romanian too', () => {
    const ro = i18n.getFixedT('ro');
    for (const key of ['title', 'seeNow', 'joinGroup', 'inGroup', 'toCaves', 'toDashboard', 'toSettings']) {
      expect(ro(`welcome.${key}`)).not.toBe(t(`welcome.${key}`));
    }
  });
});
