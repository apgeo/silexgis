// SPDX-License-Identifier: AGPL-3.0-or-later
import i18next from 'i18next';
import i18n from './index.ts';
import { CHOICE_KEY } from './languageStorage.ts';
import { BUILT_IN_NAMES } from './builtInNames.ts';
import { describe, expect, it } from 'vitest';
import type {
  AccessDomainName,
  AccessScopeKind,
  ActivityState,
  ClosestApproach,
  ExpeditionUncoveredTrip,
  NotificationCategoryName,
  NotificationChannelName,
  NotificationChoice,
  NotificationDeliveryStatus,
  NotificationRetryOutcome,
  CalendarSource,
  SearchDocumentItem,
  TerrainBuildPhase,
  TerrainBuildSourceKind,
  PatternCaveat,
  PatternFigure,
  PatternRule,
  PatternRuleOutcome,
  SpeleogeneticPatternKind,
  TerrainBuildStatus,
  TripCsvDateOrderSource,
  TripCsvDiagnosticCode,
  TripCsvEncoding,
  TripCsvEncodingSource,
  TripCsvField,
  TripPositionEventKind,
  TripTrackingState,
  SurveyModelInfo,
  TerrainDerivativeLayerInfo,
  CavePotentialModelInfo,
  CavePotentialResultInfo,
  TerrainFlowProduct,
  TerrainFlowResultInfo,
} from '../api/hooks.ts';
import type {
  TerrainCandidate,
  TerrainCandidateState,
  TerrainSearchInfo,
  TerrainSearchKind,
  TerrainSearchParameters,
} from '../api/hooks/terrainSearch.ts';
import type { components } from '../api/schema';
import { FEATURE_TYPE_GROUP_ORDER } from '../components/map/featureTypeGroups.ts';
import { COMPASS_POINTS } from '../components/map/hillshadeDirections.ts';
import type { RegistryTileName } from '../pages/dashboard/RegistryTiles.tsx';
import type { RegistryMeasureSource } from '../components/statistics/registryStatisticsFilter.ts';
import { TimelineScopeKinds } from '../components/statistics/registryTimelineFilter.ts';
import { MOVIE_PRESETS } from '../caveview/movie/moviePresets.ts';
import { MOVIE_VIEW_DIRECTIONS, MOVIE_VIEW_LAYERS } from '../caveview/movie/movieSettings.ts';
import type { MovieProgress } from '../caveview/movie/movieRecorder.ts';
import {
  MOVIE_ASPECTS,
  MOVIE_CAVER_LABELS,
  MOVIE_COLOUR_BY,
  MOVIE_FORMATS,
  MOVIE_QUALITIES,
  MOVIE_SETTINGS_GROUPS,
  MOVIE_SHADINGS,
} from '../components/caveview/movie/movieChoices.ts';
import type { DrawShape } from '../map/mapEdit.ts';
import { RESLINK_ANCHOR_KINDS, RESLINK_TARGET_TYPES } from '../components/reslinks/registry.ts';
import {
  SEEDED_RELATION_CODES,
  DIRECTED_RELATION_CODES,
  TRIP_ROLE_CODES,
} from '../components/reslinks/relations.ts';
import {
  SEEDED_TRIP_SECTION_ENUM_VALUES,
  SEEDED_TRIP_SECTION_FIELD_CODES,
} from '../components/trips/tripSectionFields.ts';
import { SEEDED_CONTINUATION_STATE_CODES } from '../components/expeditions/continuationStates.ts';
import { SEEDED_EXPEDITION_ROSTER_ROLE_CODES } from '../components/expeditions/rosterRoles.ts';
import { SEEDED_PARTICIPANT_ROLE_CODES } from '../components/trips/participantRoles.ts';
import { TRACKING_CSV_PROBLEMS } from '../components/trips/trackingCsvProblems.ts';
import { TRACKING_PROBLEM_MESSAGE_KEYS } from '../components/trips/trackingProblems.ts';
import { PUBLISHED_LINK_STATUSES } from '../pages/admin/publishedLinkStatuses.ts';
import { KARSTNET_FAILURE_TEXT_KEYS, KARSTNET_FIGURE_TEXT_KEYS } from '../pages/admin/karstnetFigures.ts';
import { MAINTENANCE_SWEEP_TEXT_KEYS } from '../pages/admin/maintenanceSweeps.ts';
import { SEEDED_TRIP_TYPE_CODES } from '../components/trips/tripTypes.ts';
import {
  HILLSHADE_LIGHTINGS,
  RUGGEDNESS_FITS,
  SLOPE_UNITS,
  SURFACE_FITS,
  TERRAIN_DERIVATIVE_KINDS,
  type ColourRampProblem,
  type TerrainDerivativeKind,
  type TerrainDerivativeStaleReason,
} from '../pages/admin/terrain/terrainDerivative.ts';
import { TERRAIN_PROBLEM_MESSAGE_KEYS } from '../pages/admin/terrain/terrainProblems.ts';
import {
  WORKER_BUILD_REASONS,
  WORKER_CAPABILITIES,
  WORKER_OPENINGS,
  WORKER_OWN_REASONS,
  WORKER_REFUSAL_KEYS,
  WORKER_STATES,
} from '../components/pipelines/admin/pipelineWorkerWords.ts';
import { SURVEY_MODEL_PROBLEM_MESSAGE_KEYS } from '../pages/caves/surveyModelProblems.ts';
import {
  ARTEFACT_KINDS,
  COMPILER_MODES,
  CONFINEMENTS,
  CONFINEMENT_SCOPES,
  JOB_LANES,
  KILLED_BY_REASONS,
  SERVICE_STATES,
  SERVER_PLACES,
  STEP_TYPES,
} from '../components/pipelines/pipelineResources.ts';
import { CHART_PERIODS } from '../components/statistics/buildChartOption.ts';
import {
  COMPARE_STATES,
  PUBLICATION_MODES,
  PUBLICATION_STATUSES,
  PUBLISH_MODES,
  PUBLISH_OUTCOMES,
  PUBLISH_POWERS,
  PUBLISH_TO_CHOICES,
  RECORD_AGREEMENTS,
  RECORD_FIGURES,
  SLOT_ROLES,
} from '../components/pipelines/publishing.ts';
import { EVIDENCE_FILTERS, MOVE_REFUSALS, WEAK_RUNGS } from '../components/pipelines/data/pipelineDataValues.ts';
import { SETTINGS_SECTIONS } from '../pages/settings/sections.ts';
import { RECORD_GROUPINGS } from '../pages/calendar/recordGrouping.ts';
import type { TerrainDepthBand } from '../pages/admin/terrain/terrainDepth.ts';
import type { FlybyRenderFileRole, FlybyRenderPhaseWord, FlybyRenderReason } from '../api/hooks/flybyRenders.ts';
import en from './locales/en.json';
import ro from './locales/ro.json';

function flattenKeys(value: object, prefix = ''): string[] {
  return Object.entries(value).flatMap(([key, child]) =>
    typeof child === 'object' && child !== null
      ? flattenKeys(child, `${prefix}${key}.`)
      : [`${prefix}${key}`],
  );
}

/**
 * Every source file's text, read through the bundler rather than the filesystem so this
 * stays inside the app's own module world (the browser type project has no `node:fs`).
 */
const sourceText = import.meta.glob('../**/*.{ts,tsx}', {
  query: '?raw',
  import: 'default',
  eager: true,
}) as Record<string, string>;

function lookup(locale: object, key: string): unknown {
  return key
    .split('.')
    .reduce<unknown>(
      (node, part) =>
        typeof node === 'object' && node !== null ? (node as Record<string, unknown>)[part] : undefined,
      locale,
    );
}

/**
 * Every resource domain the server publishes, listed so the labels can be checked against
 * it. The type makes the list exhaustive in both directions: a domain added on the server
 * fails to compile here until it is named, and a name that is no longer a domain fails too.
 * Without this, a new domain would reach the rules editor and the permission preview
 * showing its own lookup key where its name belongs.
 */
const accessDomains: Record<AccessDomainName, true> = {
  features: true,
  tripLogs: true,
  geofiles: true,
  georeferencedMaps: true,
  mapViews: true,
  files: true,
  documents: true,
  expeditions: true,
  checklists: true,
  events: true,
  mapLayers: true,
  tags: true,
  taxonomies: true,
  cavers: true,
  cavingGroups: true,
  users: true,
  permissionGroups: true,
  featureSets: true,
  settings: true,
  messageTemplates: true,
  audit: true,
  jobs: true,
  terrain: true,
  uploadReview: true,
  scanProfiles: true,
  pipelineProjects: true,
  pipelineTemplates: true,
};

/**
 * The same exhaustiveness, for what a rule can be scoped to. The rules editor builds its
 * scope list from the server's catalogue and labels each option by looking the scope kind
 * up here, so a scope added on the server ships as a raw lookup key until it is named —
 * silently, because nothing else in the client mentions the vocabulary.
 */
/**
 * Every kind of event a person can be notified about. Three things read this vocabulary by name —
 * the notification settings page, the page an opt-out link lands on, and the inbox — and none has
 * any other mention of it, so a category added on the server ships showing its own lookup key in
 * every language with nothing failing. The type closes it in both directions: a new category
 * fails to compile here until it is named, and a name that is no longer a category fails too.
 */
const uncoveredReasons: Record<NonNullable<ExpeditionUncoveredTrip['reason']> | 'none', true> = {
  none: true,
  notAdministered: true,
  beyondHolding: true,
};

