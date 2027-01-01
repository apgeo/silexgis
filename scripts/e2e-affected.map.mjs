// SPDX-License-Identifier: AGPL-3.0-or-later

// Which browser specs answer for a change, by the area the change lands in.
//
// The browser suite takes twenty minutes; a change to one page is answered by a handful of specs.
// `node scripts/e2e.mjs --affected <base>` runs those — and the smoke spec, always — so a look at
// work in progress is minutes long. It is the browser suite's counterpart of gate-affected.map.mjs
// and borrows from it: a server path is read through that map's `areas`, so an API feature has ONE
// name whichever suite is asked about it, and this file only says which specs go with each name.
//
// Like that map it fails CLOSED. A path under the application's sources that nothing here claims,
// and an area whose list is empty, select the whole suite: a selection that quietly ran nothing
// would be read as a pass. The whole suite remains the verdict; this decides what is looked at first.
//
// Maintenance is enforced: e2e-affected.test.mjs fails when a spec on disk is named by no area,
// when an area names a spec that does not exist, and when the server map names an area this file
// has no line for. A new client directory needs no line to be safe — unclaimed, it selects
// everything — only to be quick.

/** The specs that run whatever the change: the application starts, signs in and draws its map. */
export const always = ['smoke.spec.ts'];

/** Area name → the specs that answer for it. An empty list means "nothing narrower than everything". */
export const specs = {
  about: [],
  // WhiteboxTools and its analysis service: what they compute is drawn as terrain derivatives.
  analysis: ['terrain-derivatives.spec.ts', 'terrain-landforms.spec.ts'],
  // Cave-potential models: written, run over an area and drawn on the map.
  cavePotential: ['cave-potential.spec.ts'],
  // Water-flow runs, their pictures on the map, and the catchment above a place.
  terrainFlow: ['terrain-flow.spec.ts'],
  // Searches of the elevation for sinkholes and possible entrances: asked for and gone through.
  terrainSearches: ['terrain-search.spec.ts'],
  // A flyby handed over as a render bundle for Blender: asked for through the movie panel, read back.
  // And rendered on the server by a render node: the node issued, the render followed, the film downloaded.
  flybys: ['scene3d-flyby-bundle.spec.ts', 'scene3d-flyby-render.spec.ts'],
  access: ['permission-groups.spec.ts', 'cave-grant-link.spec.ts', 'expedition-sharing.spec.ts'],
  admin: [
    'settings.spec.ts', 'notification-health.spec.ts', 'published-trips-admin.spec.ts',
    'users-admin.spec.ts',
    'feature-sets.spec.ts',
    'users-admin.spec.ts', 'map-background-kinds.spec.ts', 'sync-settings-admin.spec.ts',
    'new-accounts-settings.spec.ts', 'sms-settings-admin.spec.ts',
    'storage-admin.spec.ts', 'report-layouts.spec.ts', 'maintenance-admin.spec.ts',
  ],
  audit: ['panel.spec.ts', 'history-phone-upload.spec.ts', 'activity-log.spec.ts'],
  cabinets: ['documents.spec.ts'],
  calendar: ['calendar.spec.ts', 'calendar-feed.spec.ts'],
  catalogue: ['speologie-catalogue.spec.ts'],
  cavers: [
    'expeditions.spec.ts', 'settings.spec.ts', 'trip-removal-and-roster-times.spec.ts',
    'caver-caving-groups.spec.ts', 'phone-users.spec.ts', 'phone-users-mobile.spec.ts',
  ],
  caves: [
    'map-editing.spec.ts', 'cave-attachments.spec.ts', 'cave-grant-link.spec.ts', 'cave-levels.spec.ts', 'cave-morphometry.spec.ts',
    'cave-statistics.spec.ts', 'cave-system-figures.spec.ts', 'cave-topology.spec.ts', 'cave-clustering.spec.ts',
    'overburden-profile.spec.ts', 'feature-passages-least-cover.spec.ts', 'survey-sources.spec.ts', 'qr-landing.spec.ts',
    'feature-restore.spec.ts', 'cave-registry-filters.spec.ts',
    // A cave's declared places are written through the cave's own door and published on a trip's
    // page, so a change here is answered by the walk that reads one as a visitor.
    'public-trip-as-installed.spec.ts',
    'table-map.spec.ts',
    'filter-spatial.spec.ts',
    'object-selector-pickers.spec.ts',
    'map-filter-layers.spec.ts',
    'cave-club-fields.spec.ts',
    // The cave page's survey-model rows for a scan and the scan's placement control.
    'point-clouds.spec.ts',
    // The cave's survey drawn in its scan's own viewer, and compared with it.
    'scan-survey.spec.ts',
    // The cave page's point-cloud dialog in its recording-folder form.
    'scan-recordings.spec.ts',
    // The watch switch on a cave's page.
    'cave-watch.spec.ts',
    // The list pages measured at a phone's width.
    'list-pages-phone.spec.ts',
  ],
  cavingGroups: [
    'announcements.spec.ts', 'events.spec.ts', 'plan-trip.spec.ts', 'caver-caving-groups.spec.ts',
  ],
  // How long an uploaded or compiled centreline is: the cave figures that show it.
  centerlines: ['cave-statistics.spec.ts', 'survey-extraction.spec.ts'],
  checklists: ['checklists.spec.ts'],
  crs: [],
  dashboard: ['my-trips.spec.ts', 'dashboard-registry.spec.ts'],
  diagnostics: ['consoleGuard.spec.ts', 'errorReporting.spec.ts'],
  // The relations graph: its server routes and the explorer page, driven on a canvas.
  graph: ['graph-explorer.spec.ts'],
  documents: [
    'documents.spec.ts', 'document-delete-restore.spec.ts', 'annotated-text.spec.ts',
    'reslinks.spec.ts',
  ],
  events: ['events.spec.ts', 'calendar.spec.ts'],
  expeditions: [
    'expeditions.spec.ts', 'expedition-sharing.spec.ts', 'calendar.spec.ts',
    'expedition-watch.spec.ts', 'expedition-watch-mobile.spec.ts', 'expedition-sections-phone.spec.ts',
  ],
  exports: [
    'karstlink-export.spec.ts', 'registry-statistics.spec.ts', 'trip-list.spec.ts',
    'cave-registry-filters.spec.ts',
  ],
  featureSets: ['doline-morphometry.spec.ts', 'vector-import.spec.ts', 'feature-sets.spec.ts'],
  featureShares: ['shared-feature.spec.ts'],
  files: [
    'uploads.spec.ts', 'documents.spec.ts', 'gallery.spec.ts', 'cave-attachments.spec.ts',
    'attachment-default-set.spec.ts', 'place-map.spec.ts',
  ],
  filters: [
    'filter-editor-row-layout.spec.ts',
    'trip-list.spec.ts', 'trip-map.spec.ts', 'registry-statistics.spec.ts',
    'cave-registry-filters.spec.ts', 'gallery-filters.spec.ts', 'reslinks.spec.ts',
    'map-filters.spec.ts', 'table-map.spec.ts', 'filter-spatial.spec.ts',
    'gallery-cave-position.spec.ts',
    'object-selector-pickers.spec.ts',
    'saved-filter-audience.spec.ts',
    'map-filter-layers.spec.ts',
    // The map's own filter written in the condition editor.
    'map-filter-editor.spec.ts',
    // The geodata and map-sheet lists' conditions and saved filters.
    'geodata-filters.spec.ts',
    'list-pages-phone.spec.ts',
  ],
  geoFeatures: [
    'map-editing.spec.ts', 'doline-morphometry.spec.ts', 'vector-import.spec.ts',
    'photo-import.spec.ts', 'feature-restore.spec.ts', 'table-map.spec.ts',
    'feature-sets.spec.ts',
    'list-pages-phone.spec.ts',
    // An area page's terrain card.
    'area-terrain-statistics.spec.ts',
  ],
  geofiles: ['vector-import.spec.ts', 'geodata-filters.spec.ts', 'geodata-replace-file.spec.ts'],
  georeferencedMaps: [
    'rastermap.spec.ts', 'rastermap-authoring.spec.ts', 'rastermap-public.spec.ts',
    'rastermap-tracking.spec.ts', 'rastermap-mobile.spec.ts',
    // A phone's map of a cave opened as a map, and its places on a survey's map tab.
    'place-map.spec.ts',
    // The map-sheet list's conditions and saved filters.
    'geodata-filters.spec.ts',
    // A map sheet drawn from a PDF, placed by its corners, and one that carries its own place.
    'georeferenced-sheet.spec.ts',
    // A sheet's file replaced in place, its hand placement kept.
    'map-sheet-replace.spec.ts',
  ],
  history: ['panel.spec.ts', 'map-editing.spec.ts'],
  imports: [
    'vector-import.spec.ts', 'geology.spec.ts', 'photo-import.spec.ts', 'trip-import.spec.ts', 'import-batch-undo.spec.ts',
    // A phone recording reviewed and recorded onto a trip.
    'speleoloc-recording-commit.spec.ts',
  ],
  jobs: ['survey-extraction.spec.ts', 'documents.spec.ts', 'maintenance-admin.spec.ts'],
  map: [
    'map-workspace-narrow-pane.spec.ts',
    // A window narrowed to a phone's width and widened again under an open map.
    'map-window-resize.spec.ts',
    'map-editing.spec.ts', 'cave-clustering.spec.ts', 'karst-density.spec.ts', 'karst-autocorrelation.spec.ts',
    'karst-layers.spec.ts', 'geology.spec.ts', 'passage-depth-layer.spec.ts', 'trip-map.spec.ts', 'panel.spec.ts', 'mobile.spec.ts', 'mobile-ios.spec.ts',
    'accessibility.spec.ts', 'workspace-state.spec.ts', 'map-filters.spec.ts', 'table-map.spec.ts',
    'coordinate-converter.spec.ts', 'terrain-profile-tool.spec.ts',
    // Saved-filter layers clicked on the map and drawn in the 3D view beside it.
    'map-filter-layers.spec.ts',
    // The workspace's panes, presets, the table under the map, and the corner notice's place.
    'map-workspace.spec.ts', 'map-workspace-mobile.spec.ts',
    // GeoTIFF and vector backgrounds drawn from catalogue entries.
    'map-background-kinds.spec.ts',
    'map-filter-editor.spec.ts',
  ],
  // A shared view opened with no account: its background and the public data its link draws.
  mapViews: ['shared-view.spec.ts', 'karst-layers.spec.ts', 'map-filters.spec.ts'],
  basemap: ['map-background-kinds.spec.ts'],
  me: [
    'settings.spec.ts', 'my-trips.spec.ts', 'workspace-state.spec.ts', 'sign-out.spec.ts',
    'account-pages-phone.spec.ts', 'account-identity.spec.ts', 'two-factor-sign-in.spec.ts',
  ],
  messaging: ['announcements.spec.ts', 'notifications.spec.ts', 'notification-health.spec.ts'],
  metadata: ['documents.spec.ts', 'gallery.spec.ts'],
  notifications: [
    'notifications.spec.ts', 'notification-health.spec.ts', 'announcements.spec.ts',
    'account-pages-phone.spec.ts',
    // A cave watched from its page, and the settings row of the notice it asks for.
    'cave-watch.spec.ts',
  ],
  photoLibraries: [
    'photo-library-smoke.spec.ts', 'photo-library-browse.spec.ts',
    'photo-library-health.spec.ts', 'photo-library-pictures.spec.ts',
  ],
  // The gallery, and the one surface outside it that a consented photograph reaches: a published
  // trip's replay shows the pictures somebody put in the public gallery, so a change to what that
  // consent means is answered by the walk that reads one as a visitor.
  photos: [
    'gallery.spec.ts', 'photo-import.spec.ts', 'cave-attachments.spec.ts', 'gallery-filters.spec.ts',
    'gallery-cave-position.spec.ts',
    'public-trip-as-installed.spec.ts',
  ],
  qr: ['qr-landing.spec.ts'],
  // Processing profiles for scan steps: the settings page, its import report and its export.
  scanProfiles: ['scan-profiles.spec.ts'],
  resLinks: [
    'reslinks.spec.ts', 'annotated-text.spec.ts', 'cave-grant-link.spec.ts', 'place-map.spec.ts',
    // A place a phone mapped to a survey station, listed and removed on the place's page.
    'place-station.spec.ts',
  ],
  scene: [
    'scene3d-details-layout.spec.ts',
    'scene3d.spec.ts', 'scene3d-walls.spec.ts', 'scene3d-cutaway.spec.ts', 'scene3d-mobile.spec.ts', 'survey-photos.spec.ts', 'scene3d-backgrounds.spec.ts',
    // A tiled scan drawn in the scene and opened in the local viewer.
    'point-clouds.spec.ts',
    // The cave's survey drawn in its scan's own viewer, and compared with it.
    'scan-survey.spec.ts',
    // A flyby played in the scene: the camera flown, the address left alone, the camera handed back.
    'scene3d-flyby.spec.ts',
    // A flyby written to a movie file: the capture session, the boxed scene, the file read back.
    'scene3d-flyby-movie.spec.ts',
    // A flyby downloaded as a bundle for Blender: what the panel says it leaves out, and the zip read back.
    'scene3d-flyby-bundle.spec.ts',
    // A flyby rendered on the server by a render node: followed in the panel, its film downloaded.
    'scene3d-flyby-render.spec.ts',
    // A flyby that crosses backgrounds and colours the caves: the look changed, scrubbed back, handed back.
    'scene3d-flyby-look.spec.ts',
    // A flyby built by hand: views captured, sections added and moved, a change written, flown as edited.
    'scene3d-flyby-edit.spec.ts',
    // A flyby about what a saved filter selects, with features of a kind drawn while it flies and gone after.
    'scene3d-flyby-features.spec.ts',
    // A flyby that grows the relief: the engine's factor read mid-flight, the mark over the picture, the viewer's handed back.
    'scene3d-flyby-relief.spec.ts',
    // The relief setting over served relief: a marker on the ground stays on the stretched ground.
    'scene3d-relief.spec.ts',
    // The engine's download dropped: asked for again, and said to be a download when it never arrives.
    'scene3d-download.spec.ts',
    // The controls over the scene pressed where they are drawn: presets, projection, coupling, the
    // callout beside them, the saved picture read back, a lost drawing context rebuilt and reloaded.
    'scene3d-overlay-controls.spec.ts',
  ],
  search: ['documents.spec.ts'],
  settings: [
    'settings.spec.ts', 'settings-language-nav.spec.ts', 'not-found.spec.ts', 'saved-filter-audience.spec.ts', 'coordinate-converter.spec.ts',
    'accessibility.spec.ts', 'account-identity.spec.ts', 'two-factor-sign-in.spec.ts',
  ],
  sms: ['notifications.spec.ts', 'notification-health.spec.ts'],
  statistics: [
    'registry-statistics.spec.ts', 'cave-statistics.spec.ts', 'cave-morphometry.spec.ts',
    'cave-topology.spec.ts', 'cave-levels.spec.ts', 'doline-morphometry.spec.ts',
    'karst-density.spec.ts', 'karst-autocorrelation.spec.ts', 'karst-layers.spec.ts', 'geology.spec.ts', 'trip-stats.spec.ts',
    // The dashboard draws the statistics pages' own charts.
    'dashboard-registry.spec.ts',
    // The terrain class charts on an area page.
    'area-terrain-statistics.spec.ts',
    // Structural readings on a stereonet and the passage tested against their strikes.
    'structural-stereonet.spec.ts',
  ],
  // Repositories linked to a cave and built into survey versions: the cave's repository tab, the
  // templates page, and the administrators' page of the builds' queue, compiler and file store.
  // Publishing a release, the releases drawer, what publishing wrote, and the card's watch switch.
  pipelines: [
    'cave-repository.spec.ts', 'cave-repository-rights.spec.ts', 'pipeline-templates.spec.ts', 'admin-pipelines.spec.ts',
    // The administrators' outside addresses, on the builds page's second tab.
    'admin-pipeline-webhooks.spec.ts',
    // The build workers: one issued, its token shown once, changed and withdrawn.
    'pipeline-workers.spec.ts',
    // The code editor, allowing a repository's commands, and a release moved to a stage.
    'pipeline-file.spec.ts',
    'cave-repository-trial.spec.ts', 'cave-repository-publish.spec.ts', 'cave-repository-releases.spec.ts',
    'cave-repository-save-output.spec.ts', 'cave-repository-protected-layer.spec.ts',
    'cave-repository-protected-drawing.spec.ts',
    'cave-repository-slots.spec.ts', 'cave-watch.spec.ts', 'pipeline-data.spec.ts', 'pipeline-share.spec.ts',
    'pipeline-survey-acts.spec.ts',
    // A survey joined to a repository's project: the lists, the models, the trial, the files.
    'pipeline-join.spec.ts', 'pipeline-join-mobile.spec.ts',
  ],
  // The survey compiler, which a browser meets only as what the administrators' queue page says of
  // it: the installation the suite runs against has none.
  compiler: ['admin-pipelines.spec.ts'],
  // The build worker's own program, which no browser spec starts: a browser meets it only as the
  // administrators' page of the issued workers.
  buildWorker: ['pipeline-workers.spec.ts'],
  // The installation's own git server: a person's git account and tokens, its administrators' page,
  // and a cave linked to a repository on it. Both specs skip unless scripts/e2e-git-server.mjs runs them.
  gitServer: ['git-access.spec.ts', 'hosted-link.spec.ts'],
  // Room in storage: the administrators' report, and the scans whose uploads and runs it caps.
  storage: ['storage-admin.spec.ts', 'point-clouds.spec.ts'],
  // The test-data generator's page, driven without generating (the browser suite's database is shared).
  testData: ['test-data-generator.spec.ts'],
  surveys: [
    'survey-compare.spec.ts', 'survey-extraction.spec.ts', 'survey-photos.spec.ts', 'survey-quality.spec.ts',
    'survey-sources.spec.ts', 'cave-statistics.spec.ts', 'cave-topology.spec.ts',
    'cave-morphometry.spec.ts', 'cave-levels.spec.ts', 'scene3d-walls.spec.ts',
    'tracking-therion.spec.ts', 'caveview-label-size.spec.ts',
    'caveview-label-size-mobile.spec.ts', 'caveview-touch-mobile.spec.ts',
    // A survey opened and closed many times in its dialog without a page load: one live drawing.
    'caveview-open-close.spec.ts',
    // The switch between the two survey viewers at each place, and the second viewer's library.
    'survey-viewer-switch.spec.ts', 'survey-viewer-switch-mobile.spec.ts', 'survey-viewer-conformance.spec.ts',
    'dankez-caveview-library.spec.ts',
    // The second viewer's whole interface: in place, in a window of its own, and the same view after a switch.
    'survey-viewer-whole-interface.spec.ts', 'survey-viewer-full-window.spec.ts',
  ],
  // Surveys sent from a field device: the access-key and upload settings, the cave's list of
  // surveys, the status page of one upload and the page behind its public link.
  surveyUploads: [
    'access-keys.spec.ts', 'survey-uploads.spec.ts', 'public-survey.spec.ts', 'survey-viewer.spec.ts',
    // What a public link's page offers of the second viewer's whole interface.
    'survey-viewer-whole-interface.spec.ts',
    // The second viewer's library, mounted in the page of an upload's results.
    'dankez-caveview-library.spec.ts',
    // A point cloud dropped on a cave: its facts, the downsample choice, the scan card and its placement.
    'point-clouds.spec.ts',
    // The cave's survey drawn in its scan's own viewer, and compared with it.
    'scan-survey.spec.ts',
    // A scanner's recording folder dropped on a cave, and the card's facts of what reading it found.
    'scan-recordings.spec.ts',
  ],
  sync: [
    'settings.spec.ts', 'review-queue.spec.ts', 'review-uploader.spec.ts',
    'review-uploader-mobile.spec.ts', 'review-file-import.spec.ts',
    'phone-users.spec.ts', 'sync-settings-admin.spec.ts', 'recordings-attention.spec.ts',
    'recordings-attention-mobile.spec.ts', 'phone-users-mobile.spec.ts', 'speleoloc-recording-commit.spec.ts',
  ],
  tags: ['trips.spec.ts'],
  taxonomies: [],
  terrain: [
    'terrain.spec.ts', 'terrain-derivatives.spec.ts', 'terrain-landforms.spec.ts', 'overburden-profile.spec.ts', 'feature-passages-least-cover.spec.ts', 'terrain-profile-tool.spec.ts',
    'scene3d.spec.ts',
    // An area's entrances and sinkholes against slope, facing, position and landform classes.
    'area-terrain-statistics.spec.ts',
  ],
  trips: [
    // Skips unless scripts/e2e-write-up-pdf.mjs runs it, which configures a document converter.
    'write-up-pdf.spec.ts',
    'page-header-delete-place.spec.ts', 'public-trip-viewer-furniture.spec.ts',
    'trips.spec.ts', 'trip-list.spec.ts', 'trip-stats.spec.ts', 'trip-map.spec.ts', 'trip-two-sessions.spec.ts',
    'trip-import.spec.ts', 'trip-restore.spec.ts', 'trip-report-map.spec.ts',
    'trip-tracking-writes.spec.ts', 'trip-tracking-writes-mobile.spec.ts', 'my-trips.spec.ts',
    'plan-trip.spec.ts', 'published-trips-admin.spec.ts', 'public-trip-offline.spec.ts',
    'public-trip-past.spec.ts', 'public-trip-mobile.spec.ts', 'public-trip-past-mobile.spec.ts',
    'public-trip-as-installed.spec.ts',
    'rastermap-tracking.spec.ts', 'tracking-movie.spec.ts', 'tracking-withheld.spec.ts',
    'checklists.spec.ts', 'tracking-therion.spec.ts', 'expedition-watch.spec.ts',
    'expedition-watch-mobile.spec.ts', 'trip-tracking-held-reports.spec.ts',
    'trip-tracking-held-reports-mobile.spec.ts', 'trip-removal-and-roster-times.spec.ts',
    'tracking-movie-webkit.spec.ts', 'tracking-movie-pictures.spec.ts',
    'tracking-movie-empty-trip.spec.ts',
    'list-pages-phone.spec.ts', 'report-layouts.spec.ts',
  ],
  // The proximity pool every importer compares against: the import specs that meet it.
  proximity: ['vector-import.spec.ts', 'photo-import.spec.ts', 'trip-import.spec.ts'],
  uploads: ['uploads.spec.ts'],
  users: [
    'settings.spec.ts', 'permission-groups.spec.ts', 'users-admin.spec.ts', 'users-admin-row-actions.spec.ts', 'account-identity.spec.ts',
    'two-factor-sign-in.spec.ts',
    // The application's frame on a phone: the header's account button and navigation button.
    'phone-header.spec.ts',
    // The shared heading row of the detail pages, measured at a phone's width and a desktop's.
    'page-header.spec.ts',
    // Every page's one first-level heading, and the number fields' arrows on a touch screen.
    'page-headings.spec.ts',
    // What a phone gets instead of the desktop's layout: folded filters and buttons, a card per
    // row, the map's tools behind one button, and touch-sized targets.
    'phone-layout.spec.ts',
  ],
  // Which protected rows a window holds, decided on the position each reader is shown — the
  // workspace map's entrance and feature layers, and a shared view's link.
  windowMembership: ['cave-clustering.spec.ts', 'map-editing.spec.ts', 'shared-view.spec.ts'],
  workAreas: ['karst-density.spec.ts', 'work-areas.spec.ts'],
};

