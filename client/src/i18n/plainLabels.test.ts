// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import en from './locales/en.json';
import ro from './locales/ro.json';

describe('labels that say what a member sees', () => {
  it('titles the forgotten-password page apart from the page that sets the new password', () => {
    // The first page asks for an address; only the emailed link lets anybody choose a password.
    for (const words of [en, ro]) {
      expect(words.auth.forgotTitle).not.toBe(words.auth.resetPasswordTitle);
    }
    expect(en.auth.forgotTitle).toBe('Reset your password');
  });

  it('names the helper layers in the layer list by what they draw, not how they work', () => {
    expect(en.tableMap.highlightLayer).not.toMatch(/pointed at/i);
    expect(en.map.overburdenHighlight).not.toMatch(/overburden/i);
    expect(ro.map.overburdenHighlight).not.toMatch(/^Citirea/);
  });

  it('names cancelling a trip, a camp or an event the same way on the button, the question and the notice', () => {
    const asked = [
      en.trips.callOffConfirm,
      en.trips.callOffSuccess,
      en.expeditions.callOffConfirm,
      en.events.callOffConfirm,
      en.events.callOffSuccess,
      en.calendar.toggleCancelled,
    ];
    for (const words of asked) {
      expect(words).not.toMatch(/call(ed)?\b.*\boff/i);
      expect(words).toMatch(/cancel/i);
    }
    expect(en.trips.callOff).toBe('Cancel trip');
  });

  it('names the report of a trip and of a camp the same way, in both languages', () => {
    for (const words of [en, ro]) {
      expect(words.expeditions.report.open).toBe(words.trips.report.open);
    }
    expect(en.trips.report.open).toBe('Report');
  });

  it('words making a camp public as the Publish button does, in the draft notice and the question', () => {
    for (const words of [en.expeditions.draftNotice, en.expeditions.publishConfirm, en.expeditions.publishConfirmOk, en.expeditions.publishSuccess]) {
      expect(words).not.toMatch(/announc/i);
    }
    expect(en.expeditions.publishConfirmOk).toBe(en.trips.publish);
    for (const words of [ro.expeditions.draftNotice, ro.expeditions.publishConfirm, ro.expeditions.publishConfirmOk, ro.expeditions.publishSuccess]) {
      expect(words).not.toMatch(/anun[țt]/i);
    }
    expect(ro.expeditions.publishConfirmOk).toBe(ro.trips.publish);
  });

  it('says a camp with no open leads has none yet, leaving the visibility caveat to its own line', () => {
    expect(en.expeditions.leadsEmpty).toBe("No open leads on this camp's trips yet.");
    for (const words of [en, ro]) {
      expect(words.expeditions.leadsEmpty).not.toMatch(/—/);
    }
  });

  it('asks the list picker to be used instead of stating that nothing is chosen', () => {
    expect(en.filters.selector.nothingChosen).toBe('Choose…');
    expect(ro.filters.selector.nothingChosen).toBe('Alege…');
  });

  it('calls the photographs page by the name its title carries on the links that open it', () => {
    expect(en.gallery.openInGallery).toContain(en.gallery.title);
    expect(ro.gallery.openInGallery).toContain(ro.gallery.title);
    expect(en.gallery.albumAddPhotos).not.toMatch(/gallery/i);
    expect(ro.gallery.albumAddPhotos).not.toMatch(/galerie/i);
  });

  it('words each import distance as a whole label, not a sentence the slider is meant to finish', () => {
    // The distance is written at the slider's far end, so a label ending "within" or "în limita
    // a" was left hanging on its own line above it.
    const labels = [
      [en.vectorImport.duplicateRadius, ro.vectorImport.duplicateRadius],
      [en.photoImport.clusterRadius, ro.photoImport.clusterRadius],
      [en.photoImport.proximityRadius, ro.photoImport.proximityRadius],
    ].flat();
    for (const label of labels) {
      expect(label).not.toMatch(/(?:within|of|a|de|la)$/u);
    }
  });

  it('words the confirm button of every import review as a verb, a count and what is made', () => {
    // "Create 3 selected" named no thing, beside "Create 3 objects" and "Create 3 trips".
    expect(en.photoImport.createSelected).toBe(en.vectorImport.createSelected);
    expect(ro.photoImport.createSelected).toBe(ro.vectorImport.createSelected);
  });
});