const notificationCategories: Record<NotificationCategoryName, true> = {
  cavingGroupMembership: true,
  permissionGranted: true,
  tripParticipation: true,
  tripPublished: true,
  tripNeedsAttention: true,
  uploadAwaitingReview: true,
  uploadReviewed: true,
  jobCompleted: true,
  securityAlerts: true,
  tripPlanning: true,
  tripCallout: true,
  commentReply: true,
  commentOnMine: true,
  groupAnnouncement: true,
  expeditionUpdate: true,
  storageAlert: true,
  mapUpdated: true,
};

/**
 * Every channel the preference matrix has a column for, and every answer a cell can hold. Both are
 * looked up by building the key from the value, which no check over literal lookups can see — and
 * the matrix renders one column and three options per cell entirely from these, so a channel or an
 * answer added on the server would show its own lookup key in every language with nothing failing.
 * The channel list cannot come from the generated client: the server's channel type is bit flags
 * and crosses the boundary as a plain string, so this is the only place it is closed.
 */
const notificationChannels: Record<NotificationChannelName, true> = {
  inApp: true,
  email: true,
  sms: true,
};

const notificationChoices: Record<NotificationChoice, true> = {
  off: true,
  immediate: true,
  daily: true,
};

/**
 * Every state a delivery can be in, and every answer a hand-driven retry can give. The operator's
 * delivery page builds both lookups from the value it was handed — a status badge, and the sentence
 * an operator is shown after asking for one message to be sent again — so a state or an outcome
 * added on the server would show its own lookup key in every language with nothing failing. The
 * retry outcomes matter most: four of the six are refusals, and a refusal that renders as a key is
 * a refusal nobody reads.
 */
const deliveryStatuses: Record<NotificationDeliveryStatus, true> = {
  pending: true,
  deferred: true,
  sent: true,
  dead: true,
  loggedOnly: true,
};

const retryOutcomes: Record<NotificationRetryOutcome, true> = {
  notFound: true,
  notDead: true,
  templateUnknown: true,
  unreachable: true,
  suppressed: true,
  queued: true,
};

/**
 * Every source an upload batch can come from. The uploads page prints a batch's source through a
 * key built from the value, so a source added on the server would show as its own lookup key.
 */
/**
 * The states a repository build and each of its steps can be in, and what can start one: the
 * cave's repository card prints each through a key built from the value.
 */
const pipelineStatuses: Record<components['schemas']['PipelineStatus'], true> = {
  queued: true,
  running: true,
  succeeded: true,
  failed: true,
  skipped: true,
  cancelled: true,
};

const pipelineTriggers: Record<components['schemas']['PipelineTrigger'], true> = {
  poll: true,
  manual: true,
  retry: true,
};

const workerPreferences: Record<components['schemas']['WorkerPreference'], true> = {
  local: true,
  workers: true,
};

const uploadSources: Record<components['schemas']['UploadSource'], true> = {
  interactive: true,
  archive: true,
  serverDirectory: true,
  surveyUpload: true,
};

/**
 * Everything a Blender bundle of a flyby can be said to leave out. The movie panel lists each by a
 * key built from the name the server knows it by, so a name added there would show as its own
 * lookup key in the list a reader is told to check before making the file.
 */
const flybyBundleOmissions: Record<components['schemas']['FlybyBundleOmission'], true> = {
  ground: true,
  surfaceOpening: true,
  featureOutlines: true,
  scans: true,
  mapLayers: true,
  tracks: true,
  wallsNotDownloaded: true,
  moreCavesInView: true,
  moreMarkers: true,
};

/**
 * What the server-render panel names a running render's phase by, and a result file by its role:
 * both keys are built from the value, so one added without words would show as its lookup key.
 */
const flybyRenderPhases: Record<FlybyRenderPhaseWord, true> = {
  claimed: true,
  downloading: true,
  checking: true,
  rendering: true,
  composing: true,
  collectingOutputs: true,
  uploading: true,
  done: true,
  working: true,
};

const flybyRenderFileRoles: Record<FlybyRenderFileRole, true> = {
  movie: true,
  still: true,
  subtitles: true,
  log: true,
  status: true,
};

/** Why a render failed, as the panel says it: the key is built from the reason. */
const flybyRenderReasons: Record<FlybyRenderReason, true> = {
  refused: true,
  badJob: true,
  checksum: true,
  download: true,
  upload: true,
  cancelled: true,
  timedOut: true,
  blenderNotFound: true,
  blenderTooOld: true,
  diskSpace: true,
  scriptError: true,
  crashed: true,
  noOutput: true,
  error: true,
  interrupted: true,
  timeLimit: true,
  notTaken: true,
};

const accessScopeKinds: Record<AccessScopeKind, true> = {
  all: true,
  own: true,
  cavingGroup: true,
  subtree: true,
  featureSet: true,
  cabinet: true,
  object: true,
};

/**
 * The divisions a content hit can honestly be placed in. "whole" is deliberately absent: it
 * means the format numbers nothing, and the whole point of the distinction is that such a hit
 * is shown without a position rather than with an invented one. A label for it would be the
 * lie the type exists to prevent, so this list must stay one shorter than the server's enum.
 */
type NumberedDivision = Exclude<SearchDocumentItem['division'], 'whole'>;
const numberedDivisions: Record<NumberedDivision, true> = {
  page: true,
  sheet: true,
  slide: true,
};

/**
 * Every lifecycle state the server publishes. The badge looks its label up by the value it was
 * given, so an unnamed state ships as a raw lookup key where a word belongs — and the states a
 * trip cannot hold today are named too, because they belong to the same vocabulary and will
 * start arriving without any client change when the activities that use them land.
 */
const activityStates: Record<ActivityState, true> = {
  draft: true,
  proposed: true,
  planned: true,
  confirmed: true,
  done: true,
  published: true,
  cancelled: true,
  delayed: true,
};

/**
 * The vocabularies a terrain build is described by. The list and the pipeline view look each
 * label up by the value the server sent, so an unnamed one ships as a raw lookup key in the column
 * that says whether a build worked — and the scanner that checks written-out keys cannot see these,
 * because they are built from the value rather than typed out.
 */
const terrainBuildStatuses: Record<TerrainBuildStatus, true> = {
  queued: true,
  running: true,
  succeeded: true,
  failed: true,
};

/**
 * The states a survey model passes through. The list looks each one up by the value the server
 * sent, so an unnamed one ships as a raw key in the column a reader watches to learn whether the
 * walls they uploaded are drawable yet.
 */
const surveyModelStatuses: Record<SurveyModelInfo['status'], true> = {
  ready: true,
  pending: true,
  processing: true,
  failed: true,
};

/**
 * The formats a survey model can be in. The Format column looks each one up by the value the
 * server sent, so an unnamed one ships as a raw key beside three readable names.
 */
const surveyModelFormats: Record<SurveyModelInfo['format'], true> = {
  lox: true,
  survex3d: true,
  stl: true,
  laz: true,
  las: true,
};

/**
 * How a trip's live tracking can stand, and what one report about somebody can say. Both are
 * looked up by building the key from the value — the badge on the panel, the picker the report is
 * recorded through, the column that says what each person last said — so a value added on the
 * server ships as its own lookup key on a surface people read to learn where a party is. The types
 * close both in both directions: a new one fails to compile here until it is named, and a name
 * that is no longer one of them fails too.
 */
const trackingStates: Record<TripTrackingState, true> = {
  off: true,
  armed: true,
  closed: true,
};

const trackingKinds: Record<TripPositionEventKind, true> = {
  entered: true,
  atStation: true,
  atDepth: true,
  note: true,
  exited: true,
  caveNote: true,
};

const terrainBuildPhases: Record<TerrainBuildPhase, true> = {
  pending: true,
  fetch: true,
  prepare: true,
  bake: true,
  validate: true,
  publish: true,
};

const terrainSourceKinds: Record<TerrainBuildSourceKind, true> = {
  fetched: true,
  uploaded: true,
  serverDirectory: true,
};

/**
 * The pictures that can be computed from a build, and the states each passes through. The
 * request form offers every kind by name, the register and the map's layer list print the kind
 * under each picture, and both look the state up from the value the server sent — all built from
 * the value, so none of it is visible to the scan of written-out keys. A kind added on the server
 * fails to compile here until it is named, in both languages, and the form's own list is held to
 * the same set so that a kind it has stopped offering cannot keep its wording unnoticed.
 */
const terrainDerivativeKinds: Record<TerrainDerivativeKind, true> = {
  hillshade: true,
  slope: true,
  aspect: true,
  ruggednessIndex: true,
  positionIndex: true,
  roughness: true,
  colourRelief: true,
  contours: true,
  geomorphons: true,
};

const terrainDerivativeStatuses: Record<TerrainDerivativeLayerInfo['status'], true> = {
  queued: true,
  computing: true,
  ready: true,
  failed: true,
};

/** Where a run of a cave-potential model has got to; the badge beside a result is looked up from it. */
const cavePotentialStatuses: Record<CavePotentialResultInfo['status'], true> = {
  queued: true,
  computing: true,
  ready: true,
  failed: true,
};

/** Where a water-flow run has got to; the badge beside it is looked up from it. */
const terrainFlowStatuses: Record<TerrainFlowResultInfo['status'], true> = {
  queued: true,
  computing: true,
  ready: true,
  failed: true,
};

/** The pictures of a water-flow run; each is named, and has a legend, by the value sent. */
const terrainFlowProducts: Record<TerrainFlowProduct, true> = {
  accumulation: true,
  wetness: true,
  planCurvature: true,
  profileCurvature: true,
};

