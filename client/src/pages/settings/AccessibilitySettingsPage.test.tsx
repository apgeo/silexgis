// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import { DEFAULT_APPEARANCE, useUiPrefsStore } from '../../stores/uiPrefsStore.ts';

const savePreferences = vi.fn();

vi.mock('../../api/hooks/accountPrefs.ts', () => ({
  useSaveAccountPreferences: () => ({ mutate: savePreferences }),
}));

// The language switch saves to the account, which is not this page's to prove.
vi.mock('../../i18n/languageChoice.ts', () => ({
  useLanguageChoice: () => ({ language: 'en', choose: vi.fn() }),
}));

const { default: AccessibilitySettingsPage } = await import('./AccessibilitySettingsPage.tsx');

function show() {
  return render(
    <App>
      <AccessibilitySettingsPage />
    </App>,
  );
}

/** Everything this browser keeps that the tests below set, back as a fresh browser has it. */
function forget() {
  const prefs = useUiPrefsStore.getState();
  prefs.setLandingPage('map');
  prefs.setMapChromeHidden(false);
  prefs.setAppearance(DEFAULT_APPEARANCE);
  prefs.setCenterlineLimits({});
  prefs.setMeshesInViewLimits({});
}

beforeEach(() => {
  savePreferences.mockReset();
  forget();
});

afterEach(() => {
  cleanup();
  forget();
  localStorage.removeItem('silexgis.uiPrefs');
});

describe('what this browser alone keeps, on the accessibility page', () => {
  it('is the page the application opens on and the map’s controls, and no rendering budget', () => {
    show();

    expect(screen.getByRole('combobox', { name: 'Open the app on' })).toBeInTheDocument();
    expect(screen.getByRole('switch', { name: 'Hide the on-map controls' })).toBeInTheDocument();
    // The budgets for what the map and the 3D view draw are numbers, and all of them are on the
    // advanced page: none is left here to be set in two places.
    expect(screen.queryAllByRole('spinbutton')).toHaveLength(0);
  });

  it('puts back what the page shows, and leaves the budgets kept on the advanced page alone', () => {
    const prefs = useUiPrefsStore.getState();
    prefs.setLandingPage('dashboard');
    prefs.setMapChromeHidden(true);
    prefs.setAppearance({ theme: 'dark', density: 'compact', reduceMotion: true });
    prefs.setCenterlineLimits({ detailZoom: 16, maxPaths: 40000 });
    prefs.setMeshesInViewLimits({ maxCaves: 30 });
    show();

    fireEvent.click(screen.getByRole('button', { name: 'Reset these' }));

    const after = useUiPrefsStore.getState();
    expect(after.landingPage).toBe('map');
    expect(after.mapChromeHidden).toBe(false);
    expect(after.appearance).toEqual(DEFAULT_APPEARANCE);
    // Written through the account's one writer, which merges it into the stored document.
    expect(savePreferences).toHaveBeenCalled();
    // A button that emptied numbers this page does not show would do it where nobody is looking.
    expect(after.centerlineDetailZoom).toBe(16);
    expect(after.centerlineMaxPaths).toBe(40000);
    expect(after.meshesInViewMaxCaves).toBe(30);
  });
});

describe('what travels with the account, on the accessibility page', () => {
  it('switches the overview map', () => {
    show();

    fireEvent.click(screen.getByRole('switch', { name: 'Small overview map in the corner of the map' }));

    expect(useUiPrefsStore.getState().overviewMap).toBe(true);
    useUiPrefsStore.getState().setOverviewMap(false);
  });
});

describe('the accessibility page after language moved to the account', () => {
  // Language is not appearance: it lives in "Language and region" under Account.
  it('no longer offers the language', () => {
    show();
    expect(screen.queryByRole('combobox', { name: 'Language' })).toBeNull();
  });

  // Each switch's description used to be laid out by hand beside some switches and missing from
  // others; one row component now says what every switch does, and ties it to the switch.
  it('describes every switch, and ties the description to it', () => {
    show();
    for (const name of ['Reduce motion', 'Higher contrast', 'Small overview map in the corner of the map', 'Hide the on-map controls']) {
      const control = screen.getByRole('switch', { name });
      const describedBy = control.getAttribute('aria-describedby');
      expect(describedBy, name).toBeTruthy();
      expect(document.getElementById(describedBy!)?.textContent, name).toBeTruthy();
    }
  });
});