/** Client path prefix → the area, or areas, it belongs to. Longest prefix wins. */
export const clientAreas = {
  'client/src/caveview/': ['surveys', 'trips'],
  'client/src/diagnostics/': 'diagnostics',
  'client/src/filters/': 'filters',
  // A flyby's document, path and player: played only in the 3D scene.
  'client/src/flyby/': 'scene',
  // The placement editor's pure rules: corners, point pairs, refusal wording.
  'client/src/geodata/': 'georeferencedMaps',
  'client/src/imagelink/': 'resLinks',
  'client/src/map/': 'map',
  // The movie encoders and the file a long movie is written to, shared by the movies made here.
  'client/src/movie/': ['scene', 'surveys', 'trips'],
  'client/src/notifications/': 'notifications',
  'client/src/pdf/': 'documents',
  'client/src/photolibrary/': 'photoLibraries',
  'client/src/publictrips/': 'trips',
  'client/src/rastermap/': 'georeferencedMaps',
  'client/src/scene3d/': ['scene', 'terrain'],
  'client/src/textlink/': 'resLinks',
  'client/src/viewlinks/': 'resLinks',
  'client/src/workareas/': 'workAreas',
  'client/src/components/attachments/': 'files',
  'client/src/components/catalogue/': 'catalogue',
  // The caving-group picker sits on the profile and on the trip form.
  'client/src/components/cavingGroups/': ['cavingGroups', 'settings', 'trips'],
  'client/src/components/cavers/': 'cavers',
  'client/src/components/caves/': 'caves',
  // The upload-review parts shared by the reviewer's pages and the uploader's list on the imports tab.
  'client/src/components/review/': ['sync', 'imports'],
  'client/src/components/surveyUploads/': 'surveyUploads',
  'client/src/components/scanProfiles/': 'scanProfiles',
  'client/src/components/caveview/': ['surveys', 'trips'],
  'client/src/components/documents/': 'documents',
  'client/src/components/events/': 'events',
  'client/src/components/expeditions/': 'expeditions',
  'client/src/components/features/': 'geoFeatures',
  'client/src/components/filters/': ['filters', 'map'],
  'client/src/components/gallery/': 'photos',
  'client/src/components/geodata/': 'georeferencedMaps',
  'client/src/components/history/': 'history',
  'client/src/components/import/': 'imports',
  'client/src/components/invitations/': ['trips', 'events'],
  'client/src/components/map/': 'map',
  'client/src/components/coordinates/': ['map', 'caves', 'settings'],
  'client/src/components/permissions/': 'access',
  'client/src/components/photolibrary/': 'photoLibraries',
  'client/src/components/qr/': 'qr',
  'client/src/components/reslinks/': 'resLinks',
  'client/src/components/scene3d/': ['scene', 'terrain'],
  'client/src/components/settings/': 'settings',
  'client/src/components/shares/': 'access',
  'client/src/components/statistics/': 'statistics',
  'client/src/components/tags/': 'tags',
  'client/src/components/trips/': 'trips',
  'client/src/components/uploads/': 'uploads',
  'client/src/pages/admin/': 'admin',
  'client/src/pages/admin/ActivityLog': 'audit',
  'client/src/pages/admin/activityLog': 'audit',
  'client/src/pages/calendar/': 'calendar',
  'client/src/pages/catalogue/': 'catalogue',
  'client/src/pages/cavePotential/': 'cavePotential',
  'client/src/pages/terrainFlow/': 'terrainFlow',
  'client/src/api/hooks/terrainFlow': 'terrainFlow',
  'client/src/components/map/CatchmentCard': 'terrainFlow',
  'client/src/components/map/TerrainFlow': 'terrainFlow',
  'client/src/components/map/terrainFlow': 'terrainFlow',
  'client/src/map/catchmentLayer': 'terrainFlow',
  'client/src/map/terrainFlow': 'terrainFlow',
  'client/src/pages/terrainSearch/': 'terrainSearches',
  'client/src/pages/cavers/': 'cavers',
  'client/src/pages/caves/': 'caves',
  'client/src/pages/caves/CaveSurveysSection': 'surveyUploads',
  'client/src/pages/caves/CaveRepositoriesSection': ['pipelines', 'gitServer'],
  'client/src/api/hooks/pipelines': 'pipelines',
  'client/src/api/hooks/pipelineWebhook': 'pipelines',
  'client/src/api/hooks/pipelineWorkers': 'pipelines',
  'client/src/api/hooks/pipelineShares': 'pipelines',
  'client/src/api/hooks/pipelineScans': 'pipelines',
  'client/src/api/hooks/pipelineJoins': 'pipelines',
  'client/src/pages/pipelineJoins/': 'pipelines',
  'client/src/api/hooks/caveWatch': 'caves',
  'client/src/pages/caves/RepositoryLinkDialog': ['pipelines', 'gitServer'],
  'client/src/pages/caves/pipelineFile': 'pipelines',
  'client/src/pages/caves/HandOverDialog': 'pipelines',
  'client/src/pages/caves/PipelineScaleDialogs': 'pipelines',
  'client/src/pages/caves/pipelineScale': 'pipelines',
  'client/src/components/pipelines/': 'pipelines',
  'client/src/pages/admin/PipelineQueuePage': 'pipelines',
  'client/src/pages/admin/PipelineWorkersPage': 'pipelines',
  'client/src/components/gitAccess/': 'gitServer',
  'client/src/api/hooks/gitAccess': 'gitServer',
  'client/src/pages/settings/GitAccessSettingsPage': 'gitServer',
  'client/src/pages/admin/GitServerPage': 'gitServer',
  'client/src/pages/caves/hostedLink': ['pipelines', 'gitServer'],
  'client/src/api/aStepLogIsReadOnwardsAndStopsWhenWhole': 'pipelines',
  'client/src/api/aRefusedBuildPollStopsAsking': 'pipelines',
  'client/src/pages/caves/PointCloudUploadModal': 'surveyUploads',
  'client/src/pages/caves/RecordingFolderSection': 'surveyUploads',
  'client/src/pages/cavingGroups/': 'cavingGroups',
  'client/src/pages/checklists/': 'checklists',
  'client/src/pages/dashboard/': 'dashboard',
  'client/src/pages/documents/': 'documents',
  'client/src/pages/events/': 'events',
  'client/src/pages/expeditions/': 'expeditions',
  'client/src/pages/features/': 'geoFeatures',
  'client/src/pages/filters/': 'filters',
  'client/src/pages/gallery/': 'photos',
  'client/src/pages/geodata/': ['geofiles', 'georeferencedMaps', 'terrain'],
  'client/src/pages/links/': 'resLinks',
  'client/src/pages/notifications/': 'notifications',
  'client/src/pages/panel/': 'history',
  'client/src/pages/photolibrary/': 'photoLibraries',
  'client/src/pages/public/': 'trips',
  'client/src/pages/review/': 'sync',
  'client/src/pages/settings/': 'settings',
  'client/src/pages/settings/AccessKeysSettingsPage': 'surveyUploads',
  'client/src/pages/settings/SurveyUploadSettingsPage': 'surveyUploads',
  'client/src/pages/settings/ScanProfileSettingsPage': 'scanProfiles',
  'client/src/pages/settings/PipelineTemplatesPage': 'pipelines',
  'client/src/pages/settings/pipelineTemplatesAccess': 'pipelines',
  'client/src/pages/settings/ActivitySettingsPage': 'audit',
  'client/src/pages/surveyUploads/': 'surveyUploads',
  'client/src/pages/public/PublicSurveyResultPage': 'surveyUploads',
  'client/src/pages/public/PublicBuildSharePage': 'pipelines',
  'client/src/pages/statistics/': 'statistics',
  'client/src/pages/trips/': 'trips',
  'client/src/pages/tools/': 'map',
  'client/src/pages/workareas/': 'workAreas',
  'client/src/pages/Scene3DPage': ['scene', 'terrain'],
  'client/src/pages/QrLandingPage': 'qr',
  'client/src/pages/MapPage': 'map',
  'client/src/pages/SharedViewPage': 'mapViews',
  'client/src/pages/SharedFeaturePage': 'featureShares',
};

/**
 * Client paths that every page leans on: the generated API client, sign-in, the shell, shared
 * state, the translations, the theme, the build itself. A change here is the whole suite's.
 * Anything under `client/` that neither this list nor `clientAreas` claims is treated the same
 * way; the list exists so that the common cases say why.
 */
export const everything = [
  'client/src/api/', 'client/src/auth/', 'client/src/hooks/', 'client/src/stores/',
  'client/src/i18n/', 'client/src/geo/', 'client/src/workspace/', 'client/src/components/',
  'client/src/pages/', 'client/src/App', 'client/src/main.tsx', 'client/src/theme',
  'client/src/index.css', 'client/package.json', 'client/package-lock.json', 'client/vite.config',
  'client/playwright.config', 'client/index.html', 'client/public/', 'client/vendor/',
];

/** Paths whose change no browser spec answers for. */
export const outside = [
  '.github/', 'deploy/', 'docs/', 'scripts/', 'server/tests/', 'README.md', 'NOTICE', 'LICENSE',
];
