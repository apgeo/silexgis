// SPDX-License-Identifier: AGPL-3.0-or-later

// The colours the data overlays are drawn in, in one place because more than one renderer draws
// them now. The flat map strokes them onto a canvas and the 3D scene bakes them into marker
// images; the two are not required to be pixel-identical, but a viewer moving between them has to
// recognise the same cave as the same cave, and that stops being true the moment one of the two
// files quietly picks a different teal.
//
// Deliberately free of any rendering library so both sides can import it.

export const entrancePalette = {
  /** An entrance whose coordinates are the surveyed ones. */
  point: '#146262',
  /** An entrance shown snapped to the protection grid rather than where it really is. */
  approximate: '#d46b08',
  /** A server-side aggregation of several entrances, labelled with how many. */
  cluster: '#0f4c4c',
  stroke: '#ffffff',
} as const;

export const surfaceFeaturePalette = {
  /** Fallback dot for a feature type with no symbol file of its own. */
  point: '#7a5c1e',
  line: '#8c4a2f',
  fill: 'rgba(140, 74, 47, 0.15)',
  stroke: '#ffffff',
  highlight: '#1677ff',
  highlightHalo: 'rgba(22, 119, 255, 0.25)',
  /** An unsaved edit the server refused on the last Save: it has to be found among its look-alikes. */
  refused: '#cf1322',
  refusedHalo: 'rgba(207, 19, 34, 0.25)',
} as const;

/**
 * What was read rather than found: lineaments, geophysical survey lines and the anomalies read off
 * them. Away from the brown every mapped feature is drawn in; see `lineKindAppearance.ts`.
 */
export const interpretedPalette = {
  lineament: '#7b2d8b',
  geophysics: '#0b7285',
  geophysicsFill: 'rgba(11, 114, 133, 0.12)',
} as const;

/**
 * Geological units, filled by rock class. The karstifiable classes take the blues, violets and
 * teals geology maps conventionally give carbonates and evaporites; the others take earth tones
 * and greys, so karstifiable ground reads as one family at a glance before any one class is
 * told apart. A unit nobody classified is left unfilled behind a dashed grey outline, and one
 * whose stored class is not in the vocabulary behind a dotted magenta one: the first is simply
 * not known yet, the second is a record somebody should correct.
 */
export const lithologyPalette = {
  classes: {
    limestone: '#3d7cc9',
    dolomite: '#6f63c7',
    marble: '#3ea6bd',
    gypsum_anhydrite: '#b55db3',
    salt: '#d0679f',
    conglomerate_calcareous: '#2e9480',
    sandstone: '#d39b32',
    shale_marl: '#8f7d5d',
    granite: '#c55a4f',
    crystalline_schist: '#7d8f4c',
    volcanic: '#9a4d26',
    unconsolidated: '#c9b45a',
    other: '#8c8c8c',
  } as Readonly<Record<string, string>>,
  /** Fill opacity over the class colour: the basemap's relief has to stay readable under it. */
  fillAlpha: 0.32,
  unclassified: '#8c8c8c',
  unrecognised: '#c41d7f',
} as const;

export const centerlinePalette = {
  line: '#7a1f1f',
  /** Light casing stroked under the line where it is worth a second pass over the geometry. */
  casing: 'rgba(255, 255, 255, 0.7)',
} as const;

/**
 * Where two caves come closest. Deliberately unlike the survey colours it is drawn among: it is
 * not a thing that was surveyed, it is an answer to a question somebody asked, and it should not
 * be mistaken for a passage.
 */
export const closestApproachPalette = {
  line: '#0958d9',
  /** Casing under the line and halo behind its label, so both stay legible over any basemap. */
  casing: 'rgba(255, 255, 255, 0.85)',
} as const;

/**
 * The mark a link from the coordinate converter puts on the main map: a ring in the converter's
 * own marker colour, so the mark on the big map is recognisably the one from the small one.
 */
export const temporaryMarkerPalette = {
  fill: '#146262',
  casing: '#ffffff',
} as const;

/**
 * The one reading on an overburden curve a reader pressed, marked where it was taken.
 *
 * A bright red is chosen against everything else drawn near it: the survey line under it is a dark
 * desaturated maroon and the answer-to-a-question blue is already spoken for, so the mark reads as
 * neither a passage nor a measurement between caves. It is transient — one point at a time, gone
 * when the reader presses elsewhere — which is why it is allowed to be the loudest thing on the
 * map for as long as it is there.
 */
/** The dashed line drawn on the map to ask for a terrain profile. */
export const terrainProfilePalette = { line: '#fa8c16' } as const;

/** The outline of the ground draining to a place, and the mark on the place itself. */
export const catchmentPalette = {
  line: '#0958d9',
  fill: 'rgba(9, 88, 217, 0.18)',
  casing: 'rgba(255, 255, 255, 0.85)',
} as const;

export const overburdenHighlightPalette = {
  mark: '#f5222d',
  /** Casing under the mark and halo behind its label, so both stay legible over any basemap. */
  casing: 'rgba(255, 255, 255, 0.85)',
} as const;