/** The registry's charts on the dashboard; each tile's title is looked up from its name. */
const registryTiles: Record<RegistryTileName, true> = {
  lengths: true,
  lengthDepth: true,
  boxes: true,
  discoveries: true,
  trips: true,
};

/** Where a measurement comes from; the heading over it is looked up from that. */
const registryMeasureSources: Record<RegistryMeasureSource, true> = {
  record: true,
  network: true,
  survey: true,
};

/** How a cave-potential model comes by its weights; the method's name is looked up from the value sent. */
const cavePotentialMethods: Record<CavePotentialModelInfo['method'], true> = {
  directWeights: true,
  pairwiseComparison: true,
  frequencyRatio: true,
  weightsOfEvidence: true,
};

/** The closed vocabularies of a search of the elevation, each looked up from the value sent. */
const terrainSearchStatuses: Record<TerrainSearchInfo['status'], true> = {
  queued: true,
  computing: true,
  ready: true,
  failed: true,
};
const terrainSearchKinds: Record<TerrainSearchKind, true> = { depressions: true, entrances: true };
const terrainCandidateKinds: Record<TerrainCandidate['kind'], true> = { depression: true, pit: true, drop: true };
const terrainCandidateStates: Record<TerrainCandidateState, true> = {
  new: true,
  accepted: true,
  rejected: true,
  unsure: true,
};
const terrainSearchParameters: Record<keyof TerrainSearchParameters, true> = {
  minDepthM: true,
  minAreaM2: true,
  maxAreaM2: true,
  minRoundness: true,
  minSideSteepnessDegrees: true,
  minDropSteepnessDegrees: true,
};

/** Why a picture is out of date; the hint under the badge is looked up from the reason sent. */
const terrainDerivativeStaleReasons: Record<TerrainDerivativeStaleReason, true> = {
  elevationReplaced: true,
  methodRevised: true,
};

/** The three refusals a colour ramp can meet, each worded where the ramp is edited. */
const colourRampProblems: Record<ColourRampProblem, true> = {
  tooShort: true,
  heightMissing: true,
  duplicate: true,
};

/**
 * The sentence that says what a chosen depth is asking for is looked up the same way, from a band
 * this application decides rather than from anything the server sends. It is the one line on the
 * form that explains the number, so an unnamed band renders as its own key exactly where somebody
 * is trying to understand what they are about to ask for.
 */
const terrainDepthBands: Record<TerrainDepthBand, true> = {
  coarse: true,
  coverage: true,
  fine: true,
  survey: true,
};

/**
 * Why a measurement between two caves is missing, as the server words it. The panel looks the
 * sentence up by the value it was sent, so a reason added on the server ships as its own lookup
 * key exactly where the explanation belongs — and the key is built from a template, which the
 * scan of written-out keys below cannot see. "none" is deliberately absent: it means there IS a
 * measurement, so it never reaches the lookup and a sentence for it would be a sentence that
 * could only ever be wrong.
 */
type ClosestApproachAbsent = Exclude<ClosestApproach['absence'], 'none'>;
const closestApproachAbsences: Record<ClosestApproachAbsent, true> = {
  noLineWork: true,
  noAltitudes: true,
  altitudesRelative: true,
};

/**
 * What the altitude check can say about an entrance. The table labels each row by building the key
 * from the verdict it was sent, so a verdict added on the server would show its own lookup key.
 */
const entranceAltitudeVerdicts: Record<components['schemas']['EntranceAltitudeVerdict'], true> = {
  notRecorded: true,
  notModelled: true,
  agrees: true,
  disagrees: true,
};

/**
 * The terrain measures and their class codes, as the server's terrain statistics name them. Both
 * cross the boundary as plain strings, so this is the only place they are closed: a class or a
 * measure added there would reach the charts and tables as its own lookup key. Keep in step with
 * the server's list of class codes per measure. Landform classes are the exception: they are named
 * by the landform picture's own legend keys, which are not repeated here.
 */
const TERRAIN_STAT_MEASURES = ['slope', 'aspect', 'position', 'landform'];
const TERRAIN_STAT_CLASSES = [
  ...['lt5', '5to15', '15to30', '30to45', 'gt45'],
  ...['n', 'ne', 'e', 'se', 's', 'sw', 'w', 'nw'],
  ...['hollow', 'level', 'rise'],
];

/**
 * The shapes a feature can be drawn as. The chooser that appears when a kind accepts more than
 * one of them names each by looking it up, so an unnamed shape is offered to the drawer as a raw
 * key on the button they are about to press.
 */
const drawShapes: Record<DrawShape, true> = {
  Point: true,
  LineString: true,
  Polygon: true,
};
/**
 * Every family of dated record the calendar can answer with. The kind column looks its label up
 * by the word the row carries, so a family added on the server puts a raw lookup key in the
 * column until it is named — and a label left behind for a family that no longer exists is an
 * offer nothing can take up.
 */
const calendarSources: Record<CalendarSource, true> = {
  tripLog: true,
  expedition: true,
  event: true,
};

describe('the language this application opens in', () => {
  // Asserted here because the tests themselves are pinned to English in the setup file, so no
  // other assertion in the suite can see this — and every one of them would keep passing if the
  // default silently went back to English.
  it('is Romanian, for a browser that has never been told otherwise', () => {
    // i18next normalises a string to an array.
    expect(i18n.options.fallbackLng).toEqual(['ro']);
  });

  it('settles the language from a deliberate choice and from nothing else', () => {
    // The detector's default order consults the browser's own languages, which on most machines
    // says English — so leaving it in place would mean the fallback above was almost never
    // reached and the application opened in English for nearly everybody.
    expect(i18n.options.detection?.order).toEqual(['localStorage']);
    // The one key the switch writes. If these two ever named different keys nothing would fail:
    // every visit would re-detect, and the choice made last time would never be found again.
    expect(i18n.options.detection?.lookupLocalStorage).toBe(CHOICE_KEY);
    // The detector's own cache is not written; it would record what was detected rather than
    // what was chosen, and the rule that adopts an account's language reads the absence of a
    // choice to decide whether it may act at all.
    expect(i18n.options.detection?.caches).toEqual([]);
  });
});

