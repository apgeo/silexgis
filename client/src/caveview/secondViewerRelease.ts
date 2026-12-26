// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * What is known of the second viewer's library release this application vendors, ahead of
 * loading it: where it is served from, what it says it can do when it is ready, and which formats
 * it has been shown to name stations of the way this application stores them.
 *
 * Kept apart from the code that drives the library, with nothing imported, so the browser test
 * that measures these facts against the vendored files can read them without the application's
 * modules around them.
 */

/**
 * The library's file, under the release-named folder of `public/` it is vendored in. A new
 * release goes into a folder of its own and changes this with the facts below.
 */
export const DANKEZ_CAVEVIEW_LIBRARY = '/dankez-caveview/lib/v2.5.28-slx.14/lochviewer.js';

/**
 * What the library release this application is written against reports when it is ready
 * (v2.5.28-slx.14), written down so a place can decide whether to offer the second viewer without
 * first fetching two megabytes of it to ask.
 *
 * <b>A prediction, kept honest twice.</b> A mounted viewer's features are always worked out from
 * what that viewer really reported, never from this; and a browser test mounts the vendored
 * library and fails when what it reports is not exactly this list. So a release vendored without
 * this being brought up to date is caught, and a viewer that turns out to lack what a place needs
 * is replaced by the embedded one rather than believed.
 */
export const SECOND_VIEWER_DECLARED: { capabilities: readonly string[]; options: readonly string[] } = {
  capabilities: [
    'open',
    'chrome.full',
    'chrome.none',
    'language',
    'stationPick',
    'chrome.compact',
    'close',
    'progress',
    'drawn',
    'options',
    'theme',
    'views',
    'camera',
    'fullscreen',
    'surveyTree',
    'stationList',
    'resolveRef',
    'focus',
    'mark',
    'sections',
    'legPick',
    'entrancePick',
    'fullInterface',
    'fullControls',
    'build',
    'slimToolbar',
  ],
  options: [
    'legs',
    'splays',
    'surfaceLegs',
    'stations',
    'stationLabels',
    'entrances',
    'walls',
    'scraps',
    'box',
    'grid',
    'hud',
    'shading',
    'projection',
    'autoRotate',
    'autoRotateSpeed',
    'stationLabelScale',
  ],
};

/**
 * The formats whose stations the two viewers have been shown to name alike — the same set of
 * stations, under the same full paths, at the same places — by the browser test that puts the same
 * files through both.
 *
 * <b>A format is listed only once that test has run green for it, and that is the order on
 * purpose.</b> The library says of itself that it names the stations of `.lox` and `.3d` files the
 * embedded viewer's way; this application stores those names in anchors, pins and reported
 * positions, so it believes the claim only for a format it has measured. A format is added here by
 * the change that shows it, and the same test fails when this list and what it measures disagree —
 * in either direction. A format not listed is still shown by the second viewer; its stations are
 * not picked, listed, linked or flown to there.
 */
export const FORMATS_WITH_AGREED_NAMES: ReadonlySet<string> = new Set<string>(['.3d', '.lox']);
