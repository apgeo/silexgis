# SilexGIS

Web application for storage, viewing and editing of cave / karst topographic, geographic
and other associated data. Built for caving clubs, exploration groups, researchers and individuals to self-host. Independent, anonymous by design, secure, data and infrastructure are in your full control like on a desktop application (no central website / server). 

**v2 (2026):** full rebuild on a modern stack —
ASP.NET Core minimal API (.NET, LTS) · PostgreSQL/PostGIS · EF Core + NetTopologySuite ·
React + TypeScript · Ant Design · OpenLayers · Docker-first deployment.

## Try it

A public test installation runs at **[silexgistest.speotopo.ro](https://silexgistest.speotopo.ro)**.
Sign in with any of the demo accounts below — the login page lists them too, with a fill-in
button and a note on what each may do:

| Account | Password | What it may do |
|---|---|---|
| `admin@test.local` | `test-login-pass-1` | full administrator — everything, accounts and settings included |
| `editor@test.local` | `test-login-pass-1` | creates and edits content; no user or permission administration, and exact locations of protected caves stay hidden |
| `viewer@test.local` | `test-login-pass-1` | the signed-in baseline — browses what is visible to all accounts |

Everything there is public and disposable — do not put anything real in it. The data returns
to a curated baseline on a daily schedule, so feel free to create, edit and delete while
exploring. Running a test installation of your own is described in
[docs/INSTALL.md](docs/INSTALL.md#running-a-test-installation-public-demo-logins).

**Using it?** The handbook for cavers, archivists and whoever runs the installation is
**[docs/user-guide/](docs/user-guide/README.md)** — what the application is, the workflows,
and a page per feature. In English and **[română](docs/user-guide/ro/README.md)**, page for page.
The list below is the summary; **[docs/FEATURES.md](docs/FEATURES.md)** is the same list in full.

Previous versions:
- **v1** (PHP/MySQL/OpenLayers 3) — live at [speosilex.ro/silexgis](https://speosilex.ro/silexgis/en/index.php)
- **v1.2** (2022, React/Laravel, partial) — archived on the [`v2-archive`](../../tree/v2-archive) branch

## Features

- **Cave registry** — caves, entrances with precise coordinates, taxonomies, morphometry and
  discovery data, with protection for sensitive locations.
- **Map workspace** — OpenLayers map with base layers and overlays, geometry editing with
  snapping and undo, measurement, and search. Works on a phone, editing included.
- **3D** — a globe with the surveys drawn in place: Therion `.lox` / Survex `.3d` models, cave
  walls from `.stl` or built from the survey, centerlines, and optional real relief baked from free
  elevation data, with depth and terrain profiles and the ground measured against the caves.
- **Laser scans (LiDAR)** — point clouds uploaded as `.laz` / `.las`, or raw MANDEYE scanner
  recordings processed on the server with HDMapping (or on your own computer), under saved
  processing profiles; viewed on their own, placed by control points paired with survey stations,
  drawn in the 3D view, with a centreline, plan and profile pictures, walls made from the scan, and the
  cave's survey drawn inside it and compared with it.
- **Surveys from TopoDroid** — the phone survey app sends a survey straight to the cave's page; the
  server compiles it, keeps every version, and shows the results, with a public link to hand them
  on.
- **A cave's Therion project in git** (experimental, off by default) — each commit is built, checked and
  published to the cave as you decide; a new survey is joined to the project by a common station and tried
  before you commit it.
- **One model for everything on the map** — caves, entrances, centerlines and surface features
  share a single feature model, so anything can contain or be linked to anything else.
- **Files, media and documents** — photo galleries, audio, video, map sheets (GeoTIFF, PDF or a
  scanned sheet placed by hand with control points), and documents filed in cabinets, read in the browser without downloading and discussed where
  they live.
- **Full-text search inside documents** — accent-insensitive, stemmed per language, quoting the
  sentence that matched, and never showing you a document you may not read.
- **Import and export** — GPX, KML/KMZ, Shapefile, GeoJSON, WKT and CSV, through a review screen
  that proposes what each waypoint is; photographs become the places they show, positioned from
  the camera fix or by matching against a track.
- **Trips, plans and expeditions** — logged over the days they ran, with who was there and what
  they did, invitations and waiting lists, checklists, a callout alarm, statistics per person,
  cave and club, and a report that writes itself up as a Word document.
- **Live tracking and published trips** — while a party is underground, each relayed call is
  recorded and every person drawn on the cave's own survey where they were last reported; a
  report is corrected in place, a coordinator's spreadsheet is imported through a preview, and a
  cave declares which station each of its depths means. One link publishes the trip to families
  and to a club's website — the party live, the cave's other parties being followed and its
  finished trips replayed — and a cave with protected coordinates is never published.
- **Club events and one calendar** — meetings, training, deadlines and everything else dated,
  answered the way trips are, in one window that never names a cave.
- **Notifications you control** — a grid of what happens against how to reach you, an in-app
  inbox, per-club announcements, and a delivery page showing whether the mail is actually going
  out.
- **Accounts and permissions** — editable permission groups rather than fixed roles, per-object
  grants, two-factor sign-in, optional external login, and an explainer answering "why can this
  person see that?".
- **Share links** — revocable, public or sign-in-only, and never revealing a protected location.
- **The national cave catalogue** — where an administrator has set a key, the cave catalogue
  searches speologie.org, the Romanian community register of published caves, and brings the caves
  you pick into your own registry without re-typing them; searching creates nothing. A cave can
  also be matched to its entry in Grottocenter, the international database.
- **Storage under control** — caps for the whole store, the point clouds and each account,
  checked before an upload or a run starts, warnings as the store fills, and a page that says what
  fills it and what can go.
- **Operator-controlled email and SMS** — any SMTP server, any HTTP SMS gateway, every message
  editable per language; configure nothing and the app still runs.
- **English and Romanian** throughout, screens, dates and sent messages alike.

Each of these is a paragraph or several in **[docs/FEATURES.md](docs/FEATURES.md)**, and a page
of its own in the [user guide](docs/user-guide/README.md).
The application is in an early alpha stage. Some of the above features might be still buggy or not fully tested, and the schema and the API may still change between releases.

## Quick start

```bash
git clone --recurse-submodules https://github.com/apgeo/silexgis.git
cd silexgis/deploy
cp .env.example .env          # set the DB password, admin account and public URL
docker compose up -d          # → http://localhost:8080
```

See **[docs/INSTALL.md](docs/INSTALL.md)** for HTTPS, encryption at rest, backups, upgrades,
external login providers, and the supported install without Docker — scripted under
`deploy/native/`, for Linux with systemd, with Windows partly covered.

Word, Excel and OpenDocument files are stored, searched and downloaded out of the box, but
have no pages to show in the browser — those formats have none until something lays them out.
An optional converter service gives them real pages; see
[Showing Word and Excel files](docs/INSTALL.md#showing-word-and-excel-files).

SilexGIS stores uploaded files and database rows unencrypted, and expects the operator to
encrypt the volume or disk beneath them. What that protects against, what it does not, and how
to set it up is in [Encryption at rest](docs/INSTALL.md#encryption-at-rest).

An installation can also run a git server of its own (optional, experimental, off by default):
people get git accounts and tokens from their settings, and a cave's repository can be made there,
readable only by those who may see the cave. See
[A git server of your own](docs/INSTALL.md#a-git-server-of-your-own-optional-experimental).

## Repository layout

```
server/   ASP.NET Core API (.NET solution: Api / Domain / Infrastructure + tests)
client/   React + TypeScript SPA (Vite, Ant Design, OpenLayers)
deploy/   Docker Compose, TLS and terrain overlays (serving, and the optional tile-making
          worker), reverse-proxy configs, backup/restore, terrain pre-bake, the
          mobile-sync development server scripts, and the install without Docker (native/)
docs/     Installation and operations documentation, the contributor and test-gate rules
          (CONTRIBUTING.md), and the mobile-sync integration contract in docs/speleoloc-sync/
contract/ Recorded HTTP exchanges that are the mobile-sync contract, asserted byte for
          byte by the API test suite
```

### The mobile-sync integration

SpeleoLoc is a cave-navigation application for phones, developed as a separate project in its own
repository. What exists in SilexGIS today is the **server side** of the sync with it, both phases:
the row-level sync API (a device signs in as an installed application, names the caves it carries,
reads them a page at a time and writes its own edits back, with the server arbitrating each row),
and what the second phase added — photos and documents in both directions, the people directory,
trip recordings, raster maps with pins, and uploads that wait for a reviewer. A code printed on a
cave label also resolves to a public landing address. The phone application is developed
separately, and a version that syncs with SilexGIS is in development and not yet published for
general use; the handbook's
[mobile-sync page](docs/user-guide/features/mobile-sync.md) describes what the server offers a
device and what the settings on it do.

Whoever writes a client for it starts at [docs/speleoloc-sync/README.md](docs/speleoloc-sync/README.md).
The recorded exchanges under `contract/speleoloc-sync/` are the specification of the wire; they are
compared byte for byte by the test suite, so the way anyone finds out the contract moved is that the
server's own tests fail.

For a server to write that client against — its own database container, its own ports, seeded with
the group, the second account and the protected cave that make the rules observable:

```bash
node deploy/speleoloc-dev.mjs up
```

It prints the accounts, the client id and the whole sign-in sequence when it is up.
[docs/speleoloc-sync/07-dev-server.md](docs/speleoloc-sync/07-dev-server.md) has the rest.

## Development

```bash
docker compose -f deploy/docker-compose.dev.yml up -d db   # PostGIS only
dotnet run --project server/src/SilexGis.Api                # API on :5080
cd client && npm ci && npm run dev                          # Vite dev server
```

### Tests

The fast checks — server build, Domain and Architecture tests, the client gate, the script
tests — finish in about a minute on Linux and on Windows; `.github/workflows/ci.yml` lists the
exact commands, and also regenerates the API client from a running server to catch a drifted
contract, audits the dependencies, and starts and smoke-tests the built images, down to having
the packaged API write a trip and a camp up as documents — code no other check runs inside the
image. The API integration suite (Testcontainers + PostGIS) is measured in hours as one process:
in CI it runs in twelve shards on pushes to `master` and nightly
(`.github/workflows/integration.yml`, dealt by `scripts/gate-shard.mjs`), and the browser suite
runs the same way through `scripts/e2e.mjs` (`.github/workflows/browser.yml`). On one machine,
`scripts/gate-affected.mjs` names the test classes that answer for a change so those can run
first; `scripts/gate-sharded.mjs` runs the whole suite as several processes side by side, each
with a database server of its own, which brings it under an hour on a workstation; and
`scripts/gate-lock.mjs` makes integration runs take turns instead of colliding — a run of the
whole suite, in either form, needs its `--full` flag, on purpose. The specs that need a photo
library beside the application bring their own: `scripts/e2e-photo-libraries.mjs`.

The integration suite runs in one of two test modes. `precise`, the default, builds the
application for every test. `--mode fast` on `gate-lock.mjs run` or `gate-sharded.mjs` (or
`SILEXGIS_TEST_MODE=fast`) lets the tests of a class take turns on one running application: the
same 2,632 tests in ten minutes instead of forty-seven on that workstation. It
proves less — a test no longer starts from a newly started application — so a fast run that
passes is recorded as `green-fast`, never `green`. Iterate fast, land on precise; a failure seen
only in fast mode is one test leaving something in the application for the next, and is worth
reading rather than dismissing. `gate-sharded.mjs --affected master` runs just the classes a
change selects, in either mode.

The browser suite has a quick form of its own, for a look at work in progress.
`node scripts/e2e.mjs --mode fast` (or `npm run e2e:fast` in `client/`) runs the desktop project
only, leaves out the specs that draw a 3D scene, and spreads the tests of a file over the workers
instead of running them one after another: thirteen minutes instead of twenty with eight workers.
`node scripts/e2e.mjs --affected master` runs only the specs that answer for a change, and the
smoke spec — typically a few minutes — by the map in `scripts/e2e-affected.map.mjs`; it combines
with `--mode fast`. Neither is the suite's verdict: the run's last line says what was left out,
and the whole suite is the command without them.

The rules that keep a test run honest — name the project file and never the solution, a run of
zero tests is not a verdict, no `timeout` around the gate lock, never `pkill -f` — are written
down in **[docs/CONTRIBUTING.md](docs/CONTRIBUTING.md)**.

## License

AGPL-3.0-or-later — see [LICENSE](LICENSE). Third-party bundled components are listed in
[NOTICE](NOTICE). The published-trip fold (`client/src/publictrips/` and the files it compiles in)
is also offered under GPL-2.0-or-later, so its standalone build can ship inside a WordPress
plugin; see NOTICE.