// EN and RO must be maintained together.
describe('i18n locales', () => {
  it('en and ro define exactly the same keys', () => {
    expect(flattenKeys(ro).sort()).toEqual(flattenKeys(en).sort());
  });

  it('no empty translations', () => {
    const empty = (locale: object) =>
      flattenKeys(locale).filter((key) =>
        key.split('.').reduce<unknown>((node, part) => (node as Record<string, unknown>)[part], locale) === '',
      );
    expect(empty(en)).toEqual([]);
    expect(empty(ro)).toEqual([]);
  });

  // The section list builds its label key from a template, which the "every key the code asks
  // for" scan below cannot see. Without this, a section added with no label ships as the raw
  // key `settings.nav.<name>` in the menu and every test stays green.
  it('every settings section is named in both locales, and none is left over', () => {
    const names = [...SETTINGS_SECTIONS];
    const enNames: Record<string, string> = en.settings.nav;
    const roNames: Record<string, string> = ro.settings.nav;
    expect(names.filter((name) => !enNames[name])).toEqual([]);
    expect(names.filter((name) => !roNames[name])).toEqual([]);
    expect(Object.keys(enNames).sort()).toEqual([...names].sort());
  });

  it('every access domain the server publishes is named in both locales', () => {
    const names = Object.keys(accessDomains);
    const enDomains: Record<string, string> = en.access.domains;
    const roDomains: Record<string, string> = ro.access.domains;
    expect(names.filter((name) => !enDomains[name])).toEqual([]);
    expect(names.filter((name) => !roDomains[name])).toEqual([]);
    // The reverse direction too: a leftover label for a domain the server dropped would
    // sit unnoticed in both files forever.
    expect(Object.keys(enDomains).sort()).toEqual(names.sort());
  });

  it('every survey model state is named in both locales, and none is left over', () => {
    const names = Object.keys(surveyModelStatuses);
    const enNames: Record<string, string> = en.surveyModels.statusValues;
    const roNames: Record<string, string> = ro.surveyModels.statusValues;
    expect(names.filter((name) => !enNames[name])).toEqual([]);
    expect(names.filter((name) => !roNames[name])).toEqual([]);
    expect(Object.keys(enNames).sort()).toEqual(names.sort());
    expect(Object.keys(roNames).sort()).toEqual(names.sort());
  });

  /**
   * The movie dialog looks most of its choices up by the id of the choice — each view layer, each
   * format and its help line, each frame shape, quality, label style, colouring, shading, group and
   * export stage — so the scan for written-out keys sees none of them. Without this a layer added to
   * the settings would be offered to the reader as a raw lookup key beside its neighbours.
   */
  it('every choice the movie dialog offers is named in both locales, and none is left over', () => {
    const progressStages: Record<MovieProgress['stage'], true> = { sampling: true, rendering: true, finishing: true };
    const families: [string, readonly string[]][] = [
      ['layers', MOVIE_VIEW_LAYERS.map(({ key }) => key)],
      ['formats', MOVIE_FORMATS],
      ['formatHelp', MOVIE_FORMATS],
      ['aspects', MOVIE_ASPECTS.map(({ id }) => id)],
      ['qualities', MOVIE_QUALITIES],
      ['caverLabels', MOVIE_CAVER_LABELS],
      ['colourByValues', MOVIE_COLOUR_BY],
      ['colourByHelp', MOVIE_COLOUR_BY],
      ['shadings', ['default', ...MOVIE_SHADINGS.map(({ id }) => id)]],
      ['groups', MOVIE_SETTINGS_GROUPS],
      ['presets', MOVIE_PRESETS],
      ['presetHelp', MOVIE_PRESETS],
      ['rotationModes', ['speed', 'fullTurn']],
      ['timelineModes', ['calendar', 'together']],
      ['timelineHelp', ['calendar', 'together']],
      ['cameras', ['perspective', 'orthographic']],
      ['viewDirections', MOVIE_VIEW_DIRECTIONS],
      // 'starting' is asked for by name, before the recorder has said anything.
      ['progress', ['starting', ...Object.keys(progressStages)]],
    ];
    for (const [family, ids] of families) {
      for (const locale of [en, ro]) {
        const names = lookup(locale, `caveview.movie.${family}`) as Record<string, string> | undefined;
        expect(names, family).toBeDefined();
        expect(ids.filter((id) => !names![id]), family).toEqual([]);
        expect(Object.keys(names!).sort(), family).toEqual([...ids].sort());
      }
    }
  });

  it('every survey model format is named in both locales, and none is left over', () => {
    const names = Object.keys(surveyModelFormats);
    const enNames: Record<string, string> = en.surveyModels.formats;
    const roNames: Record<string, string> = ro.surveyModels.formats;
    expect(names.filter((name) => !enNames[name])).toEqual([]);
    expect(names.filter((name) => !roNames[name])).toEqual([]);
    expect(Object.keys(enNames).sort()).toEqual(names.sort());
    expect(Object.keys(roNames).sort()).toEqual(names.sort());
  });

  /**
   * The refusals an upload runs into are worded through a lookup table rather than written out at
   * the call, so the scan that reads keys straight out of the source text cannot see any of them.
   * Without this, somebody told their survey file was turned away would be shown a lookup key.
   */
  it('every survey model refusal has wording in both locales, and none is left over', () => {
    const keys = Object.values(SURVEY_MODEL_PROBLEM_MESSAGE_KEYS);
    expect(keys.length).toBeGreaterThan(5);
    for (const locale of [en, ro]) {
      expect(keys.filter((key) => typeof lookup(locale, key) !== 'string')).toEqual([]);
    }
    const named = keys.map((key) => key.replace('surveyModels.problems.', '')).sort();
    expect(Object.keys(en.surveyModels.problems).sort()).toEqual(named);
    expect(Object.keys(ro.surveyModels.problems).sort()).toEqual(named);
  });

  it('every tracking state and report kind is named in both locales, and none is left over', () => {
    const cases: [string[], Record<string, string>, Record<string, string>][] = [
      [Object.keys(trackingStates), en.trips.tracking.stateValues, ro.trips.tracking.stateValues],
      [Object.keys(trackingKinds), en.trips.tracking.kinds, ro.trips.tracking.kinds],
    ];
    for (const [names, enNames, roNames] of cases) {
      expect(names.filter((name) => !enNames[name])).toEqual([]);
      expect(names.filter((name) => !roNames[name])).toEqual([]);
      expect(Object.keys(enNames).sort()).toEqual(names.sort());
      expect(Object.keys(roNames).sort()).toEqual(names.sort());
    }
  });

  /**
   * The refusals the tracking routes answer with are worded through a lookup table rather than
   * written out at each call, so the scan below cannot see any of them. Without this, somebody
   * refused while trying to record where a party is would be shown a lookup key — on the one
   * surface where the sentence is the whole point of showing anything.
   */
  it('every tracking refusal has wording in both locales, and none is left over', () => {
    const keys = Object.values(TRACKING_PROBLEM_MESSAGE_KEYS);
    expect(keys.length).toBeGreaterThan(10);
    for (const locale of [en, ro]) {
      expect(keys.filter((key) => typeof lookup(locale, key) !== 'string')).toEqual([]);
    }
    // And the reverse: wording kept for a code the server no longer answers with would sit here
    // unread, with nothing else ever saying so. One code, one sentence — a shared one would make
    // two different refusals indistinguishable to whoever has to act on them.
    const named = keys.map((key) => key.replace('trips.tracking.problems.', '')).sort();
    expect(named).toEqual([...new Set(named)]);
    expect(Object.keys(en.trips.tracking.problems).sort()).toEqual(named);
    expect(Object.keys(ro.trips.tracking.problems).sort()).toEqual(named);
  });

  /**
   * The sheet importer's findings, which arrive as bare names in a response rather than through
   * the refusal table above. A finding with no wording is shown as `PlaceLabelAmbiguous` on the
   * one screen whose entire job is telling a reviewer what to go and fix, so the absence has to
   * fail here instead of reaching them.
   */
  it('every tracking sheet problem is worded in both locales, and none is left over', () => {
    const names = [...TRACKING_CSV_PROBLEMS].sort();
    expect(names.length).toBeGreaterThan(20);
    expect(Object.keys(en.trips.tracking.csvImport.problemNames).sort()).toEqual(names);
    expect(Object.keys(ro.trips.tracking.csvImport.problemNames).sort()).toEqual(names);
  });

  /** And the column roles the mapping screen offers, which the server publishes by name too. */
  it('every tracking sheet column role is named in both locales, and none is left over', () => {
    const roles = [
      'RecordedAt',
      'Date',
      'Time',
      'Depth',
      'Station',
      'ToStation',
      'Place',
      'Cavers',
      'Team',
      'Note',
      'Details',
      'State',
    ].sort();
    expect(Object.keys(en.trips.tracking.csvImport.fields).sort()).toEqual(roles);
    expect(Object.keys(ro.trips.tracking.csvImport.fields).sort()).toEqual(roles);
  });

  it('every terrain build status, phase, source kind and depth band is named in both locales', () => {
    const cases: [string[], Record<string, string>, Record<string, string>][] = [
      [Object.keys(terrainBuildStatuses), en.terrain.statuses, ro.terrain.statuses],
      [Object.keys(terrainBuildPhases), en.terrain.phases, ro.terrain.phases],
      [Object.keys(terrainSourceKinds), en.terrain.sourceKinds, ro.terrain.sourceKinds],
      [Object.keys(terrainDepthBands), en.terrain.depthBands, ro.terrain.depthBands],
    ];
    for (const [names, enNames, roNames] of cases) {
      expect(names.filter((name) => !enNames[name])).toEqual([]);
      expect(names.filter((name) => !roNames[name])).toEqual([]);
      // And the reverse: a label kept for a value the server no longer sends would sit unnoticed.
      expect(Object.keys(enNames).sort()).toEqual(names.sort());
      expect(Object.keys(roNames).sort()).toEqual(names.sort());
    }
  });

  it('every state of a cave-potential run is named in both locales', () => {
    const names = Object.keys(cavePotentialStatuses);
    expect(Object.keys(en.cavePotential.statuses).sort()).toEqual([...names].sort());
    expect(Object.keys(ro.cavePotential.statuses).sort()).toEqual([...names].sort());
  });

  it('every state and picture of a water-flow run is named and explained in both locales', () => {
    for (const locale of [en, ro]) {
      expect(Object.keys(locale.terrainFlow.statuses).sort()).toEqual(Object.keys(terrainFlowStatuses).sort());
      const products = Object.keys(terrainFlowProducts).sort();
      expect(Object.keys(locale.terrainFlow.products).sort()).toEqual(products);
      for (const product of products as TerrainFlowProduct[]) {
        expect(Object.keys(locale.terrainFlow.legend[product]).sort()).toEqual(['high', 'hint', 'low']);
      }
    }
  });

  it('every chart of the registry on the dashboard is titled in both locales', () => {
    const names = Object.keys(registryTiles);
    for (const locale of [en, ro]) {
      const titles: Record<string, string> = locale.dashboard.registry;
      expect(names.filter((name) => !titles[name])).toEqual([]);
    }
  });

  it('every heading of the measurements and every subject of a timeline is named in both locales', () => {
    for (const locale of [en, ro]) {
      expect(Object.keys(locale.registryStats.measureSources).sort()).toEqual(
        Object.keys(registryMeasureSources).sort(),
      );
      expect(Object.keys(locale.registryTimeline.scope).sort()).toEqual([...TimelineScopeKinds].sort());
    }
  });

  it('every method of a cave-potential model is named in both locales', () => {
    const names = Object.keys(cavePotentialMethods);
    expect(Object.keys(en.cavePotential.methods).sort()).toEqual([...names].sort());
    expect(Object.keys(ro.cavePotential.methods).sort()).toEqual([...names].sort());
  });

  it('everything a search of the elevation can answer with is named in both locales', () => {
    for (const { terrainSearch: words } of [en, ro]) {
      expect(Object.keys(words.statuses).sort()).toEqual(Object.keys(terrainSearchStatuses).sort());
      expect(Object.keys(words.kinds).sort()).toEqual(Object.keys(terrainSearchKinds).sort());
      expect(Object.keys(words.candidateKinds).sort()).toEqual(Object.keys(terrainCandidateKinds).sort());
      expect(Object.keys(words.states).sort()).toEqual(Object.keys(terrainCandidateStates).sort());
      expect(Object.keys(words.parameters).sort()).toEqual(Object.keys(terrainSearchParameters).sort());
    }
  });

  it('every kind of derived picture, its states and its choices are named in both locales', () => {
    const kinds = Object.keys(terrainDerivativeKinds);
    // The form offers exactly the kinds the server knows: one it stopped offering would keep its
    // wording here unnoticed, and one it offered that the server lacks would be refused on send.
    expect([...TERRAIN_DERIVATIVE_KINDS].sort()).toEqual([...kinds].sort());
    const cases: [string[], Record<string, string>, Record<string, string>][] = [
      [kinds, en.terrain.derivatives.kinds, ro.terrain.derivatives.kinds],
      [Object.keys(terrainDerivativeStatuses), en.terrain.derivatives.statuses, ro.terrain.derivatives.statuses],
      [Object.keys(terrainDerivativeStaleReasons), en.terrain.derivatives.staleHints, ro.terrain.derivatives.staleHints],
      [[...HILLSHADE_LIGHTINGS], en.terrain.derivativeForm.lightings, ro.terrain.derivativeForm.lightings],
      [[...SURFACE_FITS], en.terrain.derivativeForm.surfaceFits, ro.terrain.derivativeForm.surfaceFits],
      [[...SLOPE_UNITS], en.terrain.derivativeForm.slopeUnits, ro.terrain.derivativeForm.slopeUnits],
      [[...RUGGEDNESS_FITS], en.terrain.derivativeForm.ruggednessFits, ro.terrain.derivativeForm.ruggednessFits],
      [Object.keys(colourRampProblems), en.terrain.derivativeForm.rampProblems, ro.terrain.derivativeForm.rampProblems],
      [[...COMPASS_POINTS], en.terrain.directions.compass, ro.terrain.directions.compass],
    ];
    for (const [names, enNames, roNames] of cases) {
      expect(names.filter((name) => !enNames[name])).toEqual([]);
      expect(names.filter((name) => !roNames[name])).toEqual([]);
      expect(Object.keys(enNames).sort()).toEqual([...names].sort());
      expect(Object.keys(roNames).sort()).toEqual([...names].sort());
    }
  });

  // Steepness and facing were once computed with one distance for a degree in both directions
  // and were named as approximate for as long as that was true. They are measured on the ground
  // now, so no kind carries a qualifier in its name and the form says nothing of the sort —
  // checked as text because it is the one wording a key check cannot see: the key exists either
  // way, and a caveat left behind would go on telling readers not to trust a number they can.
  it('names no kind of picture as approximate, in either language', () => {
    for (const locale of [en, ro]) {
      const names: Record<string, string> = locale.terrain.derivatives.kinds;
      for (const name of Object.values(names)) {
        expect(name).not.toMatch(/[()]/);
        expect(name).not.toMatch(/approximate|aproximativ|latitud/i);
      }
      expect(Object.keys(locale.terrain.derivativeForm)).not.toContain('latitudeCaveat');
    }
    expect(en.terrain.derivatives.kinds.slope).toBe('Steepness');
    expect(en.terrain.derivatives.kinds.aspect).toBe('Facing');
    expect(ro.terrain.derivatives.kinds.slope).toBe('Pantă');
    expect(ro.terrain.derivatives.kinds.aspect).toBe('Orientare');
  });

  /**
   * The refusals the terrain endpoints answer with are worded through a lookup table rather than
   * written out one by one at the call, so the scan below — which reads keys straight out of the
   * source text — cannot see any of them. Without this, a refusal nobody translated would appear
   * on screen as its own key at the exact moment somebody needs to be told why the server said no.
   */
  it('every terrain refusal has wording in both locales, and none is left over', () => {
    const keys = Object.values(TERRAIN_PROBLEM_MESSAGE_KEYS);
    expect(keys.length).toBeGreaterThan(10);
    for (const locale of [en, ro]) {
      expect(keys.filter((key) => typeof lookup(locale, key) !== 'string')).toEqual([]);
    }
    // And the reverse: wording kept for a code the server no longer answers with would sit here
    // unread, and nothing else would ever say so.
    const named = keys.map((key) => key.replace('terrain.problems.', '')).sort();
    expect(Object.keys(en.terrain.problems).sort()).toEqual(named);
    expect(Object.keys(ro.terrain.problems).sort()).toEqual(named);
  });

  it('every access scope kind the server publishes is named in both locales', () => {
    const kinds = Object.keys(accessScopeKinds);
    const enScopes: Record<string, string> = en.access.scopes;
    const roScopes: Record<string, string> = ro.access.scopes;
    expect(kinds.filter((kind) => !enScopes[kind])).toEqual([]);
    expect(kinds.filter((kind) => !roScopes[kind])).toEqual([]);
    expect(Object.keys(enScopes).sort()).toEqual(kinds.sort());
  });

  it('every notification category the server publishes is named in both locales', () => {
    const names = Object.keys(notificationCategories);
    const enEvents: Record<string, string> = en.settings.notifications.events;
    const roEvents: Record<string, string> = ro.settings.notifications.events;
    expect(names.filter((name) => !enEvents[name])).toEqual([]);
    expect(names.filter((name) => !roEvents[name])).toEqual([]);
    // And the reverse: wording kept for a category the server no longer sends.
    expect(Object.keys(enEvents).sort()).toEqual(names.sort());
  });

  it('every notification channel and answer the matrix offers is named in both locales', () => {
    const channels = Object.keys(notificationChannels);
    const enChannels: Record<string, string> = en.settings.notifications.channels;
    const roChannels: Record<string, string> = ro.settings.notifications.channels;
    expect(channels.filter((channel) => !enChannels[channel])).toEqual([]);
    expect(channels.filter((channel) => !roChannels[channel])).toEqual([]);
    // And the reverse: wording kept for a channel the matrix no longer has a column for.
    expect(Object.keys(enChannels).sort()).toEqual(channels.sort());

    const choices = Object.keys(notificationChoices);
    const enChoices: Record<string, string> = en.settings.notifications.choices;
    const roChoices: Record<string, string> = ro.settings.notifications.choices;
    expect(choices.filter((choice) => !enChoices[choice])).toEqual([]);
    expect(choices.filter((choice) => !roChoices[choice])).toEqual([]);
    expect(Object.keys(enChoices).sort()).toEqual(choices.sort());
  });

  it('everything a Blender bundle can leave out is worded in both locales, and none is left over', () => {
    const omissions = Object.keys(flybyBundleOmissions);
    const enOmissions: Record<string, string> = en.flyby.bundle.leftOut;
    const roOmissions: Record<string, string> = ro.flyby.bundle.leftOut;
    expect(omissions.filter((name) => !enOmissions[name])).toEqual([]);
    expect(omissions.filter((name) => !roOmissions[name])).toEqual([]);
    expect(Object.keys(enOmissions).sort()).toEqual(omissions.sort());
    expect(Object.keys(roOmissions).sort()).toEqual(omissions.sort());
  });

  it('every phase and file role of a render on the server is worded in both locales, and none is left over', () => {
    for (const [values, enWords, roWords] of [
      [Object.keys(flybyRenderPhases), en.flyby.render.phase, ro.flyby.render.phase],
      [Object.keys(flybyRenderFileRoles), en.flyby.render.file, ro.flyby.render.file],
      [Object.keys(flybyRenderReasons), en.flyby.render.reason, ro.flyby.render.reason],
    ] as [string[], Record<string, string>, Record<string, string>][]) {
      expect(values.filter((name) => !enWords[name])).toEqual([]);
      expect(values.filter((name) => !roWords[name])).toEqual([]);
      expect(Object.keys(enWords).sort()).toEqual([...values].sort());
      expect(Object.keys(roWords).sort()).toEqual([...values].sort());
    }
  });

  it('every source an upload batch can come from is named in both locales, and none is left over', () => {
    const sources = Object.keys(uploadSources);
    const enSources: Record<string, string> = en.uploads.batchSourceValues;
    const roSources: Record<string, string> = ro.uploads.batchSourceValues;
    expect(sources.filter((name) => !enSources[name])).toEqual([]);
    expect(sources.filter((name) => !roSources[name])).toEqual([]);
    expect(Object.keys(enSources).sort()).toEqual(sources.sort());
    expect(Object.keys(roSources).sort()).toEqual(sources.sort());
  });

  /**
   * A sweep's title and explanation are looked up through a key built from its kind, which the scan
   * over literal keys cannot see; a sweep left unworded would show its lookup key on the one page
   * an operator reads to decide whether to run it.
   */
  it('every maintenance sweep and job state is named and explained in both locales, and none is left over', () => {
    const keys = Object.values(MAINTENANCE_SWEEP_TEXT_KEYS);
    for (const locale of [en, ro]) {
      const sweeps: Record<string, { title?: string; body?: string }> = locale.maintenance.sweeps;
      expect(keys.filter((key) => !sweeps[key]?.title || !sweeps[key]?.body)).toEqual([]);
      expect(Object.keys(sweeps).sort()).toEqual([...keys].sort());
    }
    const statuses: components['schemas']['ProcessingJobStatus'][] = ['queued', 'running', 'succeeded', 'failed'];
    expect(Object.keys(en.maintenance.statuses).sort()).toEqual([...statuses].sort());
    expect(Object.keys(ro.maintenance.statuses).sort()).toEqual([...statuses].sort());
  });

  it('every figure karstnet is compared on, and every reason it could not measure one, is worded in both locales', () => {
    for (const locale of [en, ro]) {
      const topology: Record<string, string> = locale.statistics.topology;
      expect(Object.values(KARSTNET_FIGURE_TEXT_KEYS).filter((key) => !topology[key])).toEqual([]);
      expect(Object.keys(locale.maintenance.karstnet.failures).sort()).toEqual(
        Object.values(KARSTNET_FAILURE_TEXT_KEYS).sort(),
      );
    }
  });

  it('every kind of layer tied to a cave its owner may not see is named in both locales, and nothing else', () => {
    const kinds: Record<components['schemas']['WithheldLayerKind'], true> = { vectorLayer: true, map: true };
    for (const locale of [en, ro]) {
      expect(Object.keys(locale.geodata.withheld.line).sort()).toEqual(Object.keys(kinds).sort());
    }
  });

  it('every repository build state and trigger is named in both locales, and nothing else', () => {
    for (const [values, enNames, roNames] of [
      [Object.keys(pipelineStatuses), en.pipelines.statuses, ro.pipelines.statuses],
      [Object.keys(pipelineTriggers), en.pipelines.triggers, ro.pipelines.triggers],
    ] as const) {
      expect(Object.keys(enNames).sort()).toEqual([...values].sort());
      expect(Object.keys(roNames).sort()).toEqual([...values].sort());
    }
  });

  /**
   * A build's files, the reason a step was stopped, and the queue page's lanes, compiler modes,
   * confinements, confinement scopes and step types are each printed through a key built from the value. Step types and
   * file kinds carry a dot, so their words sit one level deeper and are read back as dotted paths.
   */
  it('every build file kind, stop reason, lane, compiler mode, confinement, confinement scope and step type is named in both locales, and nothing else', () => {
    const leaves = (branch: object, prefix = ''): string[] =>
      Object.entries(branch).flatMap(([key, value]) =>
        typeof value === 'object' && value !== null ? leaves(value as object, `${prefix}${key}.`) : [`${prefix}${key}`],
      );
    for (const locale of [en, ro]) {
      for (const [values, branch] of [
        [ARTEFACT_KINDS, locale.pipelines.fileKind],
        [KILLED_BY_REASONS, locale.pipelines.killedBy],
        [STEP_TYPES, locale.pipelines.stepType],
        [JOB_LANES, locale.admin.pipelines.lane],
        [COMPILER_MODES, locale.admin.pipelines.mode],
        [CONFINEMENTS, locale.admin.pipelines.confinement],
        [CONFINEMENT_SCOPES, locale.admin.pipelines.scope],
        [SERVICE_STATES, locale.admin.pipelines.serviceState],
        [Object.values(SERVER_PLACES), locale.admin.pipelines.charts.place],
        [CHART_PERIODS.map(String), locale.pipelines.charts.periods],
      ] as const) {
        expect(leaves(branch).sort()).toEqual([...values].sort());
      }
    }
  });

  // The build workers' page builds each of these from what the server answers, or from what a change
  // on the page opened; a refusal's words are looked up through a table.
  it('every state, kind of work, reason, opening and refusal of a build worker is named in both locales, and nothing else', () => {
    for (const { pipelineWorkers: words } of [en, ro]) {
      for (const [values, branch] of [
        [WORKER_STATES, words.states],
        [WORKER_CAPABILITIES, words.capability],
        [[...WORKER_OWN_REASONS, ...WORKER_BUILD_REASONS], words.reason],
        [WORKER_OPENINGS, words.opened.what],
        [Object.keys(workerPreferences), words.prefer],
        [Object.values(WORKER_REFUSAL_KEYS).map((key) => key.split('.').at(-1)!), words.refusals],
      ] as const) {
        expect(Object.keys(branch).sort()).toEqual([...values].sort());
      }
    }
  });

  /**
   * Publishing prints an action's outcome, a slot's role, a figure's agreement, a compared
   * output's state, a publication's mode and status, the link's mode, a standing power, where an
   * output is published and a record figure through keys built from the value.
   */
  it('every publishing outcome, role, agreement, comparison, mode, status, power and choice is named in both locales, and nothing else', () => {
    for (const locale of [en, ro]) {
      for (const [values, branch] of [
        [PUBLISH_OUTCOMES, locale.pipelines.publish.outcome],
        [SLOT_ROLES, locale.pipelines.publish.role],
        [RECORD_AGREEMENTS, locale.pipelines.publish.agreement],
        [COMPARE_STATES, locale.pipelines.releases.compareState],
        [PUBLICATION_MODES, locale.pipelines.releases.howValues],
        [PUBLICATION_STATUSES, locale.pipelines.releases.statusValues],
        [PUBLISH_MODES, locale.pipelines.mode.line],
        [PUBLISH_POWERS, locale.pipelines.powers],
        [PUBLISH_TO_CHOICES, locale.pipelines.definition.publishTo],
        [RECORD_FIGURES, locale.pipelines.definition.caveRecordFigure],
      ] as const) {
        expect(Object.keys(branch).sort()).toEqual([...values].sort());
      }
    }
  });

  it("every filter of a survey data tab, every weak rung of a name's match and every reason an entrance is not moved is named in both locales, and nothing else", () => {
    for (const locale of [en, ro]) {
      expect(Object.keys(locale.pipelineData.filter).sort()).toEqual([...EVIDENCE_FILTERS].sort());
      expect(Object.keys(locale.pipelineData.people.rung).sort()).toEqual([...WEAK_RUNGS].sort());
      expect(Object.keys(locale.pipelineData.move.why).sort()).toEqual([...MOVE_REFUSALS].sort());
    }
  });

  it('every delivery state and retry outcome is named in both locales', () => {
    const statuses = Object.keys(deliveryStatuses);
    const enStatuses: Record<string, string> = en.notificationHealth.statuses;
    const roStatuses: Record<string, string> = ro.notificationHealth.statuses;
    expect(statuses.filter((name) => !enStatuses[name])).toEqual([]);
    expect(statuses.filter((name) => !roStatuses[name])).toEqual([]);
    // And the reverse: wording kept for a state a delivery can no longer be in.
    expect(Object.keys(enStatuses).sort()).toEqual(statuses.sort());

    const outcomes = Object.keys(retryOutcomes);
    const enOutcomes: Record<string, string> = en.notificationHealth.outcomes;
    const roOutcomes: Record<string, string> = ro.notificationHealth.outcomes;
    expect(outcomes.filter((name) => !enOutcomes[name])).toEqual([]);
    expect(outcomes.filter((name) => !roOutcomes[name])).toEqual([]);
    expect(Object.keys(enOutcomes).sort()).toEqual(outcomes.sort());
  });

  /**
   * What a published link is doing is the server's word, printed through a key built from it — so
   * the scan over literal keys sees neither the name nor its explanation. A status with no wording
   * would be shown as its own lookup key on the one page an administrator reads to learn what the
   * installation has out on the internet.
   */
  it('every status of a published link is named and explained in both locales, and none is left over', () => {
    const statuses = [...PUBLISHED_LINK_STATUSES].sort();
    for (const locale of [en, ro]) {
      expect(Object.keys(locale.publishedTrips.statuses).sort()).toEqual(statuses);
      expect(Object.keys(locale.publishedTrips.statusHelp).sort()).toEqual(statuses);
    }
  });

  it('every activity state the server publishes is named in both locales', () => {
    const states = Object.keys(activityStates);
    const enStates: Record<string, string> = en.trips.stateValues;
    const roStates: Record<string, string> = ro.trips.stateValues;
    expect(states.filter((state) => !enStates[state])).toEqual([]);
    expect(states.filter((state) => !roStates[state])).toEqual([]);
    // And the reverse: a label kept for a state the server no longer has.
    expect(Object.keys(enStates).sort()).toEqual(states.sort());
  });

  it('every family of dated record the calendar answers with is named in both locales', () => {
    const sources = Object.keys(calendarSources);
    const enSources: Record<string, string> = en.calendar.sourceValues;
    const roSources: Record<string, string> = ro.calendar.sourceValues;
    expect(sources.filter((source) => !enSources[source])).toEqual([]);
    expect(sources.filter((source) => !roSources[source])).toEqual([]);
    expect(Object.keys(enSources).sort()).toEqual(sources.sort());
  });

  // The calendar's list builds the name of each thing it can be grouped by from the word itself,
  // so the check over literal keys cannot see any of them: a grouping added to the vocabulary
  // and not named here would be offered to a reader as its own lookup key, in both languages.
  it('everything the calendar list can be grouped by is named in both locales, and none is left over', () => {
    const words: string[] = [...RECORD_GROUPINGS];
    const enNames: Record<string, string> = en.calendar.grouping.dimensions;
    const roNames: Record<string, string> = ro.calendar.grouping.dimensions;
    expect(words.filter((word) => !enNames[word])).toEqual([]);
    expect(words.filter((word) => !roNames[word])).toEqual([]);
    expect(Object.keys(enNames).sort()).toEqual([...words].sort());
  });

  // A link chip labels its target by type. An unnamed type would render as a raw lookup
  // key beside the title, in both languages, on every surface links appear on.
  it('every link target type is named in both locales', () => {
    const expected = [...RESLINK_TARGET_TYPES, 'unknown'].sort();
    for (const locale of [en, ro]) {
      expect(Object.keys(locale.resLinks.targetTypes).sort()).toEqual(expected);
    }
  });

  // The picker names every anchor kind, including the ones whose editor has not shipped —
  // they are listed disabled, and a disabled row with a raw lookup key for a label would
  // say nothing about what is coming.
  it('every anchor kind is named in both locales', () => {
    const expected = [...RESLINK_ANCHOR_KINDS].sort();
    for (const locale of [en, ro]) {
      expect(Object.keys(locale.resLinks.anchorKinds).sort()).toEqual(expected);
    }
  });

  // Relation wording is translated by code for the vocabulary that ships with the app;
  // only the rows an installation adds itself are shown as stored.
  it('every shipped relation code has wording, and every directed one reads both ways', () => {
    const shipped: readonly string[] = SEEDED_RELATION_CODES;
    for (const locale of [en, ro]) {
      const relations = locale.resLinks.relations as unknown as Record<
        string,
        { name?: string; inverse?: string } | string
      >;
      for (const code of SEEDED_RELATION_CODES) {
        const wording = relations[code];
        expect(typeof wording === 'object' && Boolean(wording.name), code).toBe(true);
        const inverse = typeof wording === 'object' ? wording.inverse : undefined;
        expect(Boolean(inverse), code).toBe(DIRECTED_RELATION_CODES.includes(code));
      }
      // The reverse direction: wording left behind for a code the app no longer ships.
      expect(
        Object.keys(relations).filter((key) => key !== 'unspecified' && !shipped.includes(key)),
      ).toEqual([]);
    }
  });

  // What a trip was for is a row an installation may extend, and the rows that ship are
  // translated by code — exactly like the relation vocabulary. Both directions matter: a
  // shipped code with no wording renders as a raw key, and wording left behind for a code the
  // application no longer ships is an offer nothing can take up.
  it('every shipped trip purpose has wording in both locales, and no wording outlives its code', () => {
    const expected = [...SEEDED_TRIP_TYPE_CODES].sort();
    for (const locale of [en, ro]) {
      expect(Object.keys(locale.trips.typeValues).sort()).toEqual(expected);
    }
  });

  // The entries an installation is created with are translated by their fixed code: a code with
  // no wording would show a raw key, and wording for a code nothing ships is an offer nobody takes.
  it('every built-in list entry has wording in both locales, and no wording outlives its code', () => {
    for (const locale of [en, ro]) {
      for (const [list, entries] of Object.entries(BUILT_IN_NAMES)) {
        const wording = (locale.builtIn as Record<string, Record<string, string>>)[list];
        expect(Object.keys(wording).sort(), list).toEqual(Object.keys(entries).sort());
      }
      expect(Object.keys(locale.builtIn.permissionGroupDescriptions).sort()).toEqual(
        Object.keys(BUILT_IN_NAMES.permissionGroups).sort(),
      );
    }
  });

  // What somebody did on a trip is the same kind of vocabulary: rows an installation may extend,
  // with the shipped ones translated by code. A shipped code with no wording renders as a raw key
  // beside a person's name, and wording left behind for a code the application no longer ships is
  // an offer nothing can take up.
  it('every shipped participant role has wording in both locales, and no wording outlives its code', () => {
    const expected = [...SEEDED_PARTICIPANT_ROLE_CODES].sort();
    for (const locale of [en, ro]) {
      expect(Object.keys(locale.trips.participantRoleValues).sort()).toEqual(expected);
    }
  });

  // What somebody was at a camp as is a third vocabulary of the same kind, and a separate one on
  // purpose: cooking and keeping the base camp are not jobs underground. Its wording is checked
  // the same way and for the same two reasons — a shipped code with no wording renders as a raw
  // key beside a person's name, and wording left behind for a code the application no longer
  // ships is an offer nothing can take up.
  it('every shipped camp-roster role has wording in both locales, and no wording outlives its code', () => {
    const expected = [...SEEDED_EXPEDITION_ROSTER_ROLE_CODES].sort();
    for (const locale of [en, ro]) {
      expect(Object.keys(locale.expeditions.rosterRoleValues).sort()).toEqual(expected);
    }
  });

  // Whether a way on is still going is a fourth vocabulary of the same kind — declared by the
  // shipped kind of place rather than by a table of rows, but read the same way and reached by a
  // key built from the code, which is exactly the shape nothing else can check. A state renamed on
  // the server would otherwise put a raw code on the leads board in both languages, and wording
  // left behind for a state nothing records any more is an answer nobody can be given.
  it('every recorded lead state has wording in both locales, and no wording outlives its state', () => {
    const expected = [...SEEDED_CONTINUATION_STATE_CODES].sort();
    for (const locale of [en, ro]) {
      expect(Object.keys(locale.expeditions.leadStates).sort()).toEqual(expected);
    }
  });

  // Why a camp's sharing does not reach a trip, and what an upload or an import will file under a
  // caving group: closed answers of this application, each reached by a key built from the word.
  it('every reason a camp\'s sharing misses a trip, and every thing filed under a group, has wording in both locales', () => {
    for (const locale of [en, ro]) {
      expect(Object.keys(locale.expeditions.sharing.uncoveredReason).sort()).toEqual(
        Object.keys(uncoveredReasons).sort(),
      );
      expect(Object.keys(locale.owningClub.only).sort()).toEqual(['files', 'trips']);
      expect(Object.keys(locale.owningClub.several).sort()).toEqual(['files', 'trips']);
    }
  });

  // A trip purpose carries JSON schemas whose field titles are one string each, written in
  // whatever language their author was working in. The codes the product ships are therefore
  // translated by code, the same way every other shipped vocabulary is — so a missing one puts
  // the schema's own language on a screen in another, and one left behind is wording that
  // overrides a title nothing writes any more.
  it('every shipped trip report field has wording in both locales, and no wording outlives its code', () => {
    const expected = [...SEEDED_TRIP_SECTION_FIELD_CODES].sort();
    for (const locale of [en, ro]) {
      expect(Object.keys(locale.trips.sectionFields).sort()).toEqual(expected);
    }
  });

  // A choice offers values, and a value is a code like any other. A translated label above a
  // list of English tokens is only half a translation, so the values the product ships are
  // worded in both locales too — and wording left behind for a value nothing offers any more is
  // an option a reader can never be shown.
  it('every shipped trip report choice has its values worded in both locales', () => {
    for (const locale of [en, ro]) {
      const worded = (locale.trips as Record<string, unknown>).sectionValues as Record<
        string,
        Record<string, string>
      >;
      expect(Object.keys(worded).sort()).toEqual(Object.keys(SEEDED_TRIP_SECTION_ENUM_VALUES).sort());
      for (const [field, values] of Object.entries(SEEDED_TRIP_SECTION_ENUM_VALUES)) {
        expect(Object.keys(worded[field]).sort(), field).toEqual([...values].sort());
      }
    }
  });

  // One unit is stored and the reader's locale decides how the figure is written, which is the
  // whole reason a metre column carries no unit beside it. A raw JavaScript number would put a
  // decimal point and a thousands comma on a screen that uses neither.
  it('writes a measured figure in the reader’s own number formatting', async () => {
    const probe = i18next.createInstance();
    await probe.init({
      lng: 'ro',
      resources: { ro: { translation: ro }, en: { translation: en } },
      interpolation: { escapeValue: false },
    });

    expect(probe.t('trips.metres', { value: 1284.5 })).toBe('1.284,5 m');
    await probe.changeLanguage('en');
    expect(probe.t('trips.metres', { value: 1284.5 })).toBe('1,284.5 m');
  });

  // The counted facts are labelled by the name they are stored under, so a column and its
  // label cannot drift apart without this saying so.
  it('every counted fact a trip records is labelled in both locales', () => {
    for (const locale of [en, ro]) {
      for (const key of ['depthReachedM', 'lengthSurveyedM', 'surveyStations', 'ropeMetres']) {
        expect(Boolean((locale.trips as Record<string, unknown>)[key]), key).toBe(true);
      }
    }
  });

  // A trip draws each of its roles as a field of its own, titled by what the field holds
  // rather than by the verb the relation reads as. The title is looked up from the code, so
  // a missing one shows as a raw key where a heading belongs.
  it('every trip role field is titled in both locales', () => {
    const expected = [...TRIP_ROLE_CODES].sort();
    for (const locale of [en, ro]) {
      expect(Object.keys(locale.trips.roles).sort()).toEqual(expected);
    }
  });

  /**
   * A key that was never added is not a crash and not a blank: the translator falls back to
   * the key itself, so the screen quietly reads "common.back" where a word belongs. Nothing
   * else here catches that — the two files can agree perfectly and still be missing a key the
   * code asks for. Only literal calls are checked; keys built from a template are covered by
   * the exhaustiveness tests above, which is why those exist.
   */
  it('every altitude-check verdict is worded in both locales', () => {
    const names = Object.keys(entranceAltitudeVerdicts).sort();
    expect(Object.keys(en.altitudeCheck.verdict).sort()).toEqual(names);
    expect(Object.keys(ro.altitudeCheck.verdict).sort()).toEqual(names);
  });

  it('every terrain measure and class is worded in both locales', () => {
    for (const locale of [en, ro]) {
      expect(Object.keys(locale.terrainStats.measure).sort()).toEqual([...TERRAIN_STAT_MEASURES].sort());
      expect(Object.keys(locale.terrainStats.classes).sort()).toEqual([...TERRAIN_STAT_CLASSES].sort());
    }
  });

  it('every reason there is no closest approach is worded in both locales', () => {
    const names = Object.keys(closestApproachAbsences);
    const enNames: Record<string, string> = en.closestApproach.absence;
    const roNames: Record<string, string> = ro.closestApproach.absence;
    expect(names.filter((name) => !enNames[name])).toEqual([]);
    expect(names.filter((name) => !roNames[name])).toEqual([]);
    // And no wording outlives its reason — including a sentence for "none", which would be a
    // sentence saying there is no measurement shown beside one.
    expect(Object.keys(enNames).sort()).toEqual(names.sort());
    expect(Object.keys(roNames).sort()).toEqual(names.sort());
  });

  it('every shape a feature can be drawn as is named in both locales', () => {
    const names = Object.keys(drawShapes);
    const enNames: Record<string, string> = en.mapEdit.shapes;
    const roNames: Record<string, string> = ro.mapEdit.shapes;
    expect(names.filter((name) => !enNames[name])).toEqual([]);
    expect(names.filter((name) => !roNames[name])).toEqual([]);
    expect(Object.keys(enNames).sort()).toEqual(names.sort());
    expect(Object.keys(roNames).sort()).toEqual(names.sort());
  });

  it('every palette group is named in both locales', () => {
    // Built from a template at the point of use as well, and it is the heading over a group of
    // symbols: unnamed, the palette grows a section titled with its own lookup key.
    const names = [...FEATURE_TYPE_GROUP_ORDER];
    const enNames: Record<string, string> = en.mapEdit.groups;
    const roNames: Record<string, string> = ro.mapEdit.groups;
    expect(names.filter((name) => !enNames[name])).toEqual([]);
    expect(names.filter((name) => !roNames[name])).toEqual([]);
    expect(Object.keys(enNames).sort()).toEqual([...names].sort());
    expect(Object.keys(roNames).sort()).toEqual([...names].sort());
  });

  it('every translation key the code asks for by name exists', () => {
    const asked = Object.entries(sourceText)
      .filter(([file]) => !file.includes('.test.'))
      .flatMap(([file, text]) =>
        [...text.matchAll(/\bt\(\s*'([\w.]+)'/g)].map((match) => ({
          key: match[1],
          where: file.replace('../', ''),
        })),
      );
    // A guard on the reader itself: if the pattern ever stops matching, an empty result would
    // pass this test silently while checking nothing.
    expect(asked.length).toBeGreaterThan(200);
    expect(
      asked
        .filter(({ key }) => typeof lookup(en, key) !== 'string')
        .map(({ key, where }) => `${where}: ${key}`),
    ).toEqual([]);
  });

  /**
   * One panel draws the answers about a trip and the answers about a club event, because there is
   * one answering mechanism behind both. It builds every label from the prefix it was handed, so
   * the check over literal `t('…')` calls above cannot see any of them: a group missing a word
   * would render its own lookup key on a shipped page, in both languages, with nothing failing.
   */
  it('the two subjects that share the answering panel name the same things', () => {
    const shared = [
      'title',
      'invite',
      'invitePlaceholder',
      'signUp',
      'signUpHint',
      'empty',
      'emptyWithheld',
      'limit',
      'noLimit',
      'place',
      'attending',
      'waiting',
      'selected',
      'select',
      'deselect',
      'notePlaceholder',
      'removeConfirm',
      'withheld',
      'withheldDetail',
      'responseValues.pending',
      'responseValues.yes',
      'responseValues.no',
      'responseValues.maybe',
    ];
    const missing = ['trips.invitations', 'events.responses'].flatMap((group) =>
      shared.flatMap((leaf) =>
        [
          ['en', en],
          ['ro', ro],
        ]
          .filter(([, locale]) => typeof lookup(locale as object, `${group}.${leaf}`) !== 'string')
          .map(([language]) => `${language as string}: ${group}.${leaf}`),
      ),
    );
    expect(missing).toEqual([]);
  });

  /**
   * The import wizard builds five of its key names from a value the server sent, so the scan
   * that reads literal keys out of the source cannot see them. A word the server adds to any
   * of these five vocabularies therefore fails to compile here until it has been named in
   * both languages — which is the only thing standing between a new diagnostic code, or a
   * seventh code page, and a reviewer reading the raw enum name off the screen.
   */
  it('names every part of a sheet, every reason a row was refused, and every way a date order or an encoding was settled', () => {
    const fields: Record<TripCsvField, true> = {
      sourceId: true,
      startDate: true,
      endDate: true,
      title: true,
      country: true,
      massif: true,
      subArea: true,
      caves: true,
      proposers: true,
      participants: true,
      details: true,
      details2: true,
      tripType: true,
      errors: true,
    };
    const problems: Record<TripCsvDiagnosticCode, true> = {
      mappedColumnMissing: true,
      mappedColumnTaken: true,
      unmappedColumn: true,
      raggedRow: true,
      blankRow: true,
      requiredFieldEmpty: true,
      dateUnreadable: true,
      dateOutOfRange: true,
      dateTwoDigitYear: true,
      dateAmbiguous: true,
      dateOrderConflict: true,
      valueDropped: true,
      duplicateSourceId: true,
      tooManyColumns: true,
      noHeader: true,
      unterminatedQuote: true,
    };
    const sources: Record<TripCsvDateOrderSource, true> = { stated: true, file: true, conflict: true };

    // The generated union carries null for "no override was stated", which is not a word
    // anything renders, so the exhaustive map is keyed off the encodings themselves.
    const encodings: Record<NonNullable<TripCsvEncoding>, true> = {
      utf8: true,
      utf16Le: true,
      utf16Be: true,
      windows1250: true,
      iso88592: true,
      windows1252: true,
    };
    const encodingSources: Record<TripCsvEncodingSource, true> = {
      stated: true,
      mark: true,
      utf8: true,
      guessed: true,
    };

    const missing = (
      [
        ['fields', Object.keys(fields)],
        ['problems', Object.keys(problems)],
        ['dateOrderSources', Object.keys(sources)],
        ['encodings', Object.keys(encodings)],
        ['encodingSources', Object.keys(encodingSources)],
      ] as const
    ).flatMap(([group, names]) =>
      names.flatMap((name) =>
        [
          ['en', en],
          ['ro', ro],
        ]
          .filter(([, locale]) => typeof lookup(locale as object, `tripImport.${group}.${name}`) !== 'string')
          .map(([language]) => `${language as string}: tripImport.${group}.${name}`),
      ),
    );
    expect(missing).toEqual([]);

    // And no more than the server can send: a word left behind by a rename is a phrase
    // nothing will ever show, and the only way anybody finds it is a test like this one.
    expect(Object.keys(en.tripImport.problems).sort()).toEqual(Object.keys(problems).sort());
    expect(Object.keys(en.tripImport.fields).sort()).toEqual(Object.keys(fields).sort());
    expect(Object.keys(en.tripImport.encodings).sort()).toEqual(Object.keys(encodings).sort());
    expect(Object.keys(en.tripImport.encodingSources).sort()).toEqual(
      Object.keys(encodingSources).sort(),
    );
  });

  it('names every numbered division a content hit can carry, and no more', () => {
    const names = Object.keys(numberedDivisions);
    const enDivisions: Record<string, string> = en.search.divisions;
    const roDivisions: Record<string, string> = ro.search.divisions;
    expect(names.filter((name) => !enDivisions[name])).toEqual([]);
    expect(names.filter((name) => !roDivisions[name])).toEqual([]);
    expect(Object.keys(enDivisions).sort()).toEqual(names.sort());
  });

  /**
   * The pattern suggestion builds every one of its labels from a value the server sent — the
   * pattern, each rule, each rule's outcome, each figure a rule read and each caveat — so the scan
   * that reads keys straight out of the source text sees none of them. Without this, a rule added
   * on the server would be shown to a reader as a lookup key in both languages with every other
   * check still green. Both directions, because a label kept for a rule the server no longer sends
   * would sit unnoticed and read as a rule that never fires.
   */
  it('names every pattern, rule, outcome, figure and caveat a suggestion can carry, and no more', () => {
    const patterns: Record<SpeleogeneticPatternKind, true> = {
      insufficient: true,
      undetermined: true,
      vadoseBranchwork: true,
      waterTable: true,
      looping: true,
      angularMaze: true,
    };
    const rules: Record<PatternRule, true> = {
      networkIsLooped: true,
      networkIsTreeLike: true,
      networkEndsOften: true,
      networkRings: true,
      bearingsAreConcentrated: true,
      passageIsSteep: true,
      passageIsLevel: true,
      profileOscillates: true,
      sectionIsWide: true,
      sectionIsTall: true,
    };
    const outcomes: Record<PatternRuleOutcome, true> = {
      notAssessable: true,
      didNotFire: true,
      fired: true,
    };
    const figures: Record<PatternFigure, true> = {
      loopsPerNode: true,
      deadEndFraction: true,
      clustering: true,
      orientationEntropy: true,
      meanAbsoluteDip: true,
      maximumDip: true,
      minimumDip: true,
      verticality: true,
      medianWidthHeightRatio: true,
    };
    const caveats: Record<PatternCaveat, true> = {
      figuresAreApproximated: true,
      networkIsIncomplete: true,
      networkCompletenessIsUnknown: true,
      noAltitudes: true,
      noCrossSections: true,
      noNetworkFigures: true,
    };

    const cases: [string[], Record<string, string>, Record<string, string>][] = [
      [Object.keys(patterns), en.passagePattern.pattern, ro.passagePattern.pattern],
      [Object.keys(rules), en.passagePattern.rule, ro.passagePattern.rule],
      [Object.keys(outcomes), en.passagePattern.outcome, ro.passagePattern.outcome],
      [Object.keys(figures), en.passagePattern.figure, ro.passagePattern.figure],
      [Object.keys(caveats), en.passagePattern.caveat, ro.passagePattern.caveat],
    ];
    for (const [names, enNames, roNames] of cases) {
      expect(names.filter((name) => !enNames[name])).toEqual([]);
      expect(names.filter((name) => !roNames[name])).toEqual([]);
      expect(Object.keys(enNames).sort()).toEqual([...names].sort());
      expect(Object.keys(roNames).sort()).toEqual([...names].sort());
    }
  });
});