/**
 * The three things a trip can be drawn as, and they are three because they mean three different
 * things. The shape a trip drew of itself is where the party worked; its meeting point is where
 * the party gathered, which is routinely a car park in a village; and a dot inherited from a cave
 * the trip names is neither — it is the cave's own surveyed entrance, standing in for a trip that
 * recorded no geometry at all.
 *
 * Drawing any two of them alike would put a car park where the reader read a cave, so each is
 * given both its own colour and its own outline: filled disc, hollow ring, square. Colour alone
 * is not enough — a reader who cannot separate teal from magenta still has to be able to tell a
 * worked cave from a rendezvous.
 */
export const tripPalette = {
  /** Where the trip worked: the shape it drew of itself. */
  sketch: '#146262',
  /** Wash under a sketch that is a line or an area rather than a single point. */
  sketchFill: 'rgba(20, 98, 98, 0.2)',
  /** Where its party met: a different place, drawn hollow so it cannot be mistaken for the first. */
  meeting: '#bc5090',
  /** The hollow ring's centre — near-opaque rather than clear, so the basemap does not read as fill. */
  meetingCentre: 'rgba(255, 255, 255, 0.9)',
  /**
   * A position the trip never stated, inherited from a cave it names. Deliberately unlike both of
   * the trip's own statements: it is an answer assembled from somewhere else, and a reader must
   * not take it for a coordinate the trip recorded.
   */
  derived: '#5a3fa0',
  stroke: '#ffffff',
} as const;

/**
 * Where the people of a watch are drawn on a survey model.
 *
 * <b>Both are opaque, and that is a correctness requirement rather than a preference.</b> The
 * survey viewer hands a marker's colour straight to a point material, whose parser accepts an
 * `rgba()` string, discards the alpha with a console warning and keeps the three channels — so a
 * 25%-black "muted" colour arrives as solid black and a 25%-white one as solid white, the second of
 * which is the most prominent thing on a dark scene. On this surface the distinction between who is
 * still underground and who has come out is the one that matters, so it may not be expressed in an
 * alpha that never survives.
 *
 * <b>Chosen against the viewer's background, not the application's.</b> The scene behind these is
 * the viewer's own dark grey whatever theme the page is in, and the colours already on it are the
 * viewer's: red default stations, yellow junctions, white entrances, cyan linked stations. A caver
 * is neither a station nor a passage, and carries their name beside them.
 */
export const trackedCaverPalette = {
  /** Still underground: the application's teal, lifted to read on the viewer's dark scene. */
  underground: '#3ab5b5',
  /** Reported out — their marker is where they were, not where they are. Quiet, but not invisible. */
  out: '#9a9a9a',
} as const;

/**
 * Photographs held by a photo library this installation does not own — one hue per library.
 *
 * Deliberately clear of every hue already on this map: the entrance teal, the approximate-entrance
 * orange, the surface-feature browns, the centerline maroon, the closest-approach blue, and the
 * purple the in-house photo pin is drawn in (which lives inline in that layer rather than here).
 * Two pins for the same photograph is a real state — one library may hold what the other does not,
 * which is the comparison this exists for — so the two libraries have to be told apart at a glance
 * and neither may be mistaken for a photograph this installation holds itself.
 */
export const libraryPhotoPalette = {
  immich: '#c41d7f',
  photoprism: '#237804',
  stroke: '#ffffff',
} as const;

/**
 * Station points pinned onto a scanned cave map.
 *
 * Drawn over paper — a scan is mostly white or sepia with dark ink — so the pin is the
 * application's own dark teal with a white stroke: a pinned station is a surveyed fact,
 * not an annotation, and it should read as kin to the entrance dot on the geo map. The
 * label halo is the near-opaque white the other over-ink labels already use, because a
 * station name printed over hatching is unreadable without one.
 */
export const rasterMapPalette = {
  station: '#146262',
  // A place a phone pinned, drawn apart from the survey's stations on the same sheet.
  place: '#9a3412',
  stroke: '#ffffff',
  labelHalo: 'rgba(255, 255, 255, 0.85)',
} as const;

/** Where the feature-type symbol images are served from; the server sends the file name only. */
export function featureSymbolUrl(symbolFile: string): string {
  return `/feature_symbols/${encodeURIComponent(symbolFile)}`;
}

/**
 * The colours a layer drawn from a saved filter can take, in the order a new layer is given them.
 *
 * Six, and chosen to be told apart from each other and from everything above: the main entrance
 * layer's teal and its snapped orange, the features' brown, the centreline maroon, the measurement
 * blue and the highlight red are all left out, so a filter layer laid over the main one never
 * reads as part of it. The keys are what a saved view stores, so a colour can be retuned here
 * without every view that names it changing meaning.
 */
export const filterLayerPalette = {
  violet: '#722ed1',
  magenta: '#c41d7f',
  indigo: '#1d39c4',
  green: '#389e0d',
  gold: '#ad8b00',
  slate: '#434343',
} as const;

