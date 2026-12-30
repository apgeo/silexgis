# Feature reference

🇬🇧 **English** · 🇷🇴 [Română](../ro/features/README.md)

[← Back to the guide](../README.md)

---

One page per part of the application. If you are looking for *how to do a whole job*, the
[workflows](../workflows/README.md) are the better starting point; these pages are the
detail those walkthroughs link into.

## Looking at the ground

| Page | Covers |
|---|---|
| [Map workspace](map-workspace.md) | The main map: layers, selection, drawing, measuring, the details panel |
| [Map services (WMS and WMTS)](map-services.md) | Agencies' maps drawn from their own servers: where they are, what is different about them |
| [3D view](3d-view.md) | The globe, surveys in place, cutaway, camera, walls |
| [Flybys in the 3D view](flybys.md) | The camera flown for you around a cave, several caves or a mountain: ready-made flights, sections and speeds, playing, the clean screen for recording, keeping a flyby as a file |
| [Terrain](terrain.md) | Real relief under the 3D scene, and what an installation must do for it |
| [Work areas](work-areas.md) | The ground your club actually works, as a browsable tree |
| [Saved views, panels and multi-window](saved-views-and-windows.md) | Saving and sharing a map, popping panels into their own windows, arrangements that follow your account |
| [Coordinates and the converter](coordinates.md) | The formats positions are written in, their settings, typing a position, converting many at once |

## The cadastre

| Page | Covers |
|---|---|
| [Caves and entrances](caves-and-entrances.md) | The cave record in full, its sections, its entrances |
| [Surface features](surface-features.md) | Everything else on the map: types, categories, properties, hierarchy |
| [Surveys, centerlines and 3D models](surveys-and-models.md) | Therion, Survex, walls, centerlines, survey sources |
| [Point clouds (LiDAR scans)](point-clouds.md) | Laser scans of a cave: uploading a cloud or a raw MANDEYE recording, processing profiles, viewing, placing on the map |
| [Measurements and statistics](measurements-and-statistics.md) | What the application computes, and what it refuses to compute |
| [Karst analyses](karst-analyses.md) | Karst-area statistics, density and spacing of entrances, the depth of a system, a cave's passage network and what its shape suggests |
| [Geology: units, structural readings and the stereonet](geology.md) | Geological units and their lithology, an area's geology split, structural readings, the stereonet, passages against measured strikes |
| [Cave potential: models, evidence and favourability maps](cave-potential.md) | Writing a model that weighs evidence, pairwise comparisons and the consistency ratio, running it over an area, the map it draws and what that map does not claim, models that learn from known entrances (frequency ratio, weights of evidence, the two rate curves and the AUC), who can see a map |
| [Water flow and catchments](water-flow.md) | Where surface water runs over an area by the shape of the ground: drained ground, wetness index, plan and profile curvature, closed hollows kept or filled, and the catchment above a point, a sinkhole or a sink |
| [Sinkhole search: closed depressions and possible entrances](sinkhole-search.md) | Searching the elevation of an area for closed hollows or for places shaped like a cave entrance, how finely the ground has to be measured, going through the list with the map and the keys, accepting and undoing, what the "Recorded" mark means, who can see a search |
| [Geodata files](geodata.md) | Vector import and export, the imports register |
| [The national cave catalogue](cave-catalogue.md) | Searching speologie.org and importing caves from it |
| [Georeferenced raster maps](georeferenced-maps.md) | Geological and topographic sheets as map overlays: GeoTIFFs, PDFs and scans, and placing a sheet by its corners or by control points |

## The library

| Page | Covers |
|---|---|
| [Photographs and albums](photographs.md) | The gallery, albums, credit, licence, publishing |
| [Documents and cabinets](documents-and-cabinets.md) | The filing tree, the document page, the viewer, discussions |
| [Uploads](uploads.md) | Getting files in, in bulk, and what happened to each one |
| [Links between records](links.md) | Named relations between anything and anything |
| [Relations graph](relations-graph.md) | See an item and everything related to it as a graph |

## Activity

| Page | Covers |
|---|---|
| [Trips](trips.md) | The trip record in full: plan, roster, what it did, report |
| [Events and calendar](events-and-calendar.md) | Club dates, repetition, and one window over everything |
| [Subscribing to your calendar](calendar-feed.md) | Your trips, camps and events in the calendar on your phone or desktop |
| [Camps](camps.md) | Multi-trip expeditions, their roster, their leads board, who is underground on their trips |
| [Checklists and the callout](checklists-and-callout.md) | What a party settles before it sets off, and the overdue alarm |
| [Live tracking and published trips](live-tracking.md) | Where the party is while it is underground, correcting the log, importing a sheet, what a cave's depths mean and its other named places, publishing a trip |
| [A movie of a tracked trip](tracking-movie.md) | A GIF or a video of the party moving through the survey: choosing trips, formats, what the file carries and its name, how long an export takes, cancelling |

## People and yourself

| Page | Covers |
|---|---|
| [People, cavers and clubs](people-and-clubs.md) | Accounts, the roster, caving groups, announcements |
| [Your account and settings](account-and-settings.md) | Profile, email, security, accessibility, saved filters, sync |
| [Notifications](notifications.md) | What you are told, where, and how to change it |
| [Search and filters](search-and-filters.md) | The search box, filters and the condition editor, position conditions, saved filters, moving between a list and the map |

## Reaching outside

| Page | Covers |
|---|---|
| [Sharing, QR codes and public pages](sharing-and-public-pages.md) | Every anonymous surface the application has |
| [Mobile and offline sync](mobile-sync.md) | What the server offers a phone app, and what is set up for it (the app itself is not released yet) |
| [Reviewing uploads](upload-review.md) | The queue of uploads held for review, reading one, and accepting it whole, by line or by field |
| [Phone recordings and trips that need a look](phone-recordings.md) | Recordings on the cave page, converting one by hand, and the notice on a flagged trip |
| [Uploading surveys from TopoDroid](topodroid-uploads.md) | Access keys, a cave's surveys and their versions, the status page of an upload, the public result link, building a survey from a linked git repository |
| [The pipeline file of a linked repository](pipeline-file.md) | `silexgis.pipeline.yaml`: every key, two examples, `local/…` templates, what is refused and why |
| [Pipeline templates](pipeline-templates.md) | The shipped templates and the installation's own: reading, copying, publishing, retiring; who may |
| [Joining a survey to a repository's project](joining-a-survey.md) | Tying a new survey to the Therion project of a linked repository: choosing the station, the trial, the figures before and after, the files to download |
| [Checking a pipeline file in your own CI](pipeline-file-ci.md) | The `silexgis-pipeline-lint` checker, and ready jobs for GitHub Actions, GitLab CI and Forgejo Actions |
| [Survey data, other systems and public shares of a linked repository](repository-data-and-sharing.md) | Surveyors' names, sessions, entrances and leads read from a published survey and bound by a person, a trip made from a session, an entrance moved to the survey's place; telling a club's website after a build or a publication; a public page of published files |

## Keeping the record honest

| Page | Covers |
|---|---|
| [History and audit](history-and-audit.md) | Per-record change history, restore, the audit trail, read history |
