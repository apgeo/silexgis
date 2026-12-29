// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import { secondViewerFeatures, SECOND_VIEWER_FEATURES } from './secondViewerHost.ts';
import { CAVEVIEW_FEATURES, featuresWithModel } from './surveyViewerHost.ts';
import {
  lostToTheFile,
  PLACE_NEEDS,
  storedSurveyViewer,
  surveyViewerOffer,
  viewersOfferedAt,
  viewerToShow,
  type SurveyViewerPlace,
} from './surveyViewerPlaces.ts';

const PLACES = Object.keys(PLACE_NEEDS) as SurveyViewerPlace[];

/**
 * What the library's first release reported when ready: it opened a file, reported a clicked
 * station, and had no strip of controls, no flying to a station and no entrance clicks. A real
 * build that some places could show and others could not.
 */
const FIRST_RELEASE = secondViewerFeatures({
  capabilities: ['open', 'chrome.full', 'chrome.none', 'language', 'stationPick'],
  options: [],
});

describe('surveyViewerOffer', () => {
  it('offers the embedded viewer at every place, with nothing left out', () => {
    for (const place of PLACES) {
      expect(surveyViewerOffer(place, CAVEVIEW_FEATURES), place).toEqual({
        offered: true,
        missing: [],
        without: [],
      });
    }
  });

  it('offers the second viewer at every place, and says what each place does without under it', () => {
    expect(surveyViewerOffer('modelWindow', SECOND_VIEWER_FEATURES)).toEqual({
      offered: true,
      missing: [],
      without: ['stationMedia', 'compare'],
    });
    expect(surveyViewerOffer('mapPane', SECOND_VIEWER_FEATURES)).toEqual({
      offered: true,
      missing: [],
      without: ['compare'],
    });
    expect(surveyViewerOffer('popOutWindow', SECOND_VIEWER_FEATURES)).toEqual({
      offered: true,
      missing: [],
      without: ['compare'],
    });
    expect(surveyViewerOffer('uploadResult', SECOND_VIEWER_FEATURES)).toEqual({
      offered: true,
      missing: [],
      without: [],
    });
    expect(surveyViewerOffer('joinPick', SECOND_VIEWER_FEATURES)).toEqual({ offered: true, missing: [], without: [] });
  });

  it('keeps the embedded viewer where a build lacks what the place cannot do without', () => {
    expect(surveyViewerOffer('modelWindow', FIRST_RELEASE)).toMatchObject({
      offered: false,
      missing: ['toolbar', 'focus'],
    });
    expect(surveyViewerOffer('mapPane', FIRST_RELEASE)).toMatchObject({ offered: false, missing: ['focus'] });
    expect(surveyViewerOffer('popOutWindow', FIRST_RELEASE)).toMatchObject({
      offered: false,
      missing: ['focus', 'entrancePick'],
    });
    expect(surveyViewerOffer('joinPick', FIRST_RELEASE)).toMatchObject({ offered: false, missing: ['focus'] });
  });

  it('offers a build that only shows a file where showing is all the place needs', () => {
    expect(surveyViewerOffer('uploadResult', FIRST_RELEASE)).toEqual({
      offered: true,
      missing: [],
      without: ['toolbar', 'labelScale', 'fullscreen'],
    });
  });

  it('offers nothing to a viewer that can do nothing', () => {
    for (const place of PLACES) {
      expect(surveyViewerOffer(place, new Set()).offered, place).toBe(false);
    }
  });
});

describe('viewersOfferedAt', () => {
  it('lists both viewers, the embedded one first, where both can serve the place', () => {
    for (const place of PLACES) {
      expect(viewersOfferedAt(place), place).toEqual(['caveview', 'lochviewer']);
    }
  });

  it('lists the embedded viewer alone where the second cannot serve the place', () => {
    const features = { caveview: CAVEVIEW_FEATURES, lochviewer: FIRST_RELEASE };
    expect(viewersOfferedAt('modelWindow', features)).toEqual(['caveview']);
    expect(viewersOfferedAt('uploadResult', features)).toEqual(['caveview', 'lochviewer']);
  });

  it('always lists the embedded viewer, which every place falls back to', () => {
    const features = { caveview: new Set<never>(), lochviewer: new Set<never>() };
    expect(viewersOfferedAt('modelWindow', features)).toEqual(['caveview']);
  });
});

describe('lostToTheFile', () => {
  it('is nothing for a file whose stations the viewer names', () => {
    const withModel = featuresWithModel(SECOND_VIEWER_FEATURES, { names: true, tree: true });
    for (const place of PLACES) {
      expect(lostToTheFile(place, SECOND_VIEWER_FEATURES, withModel), place).toEqual([]);
    }
  });

  it('is everything about names for a file whose stations the viewer cannot name', () => {
    const withModel = featuresWithModel(SECOND_VIEWER_FEATURES, { names: false, tree: true });
    expect(lostToTheFile('modelWindow', SECOND_VIEWER_FEATURES, withModel)).toEqual([
      'stationPick',
      'focus',
      'legPick',
      'stationList',
    ]);
    expect(lostToTheFile('mapPane', SECOND_VIEWER_FEATURES, withModel)).toEqual(['focus']);
    // An entrance is clicked by its marker, not by a station's name.
    expect(lostToTheFile('popOutWindow', SECOND_VIEWER_FEATURES, withModel)).toEqual(['focus']);
    expect(lostToTheFile('uploadResult', SECOND_VIEWER_FEATURES, withModel)).toEqual([]);
  });

  it('does not list again what the viewer never had', () => {
    const withModel = featuresWithModel(FIRST_RELEASE, { names: false, tree: false });
    expect(lostToTheFile('modelWindow', FIRST_RELEASE, withModel)).toEqual(['stationPick']);
  });
});

describe('storedSurveyViewer', () => {
  it('reads back either viewer', () => {
    expect(storedSurveyViewer('lochviewer')).toBe('lochviewer');
    expect(storedSurveyViewer('caveview')).toBe('caveview');
  });

  it('takes anything else for no choice, which is the embedded viewer', () => {
    for (const stored of [undefined, null, '', 'LochViewer', 'dankez', 1, true, {}, ['lochviewer']]) {
      expect(storedSurveyViewer(stored), String(stored)).toBe('caveview');
    }
  });
});

describe('viewerToShow', () => {
  it('is the preferred viewer where the place offers it', () => {
    expect(viewerToShow('lochviewer', ['caveview', 'lochviewer'])).toBe('lochviewer');
    expect(viewerToShow('caveview', ['caveview', 'lochviewer'])).toBe('caveview');
  });

  it('is the embedded viewer where the place does not offer the preferred one', () => {
    expect(viewerToShow('lochviewer', ['caveview'])).toBe('caveview');
  });
});