export type FilterLayerColor = keyof typeof filterLayerPalette;

/**
 * The density overlay's fills. A sequential ramp from pale to dark in one hue family, so "more"
 * always reads as "darker" whichever basemap is under it, and the hot and cold spots of the
 * hot-spot reading in two hues far from that ramp so they are never taken for a density band.
 * Partly transparent on purpose: a cell is a statement about an area, and the ground under it is
 * what that statement is about.
 *
 * Fixed colours rather than theme tokens, like every other overlay in this file: the basemap they
 * are laid over is the same in the light and the dark theme, so a ramp that followed the theme
 * would change what a colour means on an unchanged map. Where the app's theme does matter — the
 * legend's swatches on the panel — the legend frames them with the theme's own border colour.
 */
export const karstDensityPalette = {
  ramp: [
    'rgba(255, 237, 160, 0.55)',
    'rgba(254, 178, 76, 0.6)',
    'rgba(253, 141, 60, 0.65)',
    'rgba(227, 26, 28, 0.7)',
    'rgba(128, 0, 38, 0.75)',
  ],
  hot: 'rgba(215, 48, 31, 0.7)',
  cold: 'rgba(43, 140, 190, 0.7)',
  cellStroke: 'rgba(80, 80, 80, 0.35)',
} as const;

/**
 * The fill of one density band out of `bandCount`, lowest first. With as many bands as the ramp
 * has colours each band takes its own; with fewer — fixed bands an installation configured — the
 * bands are spread over the whole ramp, so the lowest is always the palest and the highest always
 * the darkest. The map and its legend both colour through this, so they cannot disagree.
 */
export function densityBandFill(band: number, bandCount: number): string {
  const ramp = karstDensityPalette.ramp;
  if (bandCount <= 1) {
    return ramp[ramp.length - 1];
  }
  const index = bandCount >= ramp.length
    ? Math.min(band, ramp.length - 1)
    : Math.round((band * (ramp.length - 1)) / (bandCount - 1));
  return ramp[Math.max(0, Math.min(index, ramp.length - 1))];
}

/**
 * The karstification-index choropleth's fills, one per class from very low to very high, plus
 * a neutral for an area nothing could be measured in. Purples, so an area's class is never read
 * as a density band (those are the yellow-to-red ramp above) when both overlays are on. The fill
 * is translucent for the same reason the density cells are; the stroke is the class's own colour
 * at full strength so the outline of a pale class still reads over a pale basemap, and the
 * legend draws its swatches from the same pairs so the two always agree.
 */
export const karstIndexPalette = {
  classes: {
    veryLow: { fill: 'rgba(218, 218, 235, 0.5)', stroke: '#9e9ac8' },
    low: { fill: 'rgba(188, 189, 220, 0.55)', stroke: '#807dba' },
    moderate: { fill: 'rgba(158, 154, 200, 0.6)', stroke: '#6a51a3' },
    high: { fill: 'rgba(117, 107, 177, 0.65)', stroke: '#54278f' },
    veryHigh: { fill: 'rgba(84, 39, 143, 0.7)', stroke: '#3f007d' },
    unknown: { fill: 'rgba(140, 140, 140, 0.2)', stroke: '#8c8c8c' },
  },
  /** Outline and label of the area under the cursor or selected. */
  highlight: '#1f1f1f',
  labelHalo: 'rgba(255, 255, 255, 0.9)',
} as const;

/**
 * The depth-coloured passage layer: one colour per class of rock over the passage, from the class
 * of passage reading at or above its ground (first) through the shallowest to the deepest. A
 * sequential light-to-dark ramp, so more rock reads as darker, with the first class set apart in
 * a hue the ramp does not use because it marks a reading to be checked, not a depth. The colours
 * are the ones the legend draws, so the two cannot disagree.
 */
export const passageDepthPalette = {
  classes: ['#c2185b', '#ffe08a', '#f9b24e', '#ea7a3a', '#c2483f', '#7d2a73', '#3a1a5c'],
  /** Light stroke under the line, so it stays legible over a dark basemap. */
  casing: 'rgba(255, 255, 255, 0.75)',
} as const;

/** An analysis of a passage network, leg by leg: from little to much, in the order of the passage depths. */
export const karstDrawingPalette = {
  ramp: ['#eeb62f', '#ea8f2e', '#dc6236', '#b83a4a', '#7d2a73', '#3a1a5c'],
  /** A leg with no figure, or one that carries nothing. */
  none: '#8c8c8c',
  casing: 'rgba(255, 255, 255, 0.85)',
  /** The same amounts over the 3D viewer's black, where the more is the brighter. */
  rampOnBlack: ['#6a55c9', '#a84fb0', '#dc5a80', '#f28350', '#f9b63a', '#fdf28c'],
  /** The stations of a place worth checking: over the 3D viewer's black, and as writing on its grey plates. */
  place: '#fdf28c',
} as const;
