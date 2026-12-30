# SilexGIS — User Guide

🇬🇧 **English** · 🇷🇴 [Română](ro/README.md)

This is the handbook for the people who *use* SilexGIS: cavers, club archivists, survey
teams, and whoever ends up looking after the installation. It explains what the application
is for, how it thinks, and what each of its screens does.

It is not a developer document. Nothing here asks you to read code, and where a technical
detail appears it is because it changes what you should do — not because it is interesting.

> **New here?** Read [What SilexGIS is](concept.md), then [First steps](first-steps.md),
> then [Core concepts](core-concepts.md). That is about forty minutes and it will save you
> a great deal of guessing later.

---

## Start here

| Page | What it answers |
|---|---|
| [What SilexGIS is](concept.md) | Why the application exists, who it is for, what it deliberately is not |
| [First steps](first-steps.md) | Signing in, the screen, the navigation rail, your first hour |
| [Core concepts](core-concepts.md) | The handful of ideas everything else is built on |
| [Glossary](glossary.md) | The words this application uses, and exactly what it means by them |

## Workflows — doing a whole job end to end

These are the walkthroughs. Each one takes a real task and follows it from start to finish,
linking out to the reference pages for detail.

- [Workflow index](workflows/README.md)
- [Record a new cave](workflows/record-a-cave.md)
- [Import a season of GPS waypoints](workflows/import-a-gps-file.md)
- [Turn a trip's photographs into places](workflows/photographs-to-places.md)
- [Plan a trip, run it, and write it up](workflows/plan-and-log-a-trip.md)
- [Bring in a laser scan of a cave](workflows/bring-in-a-laser-scan.md)
- [File the club archive](workflows/file-the-archive.md)
- [Share your work with someone](workflows/share-your-work.md)

## Feature reference — one page per part of the application

- [Feature index](features/README.md)

**Looking at the ground**
[Map workspace](features/map-workspace.md) ·
[Map services (WMS and WMTS)](features/map-services.md) ·
[3D view](features/3d-view.md) ·
[Flybys in the 3D view](features/flybys.md) ·
[Terrain](features/terrain.md) ·
[Work areas](features/work-areas.md) ·
[Saved views, panels and multi-window](features/saved-views-and-windows.md)

**The cadastre**
[Caves and entrances](features/caves-and-entrances.md) ·
[Surface features](features/surface-features.md) ·
[Surveys, centerlines and 3D models](features/surveys-and-models.md) ·
[Point clouds (LiDAR scans)](features/point-clouds.md) ·
[Measurements and statistics](features/measurements-and-statistics.md) ·
[Karst analyses](features/karst-analyses.md) ·
[Geology and the stereonet](features/geology.md) ·
[Cave potential](features/cave-potential.md) ·
[Water flow and catchments](features/water-flow.md) ·
[Sinkhole search](features/sinkhole-search.md) ·
[Geodata files](features/geodata.md) ·
[Georeferenced raster maps](features/georeferenced-maps.md) ·
[The national cave catalogue](features/cave-catalogue.md) ·
[Coordinates and the converter](features/coordinates.md)

**The library**
[Photographs and albums](features/photographs.md) ·
[Documents and cabinets](features/documents-and-cabinets.md) ·
[Uploads](features/uploads.md) ·
[Links between records](features/links.md) ·
[Relations graph](features/relations-graph.md)

**Activity**
[Trips](features/trips.md) ·
[Events and calendar](features/events-and-calendar.md) ·
[Subscribing to your calendar](features/calendar-feed.md) ·
[Camps](features/camps.md) ·
[Checklists and the callout](features/checklists-and-callout.md) ·
[Live tracking and published trips](features/live-tracking.md) ·
[A movie of a tracked trip](features/tracking-movie.md)

**People and yourself**
[People, cavers and clubs](features/people-and-clubs.md) ·
[Your account and settings](features/account-and-settings.md) ·
[Notifications](features/notifications.md) ·
[Search and filters](features/search-and-filters.md)

**Reaching outside the installation**
[Sharing, QR codes and public pages](features/sharing-and-public-pages.md) ·
[Mobile and offline sync](features/mobile-sync.md) ·
[Phone recordings and trips that need a look](features/phone-recordings.md) ·
[Uploading surveys from TopoDroid](features/topodroid-uploads.md) ·
[The pipeline file of a linked repository](features/pipeline-file.md) ·
[Pipeline templates](features/pipeline-templates.md) ·
[Joining a survey to a repository's project](features/joining-a-survey.md) ·
[Checking a pipeline file in your own CI](features/pipeline-file-ci.md) ·
[Survey data, other systems and public shares of a linked repository](features/repository-data-and-sharing.md)

**Keeping the record honest**
[History and audit](features/history-and-audit.md) ·
[Reviewing uploads](features/upload-review.md)

## Running the installation

Pages for whoever holds administrative rights. Still user documentation — the server-side
install is in [INSTALL.md](../INSTALL.md) and [DEPLOY-SERVER.md](../DEPLOY-SERVER.md).

- [Administration index](admin/README.md)
- [Accounts](admin/accounts.md)
- [Permissions explained](admin/permissions.md)
- [Location protection](admin/location-protection.md)
- [Vocabularies your club owns](admin/vocabularies.md)
- [Installation settings and message delivery](admin/messaging.md)
- [Building terrain](admin/terrain-builds.md)
- [Storage](admin/storage.md)
- [Build workers](admin/build-workers.md)
- [Maintenance sweeps](admin/maintenance.md)
- [Outside addresses and public shares](admin/outside-addresses-and-public-shares.md)

---

## About this guide

It is written to be edited. If something here is wrong, out of date, or missing, change it —
see [Editing this guide](editing-this-guide.md) for the conventions, the file layout, and how
to get an AI agent to extend it consistently.

**Languages.** The guide exists in English and Romanian, page for page — see
[Ghidul în română](ro/README.md). English is canonical; Romanian follows it.

**Status:** second iteration. Written against the application as it stands; every page is
open to correction by the people who actually use it.
