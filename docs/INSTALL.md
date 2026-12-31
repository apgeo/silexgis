# Installing SilexGIS

SilexGIS runs anywhere Docker runs, and can also be installed without Docker, by scripts. Everything is
configured through environment variables with sensible defaults; the only mandatory settings
are a database password, an admin account, and the public URL.

- [Quick start (Docker)](#quick-start-docker)
- [Enabling HTTPS](#enabling-https)
- [Encryption at rest](#encryption-at-rest)
- [Showing Word and Excel files](#showing-word-and-excel-files)
- [Survey compiler (optional)](#survey-compiler-optional)
- [A git server of your own (optional, experimental)](#a-git-server-of-your-own-optional-experimental)
- [Terrain analysis with WhiteboxTools (optional)](#terrain-analysis-with-whiteboxtools-optional)
- [Terrain (optional)](#terrain-optional)
- [Backups](#backups)
- [Upgrades](#upgrades)
- [External login providers](#external-login-providers)
- [Errors people's browsers see](#errors-peoples-browsers-see)
- [Non-Docker install](#non-docker-install)
- [Configuration reference](#configuration-reference)

## Requirements

- **Docker path:** Docker Engine with the Compose plugin (`docker compose`). 2 GB RAM is
  comfortable for a small community.
- **Non-Docker path** (supported, scripted — see [Non-Docker install](#non-docker-install)):
  PostgreSQL 15+ with the PostGIS 3.3+, `unaccent` and `ltree` extensions (the last two ship with
  PostgreSQL itself) and its `psql` and `pg_dump` client tools; the .NET 10 SDK (current LTS — it
  publishes the API and includes the runtime that runs it); **Node.js 24**, which builds the web
  application and runs the install scripts; and nginx. Linux with systemd is the first-class
  target; Windows is covered apart from the web server, and is proved end to end only as far as a hosted
  runner can take it (see [Windows](#windows)).

No system GDAL is required on any path — vector import/export and raster conversion run
in-process.

**A host name of its own.** An installation is served at the root of its address —
`https://gis.example.org/`, not `https://example.org/gis/`. Serving it under a path is not
supported: the web application, the sign-in flow's discovery and callback addresses, the web
server's configuration and the application's own links all assume the root, and no setting moves
them. A second installation on the same machine gets a second name (`grind.example.org`), which
any DNS provider or a wildcard name service gives for free.

## Quick start (Docker)

```bash
git clone --recurse-submodules https://github.com/apgeo/silexgis.git
cd silexgis/deploy
cp .env.example .env          # then edit .env (see below)
docker compose up -d          # → http://localhost:8080
```

**`--recurse-submodules` is required, not decorative.** The readers for the compiled cave-survey
formats (Therion `.lox`, Survex `.3d`) live in a separate repository, checked out under
`server/external/`. A plain `git clone` leaves that directory empty, and the first build then
fails with a message about a missing project file rather than about a missing checkout step. If
you have already cloned without it, run this once from the repository root and carry on:

```bash
git submodule update --init --recursive
```

Edit `.env` before first start and set at least:

| Variable | Meaning |
|---|---|
| `SILEXGIS_DB_PASSWORD` | database password (internal network only, but pick a strong one) |
| `SILEXGIS_ADMIN_EMAIL` / `SILEXGIS_ADMIN_PASSWORD` | the first administrator, created on first run |
| `SILEXGIS_PUBLIC_URL` | the URL users reach the app on (must match exactly — sign-in redirects derive from it) |

The first start creates the database schema, seeds taxonomies, default map layers and the
built-in permission groups, and creates the admin account as a member of **Full
Administrators**. Sign in at `SILEXGIS_PUBLIC_URL` with the admin credentials.

**Do not keep the passwords `.env.example` ships with.** They are published, so anybody can read
them. An installation that kept one still starts, and says so: a line beginning `INSECURE:` in the
log at every start, and a red notice to full administrators at the top of **Administration →
Installation settings**. It checks the database password and the passwords of the full
administrators' accounts. It cannot check pgAdmin or the photo libraries, whose passwords it never
learns. To change one on an installation that already runs:

- **An administrator's password**: sign in as that account and change it in its settings. Editing
  `SILEXGIS_ADMIN_PASSWORD` changes nothing once the account exists.
- **The database password**: editing `SILEXGIS_DB_PASSWORD` alone locks the application out, because
  the database read it only when it was first created. Change it in the database first, then in
  `.env`, then recreate the services, from the `deploy` directory:

  ```bash
  openssl rand -hex 24                                          # a new password: letters and digits only
  docker compose exec db psql -U silexgis -d silexgis -c '\password silexgis'   # asks for it twice
  nano .env                                                     # SILEXGIS_DB_PASSWORD=<the same>
  docker compose up -d
  ```

The built-in groups are given to an installation once. Administrators, Caving Group Managers,
Editors and Reviewers can be deleted, and a deleted one stays deleted through restarts and
updates; Full Administrators and All Users cannot be deleted and are always present.

To load a small demo dataset (six caves with their entrances, a containing karst area and two
surface features, trips with the people on them, four camps with a roster and the trips they
gathered, two leads on the camp's board, club dates including a series and one with answers, two
saved map views, plus a two-shelf archive holding a survey report and a link joining that report
to the cave it describes, and one trip that was followed underground — an invented survey of the
first demo cave, a closed tracking watch on it with ten reports from two people over about three
hours, and one depth the cave declares a place for — so the replay, the log and the movie have
something to show; re-running it puts back any row that was lost and leaves the rest alone):

```bash
docker compose exec api dotnet SilexGis.Api.dll seed-demo
```

**It refuses a database that already holds real data.** It writes nothing — says how much it
found, in counts only, and exits with code 2 so a script that runs it sees the refusal — when the database holds an account other than the bootstrap administrator
and the built-in development accounts (`admin@test.local`, `editor@test.local`,
`viewer@test.local`, `member@dev.local`), or a cave, trip or document that is not one of its own
(its caves are coded `DEMO-…`, its trips are titled `Demo: …`, its documents carry "demo" in their
titles). An installation that really is meant to have the demo beside real data says so
explicitly; the demo set then still ties its trips, links and texts only to the caves, cabinets
and documents it made itself:

```bash
docker compose exec api dotnet SilexGis.Api.dll seed-demo --alongside-real-data
```

**The demo set publishes its followed trip, and the address is not a secret.** So that a fresh
demonstration installation shows what a visitor with no account is actually given, the followed
trip comes with a published link already on it, at a fixed address:

```
<SILEXGIS_PUBLIC_URL>/shared/trips/demonstration-tracked-descent-published-link
```

Two things to know about it. **It is a real publication**, readable by anyone who can reach this
installation — which is the point, and which is why the demo set must not be loaded onto an
installation holding anything real. And **the followed trip is over**, in both of the two ways a
publication ends: its watch is written closed, and the link's own fourteen days from the end of
the trip have passed. So the address above, opened in a browser, says the link opens nothing —
no setting brings that page back for this link, `SILEXGIS__TripTracking__ShareGraceAfterClose`
included, because the grace only extends a closed watch and this link has run out as well. What
does answer behind the same address is the cave's archive — the finished trip, its replay and its
log — on the link's own archive addresses, which is what a reader outside this application asks.
Those are answers rather than a page: a published page draws itself from the followed trip, so
there is no screen on this installation that shows the demonstration archive. To see a published
page in a browser, publish a link of your own on a trip whose watch you have started.

To take it down, open **Everything published** as a full administrator and withdraw it; a later
`seed-demo` leaves a withdrawn link withdrawn.

Everything the demo set creates belongs to the admin account, which is also a full
administrator — so on a stock demo installation every signed-in caller is exempt from location
protection twice over, and a protected cave shows its exact position to everyone. For
development and for anyone building a client against this server, a second command adds the
party that is not exempt: a caving group called **Demo Caving Club**, the admin in it, and a
plain account `member@dev.local` that belongs to the group and owns nothing. It also stamps the
group onto the demo cave that was created club-visible without naming a club. Safe to run more
than once:

```bash
docker compose exec api dotnet SilexGis.Api.dll seed-speleoloc-dev
```

Unlike `seed-demo`, this one creates a **login**, so it refuses to run on anything but a
development host. On a normal installation it exits with an error and writes nothing. An
installation that wants it anyway has to set `SILEXGIS__SpeleoLocDev__Allow=true`, and should
also set `SILEXGIS__SpeleoLocDev__MemberPassword` rather than take the default printed in this
guide.

The account holds the Viewer role and belongs to Demo Caving Club, so it can read everything
public, everything visible to signed-in accounts, and everything that club may see. Treat it as
what it is: a second party that exists so location protection can be watched working.

## Generating test data

A full administrator can fill an installation with invented, realistic test data from
**Administration → Test data**: caves with every register field, their entrances and the karst
areas around them, placed in real karst massifs with real village, valley and river names around
them — the caves themselves are invented. A run writes in Romanian (the default, in Romanian massifs)
or in English (British-style names and texts, in the Yorkshire Dales, Mendip, South Wales and other
British karst); the profile's `locale` chooses, and its `regions` can put either language in any
massif. Where the installation has a terrain build over a massif, the generated entrances stand on
its real ground and every passage stays under it; elsewhere, and on an installation without terrain,
the ground is an invented surface and the run's notes say so. A run is repeatable (the same profile and seed give
the same data), listed row by row, and removable from the same page; removal never touches data the
run did not create, and keeps a generated area that somebody has since put a cave of their own in.

Every generated object carries the tag `testgenerated`, and every generated description ends with a
line saying it is test data. When the database already holds content that no run
created — caves and other places, trips, camps and events, cavers and clubs, documents, maps, surveys,
links, saved views, templates — the page names how much of each and asks for a confirmation before
generating beside it. Accounts, settings and vocabularies (types, tags) are not counted.

The same is available from the command line, for the bootstrap administrator:

```bash
docker compose exec api dotnet SilexGis.Api.dll generate-test-data --profile small
docker compose exec api dotnet SilexGis.Api.dll generate-test-data --profile default --seed 7 --alongside-existing-data
docker compose exec api dotnet SilexGis.Api.dll generate-test-data --profile small --locale en
docker compose exec api dotnet SilexGis.Api.dll remove-test-data <run id>
```

`--profile` takes `small` (25 caves), `default` (500) or `large` (5,000), or the path of a profile
file (JSON, as shown on the page). The generator is on by default; `SILEXGIS__TestData__Allowed=false`
removes it from a deployment altogether.

A run also invents people: caving clubs based in real towns (with invented names), the cavers on
their rosters and accounts for some of them — one of every kind, from full administrator to an
account in no group at all, a shut one and one with a second sign-in step — and a few access rules
that let some accounts see protected caves exactly. Every generated e-mail address is under the
reserved `.invalid` domain and every telephone number in a range kept for fiction, and the accounts'
e-mail and text messages are switched off, so nothing the installation sends can reach a real person.
To sign in as generated accounts, give the run a password: on the page, or from the command line with
`--account-password-file <file>` (the file holds the password alone). It is kept only as a hash and
forgotten when the run is removed. Removal keeps a generated account that somebody has since used —
signed in to and created something with, say — together with its roster entry and clubs.

Every generated cave is also given a survey, grown from its main entrance in the shape its kind
suggests (level tubes, a descending canyon, a series of pitches, chambers, a maze, a mine) and kept
under the ground; its length, depth, extension, area and volume in the register are that survey's
own. Most caves' surveys are written as survey models — a Survex `.3d` file, or a Therion `.lox`
for every fourth — with the Survex source beside them, and are read by the background worker
exactly as an uploaded survey is, into stations, passages, walls and a centreline; the deepest
point and the largest chamber become depth places. For the default profile (325 surveys) the
reading takes a minute or two after the run. Removal takes the surveys, what the reading made of
them and their stored files back with the caves.

And it invents what those people did: trips over the years since 1995 (4,000 in the default
profile), weekends and summers more than weekdays and winters, written by the same trip writer a
person's trip goes through, with rosters, links to the caves visited, invitations and teams on the
planned ones; the trips that drew each survey, on the survey's own days and with its lengths; summer
camps with their rosters and trips; each club's weekly meetings, trainings and gear checks; a few
survey trips watched from the surface; the links, map views and filters people keep. Nothing of it
is announced — no message goes to anybody because a generated trip or camp was written.

Last, it adds documents and media, each stored through the same intake an upload goes through:
photographs of entrances, passages and the ground above — drawn shapes, never a real picture —
carrying the camera record a phone writes, so the outside ones are placed and dated by it; notes,
articles and permits as Word, PDF and text files, with comments; trip reports on some trips (a
foreign guest's in English); a sound recording in some of the largest caves; a cabinet for each
club with its equipment inventory as a spreadsheet; an album for each photographed camp; and an
upload batch. The survey notes carry a document type of the run's own, with a metadata form. The
text is extracted in the background afterwards. Removal deletes these documents and their stored
files with the rest. The amounts are set under `documents` in the profile (`photosPerCaveMax`,
`documentsPerCaveMax`, `tripReportPercent`, `photoWidth`).

Then the geodata and what the clubs' devices leave behind, again through the routes' own paths:
map files from GPS units in every format the import reads (GPX, KML, KMZ, GeoJSON, CSV with
degrees-minutes-seconds, WKT), each queued for reading, and one or two of them read and left waiting
for a reviewer, as an account whose uploads are reviewed would leave them; invented geological maps of
the massifs as GeoTIFFs, a cave's map sheet and an old scanned sheet waiting to be placed; plans of the
surveyed caves, kept on the cave as a phone keeps them; a club's trip spreadsheet, a prospecting day's
photographs and a phone's archive opened for import and not finished; surveys uploaded from TopoDroid
with their Therion source and point clouds scanned in the larger caves, each queued for processing and
given its public link; trips recorded on a phone, the phones' people and the sets of caves the clubs keep
on their phones; a processing profile and a rule set people made for themselves; and an account's copy
of its own data. The surveys are compiled only where Therion is installed and the clouds processed only
where the scans worker is; elsewhere their uploads report that they cannot be, as any upload would. A
terrain build over the first massif is asked for only where the installation can make terrain and has
none yet, and terrain layers only over a finished build — the run says so in its notes when it did
neither. The amounts are set under `geodata` in the profile.

Then a few deliberately overloaded spots, set under `hotspots` in the profile, so that long lists,
paging and the relations graph meet more than the ordinary spread gives them: one caver, a club member
with an account, put on `busyCaverTrips` trips (400 by default; the busiest caver of the spread has about
260); one tag on `busyTagItems` caves, trips and documents (100); the cave most trips went to, linked to
`busyCaveLinks` trips, documents, cavers and nearby caves (150), across several links because one link
holds at most a hundred ends; and `resourceLinks` ordinary relations between every kind of thing the run
made (1,200). Zero leaves one out.

Finally, unless `realism.backdateTimestamps` is turned off, every row's "entered" and "changed" times
and its history are moved to the story's dates — a trip report a few days after its trip, a camp planned
two months before it — and, unless `realism.edgeCases` is, a few rows are the awkward ones real registers
hold: a very long cave name, a description of thirty thousand characters, emoji in a trip's title, a
caver's name with an apostrophe and a hyphen, a cave with nothing optional filled in. The default profile
takes about twelve and a half minutes in all — about two thousand files — and removal one to two minutes, depending on how much of the queued work has run by then. The large profile takes nearly two hours — about nineteen
thousand files, 250 MB stored — and removal about five minutes.

## Running a test installation (public demo logins)

An installation meant for strangers to try — a public demo, a place to show the application
without handing out accounts — can announce working demo credentials on its own sign-in page:

```bash
SILEXGIS__TestLogins__Enabled=true
# SILEXGIS__TestLogins__Password=test-login-pass-1   # the default; all three accounts share it
# SILEXGIS__TestLogins__AllowOnRealData=true        # only if the database holds other accounts — see below
```

The switch refuses a database that holds real data: with it on, the installation does not start
when its database holds an account other than the bootstrap administrator and the built-in
development accounts, or a cave, trip or document owned by such an account, and the log says how
many of each it found. A test installation whose visitors may register accounts of their own
needs `SILEXGIS__TestLogins__AllowOnRealData=true` to keep starting once one does.

At the next start this seeds three accounts and the sign-in page lists them, each with a
fill-in button and a note on what it may do:

| Account | Holds |
|---|---|
| `admin@test.local` | **Full Administrators** — sees and edits everything, settings and accounts included |
| `editor@test.local` | **Editors** — creates and edits content, no user/permission administration, no exact protected locations |
| `viewer@test.local` | the signed-in baseline only — browses what is visible to all accounts |

Be clear about what the switch does: **it prints an administrator login on a public page.**
Never set it on an installation holding data anybody cares about. The password is one shared,
configurable value; changing it in configuration is applied to the existing accounts at the
next start, so the page never advertises a credential that does not work. Lockout is disabled
on these three accounts — with a public password it would only be a way for one visitor to
lock the demo for everyone else.

Because visitors can (and will) change or delete data, pair the switch with a scheduled reset
to a captured baseline — the `silexgis-baseline` / `silexgis-reset` commands and the
`silexgis-reset.timer` unit, described in
[docs/DEPLOY-SERVER.md](DEPLOY-SERVER.md#test-installations-a-data-baseline-and-a-scheduled-reset).

## Enabling HTTPS

**Anything other than `localhost` needs it, or nobody can sign in.** This is worth reading
before you expose an installation on an address, because the way it fails points away from the
cause.

Signing in uses OpenID Connect authorization-code with PKCE, and the PKCE challenge is a SHA-256
computed by the browser's Web Crypto API. Browsers publish that API only in a **secure
context**: an `https://` origin, or `localhost`. Reached at `http://192.168.1.20` or
`http://203.0.113.10`, the page has no `crypto.subtle` at all, and sign-in fails in the browser
before any request is sent.

What you see is a site that loads, an API answering `/health/ready`, a valid discovery document
— and "Cannot reach the server / Sign-in could not be started", with an empty browser console.
Nothing is wrong with the server. This is also why the quick start above works: `http://localhost:8080`
is a secure context by definition, and an IP address is not.

If you have no domain yet, you do not have to wait for one. A wildcard DNS service resolves an
IP-derived name with nothing to set up, and Let's Encrypt issues for it normally — for a host at
`203.0.113.10`:

```
SILEXGIS_DOMAIN=203-0-113-10.sslip.io
SILEXGIS_PUBLIC_URL=https://203-0-113-10.sslip.io
SILEXGIS_TLS_EMAIL=admin@203-0-113-10.sslip.io
```

Moving to your own domain later is the same three lines: the OIDC client registration is
re-seeded from `SILEXGIS_PUBLIC_URL` each time the API starts, so its redirect URI follows.

Two easy options:

**Bundled Caddy (automatic Let's Encrypt).** Point a domain's DNS at the host, open ports 80
and 443, then set all three in `.env` (each is required by this overlay):

```
SILEXGIS_DOMAIN=caves.example.org
SILEXGIS_PUBLIC_URL=https://caves.example.org
SILEXGIS_TLS_EMAIL=admin@example.org
```

and bring the stack up with the TLS overlay:

```bash
docker compose -f docker-compose.yml -f docker-compose.tls.yml up -d
```

Caddy obtains and renews the certificate automatically.

**Your own proxy.** Run any reverse proxy (Caddy, nginx, Traefik) in front of the `web`
service, terminating TLS and forwarding `X-Forwarded-Proto: https`. Set `SILEXGIS_PUBLIC_URL`
to the `https://` address, and set `SILEXGIS__Proxy__Hops=2` in `.env` — your proxy and the
bundled nginx are two hops, and the API walks `X-Forwarded-For` back exactly that many to find
the caller's address, which its per-address rate limits key on. Left at the default of one,
every caller would count as your proxy and share one budget. A proxy that speaks from a public
address (a CDN, a proxy on another machine) must also be named under
`SILEXGIS__Proxy__TrustedNetworks__0=<cidr>` (an entry that is not a CIDR block, such as a bare
address or a typo, **stops the start** with a line beginning `proxy.trusted_network_malformed` that
names the entry; a blank entry is ignored) — and naming any network replaces the built-in list of
private ranges rather than adding to it, so name the range your Docker network speaks from as well
(usually inside `172.16.0.0/12` — `docker network inspect` says which — for example
`SILEXGIS__Proxy__TrustedNetworks__1=172.16.0.0/12`). The bundled Caddy
overlay needs none of this, because it sets the hop count itself. Survey files arrive at your
proxy already compressed by the bundled nginx; a proxy that compresses leaves an answer that is
already compressed alone, so there is nothing to set for them.

**To see whether the count is right**, sign in as a full administrator from outside and open
**Administration → Published trips**: under the counts the page prints the address the server
counted that very request under. It should be the address you are browsing from. If it is the
address of a reverse proxy of yours — one that adds the caller's address to `X-Forwarded-For`
itself — the count is one too low (or the proxy's network is not named), and the application
also says so in its log, at most once an hour. The line reports and changes nothing.

**Raise the count only for a proxy that writes that header.** A private address there is not
always a proxy. A gateway that passes connections on under its own address and adds nothing to
`X-Forwarded-For` — the gateway address of a Docker network (`172.18.0.1` and its like), which
is what some Docker setups show for every outside caller — is not a hop, and no count fixes it:
that is a matter of how Docker publishes the port. Counting it anyway makes the application read
one entry further back in the header, and that entry is whatever the caller chose to send — every
caller could then pick the address the sign-in and published-page limits count them under.

**A website that fetches published pages for its readers** — a relay on the club's own site, so
that its article can show a trip from the article's own address — is, to this server, one caller:
every reader of that site shares one request budget, and a busy evening spends it for all of
them. That stays so unless three things are all true. The relay sends each reader's address on in
`X-Forwarded-For`. The relay's network is named under `SILEXGIS__Proxy__TrustedNetworks__…`,
together with the private range, as above. And the relay is counted: in front of the HTTPS overlay
that makes three — the relay, Caddy, the bundled nginx. The overlay sets the count itself, to two,
and what it sets wins over a line in `.env`, so the three is written where the two is: the
`SILEXGIS__Proxy__Hops` line of `deploy/docker-compose.tls.yml`, or a Compose override file of
your own. Caddy has to be told to trust the relay as well (`trusted_proxies` in the global options
of `deploy/Caddyfile`), because it otherwise discards a forwarded address it is handed.

**When the count looks wrong, the application says so.** If the address a request ends up counted
under is itself one of your proxies, or a private address, while forwarded addresses were left
unread behind it, a warning is written to the API log — at most once an hour — naming that address
and the setting to look at. It is worded as a possibility, because somebody on your own network
whose software writes the header produces the same picture, and so does a gateway that forwards
connections without writing the header — for which the count must **not** be raised, as said
above. It changes nothing about how requests are counted.

Allow request bodies at least as large as
`SILEXGIS__Files__MaxUploadBytes` (512 MB by default) and
`SILEXGIS__SurveyUploads__MaxFileBytes` (250 MB by default — one file of a survey sent from a
field device, sent as the raw body of one request) — nginx's `client_max_body_size` and
IIS's `maxAllowedContentLength` both default well below that, and an upload refused at the
proxy fails with an error the application never sees and cannot explain.

**And turn off — or scrub — its access log.** Some of this application's addresses *are* the
password. A published trip is followed at `/shared/trips/<token>`, and the survey drawing and the
photographs on that page are fetched with a signed `token=` in the query. Whoever holds the link
holds the page; there is nothing else to prove. Every common proxy logs the full request URI and
the `Referer` by default, so a proxy in front of SilexGIS writes one live credential per line, once
a minute per follower, into the file you tail and the one that ends up attached to a support
request.

The `web` service does not: both shipped nginx configurations define their own log format that
replaces the credential with `[redacted]` in the request and in the referer, keeping the method,
the route, the status, the size and the timing. A proxy you run in front of it is outside that and
has to be configured yourself.

**Two credentials have to come out, and the filter everybody reaches for takes out only one of
them.** Every proxy offers something that rewrites named query parameters, so the signed `token=`
is the easy half — and the address this section opens with, `/shared/trips/<token>`, carries its
credential in the *path*, where a query filter never looks. That failure is silent in the worst
way: `[redacted]` starts appearing in your log and reads like success, while the follow link goes
on being written out in full beside it, once a minute per follower. Both halves have to go, in the
request line and in the `Referer` header:

- **the one path segment after** `/shared/trips/`, `/api/v1/public/trips/`,
  `/api/v1/shared/features/`, `/api/v1/shared/views/`, `/api/v1/public/albums/`, `/p/survey/`,
  `/api/v1/public/survey-uploads/`, `/api/v1/survey-uploads/by-public-link/`, `/p/builds/`,
  `/api/v1/public/builds/`, and the visitor's
  own addresses of the three shares,
  `/shared/view/`, `/shared/features/` and `/shared/albums/` — up to the next
  `/`, `?` or `#` and no further, so that a trailing slash and a sub-path such as
  `…/<token>/cover` are covered too; keeping what follows is what leaves the line useful.
- **the value of every `token=` parameter** in the query — every one, not the first.
- **the value of `confirm=` on the `/settings/emails` page** — the link that confirms a changed
  e-mail address. It is a page of the web application, so only the web server's own log sees it, and
  it comes back again as the `Referer` of every call that page makes. `confirm` on other pages is
  an ordinary parameter and stays.

In nginx that is a `log_format` of your own: copy the `map` blocks out of
`deploy/nginx/silexgis.conf`, which are written to be lifted. In Caddy one filter does both halves,
because its `regexp` filter replaces every match:

```
log {
    format filter {
        wrap console
        fields {
            request>uri regexp "(/(?:shared/trips|api/v1/public/trips|api/v1/shared/features|api/v1/shared/views|api/v1/public/albums|shared/view|shared/features|shared/albums|p/survey|api/v1/public/survey-uploads|api/v1/survey-uploads/by-public-link|p/builds|api/v1/public/builds)/)[^/?#]+|([?&]token=)[^&]*|(/settings/emails\?(?:[^#&]*&)*confirm=)[^&]*" "$1$2$3[redacted]"
            request>headers>Referer regexp "(/(?:shared/trips|api/v1/public/trips|api/v1/shared/features|api/v1/shared/views|api/v1/public/albums|shared/view|shared/features|shared/albums|p/survey|api/v1/public/survey-uploads|p/builds|api/v1/public/builds)/)[^/?#]+|([?&]token=)[^&]*|(/settings/emails\?(?:[^#&]*&)*confirm=)[^&]*" "$1$2$3[redacted]"
        }
    }
}
```

The pattern has two alternatives — a path prefix and a query parameter — which is why the
replacement names both groups: whichever alternative did not match contributes nothing. Check it
with one request rather than trusting it: ask for `/shared/trips/anything/embed?token=anything` and
read the line it wrote. **If your proxy cannot rewrite the path, turn its access log off for this
site** rather than keeping one you believe is scrubbed.

Two things this does not reach, either here or in the shipped configuration. A proxy's *error* log
quotes the request line it failed on, so an upstream timeout can still write a token into it — that
is one of the reasons follow links now expire on their own. And a token pasted into your club's own
article is in that article's HTML, which is indexed and archived; `noindex` on the SilexGIS page
does not cover the page that frames it.

## Encryption at rest

**SilexGIS does not encrypt anything it stores.** Uploaded files, the thumbnails and page
pictures derived from them, the text read out of documents, and every database row are written
in the clear. Encrypting them where they sit is the operator's job, and this section says how to
do it and what it buys you.

That is a deliberate position, not an omission, and it is worth understanding before you decide
whether this installation is a suitable home for the data you are about to put in it.

### Why the application does not do it

Encrypting inside the application would have to keep its key on the same machine as the bytes it
protects — in practice in a directory beside them. Anyone able to read the files could read the
key, so it would defend against nothing that a stolen disk does not already defend against, while
adding a permanent way to lose the whole archive: lose that key and every stored file is gone,
with no recovery and no partial answer. It would also cost real things that work today — files
are handed to the imaging and mapping libraries by path, and downloads are streamed straight off
disk with resumable byte ranges — and it would still leave the database, the derived pictures and
the search text in the clear unless each of those was solved separately.

Encryption at the volume or disk layer, by contrast, covers all of it at once, is a solved and
audited problem on every operating system, and puts key custody where the person who owns the
machine can actually manage it.

### What to do instead

**1. Encrypt the storage the volumes live on.** All application state is in three Docker volumes
(`silexgis-db`, `silexgis-files`, `silexgis-keys`), which on a default Linux install live under
`/var/lib/docker/volumes`. Encrypting the filesystem or block device that holds that path covers
the database, the uploads and the keys in one step:

- **Bare metal / VPS you install yourself:** put the filesystem on a LUKS volume
  (`cryptsetup luksFormat`), or install the operating system with full-disk encryption
  selected. The passphrase or key file must be supplied at boot and must not live on the
  encrypted device.
- **Cloud provider:** select the provider's encrypted-volume option for the disk that carries
  `/var/lib/docker` (or the whole instance). This is usually a checkbox at volume-creation time
  and cannot be turned on afterwards without moving the data.
- **Storing files elsewhere:** if `SILEXGIS__Files__Root` points at a mount of your own rather
  than the bundled volume, that mount is the thing to encrypt, and the database volume still
  needs covering separately.

**2. Encrypt the backups.** `deploy/scripts/backup.sh` writes plain `db.sql.gz`, `files.tar.gz` and,
when browser-uploaded terrain rasters exist, `terrain-uploads.tar.gz`, and when any cave-potential map has been computed, `cave-potential.tar.gz`. A backup is the copy most likely to end up somewhere you do not control, so
encrypt it before it leaves the host and keep the passphrase somewhere other than the backup
medium:

```bash
cd deploy
sh scripts/backup.sh
age -r age1yourrecipientkey... -o backups/<timestamp>/db.sql.gz.age    backups/<timestamp>/db.sql.gz
age -r age1yourrecipientkey... -o backups/<timestamp>/files.tar.gz.age backups/<timestamp>/files.tar.gz
# only when the backup has them:
age -r age1yourrecipientkey... -o backups/<timestamp>/terrain-uploads.tar.gz.age backups/<timestamp>/terrain-uploads.tar.gz
age -r age1yourrecipientkey... -o backups/<timestamp>/cave-potential.tar.gz.age backups/<timestamp>/cave-potential.tar.gz
shred -u backups/<timestamp>/db.sql.gz backups/<timestamp>/files.tar.gz backups/<timestamp>/terrain-uploads.tar.gz backups/<timestamp>/cave-potential.tar.gz
```

`gpg --encrypt --recipient …` works the same way. To restore, decrypt back to the original
file names first — `scripts/restore.sh` expects them.

**3. Turn on HTTPS.** Encryption at rest does nothing for data crossing the network, and TLS is
off by default here. See [Enabling HTTPS](#enabling-https).

**4. Keep host access short.** Volume encryption protects a disk that is switched off. While the
stack is running the volumes are mounted and readable by anyone with root on the host or access
to the Docker socket, so the list of people holding either is the real access-control boundary.

### What this does and does not protect

Disk or volume encryption protects data when the machine is off or the storage has left your
hands: a stolen or seized server, a decommissioned or resold drive, a disk image copied by
someone at the hosting provider, an unencrypted backup found on a shelf.

It protects against none of the following, and nothing at the storage layer can:

- Anyone with root on a running host, or access to the Docker socket. The volumes are mounted
  and in the clear while the service is up.
- A compromise of the application itself, which by definition can read what it stores.
- A SilexGIS account holding more rights than it should. Access control inside the application
  is a separate matter, managed through permission groups and access entries.
- Anyone who is legitimately given a copy of a file.

### What the data-protection keys hold, and what a restore loses

- **The data-protection keys** in `/data/keys` are stored unencrypted, and so are the two
  certificates the sign-in tokens are signed and encrypted with (`token-signing.pfx`,
  `token-encryption.pfx`, written readable by their owner only), unless you configure your own.
  They protect sign-in cookies, tokens, file-download links and confirmation e-mails — all
  short-lived or renewable — so losing them logs everyone out and invalidates outstanding
  download links. They also hold four things an administrator has to set again by hand: the
  outgoing-mail password and the SMS gateway's credentials saved on the settings page (next point), a
  build repository's access token (its next fetch fails until the token is entered again), an
  outgoing webhook's signing secret (its deliveries stop with "The secret can no longer be read" until a new
  secret is generated and given to the receiver) and the shown address of a public share (the
  share keeps working for whoever holds its link, but it can no longer be shown again — withdraw
  it and make a new one to hand out a fresh link). Nothing else stored in the database is lost, and
  they are deliberately excluded from backups: a copy that held both the database and its keys
  would hold every one of these secrets in the open.
  Anyone who can read them can forge a download link, a session or a token, so the directory
  deserves the same care as the files themselves.
- **Secrets saved through the admin settings pages** — the outgoing-mail password, and the SMS
  gateway's authorisation header, extra headers, address and request body, any of which may carry
  its key — are encrypted in the database with those keys, so a database dump alone does not give
  them away. An installation that saved them before they were encrypted has them encrypted at its
  next start, with nothing to do; **a database dump or backup made before that still holds them in
  plain text**, so change the password if such a copy may have left your hands.

  **After a restore onto another machine, or an import of another installation's bundle, they have
  to be entered again**, because the keys that open them stayed behind. The settings page says which
  ones, nothing is sent by that channel meanwhile (messages that wait are tried again for a while,
  and the delivery page shows why), and everything else keeps working. To move an installation
  without that, copy the keys as well, over a channel you would trust with the passwords themselves:
  the `silexgis-keys` volume, or the `keys/` directory of a native installation. A restore onto the
  same machine loses nothing, as long as that volume is still there.

  The alternative is to configure them as `SILEXGIS__Mail__Password` / `SILEXGIS__Sms__AuthHeader`
  environment variables, which keeps them out of the database — but only for as long as nobody saves
  that section from the admin page, because a saved section is stored whole and from then on takes
  precedence over the environment. The page says above every section which of the two is in force.
  Pick one place for these and stay there.

## Showing Word and Excel files

Word, Excel, PowerPoint and OpenDocument files are stored, searched and downloaded like
everything else, but the browser cannot show them page by page the way it shows a PDF. That
is not a gap in the reader: those formats have no pages until something decides a paper size
and a font, which takes a whole office suite.

SilexGIS can use one if you give it one. Start the converter alongside the stack and every
such upload gets a PDF copy stored next to it — the original file is never altered — and the
document then reads page by page in the browser, with real page numbers.

```bash
cd deploy
# in .env:
#   SILEXGIS__Conversion__Enabled=true
#   SILEXGIS__Conversion__Url=http://convert:3000
docker compose -f docker-compose.yml -f docker-compose.convert.yml up -d
```

The converter is [Gotenberg](https://gotenberg.dev/) (MIT-licensed) by default; set
`SILEXGIS_CONVERT_IMAGE` to pin a different tag. It publishes no port and is reachable only
from inside the stack, which is deliberate — it is a headless office suite that opens
whatever it is handed.

**It is entirely optional.** Without it nothing breaks: those documents are still stored,
still found by content search, still downloadable, and the document page says plainly that
this installation cannot lay them out rather than showing an empty panel or claiming the file
is damaged. Whether a document can be *found* never depends on the converter — the words are
read out of the uploaded file either way, by a reader every installation has.

What the converter does change is how precisely a match can be pointed at. Where a readable
copy exists, a content hit is read off that copy, so the page a search result names is the
page the browser opens — including for Word and OpenDocument files, which otherwise have no
page numbers at all. The uploaded file is still searched as well, so nothing a copy leaves out
(a deck's speaker notes, a hidden worksheet, a cell clipped at the column boundary) becomes
unfindable the day you turn the converter on. Without a converter, a match in a spreadsheet or
a presentation still says which sheet or slide it is in, and a match in a Word file opens the
document at its beginning.

Notes worth knowing before you turn it on:

- **Conversion happens at upload time**, in the background. Files uploaded *before* you
  enabled it are not converted by that alone — start the sweep once after enabling it
  (**Run** on *Document conversion* under **Administration → Maintenance**, or
  `POST /api/v1/jobs/document-conversion-backfill`; either needs the job-execution right) and
  every document that could have a readable copy and has none gets one. The sweep is safe to
  run as often as you like, and does nothing at all while no converter is configured.
- It costs disk. A converted copy is a second file, typically of similar size to the original.
- A document the converter cannot open is recorded as a conversion failure and stays
  downloadable. The upload itself is never touched by any of this.
- If the converter is restarting or busy when a document arrives, that document is recorded as
  *not converted yet* rather than as one this installation cannot lay out — the two sentences
  are different and the page says the right one. Nothing retries on its own, deliberately, so
  that the failure is visible in the jobs list; the same sweep above picks the document up once
  the converter is answering again.
- Turning it off again: stop the `convert` service **and** remove
  `SILEXGIS__Conversion__Enabled` from `.env`, or uploads keep queuing conversions for a
  service that is no longer there.

**The same converter also gives write-ups a PDF.** A trip's or a camp's write-up is a Word
document that SilexGIS writes itself. With the converter running, the write-up page gains a
**Download PDF** button beside *Download document*: the Word document is built exactly as
before, handed to the converter inside the request, and the PDF comes back to the person who
asked. Nothing is stored — not the PDF, not a copy on the converter — and the copy *saved to*
a trip or a camp stays a Word document, which is the one a club edits afterwards. Without the
converter the button is simply not offered, and the browser's own **Print → Save as PDF** on
the write-up page remains the way to a PDF. The same goes for a converter that is configured and
down: SilexGIS asks it whether it is well (`GET /health` at the configured address, at most twice
a minute, waiting no longer than a second) and offers the button only while it answers. The
button is back within about half a minute of the converter coming back.

Somebody waiting for a download is not kept as long as a background conversion is: the wait is
`SILEXGIS__Reports__PdfTimeoutSeconds` (60 by default, separate from
`SILEXGIS__Conversion__TimeoutSeconds`). A converter that does not answer in that time is
reported to the reader as *not answering* — try again, or take the Word document — which is a
different message from an installation that has none. No fonts are added to the application
for this: the page is laid out by the converter, with the fonts in the converter's image, so a
write-up in a script that image has no font for prints with the converter's fallback.

## Map backgrounds

The maps behind your caves — OpenStreetMap, topographic maps, aerial imagery, hiking-route overlays — are
listed in one file, `map-layers.xml`, which the application reads when it starts. A stock installation
comes with about thirty of them already grouped and ready to use, so most groups never need to touch it.

**To add your own** — a national mapping agency's tile server, a regional topographic service — copy the
shipped file somewhere the container can read and point at it:

```
SILEXGIS__MapLayers__CatalogPath=/data/config/map-layers.xml
```

Do that rather than editing the file inside the image, or your addition disappears the next time you
upgrade — quietly, with the map still working and one fewer background on it than yesterday.

An entry looks like this:

```xml
<layer name="My national topo"
       group="Topographic"
       url="https://tiles.example.gov/{z}/{x}/{y}.png"
       attribution="© National Mapping Agency"
       maxZoom="18" />
```

`group` decides which foldable heading it appears under in the layer panel. `base="false"` makes it an
overlay drawn on top of whichever background is chosen, several at a time — that is how the hiking, cycling
and ski route layers work. **`maxZoom` matters more than it looks**: a tile server asked to go closer than
it can answers nothing for the whole screen at once, and a map that goes blank when you zoom in looks like
the application breaking. Every value in the shipped file was measured against the real servers rather than
copied from their documentation.

**Map services: WMS and WMTS.** A national mapping agency usually publishes its maps as a *Web Map
Service* (WMS, which draws a picture for whatever area is asked) or a *Web Map Tile Service* (WMTS,
ready-cut tiles), rather than as `{z}/{x}/{y}` tiles. Both can be listed with a `kind` attribute; the
`url` is then the service's address, and the service is described by a few more attributes:

```xml
<layer name="National topo (WMS)"
       kind="wms"
       url="https://maps.example.gov/wms"
       layers="topo"
       attribution="© National Mapping Agency" />

<layer name="National topo (WMTS)"
       kind="wmts"
       url="https://maps.example.gov/wmts"
       layer="topo"
       matrixSet="GoogleMapsCompatible"
       attribution="© National Mapping Agency"
       maxZoom="18" />
```

For `wms`: `layers` (required, comma-separated as the service's capabilities name them), `styles`
(default: each layer's own), `format` (`image/png`), `version` (`1.3.0`, or `1.1.1`), `transparent`
(`true` for an overlay, `false` for a background, unless you say otherwise) and `crs` (`EPSG:3857`, the
map's own; `EPSG:4326` for a service that offers nothing else). For `wmts`: `layer` and `matrixSet`
(both required, exactly as the service names them), `format` (`image/png`), `style` (`default`), `crs` —
`EPSG:3857` for a web-mercator matrix set, `EPSG:4326` for a two-tile longitude/latitude one; those are
the two grids the map and the 3D view can draw — and `matrixIdPrefix` when the service names its levels
`EPSG:3857:0`, `EPSG:3857:1`… rather than `0`, `1`…. A WMTS `url` may also be the service's REST
template, naming `{TileMatrix}`, `{TileRow}` and `{TileCol}`. The grid is named rather than read from the
service's capabilities document on purpose: the 3D view reads no capabilities, so a background that
depended on them would draw in one view and not the other. The shipped file ends with one switched-off
example of each.

**Vector backgrounds.** `kind="vector"` lists shapes the browser draws in a style, rather than finished
pictures: sharp at every zoom and on every screen, labels kept upright when the map turns and written in
the reader's language, and several looks over one set of tiles. Three ship switched on — OpenFreeMap
Liberty, Positron and Dark, which need no key and allow commercial use — and so does the installation's
own basemap (see *Your own basemap* below):

```xml
<layer name="OpenFreeMap Liberty"
       group="Vector"
       kind="vector"
       format="mvt"
       url="https://tiles.openfreemap.org/planet"
       style="https://tiles.openfreemap.org/styles/liberty"
       styleSource="openmaptiles"
       labelField="name:{lang}"
       scene3d="OpenStreetMap"
       attribution="OpenFreeMap © OpenMapTiles Data from OpenStreetMap"
       maxZoom="14" />
```

`format` (required) says what `url` delivers: `mvt` — a `{z}/{x}/{y}` template, or, naming none of the
three, the service's TileJSON address, for a service whose tile addresses change with each build —
`pmtiles` (one PMTiles archive, read with range requests) or `geojson` (one file, for a small overlay).
`style` is a MapLibre style document: the look only, applied to the entry's own data; `styleSource` says
which of the style's sources the data stands for (default: its first vector source). `labelField` is the
property holding a name in a given language, `{lang}` standing for the reader's — `name:{lang}` for the
OpenMapTiles and Protomaps schemas — and the style's name labels then read it, falling back to the plain
name. `scene3d` names another entry of the file — a tile or service basemap for a basemap, an overlay for
an overlay — that the 3D view drapes in this one's place, so both views list the same backgrounds.
`maxZoom` is the last level the tiles hold (default 14): past it the map enlarges the last level, which
stays sharp. Labels are drawn in fonts the application serves itself, whatever font a style names, so a
vector background never sends the browser to a font service. OSM vector tiles carry **no contours or
relief** — keep the topographic backgrounds for reading karst.

**GeoTIFF files.** `kind="cog"` lists one cloud-optimised GeoTIFF — an orthophoto, a scanned geological map,
a LiDAR hillshade — read piece by piece from any web server that answers range requests and sends CORS
headers:

```xml
<layer name="LiDAR hillshade"
       group="Relief"
       kind="cog"
       base="false"
       url="https://data.example.org/plateau-hillshade.tif"
       projection="EPSG:3844"
       bands="1"
       min="0"
       max="255"
       attribution="© Agency" />
```

`projection` (required) is the file's coordinate system, `EPSG:` and its code; both the map and the 3D
view place the file by it, whatever its own header says, and a code the installation's PROJ database
does not know is reported at startup and the entry not offered — never drawn in the wrong place.
`bands` picks one to four bands, counted from 1 (grey, grey with transparency, colour, colour with
transparency); `nodata` is a value drawn transparent; `min` and `max` are the value range the samples are
scaled across, which a 16-bit file needs. Build the file with `gdal_translate -of COG` so it has the
internal overviews that keep the browser from reading far too much. **A raster that must stay behind
sign-in does not belong in this file** — every entry is offered to every account and may reach a shared
link — upload it as a georeferenced map instead. The shipped file ends with one switched-off example, a
Sentinel-2 scene in UTM zone 34N.

Only `{z}/{x}/{y}` tiles are ever copied into a trip's write-up, whatever an entry says: a map service, a
GeoTIFF or a vector background never is. Every problem the start-up report names comes with a stable code
in brackets, such as `[map_layer.cog_projection_missing]`.

**Backgrounds that need an account.** Some services — Thunderforest, Stadia Maps, MapTiler, Mapbox — need a
key you register for. The catalogue names the key, and you supply its value:

```
SILEXGIS__MapLayers__ApiKeys__Thunderforest=your-key-here
```

That way the file itself holds no secrets and can be shared with the group next door. Until you set the
key, those entries simply do not appear.

**Backgrounds that may be copied into a document.** A trip's write-up is downloaded with a map of the trip
in it, and that map is drawn over **one** background from this file — but only over one whose entry says
`inDocuments="true"`. The mark is separate from being switched on, because it answers a different
question: showing a map tile on a screen and putting it into a file that is then mailed and printed are
different uses, and a provider's terms usually treat the second on its own. So the answer is **no unless
the entry says yes**:

```xml
<layer name="My national topo"
       group="Topographic"
       url="https://tiles.example.gov/{z}/{x}/{y}.png"
       attribution="© National Mapping Agency"
       inDocuments="true"
       maxZoom="18" />
```

Set it only where **you have read the source's terms** and they allow a copy with the credit beside it.
Two more things have to be true, or the map simply comes out with no background:

- the entry has an `attribution` — it is what gets written under the picture, and an entry marked without
  one is reported at startup and loses the mark;
- the tile server answers **every** tile with an `Access-Control-Allow-Origin` header, whether or not the
  request named an origin. The picture is read back out of the browser, which hands over nothing that was
  fetched without that header.

Five sources ship marked — the three OpenStreetMap renderings, OpenTopoMap and CyclOSM — each published
under an open licence that allows a copy with its credit, and each measured to send that header. Everything
else ships unmarked: Esri, Carto and every keyed provider because their terms are an agreement for you to
read rather than an open licence, the Sentinel-2 composite because its licence is non-commercial, Freemap
because it does not send the header to an address it does not know, and Google because it may not be
copied at all. A document takes the default background when that one is marked, otherwise the first marked
background in the file; with none, or when the tiles do not arrive, the map is drawn on a plain ground and
says so under itself.

**An administrator can decide otherwise, without editing the file.** The file's `inDocuments` is the
answer a new installation starts with. **Administration → Installation settings → Maps in documents** lists every
background this installation publishes with one switch each, and an account that may change the
installation's settings can switch any of them on or off there — a source whose terms you have since
read, or a shipped one you would rather keep out of your documents. What is decided there:

- is kept **beside** the file's answer, not over it: restarting, upgrading or editing the file never
  overwrites it, and *Use the shipped answer* takes the decision back to whatever the file says now;
- takes effect at once for every write-up downloaded from then on, with no restart;
- leaves the file's answer in force for every background nobody has decided about, so a correction to
  the shipped file still reaches those;
- is recorded in the audit trail with who made it.

The two conditions above are not waived by the switch: a source with no `attribution` cannot be switched
on, and one that does not send the cross-origin header yields a map with no background however it is
marked. Switching a background on is the installation saying that the source's terms allow its tiles
to be copied into a file — the page says so above the first switch, and shows the group each source is
filed under, including the one for sources used against their terms.

**Backgrounds you should decide about.** Google's map, satellite, hybrid and terrain tiles are in the
file, and they are currently **switched on**. They work, and you will find them in every collection of
layer definitions passed around — but using them this way is not something Google's terms permit.

This project's own position is that such a source should ship switched off, because it is a decision about
your installation's licensing rather than one anybody can make on your behalf. That position has not been
withdrawn; the four entries are enabled at the moment as a deliberate, temporary exception while the
intended long-term imagery source is settled. **If you are installing this and did not make that choice
yourself, it is the first thing to look at.**

To switch them off, set `enabled="false"` on the four `Google *` entries and restart. Do not delete them:
a source this file stops naming is left alone rather than withdrawn, so a deleted entry would stay enabled
in your database for good.

**Backgrounds on shared links.** Switched on or not, those four — and the Sentinel-2 imagery, whose licence
allows non-commercial use only — are never drawn on a shared map view's link: they carry
`sharedLinks="false"`, and an entry in the *Restricted terms of use* group defaults to it. Showing a source
to the accounts your installation created and showing it to anybody who is sent a link are different uses.
A link saved over such a background opens over your default basemap instead (or the first one a link may
draw). Mark any source of your own the same way if its terms bind only your users. A source that needs an
access key is never drawn on a link at all, whatever the mark says, because the key would travel with the
link.

**An entry the file now refuses stops drawing.** If you edit an entry into a shape this version cannot
draw — a kind it does not support, a placeholder neither map fills — the start-up report says it was
skipped, and the source it had stored on an earlier start is switched off rather than left drawing as it
was. Put the entry right and restart, and it is switched back on.

### Your own basemap

An OpenStreetMap vector basemap served from your installation alone, labelled in the reader's language,
with no account anywhere and no request to anybody else's tile server: an administrator downloads a region
on the **Own basemap** tab of **Administration → Installation settings**, and the entry *Self-hosted basemap (light)* is offered on the map from then on.
It also works offline — an expedition laptop running SilexGIS locally has a whole country's basemap.

- **What runs it.** The basemap overlay, `docker-compose.basemap.yml`, which the sample `.env` already names
  in `COMPOSE_FILE`: it runs [Martin](https://maplibre.org/martin/) (Apache-2.0), a tile server reading the
  `silexgis-basemap` volume. Martin publishes no port; the web service passes it the tile addresses of the
  current extract only. Its image is about 900 MB, which is why it is an overlay: drop it from
  `COMPOSE_FILE` to have no basemap of your own, and the application stops offering one.
- **Downloading a region.** Choose Romania, the Apuseni karst region, or a box of your own, the last zoom
  level (15 is the deepest a build holds), and a build — the latest by default — then **Estimate size**
  and **Download**. The region is cut out of a [Protomaps](https://docs.protomaps.com/basemaps/downloads)
  daily planet build with the `pmtiles` tool inside the api container, which fetches only the parts the
  region needs: Romania to zoom 15 is about **1.3 GB**, to zoom 14 about 650 MB, and the Apuseni box
  about 36 MB. One download runs at a time, in the background, with its progress on the page and a
  **Cancel** button; a download larger than `SILEXGIS__Basemap__MaxBytes`, or one the disk has no room
  for beside the current basemap, is refused before anything is fetched.
- **Replacing it.** A new download is written beside the basemap being served and takes its place only
  when it is complete; the old one is then removed. Each download is served at an address of its own,
  `/basemap/tiles/<extract>/…`, and an address is never reused, so the tiles are cached for a year by
  browsers and by anything in between — safely, because they are public OpenStreetMap data, the same for
  every caller.
- **Fonts and icons.** The style, its icons and its label fonts are part of the web image, so the
  basemap makes no request outside your installation.
- **Licences.** The data is OpenStreetMap's (ODbL), credited "© OpenStreetMap contributors"; the style is
  Protomaps' (BSD-3-Clause, design CC0), its icons derived from Mapzen's (MIT); the fonts are Noto Sans
  (OFL). The credit is shown on the map.
- **Coming up with one already.** `SILEXGIS__Basemap__InitialRegion=romania` (or `apuseni`) makes the
  first start that finds no basemap and no download ever asked for download that region by itself —
  for a test or showcase installation that should come up with a basemap without anybody pressing a
  button. Once only: from then on the page decides.
- **Without Docker.** The setting `SILEXGIS__Basemap__SelfHosted` is what offers the basemap; the packaged
  stack sets it from the overlay. A native installation that runs no Martin should set it to `false`, or
  a download will produce a basemap nothing serves.

## Survey compiler (optional)

TopoDroid can send a survey straight to SilexGIS. Without a compiler the upload is archived against
its cave and its archive read, and that is all: the run ends saying the survey was not compiled.
With one, the Therion files in the upload are compiled into a 3D model of the cave, a Survex file,
plan and extended-elevation drawings, and whichever other outputs the upload or your settings ask
for, each stored under the survey with the upload's date and time in its name.

**In Docker**, start the compiler overlay and tell the application to use it:

```bash
# in deploy/.env
SILEXGIS__SurveyCompiler__Mode=service
SILEXGIS__SurveyCompiler__ServiceSecret=...   # written by the installer; see below

docker compose -f docker-compose.yml -f docker-compose.therion.yml up -d
```

The application and the compiler share a secret, `SILEXGIS__SurveyCompiler__ServiceSecret`: the
installer writes a random one into `.env`, and the overlay gives the one value to both containers
and refuses to start without it. The application sends it with every request; the compiler refuses
every request without it, except its health check, which answers an empty `200` and nothing else.
On a kernel whose Landlock does not fence TCP (before Linux 6.7) a compile can reach the compiler's
port, and without the secret it could ask the compiler to end another project's run early; a
compile never sees the secret, because each one starts with an emptied environment and cannot read
another process's. A compiler started by hand without one still compiles a project sent as a tar,
with a warning in its log, but refuses to compile in place in the shared volume, and does not start
at all when asked for that (the image asks for it).

**Updating an installation that already runs the compiler** from a version before the secret: add
one to `deploy/.env` before the update, or the update stops at the build with the overlay's message
and puts the previous version back:

```bash
echo "SILEXGIS__SurveyCompiler__ServiceSecret=$(openssl rand -hex 32)" >> deploy/.env
```

Any value of letters and digits works; it is read by both containers from that one line.

The overlay builds an image of about 1.6 GB from the server sources (Therion 6.3.4 and the TeX
programs it draws maps with, on Ubuntu 26.04) and starts it as `therion`, with no published port, on
an internal network the application shares with it and which has no way out. It runs with a
read-only filesystem, no capabilities, a memory limit (`SILEXGIS_THERION_MEMORY`, default `8g`), a
processor limit (`SILEXGIS_THERION_CPUS`, default `2`) and a process limit, and holds nothing worth
reading — no database password, no stored files, none of the application's settings — because the
compiler runs over files somebody uploaded, and a Therion survey can name any file to read. Each
compile is further bounded by `SILEXGIS__SurveyCompiler__TimeoutSeconds`, `__MaxMemoryBytes` and
`__MaxOutputFileBytes`, runs at most two at a time (`SILEXGIS__TherionService__MaxConcurrentCompiles`,
which the overlay sets to `2`; on a kernel older than Linux 6.12 it is held to 1, with a warning in
the container's log — see below), takes a
project of at most `SILEXGIS__TherionService__MaxProjectBytes` (default 256 MB), and its directory
(on the `silexgis-compile-work` volume) is deleted when it ends. Whatever a compile left running is
ended before its directory is read and deleted: by the compile launcher, which starts every
compile in the image, and when a compile did not end cleanly under it, by the service once no other
compile is running (`SILEXGIS__TherionService__EndLeftoverProcesses`, set by the image).

Inside the container Therion is not wrapped in bubblewrap as it is in `local` mode: under Docker's
default security profile bubblewrap cannot create the namespaces its sandbox is made of, and the
profile changes that would let it weaken the container's own boundary towards the host by more
than the inner sandbox adds. Each compile is confined with **Landlock** instead, which needs no
namespace and no change to that profile: before Therion starts, the image's compile launcher
(`silexgis-compile-launch`, a small static program built with the image) limits the compile to
writing its own run's directory and reading the system's programs and settings, so it cannot read
or change another run's files. Landlock needs Linux 5.13 or later with `landlock` among the
kernel's security modules (`cat /sys/kernel/security/lsm`); where it is missing the service
compiles without it and says so in its log. On Linux 6.12 or later Landlock also keeps a compile
from signalling any process outside it and from the network; on an older kernel it does not, one
compile could signal another, and so compiles run one at a time there. `GET /version` on the service
says which confinement its compiles run under, the Landlock version, whether the launcher starts
them, and how many it runs at once; it answers only a request that carries the shared secret in
the `X-SilexGIS-Service-Secret` header. The administration's pipeline queue page shows the same.

**Natively**, install `therion`, `texlive-base`, `texlive-metapost` and `bubblewrap` from your
distribution and set `SILEXGIS__SurveyCompiler__Mode=local`: the API then starts Therion itself,
inside a bubblewrap sandbox, and refuses to compile without one unless
`SILEXGIS__SurveyCompiler__AllowUnsandboxed=true`. With that setting and no bubblewrap, compiles
are confined with Landlock through `setpriv` where the kernel offers it, as in the container — files
only: such a compile can still reach the network and signal the API's own processes, and the API
log says which of the two it uses at the first compile.

To check the compiler is there, open the device capabilities the phone reads,
`GET /api/v1/survey-uploads/capabilities` (signed in): `compiler.available` is `true` and
`compiler.version` names Therion once the service has answered. To stop compiling, stop the
service and set the mode back to `none`; runs that fail meanwhile say the compiler is not available
and can be run again with *Rerun*.

## Build workers on other machines (optional)

The compile of a linked repository's build can run on another machine: a **build worker**. That is
for a server too small for Therion, or one that holds more surveys than it can compile in good time.
The worker calls `https://<this site>/api/v1/pipeline-workers/` with a token of its own, asks for a
build, downloads the commit, compiles it on its machine and sends back what came out. **The server
never connects to a worker**, so one behind a home router needs nothing opened, and nothing on it
listens. Only the compile moves: fetching the repository, reading the results and making survey
versions of them stay on the server. Uploads from TopoDroid are compiled by the server's own
compiler as before. The user guide has a page for whoever looks after the workers from the
application, step by step and without the settings: [Build workers](user-guide/admin/build-workers.md).

It is off as installed. `SILEXGIS__Pipeline__Workers__Enabled=true` on the server switches it on;
the other settings of that group are in the [configuration reference](#configuration-reference), and
`SILEXGIS__Pipeline__Workers__Prefer` says which side compiles when both could. With `workers`, the
server's own compiler still takes a build at once when every worker has its hands full, and after
half a minute when none took it. A build that waits for a worker, or runs on one, does not occupy
any of the server's `SILEXGIS__Pipeline__StepWorkers`: the builds behind it go on. Sixteen may be
with workers at once; one more occupies a step worker until it ends.

### What a worker is sent, and what that means

A worker is sent **the whole repository at the commit it builds**: the survey, the fixed points —
the **exact position of the cave** — the drawings, the names of the surveyors, and whatever else
somebody committed. It makes the models and drawings from them, so it holds those too. It is not
sent the repository's address or its access token, any other build, anything of the cave's record,
or an account.

**A machine that was sent a file has been sent it.** Withdrawing a worker stops the next build and
takes nothing back. So give a token only to a machine whose owner may have the files, and note what
the server does and does not check:

- Each worker has a **responsible person**, an account of the installation. The worker is sent a
  build only if that person could download the commit's files themselves, asked again at every claim
  and every download. An account that is locked or gone ends it.
- A build that feeds a cave **whose location is protected** goes only to a worker for which a full
  administrator has switched on *protected caves*. As issued it is off.
- An administrator states that the machine **runs the set-up shipped with SilexGIS, unchanged**.
  Until then the worker is offered nothing. This is a statement and not a test: a worker reports how
  it confines its compiles, and the server refuses one that says it does not, but it cannot look at
  the machine. Nor can it tell whether a result is what Therion really makes of the survey.
- Every download is recorded in the audit view, under each cave it concerns. The first of each build
  and machine is also a line of the cave's own history, for whoever may change the cave and see where
  it is.

Who may do what: an administrator who may change settings can issue and manage workers that they are
responsible for themselves, without protected caves. Everything that would give a machine more than
that needs a **full administrator**: naming somebody else responsible, switching protected caves on,
and any change to a worker that somebody else is responsible for or that has protected caves on —
**a new token included**, since whoever holds the token is sent what the worker is sent. Switching a
worker off, or withdrawing it, is open to every administrator who may change settings.

### Setting one up

Issue the worker on the server, under **Administration → Build workers**. Its token starts with
`sgw_` and is shown once. The worker's machine needs Docker with the Compose plugin, a Linux with
Landlock (5.13 or later; 6.12 or later for all of it, see [Survey
compiler](#survey-compiler-optional)), about 4 GB of disk for the image and its building, and memory
for Therion, whose container may take 8 GB (`SILEXGIS_THERION_MEMORY`). There, in a checkout of
SilexGIS **at the version the server runs**:

```bash
# paste the token, press Enter, then Ctrl+D: typed this way it is in no history and no command line
sudo sh -c 'umask 077 && cat > deploy/worker-token && chown 1654:1654 deploy/worker-token'

cat > deploy/.env.worker <<END
SILEXGIS__Worker__Server=https://caves.example.org
SILEXGIS__SurveyCompiler__Mode=service
SILEXGIS__SurveyCompiler__ServiceSecret=$(openssl rand -hex 32)
END

docker compose -f deploy/docker-compose.worker.yml --env-file deploy/.env.worker up -d --build
docker compose -f deploy/docker-compose.worker.yml --env-file deploy/.env.worker exec worker silexgis-worker check
```

`1654` is the account the containers run as: the token's file must be readable by it, and is left
readable by nobody else. The secret is made here and used here, between the two containers; it is
not the server's. `check` prints the machine's limits, what it announces, and whether the server
offers it work, or why not: a new worker is "not offered" until an administrator states what the
paragraph above says.

The file starts **two containers of one image**. `worker` holds the token, talks to the server and
compiles nothing. `therion` compiles, on a network with no way out, and never sees the token: a
survey can name any file to read and makes TeX run over text derived from it, so whatever is in the
container that compiles has to be taken as readable. Neither publishes a port. `docker ps` shows
`worker` as *unhealthy* when the server has not answered it, or its compiler is away, for two
minutes; it goes on trying by itself.

**The limits are the server's own settings**, with the same names and defaults, set in
`deploy/.env.worker`. Where you raised one on the server, raise it here too, or the server stops
offering this worker the larger builds and says that its limits are too small:

| Setting | Default | |
|---|---|---|
| `SILEXGIS__SurveyCompiler__TimeoutSeconds` | 600 | the longest compile |
| `SILEXGIS__SurveyCompiler__MaxOutputBytes` | 536870912 | the most a compile may write |
| `SILEXGIS__Pipeline__MaxRepositoryBytes` | 268435456 | the largest repository; raise `SILEXGIS__TherionService__MaxProjectBytes` with it |
| `SILEXGIS__Pipeline__MaxRepositoryFiles` | 20000 | the most files in one |
| `SILEXGIS__Pipeline__CompileQueueWait` | 00:10:00 | how long a build waits for a turn at this machine's compiler |

The worker's own settings, `SILEXGIS__Worker__…`, are in the
[configuration reference](#configuration-reference); the set-up above needs none but the address.

### Starting one only when there is work

`silexgis-worker --once` takes one build, runs it and leaves; `--wait 30` waits up to that many
seconds for one (at most 60). `silexgis-worker waiting` says how much waits that this worker may
have, and ends with 0 when something does and 10 when nothing does, so whatever starts machines for
you needs one line:

```bash
silexgis-worker waiting && start-a-machine-that-runs silexgis-worker --once
```

On a machine with the set-up above that is, from a timer:

```bash
c="docker compose -f deploy/docker-compose.worker.yml --env-file deploy/.env.worker"
$c run --rm worker waiting && $c run --rm worker --once
```

The first of the two starts the compiler as well, which stays up, idle, until it is stopped.

The compiler has to be beside the worker wherever `--once` runs, and the token has to reach the job
as a secret of whatever starts it. Several may share one token: the record's *at most* bounds how
many builds they hold together. `silexgis-worker help` lists what each command ends with.

### Without Docker, or in one container

| Set-up | Offered builds |
|---|---|
| The two containers above | yes |
| One process on a machine with Therion, its TeX programs and **bubblewrap** | yes |
| One container by itself, or a machine without bubblewrap | **no**: nothing keeps a compile from the token or from the network, and `check` says so |

For the second, install what [Survey compiler](#survey-compiler-optional) lists for a native
installation and the ASP.NET Core 10 runtime, build the program with `dotnet publish
server/src/SilexGis.TherionService -c Release -o /opt/silexgis-worker`, and start it with a unit
whose `[Service]` section has these lines:

```ini
User=silexgis-worker
StateDirectory=silexgis-worker
EnvironmentFile=/etc/silexgis-worker.env
ExecStart=/usr/bin/dotnet /opt/silexgis-worker/SilexGis.TherionService.dll worker
Restart=on-failure
```

with `SILEXGIS__SurveyCompiler__Mode=local`, `SILEXGIS__Worker__WorkDir=/var/lib/silexgis-worker`,
an empty `SILEXGIS__Worker__AliveFile=`, the server's address and `SILEXGIS__Worker__TokenFile` in
the environment file. A compile then has no limit on memory or processes but the unit's own
(`MemoryMax=`, `TasksMax=`). This way is less tried than the containers. Windows is not supported by
itself; the containers under WSL 2 have not been tried.

### Keeping one up to date

**Update the server first, then its workers, to the same version**: `git pull` (or check out the
server's version), `git submodule update --init --recursive`, and the `up -d --build` line again. In
between, a worker that does not know the new version of a step is not offered it. The build is
compiled by the server; on a server without a compiler the commit is archived and not compiled, with
the warning that there is no survey compiler, and is not looked at again: start the build by hand
once the worker is updated. A worker that is only **away** is waited for: the build is tried again
for a few minutes, then fails saying that no worker is there, and can be started again. The page of
workers shows each one's version and what it is not offered, and why. A worker started only on
demand has to be rebuilt **with** the server: nothing starts it but work it can take, and it can
take none until it was updated.

**Replacing a token:** make a new one on the page (**New token…**), write it to
`deploy/worker-token` as above and restart the worker (`… restart worker`). The old one stops at
once; what the machine was building is tried again.

### What stays on the machine

Nothing of a build that ended: done, failed, stopped or taken away, its files are deleted. Three
exceptions. A compile that could not be confirmed stopped keeps its files until they are old enough
that nothing can be working on them, a few hours. After a power cut, or containers that were killed,
whatever was there stays until a worker is next started on the same volumes, and is deleted then.
And the image and the logs stay; the logs name builds by their ids and hold no survey. To retire a
machine, withdraw the worker on the server — where you can also have its results reused no more,
then or later — and remove its containers **with their volumes**, then delete the token's file:

```bash
docker compose -f deploy/docker-compose.worker.yml --env-file deploy/.env.worker down -v
```

## A git server of your own (optional, experimental)

Linked repositories can live anywhere SilexGIS can clone from. An installation can also run a git
server of its own beside the application: Forgejo, unmodified, started by the overlay
`docker-compose.git.yml` and administered by the application through one account of its own.
Switched on:

- **each person makes a git account of their own** under *Settings → Git access*, with a name they
  choose, and makes **tokens** there — a token is what a git client signs in with, shown once, with
  read or write access and a lifetime of up to `SILEXGIS__Pipeline__GitServer__TokenMaxDays`. There
  is no password, so nobody signs in to the git server's own pages, and no token exists that the
  application did not make: it removes any other it finds. Closing an account, or the person's
  account being closed or deleted, deletes its tokens; a lockout after failed sign-ins only
  suspends them until it ends;
- **a link to a repository can have it made on this server**, empty, or build one another link
  already builds; the cave's card then gives its clone address, who can clone it and who can push
  its branch;
- **who may clone and push is computed, never set by hand.** A person can clone a repository when
  they have a git account, may see every link that builds it and read their builds' files, and may
  see where every cave the repository has ever held lies; a person who may change where a link
  fetches from may push. The application brings the server in line every
  `SILEXGIS__Pipeline__GitServer__SyncInterval`, and at once after a change of rights; full
  administrators see the server's state, and what it found, on the administration's *Git server* page.

**What a clone means for a protected cave:** a clone is a copy of every file and the whole history,
coordinates included, on the computer of the person who made it. Taking their access away later
closes the repository to them but does not take that copy back — the card says so. A repository
stays closed to people who may not see a cave it once held, even after the link to that cave is
removed; only a full administrator can take a cave out of that set, on the *Git server* page,
by typing the repository's name.

**It is a server for this installation alone.** At its first start the application looks before it
touches: a server that holds any account but the application's own, or any repository, is refused —
nothing is changed on it, the *Git server* page says it is in use, and every request about it answers
the same — and `--adopt` below is the one way to tell it otherwise. A server holding nothing is taken,
once. From then on, every pass treats every account and every repository on it that the application
did not make as something to close: such an account cannot sign in (one that carries the application's
own address domain and owns nothing is removed), and such a repository — outside the application's
organisation, in it without a link, or a fork — is made private and loses its collaborators. Each is
listed on the *Git server* page, and the full administrators are told of a new one once. **No
repository is deleted** by the application; a full administrator deletes an archived one no link uses
from that page. So never point these settings at a Forgejo or Gitea that already serves anything
else.

### Switching it on

From `deploy/`, with the stack set up as usual, run the set-up script — never edit the settings by
hand:

```bash
cd deploy
sh scripts/git-server-init.sh --tls git.caves.example.org                          # a site of its own, beside the TLS overlay
sh scripts/git-server-init.sh --port --public-url https://git.caves.example.org    # a port of this machine, for your own proxy
sh scripts/git-server-init.sh --public-url https://git.caves.example.org           # reached by nothing but the application, for now
```

It adds the overlay (and `docker-compose.git-tls.yml` or `docker-compose.git-port.yml`) to
`COMPOSE_FILE` in `.env`, once; writes `SILEXGIS_GIT_PUBLIC_URL`, the address people clone from,
which must be `https` unless it is this machine itself; gives the git server a secret key of its own
before it first starts (the image's own configuration leaves it empty); makes the account the
application administers it with (`silexgis-service`, an administrator of the git server); and gives
that account a new random password, which it writes to `.env` as `SILEXGIS_GIT_SERVICE_PASSWORD` and
nowhere else. The password is set through the git server's own API, from inside its container, so it
never appears on a command line, in the script's output or in a log, and the one-off token the
script used for that is deleted with it. `.env` is kept at mode `600`. If the application is
running, the script restarts the stack so it reads the new password; otherwise it says to start it.

**Run it again** to change the password: the account and the server's key are kept, a new password
is made and written, and nothing else changes. That is also the answer to "the password may have
been seen" — and, after a backup is restored, to "the git server refused SilexGIS's own account"
(see [Backups, restoring and updating](#backups-restoring-and-updating)).

**A git server started by hand, before the script ever ran, has no key of its own**: it runs on
the image's built-in one, and nothing afterwards says so. Running the script once is what gives it
its key — the script repairs an empty one when it finds it — so run it before anything else, and
again if the overlay was ever started without it.

### How people reach it

Nothing about the git server is published by the overlay itself. It runs on a network of its own
that is marked internal — it reaches neither the internet nor the database — and the API joins that
network to administer it. People reach it one of three ways:

- **`--tls <name>`**: the TLS overlay's Caddy serves the git server on a name of its own, with its own
  certificate (`docker-compose.git-tls.yml` adds the site in `deploy/caddy/git.caddy` to the
  application's Caddyfile, which it imports unchanged). The name needs its own DNS record pointing at
  this machine, as the application's does. Needs `docker-compose.tls.yml` in `COMPOSE_FILE`.
- **`--port`**: `docker-compose.git-port.yml` publishes the git server on this machine's loopback,
  port `3080` (`SILEXGIS_GIT_BIND`, `SILEXGIS_GIT_PORT`), for a web server of your own in front of it.
  Publishing a port takes a network that is not internal, so with this file the git server can also
  reach the internet, held back only by its own settings. Prefer `--tls` when this installation's
  own proxy serves the site.
- **Neither**: only the application reaches it. Useful to set the server up before deciding.

Either way, **the git server's administration is refused from outside**: the TLS site answers `404`
to every path starting `/api/v1/admin`, `/admin`, `/-/admin` or `/api/internal` (repeated slashes
and other letter cases included), and a proxy of your own must do the same. Nobody needs them — the
application administers the server over the internal network, and `/api/internal` is the server's
own, guarded only by a token every copy of its volume holds. Neither proxy may limit the size of a request
below the largest push you accept: a push is one request, and the git server's quota is what bounds
it.

### What it does not do

The overlay configures Forgejo entirely from the environment, and closes everything a git server for
SilexGIS has no use for: nobody can sign up, there is no SSH, every page and every repository needs a
signed-in account, every repository is private, an ordinary account can create neither a repository
nor an organisation nor a fork, and cannot change its own password or keys or delete itself. There
are no mirrors, migrations, Actions, packages, federation, mail, OpenID or OAuth2 sign-in, and no
sign-in by a proxy's header; webhooks may reach nothing; avatars are not fetched from anywhere; the
server does not look for updates. Its quota (`SILEXGIS_GIT_MAX_BYTES`, 20 GB by default) bounds what
the server as a whole holds — Forgejo counts it against the organisation that owns the repositories,
not against the person who pushes — and a push that would go past it is refused. A test suite starts
the same image with the same settings, read from the overlay, and checks each of these closures.

The image is about 262 MB. The server takes about 140 MB of memory at rest and about 650 MB at the
peak of a 250 MB push and clone; its limit is `SILEXGIS_GIT_MEMORY`, `1g` by default.

### `--adopt`: a server that already holds things

A git server whose volume already holds accounts or repositories the application has no record of
— one restored from somewhere else, or one used before the application was switched on — is refused
at the application's first start, and the administration's git server page says so. If it really is
this installation's own and used for nothing else, record that:

```bash
sh scripts/git-server-init.sh --adopt
```

It asks twice — `yes`, then `adopt` — before it does anything, and then records the adoption in the
application's database. From its next start the application closes, as above, everything on the
server it does not know; no repository is deleted.

### Backups, restoring and updating

`backup.sh` archives the git server's whole volume as `git.tar.gz` whenever the overlay is in
`COMPOSE_FILE`: the repositories, the server's own database, its configuration and the secret key it
keeps there. The server is stopped while its volume is copied — a few seconds for a small one,
during which a push or a clone fails and the application tries its own work again later — and
started again whatever happens. The volume is copied **before** the database is dumped, so the
database in a backup is never the older of the two. `restore.sh` puts the volume back while the
server is stopped; `docker compose up -d` starts it with the rest. **Then open the administration's
git server page and press *Check now***: the application closes on the server what the restored
database does not know of — repositories, accounts and tokens made after the copy — makes access
what the database says, and that page says what it found.

**How the application notices two different moments.** Every change of what a hosted repository
covers — a link attached or removed, a target bound to a cave, a cave taken out of its set — raises
a number kept twice: in the repository's row in the database and in the repository's description on
the git server, which only SilexGIS's own service account can change. Each check compares the two.
When the git server's number is **ahead** — the database is older than the git server's data for
that repository — the repository is **held**: the check still takes access away on it as the
database says, but gives none, raises nobody's level, puts nobody on a push list and does not
reopen it if it is archived; the git server page marks it *Held*, and the full administrators are
told once by e-mail. Look at its links and at the caves it is held to, put back by hand what the
restore lost (link the missing caves again, or bind the targets again), then press *Release…* and
type the repository's name; from then on access follows the database again, and the release is in
the audit log. When the database's number is ahead — the git server's data is the older one —
nothing is held: the database then knows at least everything the repository holds, the check writes
its number to the server and goes on as always. The numbers begin with the first check after the
update that brought them: that check numbers every repository, so a database backup taken
**before** the update holds none, and restoring it over a newer git server's volume holds every
repository that already had a number, whether or not its caves changed — look at each and release
it. Until that first check has reached the git server, nothing tells such a backup apart. What the
number cannot see: a change whose number never reached the git server (it was unreachable at that
moment, and no check ran before the backup), and anything that is not a change of what a repository
covers — a link's rights changed on the permission page, for example, come back as the restored
database has them.

**The other way round is not safe, and is refused.** Which caves each hosted repository is held to
is recorded only in the application's database. A database restored from an earlier moment than the
git server's volume has lost every cave a repository gained in between, while the repository still
holds those caves' surveys. The number above makes the application hold such a repository rather
than open it, but rights narrowed in between on the permission pages come back wider, and that the
number does not see. So `restore.sh` stops, before it changes anything, when the git server is in
`COMPOSE_FILE` and the backup holds no `git.tar.gz`. Restore a backup that holds it; or, having
checked that no hosted repository was linked to another cave, no target of a hosted link bound to
another cave and nobody's rights on a hosted link narrowed since the backup was taken, run it again
with `SILEXGIS_RESTORE_KEEP_GIT=1` to leave the volume as it is — and afterwards release, on the git
server page, any repository it shows as held, once you have looked at it.

If the administration's page says, after a restore, that **the git server refused SilexGIS's own
account**, the service password in `.env` was changed after the backup was taken (`.env` is not part
of a backup, and the restored volume holds the older password): run `sh scripts/git-server-init.sh` again
to set the server's password to the one in `.env`. Until then nothing on the server is checked or
changed, every request about it answers that it refused SilexGIS's account, and the reconciliation
is tried again on its own. `restore-drill.sh` also rehearses the archive:
it starts a throwaway git server of the same image on a copy of it, with no network, and compares how
many accounts it holds and what every branch of every repository points at with the running one,
printing counts only.

The overlay pins the version tested with the release (`SILEXGIS_GIT_IMAGE_TAG`, `15.0.14-rootless`).
Forgejo migrates its own database when it starts and will not start on a database a newer version
has migrated, so **going back is restoring the backup**. `silexgis-update` says before it does
anything when an update moves the pinned version, takes its backup first as always, and across a
major version empties the server's queues (`forgejo manager flush-queues`) before the new version
starts. Setting `SILEXGIS_GIT_IMAGE_TAG` in `.env` holds a version through updates; raising it across
a major version yourself is the same steps by hand: back up, `docker compose exec git forgejo manager
flush-queues`, raise the tag, `docker compose up -d`, and read the administration page.

### Without Docker

An installation without Docker can point the same settings — `SILEXGIS__Pipeline__GitServer__Enabled`,
`__InternalUrl`, `__PublicUrl` and `__ServicePassword` — at **a Forgejo installed for SilexGIS
alone**, configured like the overlay. This is not tested. The closures as an `app.ini`, for Forgejo
15:

```ini
[server]
ROOT_URL = https://git.caves.example.org/
DISABLE_SSH = true
START_SSH_SERVER = false
OFFLINE_MODE = true
[security]
INSTALL_LOCK = true
DISABLE_GIT_HOOKS = true
[service]
REQUIRE_SIGNIN_VIEW = true
DISABLE_REGISTRATION = true
DEFAULT_ALLOW_CREATE_ORGANIZATION = false
ENABLE_BASIC_AUTHENTICATION = true
ENABLE_REVERSE_PROXY_AUTHENTICATION = false
DEFAULT_USER_VISIBILITY = private
ALLOWED_USER_VISIBILITY_MODES = private
USERNAME_COOLDOWN_PERIOD = 3650
[service.explore]
DISABLE_USERS_PAGE = true
[admin]
DISABLE_REGULAR_ORG_CREATION = true
USER_DISABLED_FEATURES = deletion,manage_ssh_keys,manage_gpg_keys,manage_password
[repository]
MAX_CREATION_LIMIT = 0
FORCE_PRIVATE = true
DEFAULT_PRIVATE = private
DISABLE_MIGRATIONS = true
DISABLE_FORKS = true
DEFAULT_REPO_UNITS = repo.code
DISABLED_REPO_UNITS = repo.issues,repo.ext_issues,repo.pulls,repo.wiki,repo.ext_wiki,repo.projects,repo.packages,repo.actions,repo.releases
[quota]
ENABLED = true
[quota.default]
TOTAL = 21474836480
[mirror]
ENABLED = false
[actions]
ENABLED = false
[packages]
ENABLED = false
[federation]
ENABLED = false
[mailer]
ENABLED = false
[openid]
ENABLE_OPENID_SIGNIN = false
ENABLE_OPENID_SIGNUP = false
[oauth2]
ENABLED = false
[api]
ENABLE_SWAGGER = false
[webhook]
ALLOWED_HOST_LIST = 192.0.2.0/32
[migrations]
ALLOW_LOCALNETWORKS = false
[cron.update_checker]
ENABLED = false
[picture]
DISABLE_GRAVATAR = true
ENABLE_FEDERATED_AVATAR = false
```

Make the administrator account with `forgejo admin user create --admin --random-password` and set its
password through the API rather than on a command line, as the set-up script does; keep the web
server in front refusing `/api/v1/admin`, `/admin`, `/-/admin` and `/api/internal`; and bind Forgejo to an address
only the API and that web server reach. **A Forgejo that already serves something else is refused**,
and should be: SilexGIS closes what it does not know, so on a shared server it would lock out every
account and repository that is not its own.

## Terrain analysis with WhiteboxTools (optional)

Some terrain analyses — geomorphons, the landform class (peak, ridge, valley, pit and six more) of
every cell of the elevation model, first, and the water-flow runs behind
[surface catchments](user-guide/features/water-flow.md) — are not something the application's own
raster library can compute. They are run by [WhiteboxTools](https://www.whiteboxgeo.com/), a separate program
(the MIT-licensed open core, version 2.4.0), when the installation chooses to run it. Without it
those analyses are listed as not available, saying why; everything else works as before. The search for sinkholes and
possible entrances needs it too. What the
program is given is an elevation raster and nothing else — never a cave's position.

**In Docker**, start the analysis overlay and tell the application to use it:

```bash
# in deploy/.env
SILEXGIS__Analysis__Whitebox__Mode=service

docker compose -f docker-compose.yml -f docker-compose.whitebox.yml up -d
```

The overlay builds an image from the server sources with WhiteboxTools compiled from the source of
its tagged release, checked against a pinned checksum (the build stops if the download ever
differs), and starts it as `whitebox`, with no published port, on an internal network the application shares
with it and which has no way out. It runs with a read-only filesystem, no capabilities, a memory
limit (`SILEXGIS_WHITEBOX_MEMORY`, default `6g`), a processor limit (`SILEXGIS_WHITEBOX_CPUS`,
default `2`) and a process limit, and holds nothing worth reading — no database password, no stored
files, none of the application's settings. It runs only the tools the application has an analysis
for. Each run is further bounded by `SILEXGIS__Analysis__Whitebox__TimeoutSeconds`,
`__MaxMemoryBytes` and `__MaxOutputFileBytes`, runs one at a time
(`SILEXGIS__WhiteboxService__MaxConcurrentRuns`, default `1`), takes inputs of at most
`SILEXGIS__WhiteboxService__MaxInputBytes` (default 2 GB), and its directory (on the
`silexgis-whitebox-work` volume) is deleted when it ends. Compiling the program makes the first
build of this image slower — a couple of minutes on a large machine, longer on a small server, and
about two gigabytes more of build cache — and later builds reuse it. It is compiled for the server's own processor, ARM included.

As with the survey compiler, the program is not wrapped in bubblewrap inside the container: under
Docker's default security profile bubblewrap cannot create its namespaces, and the container is the
sandbox there.

**Natively on Linux** (the scripted [Non-Docker install](#non-docker-install) does not do this for
you), download the Linux archive, check it, and put the program somewhere of its own that the
account the API runs as can read but not write:

```bash
curl -fsSLO https://www.whiteboxgeo.com/WBT_Linux/WhiteboxTools_linux_amd64.zip
echo "370493b569aaf84977fde95921f96d4a39c1820a2d36d907da9d53772295f440  WhiteboxTools_linux_amd64.zip" | sha256sum -c -
unzip -q WhiteboxTools_linux_amd64.zip
sudo install -d /opt/whitebox
sudo install -m 0755 WhiteboxTools_linux_amd64/WBT/whitebox_tools /opt/whitebox/
echo "96bb47a9d1f0fe8a3cb46df524242c990eab9bc2ae1930e540e09328331172e4  /opt/whitebox/whitebox_tools" | sha256sum -c -
printf '{\n  "verbose_mode": false,\n  "working_directory": "",\n  "compress_rasters": true,\n  "max_procs": -1\n}\n' \
  | sudo tee /opt/whitebox/settings.json > /dev/null
/opt/whitebox/whitebox_tools --version    # WhiteboxTools v2.4.0 …
sudo apt-get install bubblewrap
```

These are the checksums of the vendor's archive and program of version 2.4.0. The vendor publishes
each release at the same address, so a mismatch means it has published a newer one, not
necessarily that the download is damaged — move to the newer one deliberately, or build 2.4.0 from
its tagged source as the analysis image does (`deploy/whitebox/Dockerfile` names the source
archive, its checksum and the compiler version). Only the program is needed, with a `settings.json` of your own beside it (the one
above is the one the analysis image writes): not the `plugins` folder beside it in the archive, two
of whose programs download and install software, and not the vendor's `settings.json`, which names
a working directory on its author's machine. Then, in the API's configuration
(`/etc/silexgis/silexgis.env` on a scripted install), and restart:

```bash
SILEXGIS__Analysis__Whitebox__Mode=local
SILEXGIS__Analysis__Whitebox__WhiteboxPath=/opt/whitebox/whitebox_tools
```

The API then starts the program itself, inside a bubblewrap sandbox (no network, its own folder
read-only, the run's directory as the only place it reads and writes, limits on time, memory and
file size, none of the API's environment), and refuses to run it without one unless
`SILEXGIS__Analysis__Whitebox__AllowUnsandboxed=true`. Each run is made in a directory of its own
beside the picture it computes, under `SILEXGIS__Terrain__BuildRoot`, and deleted when it ends; that
path must not contain `=` or a quote, which the program cannot be handed (a run refuses, saying so).

**Natively on Windows**, the same, by hand. Download
`https://www.whiteboxgeo.com/WBT_Windows/WhiteboxTools_win_amd64.zip` and check it in PowerShell:

```powershell
(Get-FileHash .\WhiteboxTools_win_amd64.zip -Algorithm SHA256).Hash
# 2B39F0FC90F73B295467850BD470BFACD3DAB34E84B8550C049D30B4F7600D6B for version 2.4.0
```

Unpack it and copy `WBT\whitebox_tools.exe` (SHA-256 `1212C668F89048E3189B9AD73F2670E60F8CD4B7A976272FC27F502C5157C925`)
and `WBT\LICENSE.txt` into a folder of their own, for example `C:\Program Files\WhiteboxTools`,
with a `settings.json` beside them holding the same contents as on Linux above. Leave the
`plugins` folder out here above all, because nothing on Windows stops a program it starts from
reaching the network. Then add to `C:\ProgramData\SilexGIS\config\silexgis.env`:

```
SILEXGIS__Analysis__Whitebox__Mode=local
SILEXGIS__Analysis__Whitebox__WhiteboxPath=C:\Program Files\WhiteboxTools\whitebox_tools.exe
SILEXGIS__Analysis__Whitebox__AllowUnsandboxed=true
```

and run the installer again, which copies the settings into the Windows service (see
[Windows](#windows) under the non-Docker install). Windows has no bubblewrap, so the third line is
required, and what the program gets is less than on Linux: it runs as the API's own account, with
the application's settings removed from its environment, its temporary files in the run's
directory, and stopped at the time limit; its outputs are measured against
`__MaxOutputFileBytes` and `__MaxOutputBytes` after it ends. There is no memory limit and no
filesystem of its own — it could read whatever the API's account can. What it is handed is an
elevation raster and nothing else, so this is a choice about trusting the program you downloaded,
not about cave data; an installation that wants the boundary runs the analysis service in Docker
instead.

**Checking it works.** On the *Terrain* page, the *Derived pictures* form lists **Landform
classes** among the kinds; where the installation cannot compute it, the entry reads *(not
available here)* and the line under the field says why — not configured, the program not found, or
(on Linux) the sandbox not found. The same answer is `GET /api/v1/terrain/derivatives/kinds`, for
an account that may read terrain. In `service` mode the kind is always offered; a service that does
not answer fails that picture, after the job queue's own retries, with a message saying so.

A mode other than `none`, `local` or `service`, or `service` without a usable `http(s)` address,
stops the application at start with a message naming the setting. In `local` mode a missing
program or a missing sandbox is not fatal: the API log says which at start, and the analyses are
listed as not available with that reason.

**Switching it off** (`SILEXGIS__Analysis__Whitebox__Mode=none`, or stopping the overlay) keeps
every landform picture already computed: it is elevation already turned into classes, so it still
draws on the map and the area statistics still count against it. Only new ones cannot be asked for.

**When the image build stops at the checksum**, the source archive it downloaded is not the one
the release was pinned to. A tagged release's archive does not change, so treat it as a damaged or
tampered download, not as a newer release: the build refuses it rather than compile code nobody
checked. The pin in `deploy/whitebox/Dockerfile` moves only with a SilexGIS update.

## Terrain (optional)

By default the 3D view draws the globe as a smooth mathematical sphere. That needs nothing
installed, nothing downloaded and no elevation server — it is what `docker compose up` gives you,
and if real relief is not wanted, **nothing in this section applies and nothing changes.**

To put the caves under real hillsides, you bake elevation data into a tile pyramid once and serve
it as static files. It is entirely local afterwards: no account, no key, and no request leaves
your installation while somebody is looking at a cave.

**There are two routes to a pyramid, and they produce the same thing.**

- **From inside the application.** Somebody signed in draws a rectangle on a map and the
  application does the whole job — obtains the elevation data, converts it, bakes the tiles,
  checks them and serves them — saying where it has got to as it goes. This is
  [Building terrain from the map](#building-terrain-from-the-map), below. It needs one extra
  service on the server, which a plain installation does not run.
- **From the command line.** You run `deploy/terrain.mjs` yourself, on any machine, and point the
  stack at what it produced. This is steps 1–3 below. It needs no extra service, and it is the
  right instrument for a first regional bake, for a machine that is not the server, and for
  anything you want to do once and never think about again.

Neither excludes the other, and an installation can end up running both: an environment variable
naming a directory of hand-baked tiles keeps working exactly as it always has, and **wins** over
anything built inside the application, deliberately, so switching the feature on changes nothing
about an installation that already had terrain.

The command-line route needs Docker (for the pre-baker, and for GDAL if you bring your own
rasters) and Node.js 24 (for the script; it uses nothing but Node's own modules, and 24 is the version this repository's tests run it on). Nothing is installed on the host itself. Budget roughly
**45 MB of download and 40 MB of tiles per 1°×1° cell**, and about **6 minutes** of one machine's
time per cell at full detail. Romania is about 30 cells.

### The command-line route

Three steps: download the data, bake it, serve it. Everything under
[Building terrain from the map](#building-terrain-from-the-map) is the alternative to these, and
the sections after them — the serving rule, re-baking, height datums, attribution — apply to both.

### 1. Download the elevation data

```bash
node deploy/terrain.mjs fetch --bbox 22,46,23,47 --out ./dem
```

The box is `west,south,east,north` in degrees. This pulls Copernicus DEM GLO-30 from the AWS
open-data bucket — free for any use including commercial, attribution required, no account and no
key. Cells that are entirely sea are simply not published, and are reported and skipped.

Each cell is written under a temporary name and moved into place only once all of it has arrived
and its length has been checked, so re-running skips the cells that are finished and re-fetches
only the one an interruption caught in the middle. Nothing that stops a run part way — a closed
terminal, a dropped link, a disk that filled — can leave behind a fragment that a later run
mistakes for a finished cell.

### 1b. Or prepare elevation data you already have

`fetch` knows one source, and Copernicus GLO-30 is 30 m worldwide. If you have something better —
a national LiDAR delivery, an aerial survey, a regional model — it will not be in degrees, it will
not use the same value for "no data", and it may be far finer than is worth baking over a whole
region. `prepare` fixes all three, and needs no GDAL installed on the machine:

```bash
node deploy/terrain.mjs prepare --in ./rasters --out ./dem
```

It reprojects every raster it finds, at any depth below `--in`, to EPSG:4326, writes the voids as
the value the pre-baker recognises, and leaves the result in the same form `fetch` produces — so
the two are interchangeable, and can be pointed at one `./dem` directory to **mix a coarse
national fill with fine local data**. Each raster is converted on its own rather than merged into
one: the pre-baker mosaics the directory itself, prefers the finer raster wherever two overlap,
and only goes deep where the data actually supports it. Merging first would flatten precisely
that.

Useful options:

| Option | When you need it |
| --- | --- |
| `--pixel-size 30m` | Coarsen everything to one resolution. Half-metre LiDAR otherwise asks the pre-baker for a depth that multiplies the tile count many times over. Accepts metres or degrees. |
| `--resampling average` | Use when coarsening a long way; it keeps a summit from being sampled away. `bilinear` is the default and is right otherwise. Never `near`, which aliases ridges. |
| `--source-srs EPSG:3844` | The raster carries no projection of its own — plain ASCII grids usually do not. `EPSG:3844` is the Romanian national grid. |
| `--source-nodata -32768` | The raster uses a void value without declaring it, which would otherwise be reprojected as an ordinary height and drawn as a pit. |

**How accurate the reprojection is.** Moving a national projected grid — the Romanian one, or any
other — onto WGS 84 is done from a handful of averaged parameters, with no transformation grids
installed and none added. That places the ground to within a few metres horizontally, which is
invisible on a hillside seen from above and is entirely acceptable for terrain that exists to be
looked at. It is **not** accurate enough for survey coordinates, and it is not what this
application uses for them: cave entrances and survey stations are converted by a different part of
the application, and nothing sends them through this one. Data whose positions have to be better
than a few metres should be converted with the transformation grids for its country before it is
brought here. The same limit applies to elevation data prepared inside the application by a terrain
build, which runs the same conversion.

Re-running skips what is already prepared, and nothing half-converted is ever left under a
finished name, so an interrupted run costs only the raster it was working on. Add `--force` to
convert everything again. `--in` and `--out` must be separate directories, neither inside the
other: the input is searched at any depth, so an output directory below it would be read as its
own input on the next run and converted a second time under a new name.

**A directory holding more than one source is baked with `--attribution`.** `prepare` cannot know
where your rasters came from, so it marks the directory as holding data it cannot speak for. If
`fetch` wrote there too, no recorded credit is true of everything in it — and `bake` says so and
stops rather than crediting the whole pyramid to one of the two. Give it the credit for your own
data; the recorded one is kept beside it — see **Attribution** below.

**Reprojection here is for drawing ground, not for surveying.** It is accurate to a few metres,
which is invisible under a hillside and is not a coordinate to put a cave entrance at.

**A build started from inside the application prepares its own rasters**, and needs neither this
script nor Docker nor GDAL on the machine. It reads whatever reached the build and converts it the
same way, to the same limits, and one raster at a time — a coarse regional fill and a fine local
survey stay two files, each keeping its own pixel size, for the same reason the script keeps them
apart. Two things it does that the script does not: it leaves out any raster covering none of the
rectangle the build was drawn over, and it cuts down one that reaches well beyond it, so a
directory holding a whole country's data does not produce a whole country's output for a box drawn
over one hillside.

Those rasters are kept for as long as the build is, under the directory named by
`SILEXGIS__Terrain__BuildRoot`. They are what makes building the tiles again over ground that did
not change cost minutes instead of hours, so that directory wants room for the sources over again:
each is converted once, at its own pixel size, so what is written is comparable to what it was made
from rather than a multiple of it. A build that was interrupted reuses them only after opening each
one and reading a pixel out of its far corner, because a raster cut short by a machine that went
down describes itself perfectly well and would otherwise be meshed into smooth ground exactly where
its data ran out — and only when the whole set is there, since a run killed with three of ten
converted leaves three perfectly good files behind.

### 2. Bake the pyramid

```bash
node deploy/terrain.mjs bake --in ./dem --out /srv/silexgis/terrain
```

This runs `gaia3d/mago-3d-terrainer` (MPL-2.0; the image carries its own Java) and writes a static
tile pyramid. The pre-baker asks for a good deal of memory; give Docker 8 GB or more before baking
a large area.

**Say whose data it is.** Anything baked from rasters you brought yourself needs
`--attribution "…"` — the credit its licence requires, which is written into the pyramid and shown
on the 3D scene:

```bash
node deploy/terrain.mjs bake --in ./dem --out /srv/silexgis/terrain \
  --attribution "Elevation data © National Mapping Agency, 2024"
```

A directory holding nothing but what `fetch` downloaded needs nothing: that command records the
Copernicus credit beside the cells, and the bake picks it up from there. A directory holding data
from more than one source needs your credit for the rest, and `bake` stops and asks for it rather
than choosing. **Your `--attribution` is added to a recorded credit, never put in its place**: the
recorded data is in the pyramid too and its licence still applies, so the scene shows
`<recorded credit> · <yours>` (a recorded credit you already wrote out in full is not repeated). A bake with a credit from none of those routes says so and leaves the
pyramid with none at all — better than the pre-baker's placeholder, which is a sentence reading
`insert attribution here` displayed to everyone looking at the scene, but not a licence you can
rely on.

**How deep to go.** Every extra level roughly quadruples both the tile count and the time, so the
depth is the one number worth choosing deliberately. It is not an abstract quality setting: each
level is a ground resolution, and past the resolution of your data it buys nothing at all.

| `--max-depth` | Ground per screen pixel | What it looks like |
| --- | --- | --- |
| 9 | about 150 m | a mountain range as a broad swell; individual hillsides are flat |
| 10 | about 75 m | the shape of a valley, but not its sides |
| 11 | about 40 m | every ridge and side valley that 30 m elevation data actually holds |
| 12 | about 20 m | the same relief, smoother, at four times the tiles |
| 13 (the default) | about 10 m | finer than a 30 m source — the last level it can still fill honestly |
| 15 | about 2.5 m | worth having only with data finer than 10 m |
| 17 | about 0.6 m | half-metre airborne LiDAR, and a very large pyramid |

**Add `--max-depth 11` for a quick first run.** That is about 40 m of ground per screen pixel —
real hillsides, with the caves properly on them — for roughly a sixteenth of the tiles and the
time of the default. Depth 9 and coarser is where relief flattens into featureless swells, which
looks like the terrain failed rather than like a first look at it.

**Ask for the depth your finest raster supports, not your coarsest.** The pre-baker works out, per
input raster, the depth that raster's pixel size can honestly carry, and advertises the deeper
levels only over the ground that has the finer data. Measured on this stack: a bake asked for
`--max-depth 16` over a 30 m regional fill with a 3.86 m raster covering a small part of it
published levels 14, 15 and 16 **only over that small part** — the coarse region simply stops at
13, and nothing anywhere was interpolated up to a detail it did not have. Roughly one level per
halving of the pixel size: 30 m reaches 13, 4 m reaches 16.

So asking for more than the coarse data supports costs nothing over the coarse ground, and asking
for less than the fine data supports throws away exactly the local detail that mixing the two was
for. The depth still governs cost where the fine data actually is, which is why a first run over a
plain Copernicus directory is a different number from a bake over a national LiDAR delivery.

When it finishes it verifies what it produced and **prints the exact `.env` lines for it**. Paste
those into `deploy/.env` rather than writing them by hand — the vertical datum in particular is
not a thing to guess at (see below).

You can re-run the verification at any time, and it is worth re-running on the machine that will
actually serve the files, after they have been copied there:

```bash
node deploy/terrain.mjs check --dir /srv/silexgis/terrain
```

It reads every tile, and refuses a pyramid that is empty, cut short, or missing whole levels it
says it holds — the shapes a bake that ran out of disk or a copy that was interrupted leave
behind. None of those announces itself while somebody is looking at it: the missing tiles answer
`404` and the ground is quietly drawn from the coarser level above them, which is the wrong
heights presented as the right ones.

### 3. Serve it

```bash
docker compose -f docker-compose.yml -f docker-compose.terrain.yml up -d
```

The overlay mounts your terrain directory read-only into the web service, which serves it at
`/terrain/`. Nothing else about the stack changes: no new service, no new image, no new port.

**Not using Docker?** Uncomment the `location /terrain/` block in `deploy/nginx/silexgis.conf`,
point its `alias` at the baked directory, and set the same `SILEXGIS__Terrain__*` variables for
the API.

### The one serving rule

**Whatever your web server declares a tile's encoding to be, it must describe the bytes on disk,
exactly.**

This is worth stating on its own because getting it wrong has practically no symptom. Terrain
tiles are a binary mesh format, and a browser handed one whose declared encoding is wrong carries
on as though nothing had happened: every request answers `200 OK`, no request fails, and the only
real sign is a globe with no ground on it. Measured on this stack, serving compressed tiles
without saying so raised **no error and no warning** — two ordinary log lines, which anyone whose
console is filtered to errors, as most are, never sees — while every sampled height came back
empty.

The shipped configuration is already correct — the pre-baker writes uncompressed tiles and the
`/terrain/` block declares no encoding — so this only matters if you change something.

If you want the tiles compressed (worth roughly 60% over the wire), **gzip each tile into a
sibling `.gz` file and keep the original**:

```bash
find /srv/silexgis/terrain -name '*.terrain' -exec gzip -k {} \;
```

`gzip_static` then serves whichever of the two the browser can accept and labels it itself, which
is the only way to get the pairing right that cannot also get it wrong. **Never gzip a tile in
place**, and never add a `Content-Encoding` header by hand.

If the tiles cannot be used, the 3D view says so on screen and falls back to the smooth globe
rather than showing an empty one. `node deploy/terrain.mjs check` reports most of the same things
from the files themselves — but not all of them: the check a build runs before it publishes is the
stricter of the two, and refuses one shape the script accepts. A pyramid the script passes may
therefore still be one a build would refuse. The script is the right instrument for a pyramid you
baked yourself and are about to serve yourself; it is not a second opinion on a build.

### Re-baking later

Elevation tiles are cached hard by browsers, for a week, because they are large and they normally
never change. Re-baking is the case where they do — extending coverage, or switching the vertical
datum — and it has to be able to reach a viewer who was looking at the old ones yesterday.

**`bake` handles this for you: it stamps the pyramid with a version derived from the tiles
themselves, and that version is on the end of every tile URL a browser requests.** Change any
tile and every address changes, so nothing stale can be reused; re-bake tiles that come out
identical and the caches stay warm. `check` prints the version, so you can confirm it moved.

Two things to keep in mind:

- **Bake through the script, not by calling the pre-baker directly.** The pre-baker writes the
  same constant version into every pyramid it has ever produced. With that, a browser that saw
  any earlier pyramid at your address keeps drawing it from its own cache — not one request
  reaches your server, nothing errors, and if what you changed was the datum, every cave is now
  forty metres off its hillside. `check` warns if it finds an unstamped pyramid.
- **If you serve the tiles yourself, do not cache `layer.json` the way you cache the tiles.** It
  is where the version comes from, so a browser that does not re-read it keeps building the old
  addresses. The shipped configuration sets `no-cache` on it and a week on everything else.

### Which heights your tiles hold

Cave survey altitudes are heights above sea level. A globe draws every terrain tile as a height
above the WGS84 ellipsoid, whatever the numbers in it actually meant — so the same surveyed
altitude needs a different correction depending on the elevation model, and getting it wrong
moves **every cave about forty metres** off its hillside with nothing on screen to say so.

That is why the datum is declared per source rather than assumed:

| `SILEXGIS__Terrain__HeightDatum` | Use it when | Correction applied |
|---|---|---|
| `Orthometric` (default) | The tiles hold heights above sea level. This is what an unconverted elevation model holds, Copernicus included, and what most hosted terrain services publish. | none — the tiles and the survey already agree |
| `Ellipsoidal` | The tiles were converted when they were baked (`--datum ellipsoidal`). | surveyed altitudes are raised by `SILEXGIS__Terrain__GeoidHeightM` |

Baking with the default leaves the heights as they came, which is the simpler and safer of the
two: terrain and survey are then consistent with each other without any correction at all. Baking
with `--datum ellipsoidal` is geodetically truer and then requires `SILEXGIS__Terrain__GeoidHeightM`
to be set to the local geoid undulation — measured values over Romanian karst run **+39 m to
+45 m**, about **+43** in the Apuseni. Leaving it at zero with an ellipsoidal bake puts every cave
that far below its hillside; the API says so in its log at startup, and so does the bake command.

### Attribution

Almost every elevation source requires a credit, and the pre-baker writes a placeholder into the
pyramid's own metadata rather than a real one — a placeholder is worse than nothing, because it is
displayed. `bake` always replaces it, and prints the credit as `SILEXGIS__Terrain__Attribution`,
which is what the 3D view shows on screen. Keep that line.

The credit is the one thing here that no command can work out for you, because it belongs to the
data rather than to the pyramid:

- **A directory of nothing but `fetch` output** carries the Copernicus GLO-30 credit, recorded in a
  small `source-credit.json` beside the downloaded cells so a bake days later still stamps the
  right one. Nothing to do.
- **Data you prepared yourself** needs `bake --attribution "…"`, in the words its own licence asks
  for. What you pass replaces anything else, including a credit left in that directory by an
  earlier bake from different data.
- **A directory holding both** — the recommended mix of a coarse national fill with fine local
  rasters — needs one credit naming every source in it. `prepare` marks the directory as holding
  data it cannot speak for, `fetch` adds its credit to that mark rather than writing over it, and
  `bake` refuses to stamp a pyramid it cannot honestly credit. It prints what was recorded so you
  can join it to your own:

  ```bash
  node deploy/terrain.mjs bake --in ./dem --out /srv/silexgis/terrain \
    --attribution "Copernicus DEM GLO-30 — © DLR e.V. … · Elevation data © National Mapping Agency, 2024"
  ```

- **None of those** leaves the pyramid with no credit, and `check` says so every time it reads it.

A credit naming data the pyramid does not actually hold is worse than none: it is a false licence
statement, on screen, that nobody looking at it can tell is false.

### Building terrain from the map

**Administration → Terrain** is the other route. It is a page with a map on it: somebody draws a
rectangle over the ground they want, says how much detail to bake and where the elevation data
should come from, and presses the button. The application then does every step the command-line
route does — obtain, convert, bake, check, publish — and reports which one it is in and how far
through it is, on a list of builds that survives leaving the page and coming back.

**A build can be called off, and a stopped one can be run again.** **Call off** on a queued build
stops it at once — nothing has been done, and nothing will be. On a running build it asks the build
to stop, and the list shows it as *being cancelled* until it does: the steps the application does
itself stop at the next point they look (between two downloaded cells, between two rasters, between
two steps), and while tiles are being made the tile-making service is told to stop the tool and the
build waits — up to a minute — for it to say it has, so that nothing it writes afterwards can be
mistaken for a finished pyramid. Whatever tiles that bake had written are then thrown away. A build
that has started publishing finishes: publishing is two renames, and a build that was called off is
never published.

A called-off build is kept, as a stopped build like any other, with everything it had obtained and
prepared still on disk. **Run again** puts a stopped build — called off, or stopped for any other
reason — back on the queue, and it carries on from the first step whose work is not already there:
a build that stopped at the tile-making step makes tiles and nothing else, and one called off while
downloading downloads only what it had not yet got. A bake that went wrong had its tiles thrown away
when it stopped, so it is baked again, and so is a pyramid the check refused. Run again is refused,
with a sentence saying why, while another build of the same rectangle is unfinished, for a build that
added to another build that has since been deleted, and — briefly — for a build called off while
making tiles whose tool has not yet confirmed it stopped; that answer arrives as soon as the
tile-making service is running.

If the tile-making service is not running when a bake is called off, nothing can confirm it stopped,
and the build says so; it can be run again once the service has been started, which answers at once.

**Who may use it — two different bars, on purpose.**

| What | What it needs |
|---|---|
| Seeing the page, the list of builds, their status and their size on disk | the **Terrain** permission with **Read** |
| Starting a build, calling one off, running a stopped one again, choosing which finished build the 3D view draws, clearing that choice | the **Terrain** permission with **Execute** |
| Deleting a build and getting its disk back | the **Terrain** permission with **Delete** |
| Naming a **directory on the server** as the source of elevation data | **Full Administrator** — nothing less |

The last row is the one that surprises people, and it is deliberate. An administrator account is
not the same thing as the person who owns the machine, and an account somebody else has got into
must not become a way to read the database's data directory. Uploading rasters through the browser
needs only the terrain right; naming a path on the server does not. The control is not offered to
an account that may not use it.

Terrain is an ordinary permission domain, so it is granted the ordinary way: **Administration →
Permission groups**, add a rule over *Terrain*. Some accounts hold it already, without anybody
having granted anything, and it is worth knowing which:

- A **Full Administrator** holds it, as they hold everything.
- On an installation seeded **after** this feature existed, so does the seeded **Administrators**
  group — with every action, read, execute and delete alike. That group is seeded with every
  permission domain except permission groups, feature sets and installation secrets, and terrain is
  not one of those exceptions. So adding somebody to Administrators does convey terrain: they can
  start builds, which spends the machine's disk and its bandwidth, choose what the 3D view draws,
  and delete a build — which, as the backups section below says, releases the only copy of any
  raster that was uploaded through the browser to be removed (the nightly backup keeps one). Remove the terrain rule from that group if that is
  not what you want.
- On an installation whose groups were seeded **before** this feature existed, nobody but a Full
  Administrator holds it: the seeded rules were written when the right did not exist to be given,
  and seeded groups are not rewritten afterwards. There, somebody has to grant it.

**Where the data comes from.** A build may take any mix of three:

- **Copernicus GLO-30** for the rectangle, downloaded by the application when the build runs. Free
  for any use, attribution required, no account and no key. 30 m worldwide.
- **Rasters uploaded through the browser** — the right instrument up to a few hundred megabytes.
- **A directory on the server** the operator has already filled — the multi-gigabyte national
  LiDAR case, where a browser upload is the wrong tool. The directory must be inside one of the
  paths the `SILEXGIS__Files__ImportRoots__0`, `__1`, … settings name; that one list governs both
  document import and terrain sources.

**A directory on the server is read where it is, never copied.** Downloaded cells and uploaded
rasters are copied into the build; the rasters in a server directory are not — a national survey
already on the machine is not worth holding twice. The application only ever opens them for
reading: nothing it does — running the build, calling it off, running it again, deleting it, or the
sweep of uploads nobody named — writes, renames or deletes anything in that directory, and the
raster library is stopped from leaving its usual `.aux.xml` notes beside the files it opens. Under
Docker the directory can, and should, be mounted into the api container **read-only** (`:ro`). A
directory inside the application's own terrain directories (the build root, the handover directory,
the published directory) is refused as a source, because those are the places the application does
delete in; a directory that *contains* them is read without them.

What the build keeps instead of a copy is a list of what it found — every raster with its size and
the time it was last written — taken the first time it reads the directory. Every later run of the
same build (**Run again**, or a restart that hands it back) looks at the directory again, checked
against the import list at that moment, and compares: if a raster was added, removed, or changed in
size or time, the build **stops with `terrain_build.source_changed`** rather than carrying on over a
set of rasters it was not made from. Put the directory back as it was and run the build again, or
start a new build, which reads the directory as it now is. The prepared rasters the build made are
its own and are kept either way; it is only the directory's contents that are compared.

Mixing is the point of it: a coarse fill over the whole rectangle with fine local rasters on top
gives deep detail exactly where the data supports it and no more, which is how the pyramid ends up
sparse rather than uniformly deep.

**What a build costs.** Measured on this project's own machine, so these are real numbers rather
than a range:

| | Time | Result | Disk |
|---|---|---|---|
| ≈ 59 km², Copernicus only, detail 12 | **11.8 s** end to end (4.4 s to obtain, 4 s to bake) | 13 levels, 342 tiles | 1.1 MB published, ≈ 46 MB of build kept beside it |
| ≈ 197 km² of 30 m fill plus 3.5 km² of 3.86 m data, detail 16 | **104 s** | 835 tiles | 3.19 MiB published |
| the same 197 km² fill alone, detail 13 | **62 s** | 536 tiles | — |

Read those the right way round: **cost follows the number of tiles, and the number of tiles follows
how much fine data there is — not how large the region is.** A modest regional detail over a few
hundred square kilometres is a couple of minutes; the fine-data islands set the price. Do not
extrapolate those figures linearly to a country. Every extra level of detail roughly quadruples
both the tile count and the time, and 30 m data cannot usefully go past detail 13 whatever is
asked for, so asking for more than the finest raster supports buys nothing but time. Peak memory
measured over that 197 km² run was **2.47 GiB**.

The published tiles are the small part. A build also keeps the rasters it downloaded or was sent and
everything it converted, under `SILEXGIS__Terrain__BuildRoot`, until somebody deletes the build —
46 MB against 1.1 MB in the run above. That is what makes re-baking ground that did not change cost
minutes instead of hours. Rasters read from a server directory are not among them: they stay where
the operator keeps them, and the build holds only its converted copy of the part of each that covers
its rectangle.

**Read the size column as "disk this build is responsible for", not "disk in the build root now".**
It is measured once, over the build's own directory, at the moment the tiles are checked — so it
counts the copied sources, the reprojected copies and the pyramid as they all stood together at that
moment. A server directory read in place is the operator's, not the build's, and is not counted:
deleting the build does not give that disk back, because the build never took it. It is not measured again afterwards, and publishing **moves** the pyramid out into
`SILEXGIS__Terrain__PublishRoot`, so the figure does not drop when a build is published and is not
meant to. It stays as the honest total of what deleting that build would get back: the run above
reads 46 MB before and after publication, and deleting it does free about that much, 1.1 MB of it
from the published directory and the rest from the build root.

**Choosing which build the scene draws.** Finished builds sit in the list until somebody makes one
current; the 3D view then draws it, immediately, with no restart and no `.env` edit. Only one is
current at a time, and the choice can be cleared again. A build that is current cannot be deleted
until it is not.

**Adding a raster to a build that already exists.** A new survey over ground that is already baked
does not have to cost the whole region again. A build can name a finished build to **extend**: the
new build starts from a copy of that build's published tiles, the tile-maker adds the new rasters
to the copy without re-meshing what is already there, and the result is checked and published as a
build of its own. What it costs is the new rasters' tiles and a copy of the base's pyramid on disk
— minutes for one fine island, rather than the hours of a full re-bake — so the price follows what
is added, not the size of the region. Three things follow from how the addition works:

- **The depth must be the base's.** The addition meshes the new rasters alone; it cannot re-mesh
  the tiles already there at a different depth, so an extension asked for at another depth is
  refused rather than half done. The heights are the base's too — the tiles it starts from already
  hold them — and coverage is not obtained again unless asked for, because the base already holds
  it.
- **The base is kept, drawable and unchanged.** The extension is a separate build at a separate
  address, with the base's sources and credit carried as its own plus whatever was added. The base
  can be deleted once the extension has finished — but not before, because until then the
  extension still reads the base's tiles.
- **The manifest is put right by the application, not by the tool.** Left to itself the tile-maker
  rewrites the pyramid's manifest from the new rasters alone, which leaves every earlier tile on
  disk and advertised nowhere — a pyramid that passes every check of its own and draws nothing but
  the newest patch. A build that extends another merges the base's coverage back into the manifest
  before the tiles are checked, and the check refuses any pyramid holding tiles its manifest does
  not advertise. Nothing in the command-line route does this, which is why the command-line route
  does not offer the addition.

**Pictures drawn from a build** — shaded relief, steepness, contour lines and the other relief
pictures requested from the terrain page — are computed by the application itself, as background
jobs, from a finished build; the tile-making service plays no part. They are kept under their build
and deleted with it. Budget the API's memory for them: a contour picture is drawn four times as fine
as the elevation it is traced from, and held whole in memory while it is drawn — up to a quarter of a
gigabyte for one picture, for the length of that computation. A contour picture made before contours
were drawn this finely is redrawn by requesting it again.

**What happens on a plain installation — which is to say, by default.** Turning rasters into tiles
needs a service this stack does not start unless it is asked to, so on a default installation a
build gets as far as the tile-making step and stops there. The page says so **before** the button
is pressed as well as after, names the setting and the exact command that enables it, and is plain
about what has happened: the work already done stands and its data is on disk under that build,
and once the service is running, **Run again** on that build carries it on from the tile-making
step without obtaining or converting anything a second time. Nothing re-queues it on its own — a
stopped build waits for somebody to press the button, because only a person knows the service is
now there.

### Running the tile-making service

The tile-making step needs a service of its own:

```bash
cd deploy
# in .env:
#   SILEXGIS__Terrain__BakeEnabled=true
docker compose -f docker-compose.yml -f docker-compose.terrain-worker.yml up -d
```

It is a separate service for two mechanical reasons rather than for tidiness. The tool that makes
the tiles is a 1.4 GB image, which an installation that never bakes terrain should not have to
download; and it is a command that runs once and exits rather than a server, so something has to
keep it alive and hand it work. That something is the worker this overlay adds. It publishes no
port, holds no database credentials and cannot start containers of its own: it watches one
directory on the terrain volume, bakes what it finds there, and writes the answer back beside the
request.

**After upgrading, rebuild it.** Calling a bake off is the application leaving a `cancel` file
beside the request and the worker stopping the tool when it sees one; a worker built from an older
image does not look for that file, so a bake called off under it runs to its end before it answers,
and the build cannot be run again until it has:

```bash
docker compose -f docker-compose.yml -f docker-compose.terrain-worker.yml up -d --build terrain-worker
```

**Give it memory.** The worker's container is limited to `SILEXGIS_TERRAIN_WORKER_MEMORY`, **8 GB
by default**, and the tile-maker inside it takes **half** of that limit as its working memory (its
heap) and offers no other setting for it — so that one line is the only control there is. Running
short of memory is not something it reports as a failure: it stops refining and writes **coarser
terrain** than was asked for — slopes and valleys drawn from fewer, larger triangles than the level
chosen, which nothing on the map would ever point out. This application reads the tool's log after
every bake, so such a bake is not published: the build stops with `terrain_build.bake_degraded`, its
tiles are discarded, and the terrain page says what happened and what to type.

What the 8 GB is based on: a couple of hundred square kilometres with one fine-resolution island in
it was measured peaking at **2.47 GiB**, so 8 GB (a 4 GB heap) leaves real headroom over the only
number measured so far. The tool itself, when given less, prints that it recommends a **16 GB heap —
a 32 GB container** — which is what to give it for national-scale or very fine data if the machine
has it. A small server (4–8 GB of memory in all) should expect regional builds at moderate detail to
work and very fine or very large ones to stop as degraded rather than to finish badly; lowering the
limit below about 4 GB is only for a machine that genuinely cannot spare more.

To raise it, set the line in `.env` and recreate the worker's container (a plain restart keeps the
old limit):

```bash
# in .env:
#   SILEXGIS_TERRAIN_WORKER_MEMORY=16g
docker compose -f docker-compose.yml -f docker-compose.terrain-worker.yml up -d terrain-worker
```

then press **Run again** on the build that stopped; what it obtained and prepared is kept.

**A bake has a time limit: 12 hours by default.** The queue builds run on has no limit of its own, and
the tile-maker says nothing about how much work is left, so a bake that has stopped making progress
looks exactly like a long one — and there is one worker, so it would hold every later build behind
it. `SILEXGIS__Terrain__BakeTimeoutSeconds` (default `43200`, held between a minute and seven days)
is the only limit there is. A bake that reaches it is **stopped the way a called-off one is**: the
application leaves the same `cancel` file for the worker, which stops the tool, and the tiles it had
written are discarded once the worker confirms. The build is recorded as `terrain_build.bake_timed_out`
and the page says *time limit reached after N h (limit M h)*. If the area is simply large, raise the
setting (in seconds — `86400` is a day), restart the application, and press **Run again**; it carries
on at the bake. If the worker has not yet confirmed the stop, **Run again** is refused briefly, as
for a called-off bake, until it does.

**It is entirely optional, and not running it is the default.** Without it the command-line route
is unchanged — terrain baked by hand is still served exactly as before — and the terrain page is
still there and still works: a build still obtains its data and converts it, and still keeps what
it converted. What it cannot do is turn that into tiles, and the page says so in those words
rather than accepting a build it will never finish.

Two things worth knowing:

- **Every later `docker compose` command must repeat the same `-f` list** — `down`, `logs`, `ps`
  and the rest all act on the files they are given, so one that leaves the overlay out is talking
  about a different stack and will happily report the worker as gone. Setting `COMPOSE_FILE` in
  `.env` (`COMPOSE_FILE=docker-compose.yml:docker-compose.terrain-worker.yml`) fixes the chain once
  and applies to every command afterwards. The same applies to any other overlay you run.
- Turning it off again: stop the `terrain-worker` service **and** remove
  `SILEXGIS__Terrain__BakeEnabled` from `.env`, or the application keeps handing bakes to a service
  that is no longer there. Stopping it while a bake is running abandons that bake; the build is
  told so when the worker comes back, and can be started again.
- **Serving what the application bakes needs an up-to-date web image.** A build that finishes is
  moved into `SILEXGIS__Terrain__PublishRoot` and served at an address of its own,
  `/terrain/builds/<build id>/`, which the web container's configuration is what knows about. That
  configuration is **baked into the image at build time**, so an installation picks it up by
  rebuilding the web image (`docker compose build web`), not by restarting the container.
- **Point nothing at the terrain volume's root.** If you write a serving rule by hand — the
  standalone reverse-proxy example is the place it happens — its `alias` must end at the published
  directory (`/srv/terrain/published/` inside the container) and nowhere above it. One level higher
  are the rasters each build was made from; terrain is the only thing here the application itself
  never serves, so a rule aimed too high hands those files to anyone who can reach the site, with no
  sign-in and nothing in the application's log.

## Point-cloud worker (optional)

A LiDAR point cloud (`.laz` or `.las`) uploaded against a cave is archived, its header read and
the scan listed with its facts whatever else is running. Showing it in the 3D view needs it turned
into 3D Tiles, and the tools that do that are Python, so they run as a service of their own:

```bash
cd deploy
# in .env:
#   SILEXGIS__Scans__ProcessingEnabled=true
docker compose -f docker-compose.yml -f docker-compose.scans.yml up -d
```

It is a separate service for the same reasons the terrain worker is, and it is isolated the way
the survey compiler is: it runs tools over files somebody uploaded, so it has **no network at all**
(not even to the application), no database credentials, a read-only filesystem, no Linux
capabilities, and limits on memory (`SILEXGIS_SCANS_WORKER_MEMORY`, 16 GB by default), processors
(`SILEXGIS_SCANS_WORKER_CPUS`, 4) and processes. It publishes no port. The application and the
worker meet on one directory of the `silexgis-scans` volume: the application copies the cloud into
a job directory there with a `request.json`, the worker runs the step, writes `progress.json` as it
goes and `result.json` with its products at the end, and the application stores the products and
removes the directory. At start the worker writes `capabilities.json` at the root of that
directory, naming the steps it can run and the tool versions, which is how the application knows
what this installation can do; a missing file means no worker.

What it runs, per upload:

- **Estimate** — one pass over the cloud counting how many points would remain at voxel sizes of
  1, 2, 3, 5 and 10 cm, with the tile size and tiling time each would take. A cloud under the
  installation's thresholds (`SILEXGIS__Scans__DisplayWarnPoints` and the two beside it) is tiled
  whole straight away. Over them the run stops here, succeeded, with the table and a suggested
  size on the scan and the note "Estimated: … Choose how much to show, then run again": tiling
  the whole of a cloud that size is hours of worker time and gigabytes of tiles, which are not
  spent unasked. The upload page shows the table and the suggestion; running the upload again
  with a choice carries on from the estimate, which is not repeated. A choice can also be sent
  with the upload itself, and the whole cloud is a choice like any other.
- **Downsample** — a display copy of the cloud at the chosen voxel size (one point per cell, the
  one nearest the cell's centre) or every n-th point. The original is never altered.
- **Tile** — 3D Tiles 1.0 from the cloud, packed into one archive. The cloud is first shifted to
  its own centre, so **the tiles carry no coordinates**, whatever the file's frame; the shift is
  kept by the application as the scan's placement, and the scan appears on the map only through
  that placement and the exact-location rules.

**Outline** is not run for an upload. It is made the first time somebody presses *Compare with the
survey* on a scan: the cloud reduced to one point per 10 cm cell (20 or 40 for a very large one), which
the application compares with the cave's survey. Measured on generated clouds with 6 processors: 2
seconds and half a gigabyte of memory for 5 million points, about a minute and 1 GB for 100 million; the
outline itself was 3 to 31 MB, is kept with the scan and counts in its space.

**Give it memory.** Tiling was measured at 3.4 GB peak for a cloud of 34 million points and 5.9 GB
for 73 million (12 processors); the estimate and the downsample hold a few bytes per point. The
16 GB default leaves room for a couple of hundred million points, which is where the application
starts advising a downsampled display copy anyway. The tiler takes its own cache size from
`SILEXGIS_SCANS_WORKER_CACHE_MB` (2048) rather than from the machine, because inside a container
the free memory it would otherwise read is the host's. A changed limit takes effect when the
container is recreated:

```bash
# in .env:
#   SILEXGIS_SCANS_WORKER_MEMORY=24g
docker compose -f docker-compose.yml -f docker-compose.scans.yml up -d scans-worker
```

**A job has a time limit.** The application names one with each request; a job that reaches it is
stopped and answered as failed, and the upload says so. `SILEXGIS_SCANS_WORKER_TIMEOUT_SECONDS`
(14400) applies only to a request that names none.

**It is entirely optional, and not running it is the default.** Without it a point cloud is still
archived, its facts shown on the cave, and the run ends saying the cloud was not tiled; *Rerun*
tiles it once a worker is there. The same two notes as for the terrain worker apply: every later
`docker compose` command must repeat the same `-f` list (or set `COMPOSE_FILE` in `.env`), and
turning it off again means stopping the `scans-worker` service **and** removing
`SILEXGIS__Scans__ProcessingEnabled` from `.env`.

**Restarts.** Restarting or updating the *application* does not cost a scan its work: the worker
goes on with the step it is on, and the application, once it is back, waits for that same step or
takes the answer that came meanwhile, and carries on from there. The step's time limit counts from
when it was handed over, so it runs on while the application is away. The same holds when the
*database* is away for a while: the run is taken up again by itself within a few minutes. At the
tenth such interruption of one run, of either kind, the upload fails and says so. Restarting the
*worker* loses the step it was on: when it is back, the application has the step done once more by
itself, and if the worker is stopped in it a second time the upload fails, says so, and can be run
again with *Rerun* — which keeps the steps that were finished. What a run that ended badly leaves in
the shared directories is removed by the application within about a minute, or as soon as the scan
it is working on is done.

**Beside other work.** Scans have a line of their own in the application's queue: a scan waits for the
scans before it and for nothing else, and a terrain build no longer waits behind a scan or a scan
behind a terrain build. The two can therefore run **at the same time**, so give the machine memory for
both: the terrain worker's limit (`SILEXGIS_TERRAIN_WORKER_MEMORY`, 8 GB by default) **and** the larger
of the two scan workers' (16 GB each by default). A limit is each container's own and says nothing
about their sum; a machine that cannot hold both has to be given smaller limits, or the kernel ends one
of them in the middle of its work. *Administration → Builds and queue* shows how many scans wait and
which step each one being processed is in.

**One scan at a time, or two.** Scans are processed one after another unless you say otherwise.
`SILEXGIS__Scans__RunsAtOnce=2` in `.env` lets two be processed at the same time. Each worker still does
one step at a time, so this helps an installation that runs the HDMapping worker beside the tiler: one
scan is registered while another is tiled, and two scans that need the same worker take turns, the
waiting one saying so on its page. With the tiler alone there is little to gain. Before setting it:

- **memory** — both scan workers can be at their limits together (`SILEXGIS_SCANS_WORKER_MEMORY` and
  `SILEXGIS_SCANS_HDM_MEMORY`, 16 GB each by default) and a terrain build beside them (8 GB): 40 GB with
  the defaults, on top of the database and the application;
- **disk** — nothing to set: a step that does not fit beside what the other scan's step has written
  and is about to write waits until that one is done. It is refused at once only when it would not
  fit even then, and after the wait when the disk has still no room for it.

The setting is read when the application starts, so it takes effect when the `api` container is
recreated (`docker compose … up -d api`); a value other than 1 or 2 stops the application from starting,
and its log says why. After it is lowered from 2 to 1, two scans that were being processed are both
finished before the rule of one applies. After a restart, no other scan is started until the
interrupted one has been taken up again, which can take about three minutes.

**Proving a built image.** `node scripts/scans-worker-check.mjs <cloud.las|cloud.laz>` starts the
worker image the way the overlay does (no network, read-only, no capabilities, bounded), hands it
the three steps on that cloud one after another and prints a verdict: points in and out, tiles and
bytes, timings, and whether every answer agreed with what was written to disk and the tiles sit at
their own centre. Run it after changing the image or the worker; it needs the image built
(`--build` builds it) and a cloud of your own, and it is not part of the hosted build.

**Raw scanner recordings.** A raw MANDEYE recording — the scanner's folder of `lidarNNNN.laz`
chunks with their `imuNNNN.csv` logs, and the optional `lidarNNNN.sn`, `gnssNNNN.gnss`, `.nmea`
files and `calibration.json` — is uploaded with origin `mandeye`. The application archives every
file, pairs the chunks, reads each chunk's header and records the recording's facts (chunks,
duration, points, sensors, whether it holds GNSS) whatever else is running; a recording that holds
GNSS positions is treated as georeferenced, so its files need the exact-location right. Turning it
into a scan needs a second worker, `scans-hdmapping`, built from the same Dockerfile's `hdmapping`
target with HDMapping compiled in from a pinned commit. It runs the odometry
(`lidar_odometry_step_1`), the export (`multi_view_tls_registration_step_2`) and a check of the
exported cloud; from there the tiler finishes the scan exactly as it does an uploaded cloud. The
HDMapping session (without its cache), the exported cloud and its trajectory are kept as the scan's
products, and the parameters the odometry ran with are recorded on the upload.

```bash
# in deploy/.env, beside SILEXGIS__Scans__ProcessingEnabled=true:
#   COMPOSE_PROFILES=hdmapping
docker compose -f docker-compose.yml -f docker-compose.scans.yml up -d --build
```

It is behind the `hdmapping` profile because building it compiles HDMapping, which takes most of an
hour. It is isolated exactly as the tiler is (no network, read-only, no capabilities, bounded
processes), and works on a volume of its own, `silexgis-scans-hdmapping`, rather than the tiler's
`silexgis-scans`: it runs C++ programs over raw uploads, so it is given only its own jobs and never
sees the tiler's jobs or its announcement. The application mounts both volumes and leaves each step's
job in the directory of the worker that runs it (`SILEXGIS__Scans__HdmappingHandoffRoot`), and reads
each worker's `capabilities.json` from its own directory. Its limits are
`SILEXGIS_SCANS_HDM_MEMORY` (16 GB; odometry peaked at 11.9 GB on a 15-minute two-sensor recording
and 5.7 GB on a 6-minute one) and `SILEXGIS_SCANS_HDM_CPUS` (8; odometry runs about 1.4 times as
long as the recording on 12 processors). **Disk:** while odometry runs its cache grows to about
twenty times the recording inside the job's directory on its volume, and the worker refuses a
recording the volume has no room for (it wants 22 times the recording free) rather than fill it.
The cache is removed when the step ends. Without this worker a recording is archived and inspected,
and its run ends saying it was not processed; *Rerun* processes it once the worker is there.

**Proving the HDMapping image.** `node scripts/scans-hdmapping-check.mjs <recording folder> --work
<dir>` starts the `hdmapping` image twice, as the HDMapping worker and as the tiler, isolated as the
overlay isolates them and sharing one hand-off directory under `<dir>`, and hands the recording
through every step in the application's order: preflight, odometry, export, the export check, the
estimate and tiling (`--voxel-cm <n>` adds a downsample). It prints a verdict — what the two workers
announced, each step's time, the points, the session and tile sizes and each step's memory peak —
and never a point or a position. `--work` must be on a disk with room for the odometry cache (about
twenty times the recording), not a memory-backed temporary directory. It needs the image built
(`--build` builds it) and a recording of your own, takes about 1.5 times the recording's length,
and is not part of the hosted build.

## Commands of a repository's pipeline file (optional)

A linked repository's pipeline file can add steps to its builds: a ZIP of a target's files, a table of
the survey's loops. Where those are not enough, it can run commands of its own (`run.shell`) — a
club's own converter, a report, a check. **None run until all three of these have happened:**

1. **You**, the operator, choose the image the commands run in and start this overlay with it, named by
   its digest;
2. **a full administrator** allows them for the one repository, on its card on the cave page, after a
   warning that says what it means. The change history and the activity log keep who did. Changing the
   repository's address or branch takes it back;
3. **somebody who may start that repository's builds** starts the build by hand. A build a new commit
   started by itself fails instead and says why, because nobody here knows who pushed; press *Build
   now* to run it.

Whoever can change the repository's files then decides what runs in the sandbox, so allow it only for
repositories whose writers you would trust with that.

```bash
cd deploy
docker pull debian:bookworm-slim          # or an image of your own, with the tools your commands need
docker image inspect debian:bookworm-slim --format '{{index .RepoDigests 0}}'
# put what that prints into .env:
#   SILEXGIS_SHELL_IMAGE=debian@sha256:…
docker compose -f docker-compose.yml -f docker-compose.therion.yml -f docker-compose.shell.yml up -d --build
```

A step in the pipeline file then reads:

```yaml
steps:
  - id: report
    uses: run.shell
    with:
      image: tools                 # SILEXGIS_SHELL_NAME
      outputs: [plan]              # the target's outputs it is given; left out, every one
      script: |
        ls -l "$SILEXGIS_IN" > "$SILEXGIS_OUT/list.txt"
```

The commands are run by `/bin/sh` and stop at the first that fails. They read copies of the build's
outputs in `$SILEXGIS_IN` and write to `$SILEXGIS_OUT`; what is there at the end is kept as one ZIP with
the build, downloaded by the people who may download the build's other files, and never published.
What they print is in the step's log.

**What holds them.** A container of its own with **no network at all**, not even to the application,
which leaves a job on a shared volume (`silexgis-shell-work`) and reads the answer there; a read-only
filesystem; no Linux capabilities; no setting and no password of the application; limits on time
(`SILEXGIS_SHELL_TIMEOUT_SECONDS`, 600), memory (`SILEXGIS_SHELL_MEMORY_BYTES` for one process, 1 GB;
`SILEXGIS_SHELL_MEMORY` for the container, 2 GB), file size (`SILEXGIS_SHELL_FILE_BYTES`, 256 MB),
processes (`SILEXGIS_SHELL_TASKS`, 64) and processors (`SILEXGIS_SHELL_CPUS`, 1); and half a gigabyte or
50,000 files written at any moment, in folders nested at most 64 deep. Inside the container each step's commands are confined with
Landlock to their own folder, and a filter of system calls keeps them from touching or watching any
other process and leaves them only sockets inside the container. The runner has an account of its own
(1655, in the application's group 1654), because the kernel counts some things per account for the whole
server and commands could otherwise use up the application's. All this needs **Linux 6.12 or later** on the server (`uname -r`); on an older kernel no
command runs, and the step's log says why. Links, odd file names and anything that is not an ordinary
file make the step fail rather than being kept. Commands are never sent to a build worker on another
machine. `node scripts/shell-runner-check.mjs` builds a runner and tries to break out of it.

**The container restarts after every step that runs commands.** This is deliberate: when it ends, the
kernel ends everything the commands started, however they hid it, and only once it has started again
does the application read or remove what they left. A step therefore takes a second or two longer
than its commands, and now and then a dozen seconds when many run one after another. If you stop the
container while commands run, the build waits a minute and a half and then fails, saying that the runner went
away; what the commands wrote stays on the volume until the runner has started again.

**When the runner does not start.** The build says that the runner shows no life, and
`docker compose … logs shell` says why. `this account … may not use …` means that the volume was made by an
earlier version of the runner or for another account, which Docker does not correct on a volume that is in use:
stop the `api` and `shell` services, remove the volume (`docker volume rm silexgis_silexgis-shell-work`) and start
them again. It holds only the files of steps that have not ended. Change the runner's `user:` only while no build
runs, or remove the volume with it: files a job of the former account kept to itself can be removed by nobody
else, and would stay on the disk.

**What does not hold them.** The commands run on the server's own kernel, not in a virtual machine: a
flaw in the kernel is a flaw in this sandbox, so install kernel updates. They can use the processor,
memory and disk you allow them for as long as you allow it, and they see everything in the image and
every output of the build they are given. Two runners on one server, of one installation or of two, share the
account 1655 unless you give one another `user:` (the group stays 1654): commands in the one could then
make commands in the other fail, and nothing else. A change of a file's mode is accepted and not carried out,
and programs the commands write themselves are not started, except through an interpreter of the image
(`sh`, `python3`).

To update the image, put the new digest into `.env` and run `up -d --build` again: the application uses
a runner only when it was built from the image the settings name. To stop offering commands, stop the
`shell` service and leave the file out of the `-f` list. A build with commands then fails and says that
this server offers no such image.

## karstnet worker (optional)

The figures of a cave's **Passage network** card (loops, junctions, branch lengths, tortuosity and the
rest) are computed by the application itself. [karstnet](https://github.com/karstnet/karstnet) is the
published reference program for the same figures. With this overlay the application has karstnet
measure every survey it reads and compares the results, so that a mistake in either program is seen
rather than believed. karstnet is Python, so it runs as a service of its own:

```bash
cd deploy
# in .env:
#   SILEXGIS__Karstnet__Enabled=true
docker compose -f docker-compose.yml -f docker-compose.karstnet.yml up -d
```

**What changes when it runs.** Nothing in the figures: the application's own are the ones shown,
always. Where karstnet confirms all of them, the card says so, naming the karstnet version. Where it
does not, readers are told nothing, and **Administration → Maintenance** lists the survey and the
figures that differ, for accounts with the *Read* right on Jobs. Such a difference is a defect in one
of the two programs; please report it. The check runs after a survey's reading, on a queue of its own:
it never delays the reading and never makes it fail.

**Surveys read before the worker was switched on** are checked when somebody runs the sweep *Network
figures checked by karstnet* on the same page. Run it again after an upgrade that brings a newer
karstnet: a check made by another version counts as not done. It also tries again the surveys karstnet
could not check, so run it after raising one of the limits below.

While the worker is stopped the checks wait in the queue and run when it is back. The two figures for
the spread of passage directions are left out of the comparison where a leg points exactly along the
line between two ten-degree bins, because rounding alone then decides which bin it counts in.

It is isolated the way the point-cloud worker is: **no network at all**, no database credentials, a
read-only filesystem, no Linux capabilities, and limits on memory (`SILEXGIS_KARSTNET_MEMORY`, 2 GB by
default), processors (`SILEXGIS_KARSTNET_CPUS`, 1) and processes. The application and the worker meet on
the `silexgis-karstnet` volume: the application writes the positions of a survey's stations, in the
survey file's own metres, and the legs between them, without any name; the worker writes its figures
back; the directory is removed as soon as the answer has been read. The image is built on your machine
from `deploy/karstnet` (about 1 GB, every package at a pinned version). An ordinary survey takes about a
tenth of a second.

**It is entirely optional, and not running it is the default.** The same two notes as for the other
workers apply: every later `docker compose` command must repeat the same `-f` list (or set
`COMPOSE_FILE` in `.env`), and turning it off again means stopping the `karstnet-worker` service **and**
removing `SILEXGIS__Karstnet__Enabled` from `.env`.

**Analyses on request.** The same worker computes figures that are too slow to compute for every survey:
the fractal dimension, the random-walk dimension, the conductance exponent, and the conductance between
two chosen stations. They are asked for on the cave's page (*Network analyses*) and read by everyone who
may read the cave. The worker does one job at a time, so who may start one is a choice of the
installation, in **Administration → Installation settings → Network analyses**: whoever may edit the cave
(the default), full administrators only, or whoever may read it.

**Proving a built image.** `node scripts/karstnet-worker-check.mjs` starts the image the way the overlay
does and hands it a reference network with known figures, a survey of one leg and several requests it
must refuse, and prints a verdict. It needs the image built as `silexgis-karstnet:dev`
(`docker build -t silexgis-karstnet:dev deploy/karstnet`).

## Render nodes

A member can ask for a flyby to be **rendered on the server**: its Blender bundle is stored here and
rendered by a **render node** — a machine you run ThIDE's render worker on, usually one with a
graphics card. The node pulls: it calls `https://<this site>/api/v1/render-nodes/` with its token,
takes a render, downloads the bundle, reports its progress, uploads the film and says it is done.
**SilexGIS starts no process for a render, contains no Blender in any image, and never connects to
the node**, so a node behind a home router needs nothing opened. The worker is ThIDE's
(`therion-cli render-worker`, MPL-2.0) and runs on your machine under its own licence.

Issue a node under **Administration → Render nodes** (see
[Render nodes](user-guide/admin/render-nodes.md)): the token is shown once, goes into a file only
the node's owner can read, and the node is started with
`therion-cli render-worker --server https://<this site>/api/v1/render-nodes/ --token-file <file>`.
The address must be HTTPS; the worker refuses plain HTTP to anything but its own machine.

**What a node receives.** A node renders the bundles of every member who renders on the server, so
it is given **no cave, entrance or feature under location protection** — they are left out of every
bundle made for a node, whoever asks, and the member is told how many. The flyby's own name and
texts still go with it. Give a token only to a machine whose owner may see the club's other caves.
The address the node is given must be the one the browser uses: the worker downloads a bundle only
from the server's own origin, and refuses a redirect from `http://` to `https://` as another origin.

The settings (all optional; also in `deploy/.env.example`):

| Setting | Default | |
|---|---|---|
| `SILEXGIS__RenderNodes__LeaseSeconds` | 120 | how long a node keeps a render without a heartbeat; a render whose node goes quiet goes back to the queue |
| `SILEXGIS__RenderNodes__HeartbeatSeconds` | 40 | how often the node is asked to report |
| `SILEXGIS__RenderNodes__MaxAttempts` | 5 | tries a render gets in all |
| `SILEXGIS__RenderNodes__MaxHours` | 24 | the longest one render may run on the node; the node stops it then, and the server ends a render that has run an hour past it |
| `SILEXGIS__RenderNodes__QueuedDays` | 7 | how long a render may wait for a node; one no node has taken by then is ended and its bundle deleted |
| `SILEXGIS__RenderNodes__MaxResultBytes` | 1000000000 | the largest file a node may upload. A film is sent in one request, so keep it under the proxy's `SILEXGIS_MAX_BODY_SIZE` (1 GB by default) |
| `SILEXGIS__RenderNodes__MaxFilesPerRender` | 2000 | the most files one render may upload (a plan that writes frames writes many) |
| `SILEXGIS__RenderNodes__StorageCapBytes` | 50000000000 | stored bundles and films together; a render or an upload past it is refused |
| `SILEXGIS__RenderNodes__RetentionDays` | 14 | how long a finished film is kept |
| `SILEXGIS__RenderNodes__OnlineSeconds` | 180 | how recently a node must have called for rendering on the server to be offered |
| `SILEXGIS__RenderNodes__ClaimHoldSeconds` | 20 | the longest a waiting node's claim is held open for a render to arrive |
| `SILEXGIS__RenderNodes__MaxActivePerAccount` | 1 | renders one member may have waiting or running at once |

Bundles and films are kept in the file store beside the other stored files, so they count in
[Storage](user-guide/admin/storage.md) and are in the backups while they exist.

## Photo libraries (optional): who keeps them up to date

SilexGIS can read photographs from an **Immich** or a **PhotoPrism** library running beside it
(`deploy/docker-compose.immich.yml`, `deploy/docker-compose.photoprism.yml`). Read this before
adding either, because it says what this project does and does not do for you.

**SilexGIS connects to these products; it does not maintain them.** They are separate products with
their own release schedules, made by other people, and **your club keeps them up to date**: their
security fixes, their upgrades, their backups. Neither is a small commitment — Immich publishes a
release every five to seven weeks, changes its API at each major version, does not back-port fixes
and does not support going back to an older version; PhotoPrism versions its builds by date and has
no deprecation policy. If nobody at your club will follow their release notes, do not add them: the
rest of SilexGIS, including its own photographs and documents, works without either.

**What this project does instead** is test against exact builds and say which. The builds a release
was tested with are the ones named in `deploy/.env.example` (`SILEXGIS_IMMICH_VERSION`,
`SILEXGIS_PHOTOPRISM_VERSION`); the project's photo-library browser checks run against exactly those,
read from that file, so the example and the test cannot drift apart. Treat them as the support
matrix:

| Situation | What to expect |
|---|---|
| You run the builds named in `deploy/.env.example` | Tested with this release. |
| You run a newer build of the same major version | Usually works; not tested. Check the map layer, the browsing page and the search after updating. |
| You run a newer major version | Not supported until a SilexGIS release names it; expect parts of the integration to stop working. |

**Updating one** is updating that product, not SilexGIS: read its release notes, change the pinned
build in `.env`, then `docker compose pull <service>` and `docker compose up -d`. An administrator can
first suspend the library from the installation settings, so nothing in SilexGIS asks it for anything
while it is down.

**Backing one up is yours too.** `deploy/scripts/backup.sh` covers SilexGIS's own database, files and
browser-uploaded terrain rasters, and deliberately not these products' databases, albums, faces or
settings: their state is theirs, their formats change at their releases, and a copy this project made
could not be restored by them. Use each product's own backup procedure; what there is to protect:

- **Immich:** its database (the `immich-db-data` volume — Immich's own documentation describes the
  database dump it writes and the one to take yourself) and its `immich-data` volume, which holds the
  thumbnails and, when photographs were imported into it rather than read from your disks, the
  photographs themselves. Photographs read from your own disks are as safe as that disk is.
- **PhotoPrism:** the `photoprism-storage` volume (its database, sidecar files and cache) and, if you
  import into it, the originals volume. Photographs read from your own disks are as safe as that disk.

The thing in each library that cannot be rebuilt is the photograph, wherever you keep it; the rest
can be re-indexed, slowly. Whatever you do, do it with the product stopped or with its own tool, not
by copying a running database's directory.

**Who can see what inside the library is the library's own business, not SilexGIS's.** The photo
library is a separate product with accounts of its own, and nothing in it knows which caves your
installation protects. Measured on the Immich release this project was tested with (and to be
measured again at each release change):

- **Any account on the Immich instance can read the position of every photograph it can see.**
  Switching Immich's map off in its settings (or in a configuration file) only hides its own world
  map page; the route that lists photograph positions, the photograph detail and the search all
  keep answering. Do not treat "map off" as protection. The protection is who holds a login there:
  give the instance one account, the one SilexGIS reads through, and keep it off the public
  internet.
- **Turn reverse geocoding off before the first start, with a configuration file.** With it on,
  Immich attaches a place name (city, region, country) computed from the position to every photograph
  and keeps it; switching the setting off afterwards does not remove names already written. The
  setting is not an environment variable. It is `{"reverseGeocoding": {"enabled": false}}` in a
  server configuration file that the container is pointed at with `IMMICH_CONFIG_FILE` and mounted
  read-only, from the very first start (the commented lines in `deploy/docker-compose.immich.yml`
  say where). No such file ships in this repository. While a configuration file is in use Immich
  refuses every change to the settings it holds, administrators included.
- PhotoPrism behaves the same way about positions: its places switch hides a page and leaves its
  position interface answering.

## Backups

`deploy/scripts/backup.sh` dumps the database, the uploaded-files volume and the rasters uploaded
through the terrain page:

```bash
cd deploy
sh scripts/backup.sh                 # → ./backups/<timestamp>/{db.sql.gz,files.tar.gz[,terrain-uploads.tar.gz][,cave-potential.tar.gz][,git.tar.gz]}
```

A backup is all of those files or none of them. Each archive is written into a hidden `.incomplete`
folder inside the target and read back before it counts: the dump must report success, decompress
cleanly and end with pg_dump's own completion line, and the other archives must decompress
cleanly. Only then is everything moved into place. If any step fails, for example a database that
cannot be reached, a dump cut off part-way or a full disk, the script removes what it wrote,
prints `FAILED: …` with the cause, and exits non-zero. The updater, the reset and baseline
commands and the nightly unit stop on that exit status, so a failed backup is never taken for a
good one.

Restore into a stopped stack:

```bash
docker compose stop api
sh scripts/restore.sh ./backups/<timestamp>
docker compose up -d
```

**The settings file `deploy/.env` is not in a backup, and you have to keep a copy of it yourself.**
It holds passwords in the clear — the database's, and those of the mail server, the text-message
gateway and the git server where you set them — so the script never copies it: a backup is the copy
most likely to end up somewhere you do not control. Every backup ends by naming the file. Keep the copy
where you keep other passwords, off this machine, and renew it whenever you change the file. If you
wrote a compose file of your own, keep that beside it.

On another machine than the one the backup was made on, the mail password and the SMS gateway's
credentials have to be entered again afterwards if they were saved on the settings page; see
[what the data-protection keys hold](#what-the-data-protection-keys-hold-and-what-a-restore-loses).

A backup without `terrain-uploads.tar.gz` or without `cave-potential.tar.gz` — one made before it
existed, or by an installation that never uploaded a raster or computed a cave-potential map —
restores as before and leaves that folder of the terrain volume as it is.

With the installation's own git server switched on, the backup also holds its whole volume as
`git.tar.gz`, copied while the server is stopped for a moment, and the restore puts it back; see
[Backups, restoring and updating](#backups-restoring-and-updating) under its chapter. A backup
without that file is refused while the git server is in `COMPOSE_FILE`, because a database older
than the git server's volume can open repositories to people who may not place their caves; that
section says when `SILEXGIS_RESTORE_KEEP_GIT=1` leaves the volume as it is, and when to run
`scripts/git-server-init.sh` again after a restore.

### Restoring on a new machine

When the old machine is gone, you need two things: the backup folder, and your copy of `.env`.

1. Install Docker and fetch SilexGIS as for a new installation, **the same version or a newer one**
   than the backup was made with.
2. Put your copy of `.env` in `deploy/`, and any compose file of your own beside it. Check the settings
   that name the old machine: the public address, the ports, and folders such as
   `SILEXGIS_TERRAIN_DIR`.
3. Start the stack once and let it come up, so that it creates its database and its volumes. Then
   restore into it:

   ```bash
   cd deploy
   docker compose up -d
   docker compose stop api
   sh scripts/restore.sh /path/to/backup/<timestamp>
   docker compose up -d
   ```

4. Sign in with an account of the old installation: the accounts and their passwords are in the
   backup. The first administrator named in `.env` is not created again beside them.

**Without a copy of `.env`** the data can still be restored, but the settings are lost. Write a new
`.env` from `.env.example`, with a new database password — a backup does not hold the old one and does
not need it, because the new database takes the password it is first started with — and then set again
everything you had set in it: which parts run (`COMPOSE_FILE`), the public address, mail and text
messages, limits, workers and photo libraries. What was saved on the administration pages is in the
database and comes back with it. With the installation's own git server, run
`sh scripts/git-server-init.sh` after the restore, because the restored server still holds the old
password.

**If only `.env` is lost and the machine is not**, do not put a new database password in: the existing
database keeps the one it was first started with, and the application could no longer sign in to it. The
old password can be read from the running container before anything is recreated —
`docker compose exec db printenv POSTGRES_PASSWORD` — or a new one set in the database first, with
`docker compose exec db psql -U silexgis -c '\password silexgis'`, and then in `.env`.

### Copying an installation's data to another installation

To replicate one installation's dataset in another, make a bundle and serve it over HTTPS:

```bash
sh scripts/export-bundle.sh /srv/export/<random-name>      # db.sql.gz, files.tar.gz, SHA256SUMS, MANIFEST.txt
```

Browser-uploaded terrain rasters are left out unless `--with-terrain` is given, and baked terrain is
never included (it is rebuilt from its recipe). Nor is the installation's own git server: its volume
holds every repository on it, the hashes of everybody's git tokens and the server's own key, and
belongs to that server alone, so the receiving installation's git server is left as it is. On the receiving installation:

```bash
sh scripts/import-bundle.sh https://host/<random-name>/ --yes
```

The import downloads everything, checks it against `SHA256SUMS`, and only then stops the api, runs
`restore.sh` and starts the stack again, which applies any newer migrations. **It replaces the
receiving installation's database and uploads.** The bundle carries everything the database holds,
password hashes and share tokens included, so serve it only where that is acceptable. The mail
password and the SMS gateway's credentials travel encrypted and without their keys, so the receiving
installation asks for them again on its settings page.

### Rehearsing a restore

A backup that has never been restored is a hope. `restore-drill.sh` loads one into a throwaway
database container of the same image — no network, no volume, removed afterwards — reads the
uploads archives end to end, and compares all of it with the running installation, which it only reads:

```bash
cd deploy
sh scripts/restore-drill.sh                       # back up now, then rehearse that backup
sh scripts/restore-drill.sh ./backups/<timestamp> # rehearse an existing one
```

It prints numbers only — rows per table on each side, a checksum of each table's contents, files
and bytes — never a row's contents, and ends `PASS` when the dump loads without an error, every
table's count and checksum agree and the archives hold the files the installation does. The
checksum is what a count cannot be: a column that came back as something else, or a value that
changed, with the same number of rows. It reads every row of the running installation once, so on a
large one run it at a quiet hour. Against an older backup, tables written since then differ; the
script says so. Run it after the first backup of a new installation, after an upgrade that
changed the schema, and from time to time.

A cron example that keeps nightly backups:

```
15 3 * * *  cd /opt/silexgis/deploy && sh scripts/backup.sh >> /var/log/silexgis-backup.log 2>&1
```

An installation without Docker backs up with `deploy/native/backup.mjs` instead, into the same
files — see [Backups and restoring](#backups-and-restoring) under Non-Docker install.

Both outputs are unencrypted. If a copy leaves the host — offsite, object storage, a USB disk —
encrypt it first; see [Encryption at rest](#encryption-at-rest).

**Terrain: only the rasters uploaded through the browser and the computed cave-potential maps are
backed up.** A raster somebody
uploaded on the terrain page has exactly one copy — in the `builds/uploads` folder of the terrain
volume, with no copy in the file store — and a build keeps the ones it names there until somebody
deletes the build (one no build names is removed after a day; see
`SILEXGIS__Terrain__UploadRetentionHours`). So `backup.sh` archives that folder, and only that, as
`terrain-uploads.tar.gz`; an installation that never uploaded one gets no such file. A computed
cave-potential map is dated on purpose, and elevation and features move on, so it cannot be recomputed
into the same answer; its row is in the database, so a restored installation without the file would
list maps nobody can open. `backup.sh` therefore also archives the volume's `builds/cave-potential`
folder, and only that, as `cave-potential.tar.gz` (no file when no map has been computed). A map whose
run was deleted, or whose area or account was purged, is removed from that folder by the hourly
housekeeping pass, so the archive does not grow with maps nobody can reach. Water-flow runs
(`builds/terrain-flow`) are not in it: the same elevation and settings give the same pictures again, so
after a restore each is listed with its files missing and is deleted and asked for anew. Everything else
on the volume is left out on purpose, and this is the reasoning so that you can disagree with it
knowingly:

- **It is derived data with a recipe that survives.** The database is backed up, and the database
  is where a build's rectangle, its detail, its sources and which build the scene was drawing all
  live. What is lost is the output, not the decision that produced it.
- **It is the largest thing here and the least valuable per byte.** A build keeps the rasters it
  downloaded or was sent beside its tiles, so the volume is dominated by copies of data that came
  from somewhere else — forty times the size of the tiles themselves, in the measured case. (A
  directory on the server is read in place and never copied onto this volume.) Nightly-copying tens of
  gigabytes of regenerable raster to protect a pyramid that rebakes in minutes is a poor trade.
- **Nothing waits on it.** Losing the volume costs the 3D view its ground until a build is run
  again: the smooth globe comes back, the application says so on screen, and everything else works
  exactly as before. No cave record, no document, no photo and no survey depends on a terrain tile.

What remains yours: elevation data downloaded from Copernicus can always be downloaded again, and a
directory on the server you filled yourself is presumably already in whatever backs that machine up.
If you would rather have the whole terrain volume in the backup anyway:

```bash
docker run --rm -v silexgis_silexgis-terrain:/data:ro -v "$PWD/backups":/backup \
  alpine tar czf /backup/terrain.tar.gz -C /data .
```

(`restore.sh` does not read that file; unpack it into the volume by hand.) The restore replaces only
the volume's `builds/uploads` and `builds/cave-potential` folders, so builds and pyramids beside them
are not touched by it.

### Restoring a backup from before the migration baseline

A dump taken before the release that replaced the migration history with one baseline (see
[Upgrading across the release that replaces the migration history with one
baseline](#upgrading-across-the-release-that-replaces-the-migration-history-with-one-baseline)) restores
into a current build only if its database stood at one of the three steps that release moves forward
by itself. For any other, the current API refuses to start on it and logs one line beginning
`migrations.before_baseline`. The way through is to restore into a build that still has the old
chain, let that build bring the database forward, and then update:

1. **Find out where the dump stands**, without loading it. The newest migration it records is the
   largest name of this shape (a migration name is code, not data):

   ```bash
   gunzip -c backups/<timestamp>/db.sql.gz | grep -aE '^[0-9]{14}_[A-Za-z0-9]+[[:space:]]' | cut -f1 | sort | tail -1
   ```

   If that is `20261016125428_MapLayerOnSharedLinks`, `20261016090838_SavedFilters` or
   `20261016021043_JobRetryAndProgress`, skip the rest: restore as usual into the current build.
2. **Stop the API and check out the last revision that still has the old chain**, exactly as in the
   upgrade procedure above (`git checkout "$(git log -1 --format=%H -- server/src/SilexGis.Infrastructure/Migrations/20261016125428_MapLayerOnSharedLinks.cs)^"`), then build it:
   `docker compose build api`.
3. **Restore into it**: `docker compose stop api && sh scripts/restore.sh ./backups/<timestamp> && docker compose up -d`.
   The old build migrates the restored database forward as it starts; wait until
   `/health/ready` answers.
4. **Return to the current revision** (`git checkout <your branch>`), rebuild and start; the
   current build then moves the history onto the baseline by itself.

The files archive, `terrain-uploads.tar.gz` and `cave-potential.tar.gz` do not depend on the schema and restore the same way
whichever build is running. The restore rehearsal (`restore-drill.sh`) loads a dump into a throwaway
database that has no application on it, so it works on a pre-baseline dump too — it compares
tables with the running installation, which has since moved on, and says so.

## Logs, health and response headers

**Container logs are bounded.** Every service the compose files start keeps at most five log files of
20 MB each (`docker logs` shows what is kept; older output is dropped). Docker's default driver never
rotates, so a container left running for a year used to be able to fill the disk with its own output.
If you ship logs elsewhere, ship them from the container's output as before; the bound only limits
what stays on the host.

**The SQL the application runs is not logged by default.** The database library's per-command log
lines are set to `Warning`, so a normal log holds requests, warnings and errors and not a line per
query. To see every command while chasing a problem, set
`SILEXGIS__Serilog__MinimumLevel__Override__Microsoft.EntityFrameworkCore.Database.Command=Information`
in `.env` and `docker compose up -d api`; take it out again afterwards, because the log grows quickly.

**Health.** `docker compose ps` shows `healthy` for `api` once the application answers
`/health/ready` (the database is reachable and the start-up migration has finished) and for `web` once
the web server answers its front page. `web` is started only after `api` is healthy, so a front that
comes up always has an application behind it; a first start that has to run migrations can take a
minute or two before it says so. `/health/live` and `/health/ready` are also reachable through the
web server for an external monitor.

**Response headers.** Every response carries `X-Content-Type-Options: nosniff` (a browser does not
reinterpret a file as another type) and `Referrer-Policy: strict-origin-when-cross-origin` (a link
followed from here tells another site the origin, not the full address). Who may frame a page is a
separate rule and is unchanged: nothing, except published trips for the sites named in
`SILEXGIS_FRAME_ANCESTORS`. If you put your own proxy in front, let these headers through; a hand-
installed nginx takes them from `deploy/nginx/silexgis.conf`.

## Telemetry (optional)

The application can send its **traces, metrics and logs** to an [OpenTelemetry](https://opentelemetry.io/)
collector. It is off until you name one; an installation that does not pays nothing for it.

What is sent:

- **Traces** — one span for every request the application serves (the `/health` probes and everything
  they do left out), one for every HTTP call it makes (photo libraries, Grottocenter, workers — named
  by the service's address only, scheme, host and port, never the path), and one for every database
  command, carrying the statement's text and never its parameter values. A slow page shows which of
  those its time went to. Every repository build is one trace as well, with a span for each of its
  steps; a build somebody asked for belongs to the trace of that request. A database command that fails carries the database's error message, which
  can quote a value it refused — as the console log does.
- **Metrics** — request rates and durations by route, rate-limiter refusals, database connections and
  command durations, outgoing HTTP calls, the runtime's memory and thread pool, and the application's
  own counters (for instance why a published trip's page was refused). For repository builds
  (`silexgis.pipeline.…`): how many builds and steps ended and how, how long they waited and ran, and
  the processor time, memory and output they took.
- **Logs** — the events the console gets, each linked to the trace it was written in, except the
  one-line summary of each request (method, path, status, time), which stays on the console; the
  request's span carries the same facts.

What is kept out: a share or follow link's token is replaced by the same short handle the request log
shows (`[token:Ab12Cd34]`), in every attribute of every span and in the address properties of log
events; query strings are sent with their values replaced by `Redacted`. What is said of a repository
build never names the cave, the repository, a file, a person or the machine it ran on. What remains is still the shape of the installation's traffic — which
routes, which record identifiers, when and how often — so **send it to a collector you run**, on the
same machine or network, rather than to a hosted service, unless you have decided that is acceptable.

**The quick way: the dashboard overlay.** `deploy/docker-compose.otel.yml` adds a small dashboard
(the standalone Aspire dashboard) and points the API at it. Put a key in `.env` and start both:

```bash
echo "SILEXGIS_OTEL_API_KEY=$(openssl rand -hex 24)" >> .env
docker compose -f docker-compose.yml -f docker-compose.otel.yml up -d
docker compose -f docker-compose.yml -f docker-compose.otel.yml logs otel-dashboard | grep login
```

Open the sign-in address the last command prints on the server itself, or through an SSH tunnel
(`ssh -L 18888:127.0.0.1:18888 server`): the dashboard is published on loopback only. The token in
that address stays valid until the dashboard restarts and is readable by anyone who can read the
container's log. The dashboard keeps everything in memory — nothing survives a restart, and logs and
traces are each capped at the newest ten thousand (set in the overlay) — so it is for looking at what
is happening now. Leave the file out of the command again to stop sending.

**When nothing arrives.** Export failures are not logged by the application: a wrong address, the
wrong `OtlpProtocol` for the port, or a key the collector refuses all look like an empty dashboard.
Check the three settings against the collector's own log, and remember that gRPC is conventionally port 4317 and HTTP 4318 (18889 and 18890 on the dashboard).

**A collector of your own.** For history and alerting, run whatever stores OTLP (an OpenTelemetry
Collector, Grafana's `otel-lgtm`, SigNoz, Jaeger, OpenObserve) and set
`SILEXGIS__Telemetry__OtlpEndpoint`, with `SILEXGIS__Telemetry__OtlpProtocol` and, if it wants a key,
`SILEXGIS__Telemetry__OtlpHeaders` — see the [configuration reference](#configuration-reference).
Nothing else changes on the application side.

Not covered yet: the survey compiler, terrain, Whitebox and point-cloud workers send nothing of their
own, and a job's trace ends where the application hands it to a worker. For a repository build the
compile service and the build workers are given the trace and write its id in their own log, so a line
there can be matched to the build.

## Browsing the database

The database container publishes no port — it is reachable only from inside the stack's Docker
network. To inspect it, add pgAdmin to that network instead of opening the database to the host:

```bash
cd deploy
# set SILEXGIS_PGADMIN_PASSWORD in .env first
docker compose -f docker-compose.yml -f docker-compose.pgadmin.yml up -d pgadmin
```

Open <http://127.0.0.1:5050> and sign in with `SILEXGIS_PGADMIN_EMAIL` (default
`admin@example.com`) and `SILEXGIS_PGADMIN_PASSWORD`. A server entry named **SilexGIS** is
already there; expanding it asks for the database password, which is `SILEXGIS_DB_PASSWORD`.
Tick *Save password* to be asked only once.

The web UI binds to `127.0.0.1` — it is not reachable from other machines, which is deliberate
for a tool that stores database credentials. Reach a remote installation's pgAdmin over an SSH
tunnel (`ssh -L 5050:127.0.0.1:5050 user@host`) rather than by changing the binding.

Stop it when you are done; it is not part of the running service:

```bash
docker compose -f docker-compose.yml -f docker-compose.pgadmin.yml stop pgadmin
```

### Desktop clients, during development only

A client on your own machine (DBeaver, psql, a desktop pgAdmin) needs the database to have a
host port, which the deployed stack deliberately does not give it.
`deploy/docker-compose.dbport.yml` adds one, bound to `127.0.0.1`:

```bash
cd deploy
docker compose -f docker-compose.yml -f docker-compose.dbport.yml up -d db
```

| Setting | Value |
|---|---|
| Host / Port | `localhost` / `5433` (`SILEXGIS_DB_HOST_PORT` to change it) |
| Database | `silexgis` |
| User | `silexgis` |
| Password | `SILEXGIS_DB_PASSWORD` from `.env` |

Applying or removing the overlay recreates the database container — the data is in a named
volume and survives, but open connections drop, so the API logs one connection error and
reconnects. Plain `docker compose up -d db` puts it back the way it was, without the port.

Do not use this overlay on a deployed installation. Keeping the database off the host is what
stops a single guessed password from reaching every row, entrance coordinates included; use
the pgAdmin overlay above there instead.

## Upgrades

```bash
cd silexgis
git pull
cd deploy
docker compose build --pull
docker compose up -d
```

Database migrations run automatically on start. Take a backup first. There are no separate
release notes: a manual step that a particular upgrade needs is written up in the section of
this page headed "Upgrading across …" below, so read those that fall between the version you run
and the one you are moving to. An installation without Docker updates with `deploy/native/update.mjs`, which
backs up first and rolls back a build that does not come up — see [Updating](#updating).

Build workers on other machines are updated after the server, to the same version: see
[Keeping one up to date](#keeping-one-up-to-date).

### Upgrading across the document text-reading release

An installation that already holds documents queues one background sweep the first time it
starts on the new schema, and that sweep queues one reading per stored file whose format
carries text. Nothing you uploaded is modified — a reading only writes the text it found beside
the file it read — but on a large archive the background worker will be busy for a while after
the upgrade, and until a document has been reached its panel says its text has not been read
yet. Nothing else waits on it: the site is usable throughout.

An administrator can start the sweep again at any time (**Run** on *Text extraction* under
**Administration → Maintenance**, or `POST /api/v1/jobs/text-extraction-backfill`; either needs the
job-execution right). It is safe to run as often as you like — a file that has
already been read by the current reader costs one query and nothing else — and it is how you
pick up an improved reader after a later upgrade.

Two things about the schema step itself are worth knowing before you take it. It arrives as a
single migration on top of the one every earlier release shipped, so an installation that has
been running a **released** version upgrades in place: every stored file becomes a version of a
document, keeping its own identifier and the version chain it was already in, and the accounts
that could upload before can still upload afterwards. Nothing is deleted and nothing is moved
on disk.

An installation that has been tracking an **unreleased development branch** of this feature is
the exception. The development history was rewritten into that single step, so its identifier
is one such a database has never seen while the tables it creates are already there, and
starting the new build against it will fail — repeatedly, because migration runs on start.
There is no upgrade path across that rewrite: recreate the database (or restore the backup you
took before switching to the development branch) and load your data again. A released
installation is never in this position.

### Upgrading across the release that names the party on published trips

**Read this one before you upgrade if your installation has follow links in circulation.** Before
this release, a published trip named nobody: every participant appeared as their place in the party
— "Caver 1", "Caver 2" — unless an administrator had captioned them by hand. From this release
`SILEXGIS__TripTracking__PublishRealNames` defaults to `true`, and a published trip names each
participant by the name your roster holds for them.

It applies to **links already handed out**, not only to links minted afterwards. The setting is read
as each page is drawn rather than stored on the share, so the first time somebody opens a follow link
you issued months ago on the old build, it names the party. Nothing is re-minted, nothing is revoked,
and nobody is asked. In the application an administrator is told what a page will show at the moment
they publish — but that card is on each trip's page, so it is not where an operator finds out, which
is why it is here.

Decide before you upgrade, not after:

- **Keep the old behaviour for the whole installation.** Put `SILEXGIS__TripTracking__PublishRealNames=false`
  in `.env` *in the same step as the upgrade*, and every published page stays exactly what it was.
- **Take the new behaviour but keep one person off the page.** Leave the setting alone and caption
  that person on each trip they are on (the tracking panel, "what followers see"). A caption is what
  the page shows whichever way the setting is set, so this works without turning the feature off for
  everybody.
- **Take the new behaviour and start clean.** Revoke the links minted under the old promise —
  each trip's publish panel lists its live links — and mint new ones, so that nobody is following an
  address they were given on different terms.

Both published addresses are served with `X-Robots-Tag: noindex, nofollow`, so this does not put
anybody's name into a search index; see "Letting a website embed a live trip".

### Upgrading across the release that records station names as the 3D viewer spells them

**Almost certainly nothing to do here.** This release settles which spelling of a station name a
tracked position is stored under, because a `.lox` survey file *may* name its own root survey, and
where it does, the name the survey rows carry for a station and the name the 3D viewer knows the
same station by differ by that one leading component. Every `.lox` file we have been able to examine
— eighteen of them, from several unrelated surveying projects — leaves its root survey unnamed, and on
those the two spellings are identical and always were. `.3d` files never carry a survey tree at all,
so they were never affected either.

If your installation does hold a `.lox` model whose file names its root survey, markers on that
model and reports made by pressing a station on it would not have worked before this release, and
they will work for models uploaded from now on. The fix needs one fact read out of the file, and
that fact is recorded when a file is read, so a model already in your installation keeps behaving as
it did until it is read again. Somebody who may edit the cave does that with **Read again** on the
model's row in the cave's list of survey models; an administrator does it for every line plot of the
installation at once with the survey-reading sweep described under
[Maintenance sweeps](user-guide/admin/maintenance.md)
(**Run** on *Survey reading* under **Administration → Maintenance**, or
`POST /api/v1/jobs/survey-reading-backfill`; either needs the job-execution right). Nothing has to
be uploaded a second time, trips already tracked on the model stay on it, and a model goes on being
drawn and measured from its earlier reading until the new one has replaced it. Positions recorded before the upgrade keep the name they were
written with: nothing rewrites a report by itself. A report that names the wrong station is put
right by a person, with **Correct** on its row in the trip's tracking tab — the report keeps its
place on the log and whatever is pinned to it — or taken out with **Delete this report**. Both work
on tracking that has been closed as well as on tracking that is running.

### Upgrading across the release that publishes place names and a replay's photographs

**Read this one before you upgrade if your installation has follow links in circulation.** Two
settings that used to be off change their default in this release:

- `SILEXGIS__TripTracking__PublishDepthPlaces` now defaults to `true`. A published page shows the
  name a cave gives a place over the station somebody was reported at — *Sala Mare* over `p.g.7` —
  and hands over the cave's list of named places for the survey it draws. Before this release the
  page sent nothing at all under that name.
- `SILEXGIS__TripPastTracks__PublishMomentPictures` now defaults to `true`. The replay of a
  **finished** published trip shows, under its rail, the photographs of the moment its clock has
  reached — only those an administrator has put in the public gallery. Before this release the
  replay sent an empty list whatever the trip held.

Both apply to **links already handed out**, not only to links minted afterwards: each is read as a
page is drawn rather than stored on the share, so the first time somebody opens a follow link you
issued months ago on the old build, it carries them. Nothing is re-minted, nothing is revoked, and
nobody is asked.

Neither opens anything about a cave whose coordinates are protected — such a cave cannot be
published at all — and neither sends anything that was not already in the installation's own public
gallery or in the cave's own declarations.

Decide before you upgrade, not after:

- **Keep the old behaviour for the whole installation.** Put
  `SILEXGIS__TripTracking__PublishDepthPlaces=false` and
  `SILEXGIS__TripPastTracks__PublishMomentPictures=false` in `.env` *in the same step as the
  upgrade*, and every published page stays exactly what it was, byte for byte.
- **Take the new behaviour and check what it will say first.** The names come from each cave's own
  declarations (the cave's page, *what its depths mean*) and the photographs from the public gallery
  — both are lists somebody in your club can read before the upgrade and tidy if they would rather
  not have a particular wording or picture in front of strangers.

**If a page outside the application reads these addresses, tell whoever keeps it.** A site that
draws its own list of a cave's places and treats the published list as an override of it will start
receiving real names where it received nothing, and a site that lays photographs out itself will
start receiving them where it received an empty list. That is a change on their side to check, not
on the installation's.

### Five things a published trip can tell, and which of them it tells as installed

A published trip is read by people who hold a link and have no account. Five things it could tell
them each sit behind a setting of their own. **Two are on as installed** — the names a cave gives
its places, and the photographs hung on the moments of a finished trip — because each is what makes
a published page answer the question it was opened with, and because this project's owner was asked
and said they may be published. **Three are off as installed**, because each tells a visitor
something a published page did not say before and whether to say it is your club's decision.

Each is read as a page is drawn, so each applies to links already handed out, in both directions:
switching one on opens it on every link ever issued, and switching one back off takes the thing off
every page again, with nothing to re-issue. None of them opens anything about a cave whose
coordinates are protected — such a cave cannot be published at all.

If you are upgrading from a build in which all five were off, read
"Upgrading across the release that publishes place names and a replay's photographs" just above
before you upgrade: the two that are now on as installed widen what a visitor reads on links you
have already handed out.

| Setting | On, a visitor sees | Never, whichever way it is set |
|---|---|---|
| `SILEXGIS__TripTracking__PublishExpectedReturn` **(off as installed, and off by decision)** | on a trip being followed, one line under "followed since": *Planned out by 17:00* while somebody of the party is underground, and *The plan was to be out by 17:00* once that hour has passed | anything about the trip's overdue callout — its alarm hour, whether it has gone off, when it was last checked; nothing is sent and nobody is alerted |
| `SILEXGIS__TripTracking__PublishDepthPlaces` **(on as installed)** | on a trip being followed and on a finished trip's replay, the name the cave gives a place — *Sala Mare* — over the station somebody was reported at; and, for a page built on the link, the cave's whole list of named places for the survey drawn — places named without a depth included, with their notes and whether each is named on the drawing | a name declared for a station the survey on the page does not hold; a declaration with no name |
| `SILEXGIS__TripTracking__PublishClubs` **(off as installed)** | beside each person named by their own name, on a trip being followed, the list of trips being followed and a finished trip's replay, the names of the caving groups they belong to — so a club's page can count its figures per club from the installation itself | a club beside a caption an administrator typed to keep somebody off the page; any club where names are not published; a person's role in a group, or anything else about the group |
| `SILEXGIS__TripPastTracks__PublishMomentPictures` **(on as installed)** | on a finished trip's replay, under the rail, the photographs of the moment the clock has reached — only those in the public gallery — each labelled with what the page already calls the person it is of | a photograph that is not in the public gallery, or is linked together with something whose position is protected; the uploaded file itself; the note typed when the picture was hung on the trip; anything about a person but their place in the party; any of it on the page of a trip still being followed |
| `SILEXGIS__TripPastTracks__PublishReportWords` **(off as installed)** | on a finished trip's replay, beside each report it already carries, what the party was doing and what was noted with it, as the log holds them | the words of a report whose place is withheld; a note that is a report of its own; anything on the page of a trip still being followed |

The settings table below has the detail of each.

### Upgrading across the release that checks the published-trip settings at start

Seven settings that used to be taken as written are now checked while the application starts,
and a value that cannot mean anything **stops it**, with a line in the API log that names the
setting and says how to write what was probably meant:

- `SILEXGIS__TripTracking__ShareLifetime` — zero or less;
- `SILEXGIS__TripTracking__ShareGraceAfterClose` — negative (`00:00:00` is allowed);
- `SILEXGIS__TripPastTracks__Retention` — zero or less (unset is "no limit");
- the per-minute limits, `SILEXGIS__Auth__RateLimitPerMinute`,
  `SILEXGIS__Qr__RateLimitPerMinute`, `SILEXGIS__TripTracking__PublicRateLimitPerMinute`,
  `SILEXGIS__CalendarFeed__RateLimitPerMinute` and
  `SILEXGIS__SurveyUploads__PublicRateLimitPerMinute` — zero or less.

An installation that never set them, or set them sensibly, sees no difference. One that had such
a value was already not working — links that stopped answering at the midnight their trip ended
or before it, an archive that emptied itself at that same midnight, a server error on every
sign-in — without
anything saying why; after this upgrade its API
container does not come up until the line is corrected. `docker compose logs api` shows the
message.


### Upgrading across the release that can call off a terrain bake

From this release a terrain build can be called off, and a bake that reaches its time limit is
stopped rather than abandoned. Both work by the application leaving a request beside the bake that
the **terrain worker** watches for, and only the new worker image watches for it.

- **Updated with `deploy/server/update.sh` (or `silexgis-update`):** nothing to do — it rebuilds
  every image in `COMPOSE_FILE`, the worker's included, and recreates the containers that changed.
- **Updated by hand:** rebuild and recreate the worker as well as the application:
  `docker compose build terrain-worker && docker compose up -d terrain-worker`.

With the old worker still running, a cancelled or timed-out bake is not stopped: it runs to its own
end, and the build can be run again only once it has. A bake that is running while you update
finishes on the old worker either way; update between bakes if you can.

### Upgrading across the release that keeps the day each survey leg was surveyed

From this release a Survex `.3d` survey keeps, for each leg, the day the file says it was surveyed
— what a Blender bundle shows the caves by when it reveals them *by survey date* —, a Therion `.lox`
that a survey upload compiled takes those days from the `.3d` the same compile wrote, and every survey
model records which version of the reader produced its stations and legs. The update adds an empty
column to the survey legs and a column to the survey models, which it fills in for every survey
that has been read with "an earlier version", because which one read it is not known; no other
stored row changes, and every survey goes on being drawn and measured as before.

Surveys read before the update hold their legs without the days, and a bundle revealed by date
shows such a cave as one with no leg dates: whole on its survey model's date if it has one, else
from the start. Each such survey says **Read by an earlier version** in its cave's list of survey
models. To give them their days, an administrator runs the survey-dates sweep once after the update
(**Run** on *Survey dates* under **Administration → Maintenance**, or
`POST /api/v1/jobs/survey-leg-dates-backfill`; either needs the job-execution right; see
[Maintenance sweeps](user-guide/admin/maintenance.md#survey-dates)). It reads again exactly the
surveys an earlier version read — `.lox` files among them: one a survey upload compiled gains its
days from the `.3d` the same compile wrote, and one uploaded by hand gains none but is then read by
the present version — and each survey goes on answering from its earlier reading until the new one
has replaced it. Nothing has to be uploaded again. How many are left is shown on the sweep's card on
the same page; behind it, `GET /api/v1/jobs/survey-leg-dates-backfill/due` (the job-reading right) answers with
`readByOlderReader`; it reaches 0 once the sweep's readings have all run. The update does not start
the sweep by itself, as no update starts any sweep.

If you ran this sweep on a build of this release from before the reader version was recorded, run it
once more after updating: that earlier form could not tell a survey it had read from one it had not,
so the update counts every survey as read by an earlier version.

### Upgrading across the release that tells phones how a survey file is placed

From this release the server keeps, for each line-plot survey it reads, which point of the file it
placed on the map and the scale of the file's grid, and tells phones both with the survey, so that
they can draw it at its place without a connection. The update adds four empty columns to the survey
models and changes no stored row.

Surveys read before the update do not have these values and say **Read by an earlier version**; a
phone places them only roughly, by the cave's entrance. To fill them in, an administrator runs the
survey-dates sweep once after the update, as described [above](#upgrading-across-the-release-that-keeps-the-day-each-survey-leg-was-surveyed).
Each survey stays in use while it waits, and reaches the phones again by itself once it is read.

### Upgrading across the release that renders flybys on render nodes

The update adds three empty tables (the render nodes, the renders and their films) and changes no
stored row. Nothing renders until an administrator issues a render node and somebody starts its
worker; see [Render nodes](#render-nodes).

### Upgrading across the release that joins surveys to a repository's project

The same release brings checks, stages, extra steps and commands to a repository's pipeline file,
public shares that keep one version, and the comparison of a scan with a survey. The update adds
tables and columns and keeps every stored row; there is nothing to run once by hand. Four things to know:

- **Some public shares answer *not found* until they are confirmed again.** Two kinds, both because
  their files may show a cave that whoever made the share was never asked about: shares of a repository
  on the installation's own git server when another cave is linked to the same repository; and shares
  serving a file that was published while the repository was linked to a cave it is no longer linked to.
  Somebody who may share all those caves presses **Confirm again…** on the repository's *Public sharing*
  panel, and a full administrator then opens the share under **Administration → Builds and queue →
  Public shares**. The addresses stay the same. An installation that never set
  `SILEXGIS__Pipeline__PublicSharing=true` has no shares.
- **The scans worker has to be updated too**, or *Compare with the survey* answers that no processing
  worker that can do it is running on this server. Everything else about scans goes on working. With the
  overlay in `COMPOSE_FILE`, `silexgis-update` rebuilds it with the rest; by hand:
  `docker compose -f docker-compose.yml -f docker-compose.scans.yml up -d --build scans-worker`.
- **Commands of a pipeline file need Linux 6.12 or later**, and are off until you offer an image for them:
  see [Commands of a repository's pipeline file](#commands-of-a-repositorys-pipeline-file-optional). If
  you tried them on an earlier build, build both images again, the application's and the runner's; an
  application and a runner of different releases do not work together.
- **Joining a survey to a repository's project is on** wherever repository builds are. To leave it out,
  set `SILEXGIS__Pipeline__Joins__Enabled=false`.

A repository file that already has `checks`, `stages` or `steps` was refused before this release and is
built after it.

### Upgrading across the release that replaces the migration history with one baseline

The database schema used to be written by a long chain of migrations, about a hundred of them; from
this release it is written by **one baseline migration** (`20261017161527_Baseline`), and later
schema changes are ordinary migrations on top of it. The schema itself does not change, and no row
is touched — what changes is the list of migrations the database records as applied.

A database the old chain built is **moved onto the baseline by itself** the first time the new
version starts, before any migration runs, in one transaction:

- at the old chain's last step (`20261016125428_MapLayerOnSharedLinks`), its migration history is
  replaced by the baseline's;
- at either of the two steps before that (`20261016021043_JobRetryAndProgress`,
  `20261016090838_SavedFilters`), the missing steps are applied first and then the history is
  replaced.

The API log then says *The database's migration history was moved onto 20261017161527_Baseline*,
and nothing else is different. A fresh database simply gets the baseline.

**A database further back than that is refused.** The steps it is missing no longer exist to be run,
so the API does not start, and its log carries one line beginning `migrations.before_baseline` that
names the step the database stands at. The database is left exactly as it was. In practice this
is an installation last updated **before mid-October 2026**; the step the line names is what
decides. Update it in two stages: first to the last revision that still carries the old chain, let
the API start once on it, then to the current one. From the checkout:

```bash
git checkout "$(git log -1 --format=%H -- server/src/SilexGis.Infrastructure/Migrations/20261016125428_MapLayerOnSharedLinks.cs)^"
# build and start as usual, wait until /health/ready answers, then:
git checkout <your branch, e.g. master>
# build and start as usual
```

On the server scripts (`silexgis-update`, `deploy/native/update.mjs`) the first, refused attempt is
harmless: the new version never becomes healthy, the previous build is put back and started again,
and the database was not changed. Run the two stages by hand (`update.mjs --no-pull` builds the
checkout as it stands), then return to the ordinary update.

Three things follow from the same rule:

- **An old backup restores only as far as the build it is started on can carry it.** A dump taken at
  one of the three steps above is moved onto the baseline when this release starts on it; an older
  one is refused in the same way, and is restored into a build from before the baseline and brought
  forward from there.
- **A test installation's data baseline** (`silexgis-baseline`) captured before this release is such a
  dump. Capture a fresh one once the update has run, as after any schema change.
- **The move is part of the migration run at start.** An installation with
  `SILEXGIS__Db__AutoMigrate=false` should start once with it switched back on; applying the
  migrations by another route instead would try to create every table again over a database that
  already has them.

### After upgrading past the hierarchy-write fix: count, then repair, stored ancestry

Every feature stores, beside its containment edges, the list of everything above it and a flag
saying whether anything above it (or itself) is location-protected. Reads trust that flag. Before
the release that fixed it, **naming a feature's parent again while editing its parents** stored the
feature without that parent in its ancestry, so a feature under a protected cave or area could be
stored as unprotected and shown at its exact position to accounts that may not see it. The fix stops
new damage; rows written before it stay wrong until they are rewritten. The background integrity
pass reports them in the log (`ancestor_ids`, `closure`, `protected_effective`) but deliberately
repairs nothing. Three scripts do the counting and the repair. Each prints **numbers only**, and
each runs from `deploy/` against the running stack:

```bash
sh scripts/ancestry-count.sh              # how many features are wrong, and in which stored fact; changes nothing
sh scripts/backup.sh                      # before any repair
sh scripts/ancestry-repair.sh             # dry run: does the repair in a transaction, prints, rolls back
sh scripts/ancestry-repair.sh --apply     # commits, only if the count afterwards is zero
sh scripts/ancestry-count.sh              # should now say 0 wrong
```

- The figure to read first is *shown as unprotected while a protected feature contains them*: those
  are the rows that disclose a position. Any figure above zero is worth repairing.
- The repair rewrites **only the features the count names**, from the containment edges by the same
  rule every ordinary write uses, and of their closure rows only the missing and the extra ones. It
  runs in one serialisable transaction: if somebody edits the hierarchy meanwhile, it fails rather
  than overwriting their change — run it again. If the count afterwards is not zero it rolls back,
  changes nothing and exits 1.
- `sh scripts/centerline-length-count.sh` counts uploaded centrelines whose stored length is longer
  than the passage they trace (an earlier version measured every wall shot of a survey export). It
  changes nothing.
- `sh scripts/centerline-length-repair.sh [--apply]` rewrites those stored lengths in place, each
  measured the way an upload now measures the passage. Only the length column of the centrelines
  the count calls longer or shorter is written: no row is added, removed or moved, centrelines read
  out of a survey model and ones with no stored length are left as they are, and a second run finds
  nothing to do. Without `--apply` it is a dry run in a transaction that is rolled back. Suggested
  order: count, back up (`sh scripts/backup.sh`), dry run, `--apply`, count again (all figures in
  *longer* and *shorter* should be zero). If somebody uploads a centreline while it runs, the commit
  fails rather than overwriting their figure — run it again; it exits 1 when `--apply` committed
  nothing.
- An installation without Docker runs the same commands as arguments to the API, from its install
  directory and with its configuration: `dotnet SilexGis.Api.dll ancestry-count`,
  `… ancestry-repair [--apply]`, `… centerline-length-count`,
  `… centerline-length-repair [--apply]`.

## External login providers

Sign-in with Google, GitHub, or any OpenID Connect provider is optional and off by default —
the login page shows only the password form until you configure a provider. Add one block per
provider to `.env` (they pass straight through to the API):

```
SILEXGIS__Auth__ExternalProviders__0__Name=google
SILEXGIS__Auth__ExternalProviders__0__Type=google
SILEXGIS__Auth__ExternalProviders__0__DisplayName=Google
SILEXGIS__Auth__ExternalProviders__0__ClientId=...
SILEXGIS__Auth__ExternalProviders__0__ClientSecret=...
```

Register this redirect URI with the provider (using the `Name` value):
`<SILEXGIS_PUBLIC_URL>/api/v1/signin-<name>`. Types are `google`, `github`, or `oidc`
(generic — also set `__Authority`). External identities link into local accounts; a new local
account is created on first sign-in only when the provider block sets `__AllowCreate=true`
and the email is verified by the provider. To hide the password form entirely once a provider
is configured, set `SILEXGIS__Auth__ExternalOnly=true`. A provider proves who someone is at the provider and
nothing more: an account with two-factor sign-in switched on is still asked for its code after
signing in through one, exactly as after its password.

A block may carry four more lines, each optional:

| Variable | Default | Meaning |
|---|---|---|
| `SILEXGIS__Auth__ExternalProviders__0__Authority` | — | the issuer's address. Required for `oidc`; for `google` it replaces the built-in issuer; ignored for `github` |
| `SILEXGIS__Auth__ExternalProviders__0__Scopes__0`, then `__1`, … | *(none)* | scopes to ask the provider for beyond the usual ones (`openid`, `profile` and `email` for OpenID Connect), one per line |
| `SILEXGIS__Auth__ExternalProviders__0__AllowCreate` | `false` | create a local account at somebody's first sign-in through this provider when none is linked and none has the same address. Needs an address the provider has verified. Off, the account has to exist already, or the person links the provider from their own account settings |
| `SILEXGIS__Auth__ExternalProviders__0__RequireHttpsMetadata` | `true` | whether the provider's own description of itself must be fetched over HTTPS. Set `false` only for an OpenID Connect provider you host yourself and reach over plain HTTP on a network you trust |

See `deploy/.env.example` for GitHub and generic-OIDC examples.

## Email and SMS

SilexGIS starts and runs with neither configured, but then **nothing is delivered**: confirmation
links, password-reset links and sign-in codes go nowhere. The API log says that a message was due —
the recipient and which message it was — and **never what it said, subject included**, because the text
holds the link or the code and a log is copied into support threads and bundles. The one thing an
installation without mail can still do is open an account: **Invite someone** in the account
register shows the invitation link to the administrator once, to hand over in person. For
everything else (a forgotten password, an address to confirm, a sign-in code), configure one or
both. Everything below is also editable in the app under **Installation settings** (administrators only); what
you save there replaces the values here.

**Email (SMTP).**

```env
SILEXGIS__Mail__Enabled=true
SILEXGIS__Mail__Host=smtp.example.org
SILEXGIS__Mail__Port=587
SILEXGIS__Mail__Security=Auto          # Auto | StartTls | SslOnConnect (465) | None
SILEXGIS__Mail__Username=silexgis@example.org
SILEXGIS__Mail__Password=...
SILEXGIS__Mail__FromAddress=silexgis@example.org
SILEXGIS__Mail__FromName=Cave Register
```

**SMS.** There is no vendor lock-in: you describe the HTTP request your gateway expects, and
`{to}`, `{text}` and `{from}` are substituted in (escaped for the content type, so message text
can contain anything).

```env
SILEXGIS__Sms__Enabled=true
SILEXGIS__Sms__Url=https://gateway.example.org/send
SILEXGIS__Sms__Method=POST
SILEXGIS__Sms__ContentType=application/x-www-form-urlencoded
SILEXGIS__Sms__BodyTemplate=To={to}&From={from}&Body={text}
SILEXGIS__Sms__AuthHeader=Basic <base64 of user:password>
SILEXGIS__Sms__From=+40712345678
```

For Twilio, point `Url` at
`https://api.twilio.com/2010-04-01/Accounts/<ACCOUNT_SID>/Messages.json` and set `AuthHeader` to
`Basic <base64 of ACCOUNT_SID:AUTH_TOKEN>`. For a JSON gateway, set
`ContentType=application/json` and a body such as
`{"to":"{to}","from":"{from}","message":"{text}"}`.

The gateway has to be a service on the internet. An address on the server itself, or on a private,
shared (`100.64.0.0/10`, which tailnets use) or link-local network, is refused when the settings
are saved and again whenever a message is sent, and the gateway's redirects are not followed — so
the settings page cannot be used to reach what only the server can reach. If your gateway really
does run beside the installation, allow it here (the settings page cannot change this):

```env
SILEXGIS__SmsGateway__AllowInternalAddresses=true
```

Moving the mail settings to another host or port, or the SMS settings to another gateway address,
drops the stored mail password or the gateway's authorisation header unless the same save types
it again. After such a save the settings page shows a warning above the section naming the secret
it dropped, and the warning stays until the next save; type the password or header again.

A configured SMS gateway is also what a charging notification channel needs: with
`SILEXGIS__Announcements__PaidChannelsEnabled` on, an announcement to a caving group may be
texted to the members who have confirmed a telephone number, and every such message is charged by
your gateway. `SILEXGIS__Announcements__DailyPaidMessageCap` bounds what one day of it may cost.

**Alarms about an overdue party are outside both settings.** As soon as a gateway is configured,
the alarm is texted to every member it concerns who has confirmed a telephone number and chosen
text messages for it in their own notification settings — whether or not paid announcements are
switched on, and however much was already sent that day. Your gateway charges for each of these
messages. They use up none of the announcements' daily allowance, and
**Administration → Message delivery** shows what they cost today beside it. No other notification is
ever texted.

That bound is counted in **segments**, which is what a gateway bills for, and not in messages. A
text message travels in segments of 160 characters while every character in it is in the plain
Latin alphabet the GSM standard defines; one character outside that alphabet — any Romanian
diacritic, `ă î â ș ț` among them — re-encodes the whole message, and a segment then holds 70.
So the same wording costs one segment in English and two in Romanian at the same length, and a
day's ceiling of a hundred buys an installation whose members read Romanian about half as many
messages as one whose members read English. A longer message costs more again: an announcement
names the club it is about, so a club with a long name is dearer to write to than one with a short
name. Set the ceiling for the language your members actually read.

Use **Installation settings → Send test** in the admin pages to confirm a channel works before anyone
depends on it; a failure is reported with the server's own error message.

**Message wording** is editable per language under **Message texts**. Leave a message alone and
it follows the product; rewrite it and your version is used until you reset it.

## Accounts and permissions

There are no fixed roles. What an account may do is decided by **permission groups** — named
rulesets of allow/deny rules, managed under **Administration → Permission groups** — plus a
per-object *Permissions* tab for one-off grants. The first start seeds a working set:

- **Full Administrators** — membership itself is the grant; the bootstrap admin starts here.
  The application refuses any change that would leave it without a member who can sign in.
- **Administrators** — runs the installation (users, settings pages, audit, jobs) but cannot
  edit permission groups, feature sets or installation secrets.
- **Editors** and **Reviewers** — create/edit content, and read-past-visibility, respectively.
- **All Users** — implicit for every account: the map-layer/taxonomy/tag catalogues, the
  caving-groups and people directories, saving map views, and creating a caving group.

A fresh account is a member of *All Users* only: it can sign in, browse what visibility
settings and share links admit, keep its own saved views and content, and take part in trips —
but it cannot create shared content until somebody adds it to a group that allows that, or until
the installation names groups every new account joins: under **Administration → Installation
settings → Sign-in policy → New accounts**, or with `SILEXGIS__Auth__DefaultPermissionGroups`
(e.g. `editors`), which holds until that page is saved for the first time. The page refuses Full
Administrators, and refuses a group whose rights the person saving does not hold; the variable is
yours and is taken as written, so the log warns at every start if it names Full Administrators.
Every group, including the seeded ones except Full Administrators and All Users,
is editable — rename them, change their rules, or add your own.

**Terrain is a right of its own.** On a freshly seeded installation the *Administrators* group
above receives it automatically, with every action, along with every other domain that is not
permission groups, feature sets or installation secrets — so an account added to Administrators can
already start builds and delete them. Only an installation whose groups were seeded **before** this
feature existed lacks it, because the seeded rules were written when the right did not exist to be
given and seeded groups are not rewritten afterwards; there, nobody but a Full Administrator holds
it until somebody grants it. Grant it — or take it away — like any other, over the *Terrain*
domain: *Read* to see the builds, *Execute* to start one and to choose which one the 3D view draws,
*Delete* to remove one. Naming a directory **on the server** as a source of elevation data is the
one part of it that stays with Full Administrators whatever is granted. See
[Building terrain from the map](#building-terrain-from-the-map).

## Sign-in security

Users choose their own second factor under *Settings → Security*: an authenticator app (scan the
QR code), an emailed code, or a texted code. Recovery codes are issued the first time any of them
is switched on and are always accepted, so nobody is locked out if a channel later becomes
unavailable.

As an administrator you decide what the installation permits, under **Installation settings → Sign-in
policy**:

- **Require a confirmed address to sign in** — off by default. It has no effect until a mail
  server is configured, because otherwise nobody could ever confirm. Existing accounts are not
  affected by upgrading.
- **Which second factors are allowed.** Texted codes are **off by default**: a phone number can be
  moved to another SIM by persuading a mobile operator, which makes SMS the weakest of the three.
- **Code lifetime and the wait between codes.** The wait is counted **per account**, in the
  database, and nobody can reset it by deleting their number and starting again. A wrong code
  counts against the account's ordinary lockout, so a six-digit code cannot be sat and guessed at.
  The **Send a test message** buttons on the mail and SMS pages carry the same per-account wait, so
  a test cannot be looped into a bill.

A member's **telephone number is a sign-in credential**, not a profile field: it can only be changed
through the security page, by returning a code texted to the new number, and one number belongs to
one account. Whether other members can see it is still a profile setting. A **confirmed** number is
also the only address a notification can be texted to, so a member who has never confirmed one is
never reached that way — and a number waiting for its code is nobody's address, only the
destination of the code that proves it.

## Errors people's browsers see

When something goes wrong in a signed-in person's browser — an error the page did not handle, or one
a library reported — the browser sends a short report to this installation's own API, which writes it
into the API log as a warning beginning `Browser error`, with a fingerprint that is the same for every
occurrence of the same fault. Nothing goes anywhere else: there is no outside service and no account.
Read them with `docker compose logs api | grep "Browser error"`; on an installation without Docker,
`journalctl -u silexgis-api | grep "Browser error"`, or the API's log file where it runs as a
Windows service or a plain process.

Only signed-in accounts can report, at most 30 times a minute each and 50 errors at a time; a page
caught in a loop is stopped there rather than filling the log. The page's address is logged without
its query, so a share token or a typed search never reaches the line. The built application ships
its source maps beside the bundle, so a reported line and column can be traced to the source.

## Non-Docker install

Docker Compose stays the recommended path: it is the one with the TLS front, the document converter
and the terrain tile-maker as overlays, and the one most installations run. Installing without
Docker is **supported** as well, and is done by scripts rather than by following steps: everything
under `deploy/native/` is plain Node, needs nothing installed beyond the requirements below, and is
proved on a fresh machine by a workflow of its own every week. **Linux with systemd is the
first-class target**; what Windows gets is set out at the end of this section.

It is the same application with the same settings — every `SILEXGIS__*` variable in the
[Configuration reference](#configuration-reference) applies unchanged — and its backups have the
same form as the Docker path's, so an installation can move between the two.

### What you need

| | |
|---|---|
| **PostgreSQL 15 or later** | with **PostGIS 3.3 or later** (on Debian and Ubuntu, `postgresql-<version>-postgis-3`) and the `unaccent` and `ltree` extensions, which ship with PostgreSQL's contrib modules. The client tools `psql` and `pg_dump` on this machine, of at least the server's major version |
| **.NET 10 SDK** | to publish the API; it includes the ASP.NET Core runtime that runs it. Installed system-wide (`/usr/bin/dotnet` or `/usr/share/dotnet`), not in a home directory, because the service account has to run it |
| **Node.js 24** | to build the web application — `npm ci && npm run build` in `client/`, which declares `node >=24` — and to run the scripts |
| **nginx** | the web server in front; the scripts install its site |
| `tar`, `tzdata`, `git` | backups, time zones (tracking imports and quiet hours look zones up), and the checkout |

On Ubuntu 24.04, for example (the distribution's PostgreSQL is 16; the PostgreSQL project's own
repository has later ones):

```bash
sudo apt-get install postgresql postgresql-contrib postgresql-16-postgis-3 nginx tzdata git
# .NET 10 SDK: the dotnet-sdk-10.0 package, from wherever Microsoft's "Install .NET on Linux"
#   page says your release gets it
# Node 24: from nodejs.org, or the NodeSource repository
```

A server where the database runs on another machine works too: give its address with `--db-host`
and either administrative access (below) or a role and database somebody created for you.

### Install

From a checkout **with its submodules** — the cave-survey readers are one:

```bash
git clone --recurse-submodules https://github.com/apgeo/silexgis.git /opt/silexgis-src
cd /opt/silexgis-src
sudo node deploy/native/install.mjs --public-url https://caves.example.org --admin-email you@example.org
```

Keep that checkout: updates are built from it, and the nightly backup runs the script in it.

The installer, in order:

1. **checks the prerequisites** and reports every missing one at once, each with what to install;
2. **prepares the database.** With administrative access — the local `postgres` account when it
   runs as root on the database's own machine, or `--db-admin-url
   postgres://postgres:…@host:5432/postgres` — it creates the role (`silexgis`), the database it
   owns and the `postgis`, `unaccent` and `ltree` extensions. Without it, give `--db-password` for a
   role and database that already exist; PostGIS must then already be in the database (a superuser
   runs `CREATE EXTENSION postgis;`), since no ordinary role may create it. Either way it then
   connects as the application's role and checks PostgreSQL 15+, PostGIS 3.3+ and the extensions;
3. **creates the service account** `silexgis` and the directories, each owned and protected for
   what writes it;
4. **writes the configuration** to `/etc/silexgis/silexgis.env` (mode 600): the connection string,
   the public address, the first administrator, the data directories. As the Docker installer
   does, it generates the database password and the administrator's password when you give none,
   and prints the administrator's once at the end;
5. **installs the systemd unit** `silexgis-api` and **the nginx site**, both rendered from the
   templates in `deploy/systemd/` and `deploy/nginx/`;
6. **publishes the API and builds the web application**, starts the API — which creates the schema
   and seeds what every installation needs as it starts, the first administrator included — and
   runs the [check](#checking-an-installation);
7. enables a **nightly backup** (a systemd timer at 03:20 keeping 14), and with `--seed-demo` loads
   the demonstration data set.

Sign in at the public address with the administrator's address and password.

**Re-running it converges.** It keeps every password and setting already written, changes only
what an option given on that run names, rebuilds only when the checkout is not what is installed
(or with `--rebuild`), and restarts the API on the configuration in the file.

Where an installation lives, and the options that move it (each can also be set by the
environment variable named in `node deploy/native/install.mjs --help`):

| What | Default (Linux) | Option |
|---|---|---|
| configuration: `silexgis.env`, `install.json` | `/etc/silexgis` | `--config-dir` |
| the published API (`api/`) and web application (`web/`) | `/opt/silexgis` | `--app-dir` |
| uploads (`files/`), keys (`keys/`), terrain (`terrain/`) | `/var/lib/silexgis` | `--data-dir` |
| the API's log in process mode | `/var/log/silexgis` | `--log-dir` |
| backups | `/var/backups/silexgis` | `--backup-dir` |
| the port nginx listens on | `80` | `--http-port` |
| the loopback port the API listens on | `5080` | `--api-port` |

The other scripts find the installation through `/etc/silexgis/install.json`; one installed
elsewhere is named with `--config-dir` (or `SILEXGIS_CONFIG_DIR`) on every command.

### Configuration

`/etc/silexgis/silexgis.env` is what the API reads, through the unit's `EnvironmentFile`. Add any
setting from the [Configuration reference](#configuration-reference) to it under its full name —
`SILEXGIS__Mail__Host=smtp.example.org` — and restart:

```bash
sudo systemctl restart silexgis-api
```

The short names in the Docker path's `deploy/.env` (`SILEXGIS_DB_PASSWORD`, `SILEXGIS_ADMIN_EMAIL`,
…) are read by Docker Compose, not by the application, and mean nothing here. A re-run of the
installer keeps every line of this file and changes only what its options name.

There is no separate command to create the first administrator: the API creates it from
`SILEXGIS__Admin__Email` and `SILEXGIS__Admin__Password` on its first start against an empty
database, which is why the installer asks for the address.

### The web server

The installer renders `deploy/nginx/silexgis.conf` for this installation — host name, port, the
web application's directory, the API's address and the published-terrain directory — writes it to
`/etc/nginx/sites-available/silexgis.conf` (linked into `sites-enabled`; on a distribution without
that layout, `/etc/nginx/conf.d/silexgis.conf`), tests nginx's whole configuration with it, and
reloads. A rendering nginx rejects is taken back out before anything is reloaded. A copy of the
rendering is also kept in `/etc/silexgis/nginx-silexgis.conf`.

**HTTPS.** Run your certificate tool against the site once the installation answers on port 80 —
`sudo certbot --nginx -d caves.example.org` — and make sure `SILEXGIS__PublicUrl` is the `https`
address. A file somebody changed is never overwritten: later installs and updates put their own
rendering beside it as `silexgis.conf.new` for you to compare, the way a package manager treats a
changed configuration file.

Two things to know about the site:

- **One installation per nginx.** The site defines `map` variables and a log format at nginx's top
  level, under fixed names, so a second copy of it beside the first is refused by `nginx -t`. A
  second installation on the same machine is a Docker one, or a copy of the site with those names
  changed by hand.
- **The distribution's default site** stays enabled and keeps answering requests for any other
  name. The SilexGIS site answers its own host name.

Caddy, Apache and IIS are not scripted. The nginx site carries more than proxying — the framing
headers that decide which pages may be embedded elsewhere, the scrubbing that keeps the credential
in a published-trip or file-link address out of the access log, the caching rules and the type for
module scripts — and another web server has to be given each of those by hand. Treat
`deploy/nginx/silexgis.conf` as the specification and `check.mjs` as the test.

### The service

```bash
systemctl status silexgis-api
journalctl -u silexgis-api -f
```

The unit runs the API as the `silexgis` account with the filesystem read-only except the data
directory, listening on `127.0.0.1:5080` only. Change it with `sudo systemctl edit silexgis-api`:
a drop-in survives every re-install, and an edit to the unit file itself is kept the same way the
nginx site's is.

`--service process` runs the API as a plain detached process instead — for a machine with no
service manager: a container, a continuous-integration runner, Windows. Its log is
`/var/log/silexgis/api.log` and its process id is kept in the data directory, so the scripts can
stop and restart it. It does **not** start again after a reboot.

### Updating

```bash
cd /opt/silexgis-src
sudo node deploy/native/update.mjs            # update if the branch has moved
sudo node deploy/native/update.mjs --check    # say whether it has; change nothing
sudo node deploy/native/update.mjs --force    # rebuild and restart at the same commit
sudo node deploy/native/update.mjs --no-pull  # build the checkout as it is, without fetching
```

The same procedure as the Docker path's update script: one update at a time; fetch and
fast-forward the checkout, submodules included; **back up first** (to
`/var/backups/silexgis/<timestamp>/`, keeping as many as the nightly backup timer keeps — the
installer's `--backup-keep`, recorded at install time, default 14; `SILEXGIS_BACKUP_KEEP` overrides
it for one run); build
the new version beside the running one, so a build that fails changes nothing; bring the nginx site
and the unit up to date; switch, start, wait for `/health/ready` (up to
`SILEXGIS_HEALTH_TIMEOUT` seconds, default 300) and run the check. **If the new version is not
healthy, the previous build is put back and started again**, and the message names the backup.

The program directory keeps the build before the running one (`api.previous`, `web.previous`;
after a rollback, the one that failed as `api.failed`, `web.failed`) — budget about 2 GB for it.
The checkout needs about as much again for the build's own output and the client's packages.

The limit is the same as on the Docker path: the database is not rolled back. Migrations run as the
new API starts, so if it got that far, putting the previous build back is not enough — restore the
backup the update took, as the message says.

### Backups and restoring

```bash
sudo node deploy/native/backup.mjs                 # → /var/backups/silexgis/<timestamp>/
sudo node deploy/native/backup.mjs /path/out       # → /path/out/
sudo node deploy/native/backup.mjs --keep 14       # and delete all but the newest 14
```

It writes **the same files the Docker path's `backup.sh` writes**: `db.sql.gz` (a plain
`pg_dump`, made with this machine's `pg_dump` as the application's role), `files.tar.gz` (the
uploads directory) and, when rasters were uploaded through the terrain page,
`terrain-uploads.tar.gz` (the terrain directory's `builds/uploads` folder, the same member path as on
the Docker path, so either path restores the other's) and, when any cave-potential map was computed,
`cave-potential.tar.gz` (`builds/cave-potential`, likewise). The keys and the rest of the terrain are left
out for the reasons given under [Backups](#backups). So is the settings file (`/etc/silexgis/silexgis.env`
on Linux), which holds passwords in the clear: every backup ends by naming it, and you keep a copy of it
yourself. To restore on a new machine, install there first, set again in the new settings file what you
had set in the old one — but keep the new file's database connection, which belongs to the new machine's
database — and then restore. The installer's nightly timer runs this command; see it with
`systemctl list-timers silexgis-backup.timer`.

```bash
sudo node deploy/native/restore.mjs /var/backups/silexgis/<timestamp> --yes
```

It first reads every archive of the backup back in full, and refuses with nothing changed a backup
that does not: a `db.sql.gz` cut short or without `pg_dump`'s closing line, or a `files.tar.gz` or
`terrain-uploads.tar.gz` or `cave-potential.tar.gz` that `tar` cannot list. Then it stops the API, drops and recreates the
database's `public` schema, loads the dump, unpacks the files, hands them to the service account and starts the API again. **It fails on any error in the
load** except the three the Docker restore also lets through (the PostGIS image's `tiger`,
`tiger_data` and `topology` schemas already existing) — and then leaves the files untouched and the
API stopped, so a half-restored database is not mistaken for a working one. The load recreates
PostGIS, which needs administrative access: as root on the database's machine it uses the local
`postgres` account, otherwise give `--db-admin-url` — on Windows always, since there is no local
account to borrow there.

**Moving between the Docker path and this one.** A backup from either restores on the other, with
two conditions. The dump sets every object's owner to the role it was taken from, so the role must
have the same name on both sides (`silexgis` is the default on both). And PostgreSQL must be the
same major version or later on the receiving side: the Docker path runs PostgreSQL 17, whose dumps
set a parameter PostgreSQL 16 does not know, so restoring one into a distribution's PostgreSQL 16
fails on that line — by design, since a restore that fails is the one that reports it.

### Checking an installation

```bash
sudo node deploy/native/check.mjs
sudo node deploy/native/check.mjs --url http://127.0.0.1   # through another address, as the public host
```

Each check prints `ok` or `FAIL <name>: <reason>`, and the command exits non-zero if any failed:
`api-health` (readiness, through the web server), `web-app` (the built application, and its script
served as JavaScript), `module-scripts`, `api-proxy` (`/api` reaches the API rather than the web
application or a gateway error), `sign-in-discovery` (and that it names the address users reach),
`migrations` (every migration the installed build defines is applied), `files-writable` and
`keys-writable` (as the service account). The installer and every update run it; run it yourself
after changing the configuration or the web server.

### Windows

The same scripts run on Windows (PowerShell or `cmd`, as Administrator), with these defaults:
the program under `C:\Program Files\SilexGIS`, data, configuration, logs and backups under
`C:\ProgramData\SilexGIS`, `--service windows-service` when the prompt is elevated (`process`
otherwise) and `--web-server none`. What that covers, and what it does not:

- **Covered:** the prerequisite check (`--pg-bin "C:\Program Files\PostgreSQL\17\bin"` if the client
  tools are not on `PATH`); creating the role, database and extensions with `--db-admin-url`; the
  publish and the build; the directories and the configuration file; `backup.mjs` and `restore.mjs`
  (Windows 10 and later carry the `tar` they use); `check.mjs`. The scripts' unit tests run on
  Windows in continuous integration.
- **Covered: the API as a Windows service.** `--service windows-service` registers it with the
  service manager as `silexgis-api` (`--service-name` to change it), starting automatically after
  boot, under its own virtual account `NT SERVICE\silexgis-api` rather than as the local system.
  That account is given the data and log directories and nothing else; the configuration directory
  is restricted to Administrators and the system, since `silexgis.env` holds the database and
  administrator passwords. The service does not read that file: its settings are copied into the
  service's own registry key (`HKLM\SYSTEM\CurrentControlSet\Services\silexgis-api`,
  `Environment`) on every install and update, so **change settings in `silexgis.env` and run the
  installer again** rather than editing the registry. A service has no console, so the API also
  writes `C:\ProgramData\SilexGIS\logs\api.log` (rolled at 100 MB, ten kept). Stop and start it
  with `sc.exe stop silexgis-api` / `sc.exe start silexgis-api` or the Services console; the
  update script does both itself. Hosting the API in **IIS** with the ASP.NET Core Module instead
  remains possible (the publish output in `api\` carries the `web.config` it needs) and is not
  scripted.
- **Not covered: the web server.** Nothing is installed; the rendered nginx site is left in
  `C:\ProgramData\SilexGIS\config\nginx-silexgis.conf`, ready for nginx for Windows. IIS in front
  needs URL Rewrite and Application Request Routing, and the site's headers and log scrubbing
  rebuilt by hand (see [The web server](#the-web-server)).
- **Not covered: the optional programs.** The terrain-analysis program (WhiteboxTools) is set up by
  hand, in `local` mode and without a sandbox — see
  [Terrain analysis with WhiteboxTools (optional)](#terrain-analysis-with-whiteboxtools-optional).
  Leave its folder under `C:\Program Files`, where the service's account can read and run it but
  not change it.
- **File permissions** are set as described above in `windows-service` mode only; in `process` mode
  the directories inherit ProgramData's, which every local account can read — restrict `config\`
  to Administrators yourself.
- **What is proved, and what is not.** The Linux path is installed, updated, backed up and restored
  on a fresh machine every week. The Windows path has a weekly job of its own (and runs when the
  installer changes) on a hosted Windows runner: it installs the API as the service, checks that it
  is running and answering its health check, takes a backup, updates, restores the backup and
  compares row counts, stops the service through the service manager within thirty seconds and
  starts it again. Because the installer puts no web server in front on Windows, the checks that
  need one (the web application and its module scripts) are reported as skipped and the API is
  asked on its own port. **Not proved:** a web server in front (nginx for Windows or IIS), a
  machine that already runs other software, the service starting by itself after a reboot, and a
  database installed the way an operator would install it — the job initialises a cluster with the
  runner's PostgreSQL and a PostGIS bundle copied onto it.

## Configuration reference

All settings bind from `SILEXGIS__{Section}__{Key}` environment variables. **This table is the
list to read**: `server/src/SilexGis.Api/appsettings.json` carries only the settings whose default
depends on the deployment, and the rest take their defaults from the code, so a key can be entirely
valid and absent from that file. `deploy/.env.example` names the same settings at greater length, with
the reasoning beside each one.

| Variable | Default | Meaning |
|---|---|---|
| `SILEXGIS__Db__ConnectionString` | — | PostgreSQL connection string. It must reach PostgreSQL directly, or through a pooler in session mode: a repository build's step holds a session-level lock for as long as it runs, and a pooler in transaction mode (PgBouncer's `pool_mode = transaction`) can hand two holders one server session, which lets both through the lock |
| `SILEXGIS__Db__AutoMigrate` | `true` | run migrations on start |
| `SILEXGIS__Db__DisableJit` | `false` | `true` switches PostgreSQL's JIT compiler off for every connection the application opens (it is passed as the connection's `-c jit=off` startup option, beside any `Options` already in the connection string). Left `false`, the server's own setting applies; the map's cluster statement switches JIT off for itself either way, and no other route was measured to need it. Set it if the database log or `EXPLAIN ANALYZE` shows wide map or filter questions spending most of their time in `JIT:` compilation — typical on a large register whose access rules make the planner price ordinary questions high |
| `SILEXGIS__PublicUrl` | `http://localhost:8080` | public URL (sign-in redirects derive from it) |
| `SILEXGIS__Admin__Email` | — | first-run administrator: the address it signs in with. The packaged stack sets it from `SILEXGIS_ADMIN_EMAIL` in `.env` |
| `SILEXGIS__Admin__Password` | — | first-run administrator: its password. The packaged stack sets it from `SILEXGIS_ADMIN_PASSWORD` in `.env` |
| `SILEXGIS__Auth__OpenRegistration` | `false` | allow self-registration |
| `SILEXGIS__Auth__ExternalOnly` | `false` | hide the password form when providers exist |
| `SILEXGIS__Auth__AdditionalRedirectUris__0`, then `__1`, `__2`, … | *(none)* | further addresses a sign-in may return to, each written whole — `https://www.club.example.org/auth/callback`. The one under `SILEXGIS__PublicUrl` is registered by itself; an installation also served under a second name needs that name's address listed here, or signing in through it is refused as an invalid redirect |
| `SILEXGIS__Auth__RateLimitPerMinute` | `60` | sign-in, password-reset and token requests one IP address may make per minute. Raise it for an installation whose users share an outbound address |
| `SILEXGIS__Qr__RateLimitPerMinute` | `60` | requests to the printed-cave-code landing address one IP address may make per minute. Its own window rather than the sign-in one, so that a group scanning labels at a cave entrance from behind a single connection cannot spend everyone else's sign-in allowance. **This is abuse and cost control, not a confidentiality control** — a printed code is short and reproducible outside this server, so its space is exhaustible at any rate a person would tolerate; what makes that pointless is that a code which resolves discloses only this installation's own name |
| `SILEXGIS__Proxy__Hops` | `1` | how many reverse proxies stand between a caller and the application, **exactly**. The three per-address limits above and below find the caller by walking `X-Forwarded-For` back this many hops. The packaged stack has one (its web front); the HTTPS overlay has two and sets `2` itself; your own proxy in front of the web service makes two, and you set it — see "Your own proxy" under [Enabling HTTPS](#enabling-https). Too low, and every caller counts as your proxy and shares one allowance; too high, and a caller can write an address of their own into the header |
| `SILEXGIS__Proxy__TrustedNetworks__0`, `__1`, … | loopback and the private ranges | the networks those proxies speak from, in CIDR notation, one per index. Only needed for a proxy on a public address (a CDN, a proxy on another machine). An entry that is not a CIDR block **stops the start** (`proxy.trusted_network_malformed`, naming the index and the entry). **Naming any replaces the built-in list** rather than adding to it, so name the private range your own services speak from too |
| `SILEXGIS__Auth__SpeleoLocRefreshTokenDays` | `45` | how long the SpeleoLoc mobile app may stay offline before a caver has to sign in on it again. The clock restarts at every successful sync, not at sign-in. Values outside 1 to 365 days are brought back inside that range |
| `SILEXGIS__Auth__AccessKeyMaxDays` | `365` | the longest a personal access key may be made to last. A caver makes a key under *Settings › Access keys* and pastes it into a field device (TopoDroid) to send surveys; the form offers 30, 90 and 365 days, capped by this figure, and there is no "never". A key opens only the survey-upload routes, the caver's own profile and the cave search — every other route refuses it — and locking the account, or an administrator's reset of the second factor, stops every key at once; changing or resetting the password stops them only when *Also revoke my access keys* is ticked, and otherwise leaves them working. Values outside 1 to 3650 days are brought back inside that range |
| `SILEXGIS__Auth__SigningCertificatePath` | *(unset)* | a PKCS#12 (`.pfx`) file, private key included, to sign sign-in tokens with. Unset, the API makes one on first start and keeps it in the keys directory as `token-signing.pfx` (owner-readable only), renewing it by itself thirty days before its five years run out and keeping the outgoing one so nobody is signed out. A file of your own is never renewed: the log warns at every start in its last thirty days, and replacing it signs everybody out once |
| `SILEXGIS__Auth__SigningCertificatePassword` | *(unset)* | the password of that file, if it has one |
| `SILEXGIS__Auth__EncryptionCertificatePath` | *(unset)* | the same for the certificate that encrypts the tokens only the server reads (refresh tokens, authorization codes); made and kept as `token-encryption.pfx` when unset |
| `SILEXGIS__Auth__EncryptionCertificatePassword` | *(unset)* | the password of that file, if it has one |
| `SILEXGIS__Sync__PageSizeMax` | `500` | the largest page of rows the mobile sync surface hands back in one response. A phone asks for this figure before it starts and sizes its own requests to it. Values outside 1 to 5000 are brought back inside that range |
| `SILEXGIS__Sync__DefaultPageSize` | `100` | the page a phone gets when it asks the mobile sync surface for one without naming a size. Deliberately well under the ceiling above: a first sync happens on whatever connection a cave's car park has, and a page that has to be retried whole is cheaper to retry small. A value above `SILEXGIS__Sync__PageSizeMax` is served as that maximum rather than refused, because the request it applies to named no size to argue with; values below 1 are brought back to 1 |
| `SILEXGIS__Sync__AllowAdministratorRead` | `false` | lets a full administrator read a sync set belonging to another account — the named selection of caves a caver's phone carries, the club its uploads are created for, its code-generation settings and when it was last edited. Off unless you turn it on: a sync set is the one thing in the installation that says where a particular person goes, so an installation opts into that support ability deliberately rather than inheriting it. It widens **reading one set whose identifier the administrator already knows**, and nothing else — the listing still answers with the caller's own sets so it cannot be used to count anybody's, replacing and deleting a set stay the owner's alone, and no device can download or upload through a set it does not own however privileged the account it is signed in as. The identifier has to come from the caver, their phone or the database — nothing in the web interface shows another account's set identifier, and this setting deliberately adds no way to find one: it answers "what does this set carry?" for somebody already handed the identifier, never "which sets does that caver have?" |
| `SILEXGIS__Sync__UploadRowsMax` | `500` | the most rows one upload batch from a phone may carry. A batch is applied as a unit, so this bounds what a single failed or repeated request costs. Values outside 1 to 5000 are brought back inside that range |
| `SILEXGIS__Sync__DuplicateRadiusMeters` | `50` | how close something already in the registry has to be to a row a phone just created before the answer mentions it. Reporting only — it never refuses a row. `0` turns the report off; values above 5000 are brought back to 5000. The same figure a file import uses, because how close two entrances can be before they are probably one is a property of the karst rather than of the channel |
| `SILEXGIS__Sync__DownloadSettleMilliseconds` | `0` | how long a change waits before a phone's download may hand it over, on top of the wait the server already makes for writes still in flight. A download never hands a phone a position past a change that some unfinished write may still commit behind it: while an upload batch or an import holds its transaction open, changes made after that transaction began wait for it to finish and arrive on the phone's next download. This setting adds a fixed delay for the moment the server cannot see — between a write stamping its change and that write reaching the database — which is normally a few milliseconds but can stretch when the database's connections are all busy. Where the application and the database run on different hosts, it must also cover any difference between their clocks, since changes are stamped by the application's clock and the wait is measured on the database's. `0` keeps today's behaviour, where a phone that downloads straight after an edit receives it. Values outside 0 to 60000 are brought back inside that range |
| `SILEXGIS__Sync__PeopleDirectoryEnabled` | `true` | whether phones are given the people directory — the names a phone offers when one of its own users is matched to a caver — and may send which caver each of their users is. **A default only:** the administrator settings page (section *Sync*) can change it while the application runs, and a saved value wins over this one. Off, the directory answers that the part is switched off, phones are no longer told it is served, and a phone's link of one of its users to a caver is refused; the phone's users themselves are still recorded, so later uploads can still say who on the phone did something. The directory carries names only — never an e-mail address, a telephone number or a roster remark — and needs the right to read people, as the roster does |
| `SILEXGIS__Sync__PeopleDirectoryScope` | `MyGroups` | whom the people directory lists. `MyGroups`: the cavers in any caving group the caller belongs to, and the caller themselves. `Everyone`: the whole roster. A phone can only link its users to somebody it was listed, so this also bounds whom a phone may say its users are. Changeable on the settings page like the switch above |
| `SILEXGIS__Sync__ConvertTripsWithProblems` | `true` | whether a trip recorded on a phone is still made a trip when its places or its people cannot be matched unambiguously — marked as needing attention — rather than left as a recording for somebody to convert by hand. Either way the accounts that may decide about uploads (Write on the upload-review right: on a fresh installation the Administrators group and the full administrators) and the uploader are notified, each only when they may read the trip or cave; changeable on the settings page |
| `SILEXGIS__Sync__StagedUploadRetentionDays` | `7` | how many days file bytes a phone sent ahead of the upload that uses them are kept waiting for it. 1 to 365. Counted from the moment the bytes finished arriving and fixed then: a change applies to files staged after it, not to those already waiting. Bytes no upload has adopted by then are deleted by the hourly upload sweep. Staged bytes count against the sending account's storage quota (and the installation's total) from the moment their transfer opens, by the size it declared, until an upload adopts them or they are swept; size the quota with a week of a phone's photographs in mind. Changeable on the settings page |
| `SILEXGIS__Sync__RejectedHeldBytesRetentionDays` | `30` | how many days the file bytes of a held change are kept once it is decided without them being used — turned down by a reviewer, replaced by a later upload, or accepted but not written — before the hourly upload sweep deletes them. 1 to 365. While a change waits for a reviewer its bytes are kept however long that takes (they count against the sending account's storage quota throughout), so a queue nobody looks at grows; the review queue shows each batch's age. Read when the change is decided: a change of the setting applies to changes decided after it. Changeable on the settings page. A held file import keeps no bytes of its own: the file it was confirmed from stays where it is, under the account that uploaded it, until somebody deletes it |
| `SILEXGIS__SurveyUploads__MaxFileBytes` | `262144000` | the largest single file a field device (TopoDroid) may send in a survey upload, in bytes — 250 MB. A phone's survey archive carries its sketches and photos, so this is well above any survey source. The reverse proxy must let a body this size through: both packaged nginx configurations accept 1 GB, so raising this past that means raising `client_max_body_size` too |
| `SILEXGIS__SurveyUploads__MaxFilesPerUpload` | `64` | the most files one survey upload may declare (the archive, its Therion sources and sketches, and other exports) |
| `SILEXGIS__Scans__MaxUploadBytes` | `4294967296` | the largest point cloud file (`.laz`/`.las`) a survey upload of origin `pointcloud` may send, in bytes — 4 GiB. The reverse proxy must let a body this size through: both packaged nginx configurations accept 1 GB, so using the default in full means raising `client_max_body_size` |
| `SILEXGIS__Scans__MaxRawUploadBytes` | `21474836480` (20 GiB) | the most a raw MANDEYE recording's files may take together; each file is also held to `SILEXGIS__Scans__MaxUploadBytes`. The folder is declared file by file — `lidarNNNN.laz` paired with `imuNNNN.csv`, optionally `lidarNNNN.sn`, `gnssNNNN.gnss`, `.nmea` files and `calibration.json` — and a recording that holds GNSS positions is treated as georeferenced: its files need the exact-location right |
| `SILEXGIS__Scans__MaxRawFiles` | `5000` | the most files a raw MANDEYE recording upload (origin `mandeye`) may declare; a recording writes four or five files per chunk of a few seconds |
| `SILEXGIS__Scans__MaxTotalBytes` | `0` (no separate cap) | the most everything kept for point clouds may take together — uploaded originals (always kept) and every product made from them. Checked beside the installation and account caps when a point-cloud upload opens, as each file arrives, and before each processing step, which is refused before it starts with the missing amount (code `storage.insufficient` for an upload, `survey_pipeline.storage_insufficient` for a run) |
| `SILEXGIS__Scans__ProcessingEnabled` | `false` | whether this installation has a worker that can tile a point cloud. Set by the same deployment that starts the scans worker (see *Point-cloud worker (optional)*); switched on with no worker running, every point-cloud upload fails at the first worker step, saying so, once `PickupSeconds` have passed — the same wait whether the worker never announced itself or announced itself and takes nothing |
| `SILEXGIS__Scans__HandoffRoot` | `data/scans` (the compose stack sets `/data/scans`) | the directory the application and the scans worker leave jobs and answers for each other in. Both sides must name the same directory, on a volume they share, and both compose files already do |
| `SILEXGIS__Scans__HdmappingHandoffRoot` | empty (the compose stack sets `/data/scans-hdmapping`) | the HDMapping worker's own hand-off directory, on a volume only it and the application mount. The steps that worker runs (odometry, export and the exported cloud's check) are left here, and its announcement and default parameters are read from here, so it never sees the tiler's jobs. Empty, both workers share `HandoffRoot` |
| `SILEXGIS__Scans__PickupSeconds` | `300` | how long a job may wait in the hand-off directory before something takes it. Past this the run fails saying no worker is running, rather than waiting for an answer nothing will write |
| `SILEXGIS__Scans__JobTimeoutSeconds` | `14400` | the most one worker step (estimate, thin, tile) may run before it is called off and the run fails. Four hours: tiling was measured at about a minute per 40 million points |
| `SILEXGIS__Scans__RunsAtOnce` | `1` | how many scans are processed at the same time: `1` or `2`, and no other value starts the application. Two never use the same worker together, so `2` helps where the HDMapping worker runs beside the tiler, and needs memory for both at once (see *One scan at a time, or two*). Read at start: a change takes effect when the application is restarted |
| `SILEXGIS__Scans__DisplayWarnPoints` | `50000000` | above this many points, the upload is shown the estimate table and a thinned display copy is suggested |
| `SILEXGIS__Scans__DisplayAdvisePoints` | `200000000` | above this many points, a thinned display copy is strongly advised |
| `SILEXGIS__Scans__WarnTileBytes` | `2147483648` | above this many estimated bytes of tiles (2 GiB), a thinned display copy is suggested whatever the point count |
| `SILEXGIS__Scans__ControlPointWarnMetres` | `0.5` | when a scan is placed by control points, a pair whose scan point lands further than this many metres from its station is flagged as probably paired with the wrong station. Held between 0.01 and 100 |
| `SILEXGIS__Karstnet__Enabled` | `false` | whether this installation runs the karstnet worker, which checks the passage-network figures of every survey read (see *karstnet worker (optional)*). Set together with the overlay that starts the worker. Off, nothing is queued for it and no page mentions it |
| `SILEXGIS__Karstnet__HandoffRoot` | `data/karstnet` (the compose stack sets `/data/karstnet`) | the directory the application and the karstnet worker leave jobs and answers for each other in, on a volume they share; both compose files already name the same one |
| `SILEXGIS__Karstnet__PickupSeconds` | `120` | how long a job may wait for a running worker to take it before it is given up and tried again later. 1 to 3600 |
| `SILEXGIS__Karstnet__JobTimeoutSeconds` | `3600` | the most one job may run before it is stopped; the survey is then listed as one that could not be checked. 5 seconds to 7 days |
| `SILEXGIS__Karstnet__RunBy` | `CaveEditors` | who may ask the worker for a network analysis until an administrator saves a choice in the installation settings: `CaveEditors`, `Administrators` or `CaveReaders` |
| `SILEXGIS__Karstnet__MaxStations` | `100000` | the largest network handed to the worker, in stations. The time some figures take grows with the square of the network, so a larger one is listed as not checked instead |
| `SILEXGIS__SurveyUploads__CaveCreation` | `true` | whether a survey upload that names no cave may make one, named after the survey's title (numbered `(2)`, `(3)`… when a cave the uploader can see already has the name), on the uploader's ordinary right to create caves. `false` refuses such an upload, and the device has to name a cave the account can write to |
| `SILEXGIS__SurveyUploads__DefaultCaveTypeId` | *(unset)* | the cave type a cave made from a survey upload gets when the upload names none. Unset, the installation's ordinary cave type |
| `SILEXGIS__SurveyUploads__DefaultOutputs` | `lox,3d,plan-pdf,extended-pdf` | the outputs a survey upload's processing produces when the upload asks for none, as catalogue names separated by commas. The account's own *always produce* list and the setting below are added to it, never taken away |
| `SILEXGIS__SurveyUploads__AlwaysOutputs` | *(empty)* | outputs every survey upload on this installation produces whatever the upload and the account ask for, as catalogue names separated by commas |
| `SILEXGIS__SurveyUploads__UploadSessionHours` | `24` | how long an opened survey upload waits for its files before it is abandoned. The files that did arrive stay archived. Values outside 1 to 168 hours are brought back inside that range |
| `SILEXGIS__SurveyUploads__MaxUnpackedBytes` | `2147483648` | the most a survey archive from a field device may unpack to, in bytes, counting every entry it declares — its photos included (2 GB). Only the archive's manifest and its survey dump are ever unpacked, and only into memory; an archive declaring more than this, holding more than 10,000 entries, or with an entry that expands past what it declares (the shape of a decompression bomb) is refused as `survey_pipeline.archive_too_large`, and its files stay archived |
| `SILEXGIS__SurveyUploads__KeepArtefactVersions` | `0` | how many versions of each survey keep what their compile produced — the survey models, the drawings and other outputs, and the compiler's log. `0` keeps every version's; `1` keeps only the newest version's, and so on. Older versions' outputs are removed by the periodic sweep (every 30 minutes). What a version was compiled from — the device's archive, its Therion files and the generated configuration — is kept for every version, so a pruned version can be compiled again with *Rerun*. **`1` is how an installation keeps none of the older versions' outputs.** A model that is its cave's current one is never pruned, nor one a trip being tracked is following |
| `SILEXGIS__SurveyUploads__OlderVersionsWarnMegabytes` | `500` | how many megabytes the outputs a survey's older versions still hold may take before the survey's pages warn about it — the cave's *Surveys* card and each upload's status page show the size and name `SILEXGIS__SurveyUploads__KeepArtefactVersions` as the way to keep less. A warning only: nothing is removed because of it. Counted over the current revision of each stored output and log of every version older than the survey's newest. `0` or less never warns |
| `SILEXGIS__SurveyUploads__FirstModelOfCreatedCave` | `true` | whether a cave that a survey upload itself created takes that upload's first model as its shape: the Therion model becomes the cave's current model and the centreline read from it the cave's default, so the new cave is drawn from the survey that made it. Only while the cave has no other model and no centreline; a later version of the survey, or an upload to a cave that already existed, never takes the mark — which survey a cave is drawn from stays somebody's choice on the web. **A default only:** the administrator settings page (tab *Survey uploads*) can change it while the application runs, and a saved value wins over this one. `false`: every upload model waits for somebody to choose it on the web, as models of existing caves always do |
| `SILEXGIS__SurveyUploads__PublicLinks` | `true` | whether a completed survey upload gets a public link to its results — a page showing the survey's title, the cave's name, the run's progress and the files it produced (never the uploaded files, the compiler's log, the party, station names or any coordinate), which anybody holding the address can open without an account, or, for a link made for the *organization*, any account signed in to this installation. Each account can still turn links off for its own uploads in its settings and choose its default audience, and each upload can ask for or refuse its own link. **A cave whose position is protected gets one only when the uploader explicitly acknowledged, for that upload or that link, that its results show where the passages are** — no setting stands in for that; without it there is no link, and an ordinary link stops at once when protection is switched on after it was made, while an acknowledged one keeps opening. `false` makes no new links and stops every link already made from opening, for as long as it is off |
| `SILEXGIS__SurveyUploads__PublicRateLimitPerMinute` | `120` | requests one address may make per minute to public survey-upload pages. A page watching a run reads again every few seconds while it runs, so this is **cost control, not a secret** — the link cannot be guessed. **Checked at start** like the other per-minute limits: zero or less stops the application with a message naming the setting |
| `SILEXGIS__SurveyCompiler__Mode` | `none` | whether and where uploaded surveys are compiled with Therion. `none` compiles nothing: an upload is archived, its archive read, and the run ends saying it was not compiled. `local` runs the `therion` program installed beside the API (a native install, or an image you built with it), inside a bubblewrap sandbox. `service` hands each upload's project to the survey compiler container (see *Survey compiler (optional)*); a service that does not answer fails that run as `survey_pipeline.compiler_unavailable`, which *Rerun* recovers once it is back. Any other value is read as `none` |
| `SILEXGIS__SurveyCompiler__Url` | *(empty)* | the survey compiler service's address in `service` mode. The overlay sets it to `http://therion:3100`; `service` with no address is read as `none` |
| `SILEXGIS__SurveyCompiler__ServiceSecret` | *(empty)*; the installer writes a random one | the secret the API and the survey compiler container share — *read by both*, and the overlay gives both the one value from `.env`, refusing to start without it. The API sends it with every request to the compiler; the compiler answers `401` to any request without it, or with a wrong one, except its health check (`GET /health`, an empty `200`). A compiler with none compiles a project sent as a tar, with a warning at start, refuses every path-mode call, and does not start when path mode is asked for. A compile never sees it. A secret the two sides disagree on fails each run as `survey_pipeline.compiler_unavailable`, and the API log names the setting. Generate one with `openssl rand -hex 32` |
| `SILEXGIS__SurveyCompiler__MaxOutputBytes` | `536870912` | in `service` mode, the most one compile may hand back — its log and every output together (512 MB). A larger answer fails the run rather than being stored. Never below 1 MB |
| `SILEXGIS__SurveyCompiler__TherionPath` | *(empty)* | the Therion program `local` mode runs. Empty, the first `therion` on the search path |
| `SILEXGIS__SurveyCompiler__BwrapPath` | *(empty)* | the bubblewrap program `local` mode starts Therion through. Empty, the first `bwrap` on the search path. The sandbox gives Therion no network, none of the API's environment, the system's programs read-only, and the run's own directory as the only place it can read survey files from or write to — an uploaded survey can otherwise make Therion read any file the API can read, and Therion quotes what it read into a log the uploader is shown |
| `SILEXGIS__SurveyCompiler__LauncherPath` | *(empty)*; the compiler image carries it | the compile launcher, a small program that starts each compile in its own process group with its limits, confines it with Landlock where the kernel offers it (Linux 6.12 or later keeps one compile from signalling another or reaching the network), stops it on time or on request, ends everything it left behind and writes down what the compile used. Empty, the first `silexgis-compile-launch` on the search path; not found, compiles run as before without it, and nothing is measured. Linux only |
| `SILEXGIS__SurveyCompiler__AllowUnsandboxed` | `false` | whether `local` mode may run Therion without the sandbox when bubblewrap is not found. `false` refuses to compile at all (the capabilities say no compiler, and the API log says why); `true` runs Therion directly with the same limits and an emptied environment, and the API log warns at start-up |
| `SILEXGIS__SurveyCompiler__TimeoutSeconds` | `600` | how long one compile may run before it is stopped, as `survey_pipeline.compile_timeout`. Values outside 10 to 7200 seconds are brought back inside that range |
| `SILEXGIS__SurveyCompiler__MaxMemoryBytes` | `4294967296` | the address space one compile may use (4 GB): Therion and the TeX programs it starts for drawings. Never below 256 MB |
| `SILEXGIS__SurveyCompiler__MaxOutputFileBytes` | `1073741824` | the largest single file one compile may write (1 GB). Never below 1 MB |
| `SILEXGIS__SurveyCompiler__MaxConcurrentCompiles` | `1`; the overlay sets the compiler container's number, `2` | how many compiles the API starts at once, for uploads and repository builds together. Held to 1 to 8, and never more than the compiler says it runs at once: a survey compiler container that runs one compile at a time is sent one, and `local` mode runs one unless each compile is kept apart from the others. A compile that finds every turn taken waits for one before its own time limit starts; a repository build waits at most `SILEXGIS__Pipeline__CompileQueueWait`, an upload as long |
| `SILEXGIS__TherionService__MaxConcurrentCompiles` | `1`; the overlay sets `2` | *read by the survey compiler container, not the API* (the overlay passes it through, and gives the API the same number): how many compiles it runs at once; the rest wait their turn. More than one is honoured only where the compile launcher runs them on a kernel whose Landlock keeps compiles apart (Linux 6.12 or later); elsewhere it is held to 1, with a warning in the container's log. Each compile can use up to `SILEXGIS__SurveyCompiler__MaxMemoryBytes`, so raise `SILEXGIS_THERION_MEMORY` with it |
| `SILEXGIS__TherionService__EndLeftoverProcesses` | `false`; the image sets `true` | *read by the survey compiler container, not the API*: whether the service ends every other process it can see whenever no compile is running, so nothing a survey started outlives its compile and reads the next one's files. Set by the image, where every such process is one a compile started; leave it off anywhere else, where it would end the processes of the account that runs the service |
| `SILEXGIS__TherionService__MaxProjectBytes` | `268435456` | *read by the survey compiler container, not the API* (the overlay passes it through): the most one project sent to it may hold, sources and drawings together (256 MB). A larger one is refused, that run fails (as `survey_pipeline.unexpected`), and the API log names the refusal. Never below 1 MB |
| `SILEXGIS__SurveyCompiler__SharedWorkDir` | *(empty)*; the overlay sets `/data/compile-work` | in `service` mode, the directory the API shares with the compiler service (one volume mounted in both containers). A repository build writes its project there and the service compiles it in place, instead of receiving it as a tar — only when the service offers that (its compiles are confined with Landlock) and both sides see the same volume, which the service's `/version` and the directory's `.volume-id` tell. Empty: every project is sent as a tar |
| `SILEXGIS__SurveyCompiler__MaxRunBytes` | `2147483648` | the most a compile's directory may hold while it runs — the project, Therion's working files and every output (2 GB). It is summed every second; a compile past it is stopped and its build or upload fails as having written too much, so one compile cannot fill a disk others share. Never below 64 MB |
| `SILEXGIS__TherionService__PathMode` | `false`; the image sets `true` | *read by the survey compiler container, not the API*: whether it offers to compile a project the API made in the shared volume, in place. Offered only where its compiles are also confined with Landlock and nothing one compile leaves behind can reach the next: either `SILEXGIS__TherionService__EndLeftoverProcesses` is on, or the compile launcher runs them on a kernel whose Landlock keeps compiles apart (Linux 6.12 or later); `/version` says whether it is |
| `SILEXGIS__SurveyCompiler__WorkDir` | *(empty)* | where compile runs are made, one directory per run, deleted when the run ends however it ends. Empty, `survey-work` under `SILEXGIS__Files__Root` — on the volume already sized for files. Do not point it at a memory-backed temporary directory: a run writes the project, Therion's own temporary files and every output |
| `SILEXGIS__Pipeline__Enabled` | `false` | **experimental.** Whether a cave's survey can be built from a git repository holding its Therion project: linked on the cave's *Repository* tab, its branch watched, and each new commit built into a new version of a survey of the cave, compiled by the survey compiler above (without one a build is archived and says it was not compiled). Off, the routes answer not-found and nothing is watched. Linking and building need Write on the cave. The API runs `git`, which the packaged API image carries; a native install needs git 2.43 or later on the search path. A build fetches one commit, never runs anything the repository holds, and refuses a configuration that gives Therion's `system` command or inputs a file outside the repository. A repository's configuration is compiled only by a sandboxed compiler (`local` with bubblewrap, or `service`); with `AllowUnsandboxed` a build is archived and not compiled |
| `SILEXGIS__RepositoryBuilds__CompileEveryCommit` | `false` | whether every commit of a linked repository is compiled and made a new version of its survey, even a commit that changes nothing a build reads. A build first lists the files its Therion configuration reaches and compiles only when one of them, the build's settings or the compiler has changed; `false` lets a commit that changes only a README or a photo reuse the version an earlier commit made. `true` compiles every commit — for a repository whose survey a program outside Therion changes in ways the list cannot see; one link can also ask for that on its own. **A default only:** the administrator settings page (tab *Repository builds*) can change it while the application runs, and a saved value wins over this one |
| `SILEXGIS__Pipeline__PollInterval` | `00:10:00` | how often watched branches are looked at (hours:minutes:seconds). `00:00:00` watches nothing: builds are then only started by hand |
| `SILEXGIS__Pipeline__GitTimeout` | `00:05:00` | how long one call to `git` may take before it is stopped, as `pipeline.git_timeout` |
| `SILEXGIS__Pipeline__MaxRepositoryBytes` | `268435456` | the most one commit's files may hold (256 MB), checked on the fetched repository and again while it is unpacked; a larger one fails as `pipeline.repository_too_large` |
| `SILEXGIS__Pipeline__MaxRepositoryFiles` | `20000` | the most files one commit may hold |
| `SILEXGIS__Pipeline__AllowLocalRepositories` | `false` | whether a repository may be named by a `file:///` path on the API's machine as well as by an `https://` address. On, whoever may link a repository to a cave can have the API read any repository its account can read: for a mirror kept beside the API |
| `SILEXGIS__Pipeline__AllowPrivateAddresses` | `false` | whether an `https://` address may name a host on the API's own networks — loopback, private, link-local and shared (carrier-grade and tailnet) ranges, checked on the address the name resolves to. Off, a build cannot be used to look into the network the server sits in; switch it on for a git server on the same network. Redirects are never followed |
| `SILEXGIS__Pipeline__DefaultScale` | `500` | the scale drawings are made at when a linked repository names none, as 1 to this |
| `SILEXGIS__Pipeline__WorkDir` | *(empty)* | where a build's steps get their folders while they run; empty for `pipeline-work` under the file store's root. Each step's folders are deleted when it ends |
| `SILEXGIS__Pipeline__StorePath` | *(empty)* | where the files a build's steps make are kept, by their content hash, so a file made twice is stored once; empty for `pipeline-store` under the file store's root. Files no kept build names any more are deleted a day after they were last used |
| `SILEXGIS__Pipeline__StoreMinFreeBytes` | `2147483648` | a step is not started while the disk of the store has less free space than this (2 GB). The build then queues a clean-up at once — one that removes stored files no build names any more after `SILEXGIS__Pipeline__StoreUrgentGrace` instead of a day — and its step is tried again after 30 seconds and after two minutes; still short on the last try, it fails as `pipeline.store_full` |
| `SILEXGIS__Pipeline__StoreUrgentGrace` | `01:00:00` | how long a clean-up queued because free space ran short keeps a stored file no build names any more: one last written or used more than this long ago may be removed. Never under ten minutes. The daily clean-up keeps such a file for a day |
| `SILEXGIS__Pipeline__MaxStepLogBytes` | `8388608` | the most log one step keeps (8 MB); what it writes after that is cut, and the log says where |
| `SILEXGIS__Pipeline__KeepRuns` | `50` | how many ended builds each linked repository keeps; older ones are deleted once a day with their steps, logs and the files only they named. Never fewer than `SILEXGIS__Pipeline__KeepNewestRuns`. **A default only**, as are the next three: the administrator settings page (tab *Repository builds*) changes them while the application runs, and saved values win over these |
| `SILEXGIS__Pipeline__KeepNewestRuns` | `3` | how many of a repository's newest ended builds no limit removes, held to 1 to 20. A repository whose newest builds alone are over its space limit stops building, and each build it is asked for fails as `pipeline.project_store_full` |
| `SILEXGIS__Pipeline__ProjectStoreMaxBytes` | `5368709120` | the most space one repository's builds may take (5 GB), counted over the distinct stored files their rows name; `0` for no limit. Checked before a build's first step: the repository's oldest ended builds are removed until it fits, and only when that is not enough is the build refused, as `pipeline.project_store_full`. A build that has started is never stopped by it |
| `SILEXGIS__Pipeline__StoreMaxBytes` | `21474836480` | the most space all repositories' builds may take together (20 GB), counted the same way, a file two repositories name once; `0` for no limit. Handled as the per-repository limit, over every repository's oldest ended builds; refused as `pipeline.store_full`. Full administrators are told each time a build is refused by it or by the per-repository limit. It is separate from `SILEXGIS__Files__MaxTotalStoreBytes`: the build store is not in the file store |
| `SILEXGIS__Pipeline__CancelGrace` | `00:00:15` | how long a step asked to stop is given to stop before the build stops waiting for it (hours:minutes:seconds) |
| `SILEXGIS__Pipeline__StepWorkers` | `2` | how many build steps the API runs at once, each worker one step at a time; held to 1 to 8. One linked repository still builds one commit at a time, so two workers are two repositories building side by side. A step another worker is already running — a job handed on from a worker thought lost — waits for it rather than running beside it. Compiles are bounded apart from this, by `SILEXGIS__SurveyCompiler__MaxConcurrentCompiles`: a worker whose compile waits for a turn is busy meanwhile. A step that waits for a build worker, or runs on one, keeps none of these busy, up to sixteen such steps |
| `SILEXGIS__Pipeline__CompileQueueWait` | `00:10:00` | how long a build's compile, and an upload's, waits for a free compiler before giving up for now (hours:minutes:seconds). A build's step is then tried again by the queue, and fails as `pipeline.compiler_busy` when it has no attempt left; an upload fails as `survey_pipeline.compiler_unavailable`, which *Rerun* recovers. Each such wait spends one of a step's three attempts, which is why it is minutes and not hours |
| `SILEXGIS__Pipeline__MaxTargets` | `8` | the most targets one linked repository's definition may name, held to 1 to 16. A definition with more is refused when it is saved and when it is read from the repository's file |
| `SILEXGIS__Pipeline__ShellImages__0__Name`, `SILEXGIS__Pipeline__ShellImages__0__Image`, `SILEXGIS__Pipeline__ShellImages__0__WorkDir` | none | an image the commands of a repository's pipeline file may run in: what the file calls it, the image by its digest (`name@sha256:…`; a tag is not accepted), and the folder shared with its runner. More under `__1__` and so on. Set by `docker-compose.shell.yml`; see *Commands of a repository's pipeline file*. With none, no repository runs a command |
| `SILEXGIS__Pipeline__PublishEveryBuildOffered` | `false` | whether a linked repository may be set to publish every successful build to its caves with nobody looking. Off, the choice is not offered and a link already set so waits at its next release, paused, until somebody publishes it by hand or chooses another mode. Off by default because it publishes commits nobody approved |
| `SILEXGIS__Pipeline__PublicSharing` | `false` | whether published build files of linked repositories may be shared through public addresses at all — a page of a repository's chosen files, following the newest publication or kept at one version, downloadable by anybody who has the address. Off, every such address answers not found, no share can be made, changed or opened, and the repository card shows nothing of sharing; shares already made are kept and open again when it is switched back on, unless they were withdrawn. **Off by default because a disclosure cannot be undone.** Only this setting switches it on: nobody inside the application can. Even on, a share opens only after a full administrator has looked at it, and for a repository bound to a cave whose location is protected only when a person who may see exactly where the cave is, and may share it, confirmed that cave for that one share |
| `SILEXGIS__Pipeline__PublicSharingRateLimitPerMinute` | `120` | requests a minute from one client address to a share's page. Zero or less stops the application at start |
| `SILEXGIS__Pipeline__PublicSharingFileRateLimitPerMinute` | `600` | requests a minute from one client address to a share's files, counted apart from the page: a download manager or a PDF reader fetching one file in ranges sends many requests for it. Zero or less stops the application at start |
| `SILEXGIS__Pipeline__PublicSharingMaxConcurrentDownloads` | `8` | how many public files are being sent at once, for the whole installation, held to 1 to 64; one more is told to come back later |
| `SILEXGIS__Pipeline__PublicSharingMaxConcurrentDownloadsPerAddress` | `2` | how many of those one client address may hold at once, held to 1 to the installation's number; one more from that address is told to come back later, so one visitor who opens downloads and never reads them cannot take every place. Behind a proxy it counts the client address the `SILEXGIS__Proxy__…` settings recover; a proxy they do not trust makes every visitor the proxy's one address, and then two downloads at once for everybody, as the page and file rate limits do |
| `SILEXGIS__Pipeline__PublicSharingMaxDownloadSeconds` | `1800` | the longest one public file may take to be sent, in seconds, held to 1 to 86400 (a day). A reader slower than that is cut off and the place it held is given back; a download manager resumes the file with a range. Raise it for large models read over slow connections |
| `SILEXGIS__Pipeline__PublicSharingMaxArchiveMegabytes` | `1024` | the most the files of one share may come to, in megabytes, for its page to offer all of them as one zip, held to 0 to 4000; `0` offers none. Above it each file is downloaded by itself. The zip is sent as it is read, with nothing assembled on the disk, and counts as one download: of the numbers of downloads at once, of a minute's requests, and of the longest time one may take, so raise that time together with this for readers on slow connections |
| `SILEXGIS__Pipeline__PublicSharingMaxLifetimeDays` | `0` | the longest a share may stay open, in days; `0` for no maximum, the maker then chooses an end date or none. Judged at every read as well: lowering it closes shares older than the new maximum |
| `SILEXGIS__Pipeline__Joins__Enabled` | `true` | whether a survey may be joined to the Therion project of a linked repository. It writes nothing to a repository: it prepares the changed files, tries them as a build that makes no version, and gives them to download. Off as well wherever repository builds are off |
| `SILEXGIS__Pipeline__Joins__KeepDays` | `7` | how many days a prepared join is kept after its last change, held to 1 to 90; then it is removed with its files and its trial builds |
| `SILEXGIS__Pipeline__Joins__MaxOpenPerPerson` | `3` | how many joins one person may have open, held to 1 to 50 |
| `SILEXGIS__Pipeline__Joins__MaxOpenPerProject` | `10` | how many joins may be open on one linked repository, held to 1 to 200 |
| `SILEXGIS__Pipeline__Joins__PrepareTimeoutSeconds` | `120` | how long reading the repository's files and the survey may take, in seconds, held to 5 to 3600. The fetch itself is bounded by `SILEXGIS__Pipeline__GitTimeout` |
| `SILEXGIS__Pipeline__Joins__CheckTimeoutSeconds` | `60` | how long one check of a join may take, in seconds, held to 5 to 3600 |
| `SILEXGIS__Pipeline__Joins__MaxWords` | `2000000` | how many words the project and the survey may have together to be read for a join, a file that is read twice counted twice, held to 10000 to 20000000. A shot is about six words, so the default is about 330,000 shots. A reading is refused with a reason of its own unless the application may still take about 0.7 GB of memory for each million words; raise the two times above together with this |
| `SILEXGIS__Pipeline__WebhookPollSeconds` | `15` | how often messages to outside addresses (webhooks an administrator defined, told when a linked repository's build ends or a release is published) are sent, in seconds. Zero or less sends none and records no event. The messages are outbound `https` requests from the API; an installation whose outbound traffic is closed sends none, and their deliveries end as given up |
| `SILEXGIS__Pipeline__WebhookTimeoutSeconds` | `10` | how long one attempt to send such a message may take, in seconds, held to 1 to 60 |
| `SILEXGIS__Pipeline__WebhookKeepDays` | `30` | how long ended events and their deliveries are kept for the administrators' page, in days, held to 1 to 365 |
| `SILEXGIS__Pipeline__WebhookAllowInternalAddresses` | `false` | **development and tests only**: lets a message go over plain `http` and to an address inside the server's own networks. The API log warns at start when it is on |
| `SILEXGIS__Pipeline__GitServer__Enabled` | `false` | **experimental.** Whether this installation has a git server of its own, started by `deploy/docker-compose.git.yml`, which sets this. Off, nothing about it is offered or reached, and every route about it but the two that say so answers `git_server.not_enabled`. Switched on, people make git accounts and tokens under *Settings → Git access* and a link can have its repository made there |
| `SILEXGIS__Pipeline__GitServer__InternalUrl` | `http://git:3000` | where the API reaches the git server, on the network the two share. Checked at start when the git server is enabled: an `http` or `https` address |
| `SILEXGIS__Pipeline__GitServer__PublicUrl` | *(empty)* | where people reach the git server: the base of every clone address. Required when the git server is enabled, and `https` unless its host is this machine |
| `SILEXGIS__Pipeline__GitServer__Organization` | `silexgis` | the one organisation on the git server that hosted repositories live in |
| `SILEXGIS__Pipeline__GitServer__ServiceUser` | `silexgis-service` | the git server account the application administers it with |
| `SILEXGIS__Pipeline__GitServer__ServicePassword` | *(empty)* | that account's password. Required when the git server is enabled: the application does not start without it. Never logged, and never given to a git process |
| `SILEXGIS__Pipeline__GitServer__NoReplyDomain` | `users.git.invalid` | the domain of the addresses the application gives the git accounts it makes, which receive no mail |
| `SILEXGIS__Pipeline__GitServer__SyncInterval` | `00:05:00` | how often the git server is brought in line with who may read and push what (hours:minutes:seconds); one minute at least. Full administrators are told when the last good run is older than three of these |
| `SILEXGIS__Pipeline__GitServer__MaxServerBytes` | `21474836480` | the most the git server as a whole may hold (20 GB). The git server counts its quota against the organisation that owns the repositories, so this bounds the server, not one person |
| `SILEXGIS__Pipeline__GitServer__TokenDefaultDays` | `365` | how long a git token lasts when its maker names no lifetime; at most `SILEXGIS__Pipeline__GitServer__TokenMaxDays` |
| `SILEXGIS__Pipeline__GitServer__TokenMaxDays` | `365` | the longest a git token may last, 1 to 365 days; the application deletes it on the git server when its day comes, since the git server's tokens carry no date |
| `SILEXGIS__Pipeline__GitServer__MaxTokensPerAccount` | `10` | how many git tokens one person may hold at once |
| `SILEXGIS__Pipeline__GitServer__MaxRepositoriesPerAccount` | `20` | how many repositories one person may make on the git server; archived ones count until a full administrator deletes them |
| `SILEXGIS__Pipeline__Workers__Enabled` | `false` | whether a compile of a linked repository's build may run on another machine: a build worker an administrator let in, which calls this server, downloads the commit and sends back what it compiled. Off, nothing is offered to anybody, and the routes a worker calls answer that they are not there. A repository says where its cave is, so a worker receives only what the account it is tied to could download itself |
| `SILEXGIS__Pipeline__Workers__Prefer` | `local` | which side runs a compile both could run: `local`, this server's own compiler, a worker only where there is none; `workers`, a worker that may receive the repository and has room for it now, this server where there is none or none took it within half a minute. A worker marked as started on demand is waited for as long as `SILEXGIS__Pipeline__Workers__OfferWait` says |
| `SILEXGIS__Pipeline__Workers__LeaseSeconds` | `60` | how long a step stays with its worker without a word from it, in seconds, 20 to 600; after that it is taken back and tried again |
| `SILEXGIS__Pipeline__Workers__HeartbeatSeconds` | `10` | how often a worker is told to report, in seconds: 2, to a third of `SILEXGIS__Pipeline__Workers__LeaseSeconds` |
| `SILEXGIS__Pipeline__Workers__ClaimHoldSeconds` | `20` | how long a worker's request for work may be held open while there is none, in seconds, 0 to 50. Keep it under the time a proxy in front of the application lets a request be silent, usually 60 |
| `SILEXGIS__Pipeline__Workers__OfferWait` | `00:10:00` | how long one attempt of a step waits for a worker (hours:minutes:seconds), 30 seconds to 2 hours. A step this server can compile itself waits half a minute at most, unless the only worker with room for it is one started on demand |
| `SILEXGIS__Pipeline__Workers__OnlineSeconds` | `90` | how recent a worker's last call makes it one that is there, in seconds, 30 to 3600 |
| `SILEXGIS__Pipeline__Workers__TransferAllowance` | `00:05:00` | what a compile's time limit gains on a worker for its downloads and uploads (hours:minutes:seconds), up to an hour. Each value of this group is checked at start, workers on or off: one outside its bounds stops the application with a message naming the setting |
| `SILEXGIS__Worker__Server` | *(empty)*, required | *read by a build worker's program, not the API*, as is every setting of this group: the address of the installation it works for, `https://…`. An `http` address is refused unless the server is the same machine or `SILEXGIS__Worker__AllowInsecureServer` is on |
| `SILEXGIS__Worker__TokenFile` | `/run/secrets/silexgis_worker_token` | a file that holds the token the worker was issued, and nothing else |
| `SILEXGIS__Worker__Token` | *(empty)* | the token itself, for a launcher that can only pass variables. The file wins where there is one. Never give the token to the container that compiles |
| `SILEXGIS__Worker__WorkDir` | `/work/tasks` | where the worker puts the files of the step it runs; removed when the step ends. Several workers of one machine may share it |
| `SILEXGIS__Worker__Capabilities` | `therion` | what the worker offers to do, names with commas between them |
| `SILEXGIS__Worker__AllowInsecureServer` | `false` | allows an `http` address of another machine. The token and every survey then travel in clear: only for a worker on the server's own internal network |
| `SILEXGIS__Worker__AliveFile` | `/run/worker/alive` | a file touched whenever the server has answered the worker, for a health check that reads its age. Empty for none. A worker also reads this table's `SILEXGIS__SurveyCompiler__*` settings, `SILEXGIS__Pipeline__MaxRepositoryBytes`, `SILEXGIS__Pipeline__MaxRepositoryFiles` and `SILEXGIS__Pipeline__CompileQueueWait`, as the API does: give it the server's own values, because a build larger or longer than the worker's limits is not offered to it. `silexgis-worker check` prints what the worker has and whether it would be offered work |
| `SILEXGIS__Analysis__Whitebox__Mode` | `none` | whether and where WhiteboxTools runs the terrain analyses that need it (see *Terrain analysis with WhiteboxTools (optional)*). `none` runs nothing: those analyses are listed as not available. `local` starts the `whitebox_tools` program installed beside the API, inside a bubblewrap sandbox. `service` hands each run to the analysis container; a service that does not answer fails that run as not available, and the job queue tries it again. **Checked at start:** any other value stops the application with a message naming the setting |
| `SILEXGIS__Analysis__Whitebox__Url` | *(empty)* | the analysis service's address in `service` mode. The overlay sets it to `http://whitebox:3200`. **Checked at start:** `service` without an `http` or `https` address stops the application |
| `SILEXGIS__Analysis__Whitebox__WhiteboxPath` | *(empty)* | the WhiteboxTools program `local` mode runs. Empty, the first `whitebox_tools` on the search path. Its folder (which holds the program's `settings.json`) is made visible to the sandbox read-only |
| `SILEXGIS__Analysis__Whitebox__BwrapPath` | *(empty)* | the bubblewrap program `local` mode starts WhiteboxTools through. Empty, the first `bwrap` on the search path |
| `SILEXGIS__Analysis__Whitebox__AllowUnsandboxed` | `false` | whether `local` mode may run WhiteboxTools without the sandbox when bubblewrap is not found. `false` makes the analyses unavailable (the API log says why); `true` runs the program directly with the same limits and an emptied environment, and the API log warns at start-up. Windows has no bubblewrap and needs `true` |
| `SILEXGIS__Analysis__Whitebox__TimeoutSeconds` | `1800` | how long one run may take before it is stopped. **Checked at start:** outside 10 to 21600 seconds stops the application |
| `SILEXGIS__Analysis__Whitebox__MaxMemoryBytes` | `4294967296` | the address space one run may use (4 GB). Size it against the memory the server is guaranteed, not the total it reports; in the analysis container keep `SILEXGIS_WHITEBOX_MEMORY` above it. Never below 256 MB |
| `SILEXGIS__Analysis__Whitebox__MaxOutputFileBytes` | `2147483648` | the largest single file one run may write (2 GB). A larger output is removed and the run fails. Never below 1 MB |
| `SILEXGIS__Analysis__Whitebox__MaxOutputBytes` | `4294967296` | the most the outputs of one run may hold together (4 GB) — in `service` mode also the most one answer may carry. More fails the run rather than being stored. Never below 1 MB |
| `SILEXGIS__WhiteboxService__MaxConcurrentRuns` | `1` | *read by the analysis container, not the API* (the overlay passes it through): how many runs it makes at once; the rest wait their turn. Raise `SILEXGIS_WHITEBOX_MEMORY` with it |
| `SILEXGIS__WhiteboxService__MaxInputBytes` | `2147483648` | *read by the analysis container, not the API* (the overlay passes it through): the most the inputs of one run may hold (2 GB). A larger run is refused. Never below 1 MB |
| `SILEXGIS__TripTracking__PublishRealNames` | `true` | whether a **published** trip names the party for real. On by default, and the one setting here that defaults to showing something: a club publishes a trip so that families and friends can watch a party come out, and a page that will not say which person is still underground does not answer the question it was opened for. Set it to `false` and every published page in this installation goes back to naming nobody — each person appears as their place in the party ("Caver 2") and the page says nothing else about who they are. It applies as each page is read rather than being stored on a share, so it moves links already handed out in both directions: turning it off closes the disclosure on every live link with nothing to re-issue, and turning it on — which is what upgrading from a build before this setting existed does — opens it on links minted when the page named nobody. An installation with follow links in circulation should decide in the same step as the upgrade; see "Upgrading across the release that names the party on published trips" above. Two things it does not decide. An administrator can give one person a name of their own for a trip's page, and that name is what the page shows whichever way this is set — which is how somebody who does not want to appear is kept off a public page without the club turning names off for everybody. And a cave whose coordinates are protected still cannot be published at all, whatever this says. Note that where a club has also allowed its own website to embed the page, that site is told the party the same way |
| `SILEXGIS__TripTracking__PublishExpectedReturn` | `false` | whether a **published** trip says the hour its party planned to be out by. **Off by decision, not by oversight:** the question "may a published page show the hour a party planned to be out?" was put to this project's owner, who answered no, so this default is deliberate, is not waiting to be flipped, and should not be "corrected" to `true` by a later change on the assumption that somebody forgot it. The setting stays because it is how an installation whose own answer differs — or a later change of mind — gets it without new code. Off unless you turn it on: it tells people without an account something about the party's plan that a published page does not otherwise say, and whether your club wants that said in public is yours to decide. Set it to `true` and the page of a trip that is being followed gains one line under "followed since" — "planned out by 17:00" — for as long as somebody of that party is still underground; once the hour has passed the line says so in the same calm words and nothing more. It is the hour typed into the trip as "expected back", and only that: the alarm hour of the trip's overdue callout, whether that callout has gone off or been stood down, and anything else about it are never published, and switching this on sends nothing and alerts nobody. An hour that is not later than the moment the watch was started is left out, because it belongs to an earlier outing of the same trip record. Finished trips never show it — not in the list of past trips and not in a replay. Like the setting above it is read as each page is drawn, so it applies to links already handed out, in both directions |
| `SILEXGIS__TripTracking__PublishClubs` | `false` | whether a **published** trip says which caving groups each person named on it belongs to. Off unless you turn it on: whom somebody caves with is a fact about them no published page said before, and whether people without an account read it is yours to decide. Set it to `true` and each person named by their own name carries the names of their caving groups, in alphabetical order, on a trip being followed, on the list of trips being followed and on a finished trip's replay — what a club's journal page needs to count its figures per club without keeping a list of its own. Never beside a caption (that is how somebody is kept off a public page, and their club beside it would point at them), never where `PublishRealNames` is off, and nothing about a person's role in a group. Read as each page is drawn, so a person who joins or leaves a group is shown so on the next read, and it applies to links already handed out, in both directions |
| `SILEXGIS__TripTracking__PublishDepthPlaces` | `true` | whether a **published** trip's page is told the names a cave has given its places — the depths it has declared and the stations it has named without a depth. **On unless you switch it off:** a visitor told that the party is at `p.g.7` learns nothing, and a visitor told that `p.g.7` is the foot of the big pitch knows where the party is, so a page that has the names and will not show them does not answer the question it was opened for. Those names are nonetheless words your club typed for its own members — what it calls a pitch, where it camps — so set it to `false` if you would rather keep them to your members, and a published page goes back to showing the station alone and sending nothing at all under that name (never an empty list, so that a page keeping names of its own is not told to replace them with nothing). On, a published page shows a declared name beside the station it belongs to, with the station under it, on a trip that is being followed and on a finished trip's replay. Only declarations that have a name are sent, and only those whose station is in the survey that page draws — a name declared against an older survey whose stations have since been renamed is left out rather than shown beside nothing — at most 200 per cave, the depths shallowest first and then the places named without a depth in the order they were declared, each with the short note written beside it and whether it is named on the drawing. The station and its depth are already in the survey file a published page hands over; the name, the note and that mark are what this adds. It opens nothing about a cave whose coordinates are protected, which cannot be published at all whichever way this is set. Read as each page is drawn, so it applies to links already handed out, in both directions |
| `SILEXGIS__TripTracking__OfferSiblingWatch` | `true` | whether a **published** trip's page offers its reader the other parties of the same cave that are being followed at the same moment, and lets them watch one. **On unless you switch it off:** a cave with two parties in it at once is what a published page is least able to answer without this — somebody holding one link reads one party's standing and has no way of learning the other party exists, let alone that it is out. The list is read only once a reader presses for it, and it says of each party no more than the page already says of the one its own link is about. Set it to `false` and a published page offers no such control and asks for no second party at all: the list is never read on a visitor's behalf and the page carries exactly the trip its link was published for, as these pages did before the control existed. The address that answers that list goes with it — it refuses everyone, as an address nobody published does, and is refused before any link is looked up — so a holder of the link cannot read the cave's other parties either. Nothing else a link opens is affected: the page, the cave's past trips and a replay answer as they did |
| `SILEXGIS__TripTracking__OfferLanguageChoice` | `true` | whether a **published** trip's page offers its reader the choice between Romanian and English, and honours a language named in its address (`?lang=ro`, `?lang=en`). **On unless you switch it off:** one published page is read by your own members and by the families of whoever is visiting, and a page with no way to change its language serves whichever of them the installation was set up for and nobody else. The reader's press is remembered for published pages only and is written into the address, so the page can be passed on the way it was seen. Set it to `false` and no such control is drawn, a language in an address is ignored, and every published page is in the language the installation opens in. **One screen keeps the choice, by necessity:** a page whose link opens nothing — taken back, lapsed, a cave since protected — never receives this installation's answer, because the one response that carries it is the response that was refused; such a page therefore still draws the button and still honours `?lang=`, which is deliberate, since its single sentence is the one a reader most needs to be able to read. It decides nothing about the signed-in application, where the language is each account's own choice |
| `SILEXGIS__TripTracking__TellReadersNothingChanged` | `true` | whether a **published** read may answer a reader that already holds the answer by saying so (an `ETag`, and `304 Not Modified` to a reader that sends it back) instead of sending the answer again. **On unless you switch it off:** a page watching a party underground asks the same question every few seconds for hours while the answer changes only when somebody reports, so this is what keeps a family's phone usable on a cave-mouth connection and keeps a link printed in an article from costing a survey's worth of reading per reader per minute. Set it to `false` and no published answer carries that mark, no read is ever answered with "nothing changed", and every read is answered in full and marked as kept by nobody — which is the setting for an installation sitting behind a cache it does not control. It covers all four published addresses together |
| `SILEXGIS__TripTracking__ShareLifetime` | `14.00:00:00` | how long a follow link goes on working, counted from the end of the trip's last day rather than from when the link was made — so one number means the same for an afternoon and for a three-week camp. A backstop: closing the watch ends a link long before this on nearly every trip, and this covers the watch nobody closes. Lengthen it for a long expedition. Written `d.hh:mm:ss`. **Checked at start**: zero or less stops the application with a message naming this setting, because links would otherwise stop at the very midnight their trip ends, or before it, and read "not found" to a family still waiting. There is no value for "never" — write a long period |
| `SILEXGIS__TripTracking__ShareGraceAfterClose` | `00:00:00` | how long a published page keeps answering after the watch is closed, so the people who followed the party can read on that page that everybody is out. **None by default:** the moment the watch is closed the trip leaves the "being followed now" list and is among the cave's past trips, which the same link opens. Set a period (`2.00:00:00` is two days) to keep the followed page up for that long first — during it the trip is *not* among the past trips and cannot be replayed from a published page. Never past the lifetime above; a negative value stops the application at start. With the archive of past trips switched off and no period here, a link answers nothing once its watch is closed |
| `SILEXGIS__TripTracking__QuietAfter` | `03:00:00` | after how long without any report somebody **underground** is marked "no word for over 3 h" on the coordinator's tracking tab, as `[d.]hh:mm:ss`. It is a mark for the signed-in people running the watch and nothing else: nothing is sent, no alarm is raised or stood down, the trip's overdue callout is not involved, and no published page says anything about it. Only while the watch is running, never for somebody who is out or was never heard from. `00:00:00` switches the mark off; a negative value is read the same way. Write it in exactly that form, as for the two durations above: a bare number is read as **days** (`3` is three days, which in practice switches the mark off), and a value that is not a duration at all (`3h`) stops the application starting, with a line that names this setting — as it does for `ShareLifetime`, `ShareGraceAfterClose` and `SiblingWindowAfterLapse` |
| `SILEXGIS__TripTracking__FollowedListSize` | `20` | how many trips of the same cave the "being followed now" list on a published page carries. Held to `50` whatever is set here. The page says whether there are more and never how many, because how much a club is doing at this moment is itself something the page should not announce |
| `SILEXGIS__TripTracking__SiblingWindowAfterLapse` | *(unset: no limit)* | how long after its own trip is over a published link goes on listing **who is being followed in the same cave now**, counted from the end of that trip's last day, as `d.hh:mm:ss` (`90.00:00:00` is ninety days). A link is made for one trip and lives in an article; once that trip is over it still opens the cave's past trips and, beside them, the parties underground at this moment — which is what lets one article show a whole camp. Unset, it does so for as long as the trip stays among the past trips, so an article from years ago still names tonight's party. Set, an old link stops listing current parties after that time and **keeps its past trips**: the "being followed now" address then answers what an unknown link answers while the past-trip addresses go on answering. A link whose own party is still being followed is never affected. `00:00:00` is allowed and ends the list with the trip's last day; **checked at start**, a negative value stops the application with a message naming this setting |
| `SILEXGIS__TripTracking__PublicRateLimitPerMinute` | `120` | requests one address may make per minute, across all four published-trip addresses together. They answer visitors with no account and live in articles that crawlers read, so this is **cost control, not a secret** — the link cannot be guessed — and setting it low only stops your own club reading a page at once. Raise it if many readers share one connection. **Checked at start**, like the other three per-minute limits in this table: zero or less stops the application with a message naming the setting. There is no value for "no limit" — write a large number |
| `SILEXGIS__TripPastTracks__Enabled` | `true` | whether a published link also opens its cave's **past trips** — the finished trips of that cave somebody published — as a list to pick from and a replay. `false` makes the past-trip addresses answer exactly what an unknown link answers, for every link ever handed out, and also stops a link whose own trip is over from listing who is in the cave now (to stop only that, and keep the past trips, see `SILEXGIS__TripTracking__SiblingWindowAfterLapse`). A link whose own party is still underground is unaffected |
| `SILEXGIS__TripPastTracks__Retention` | *(unset: no limit)* | how long a finished trip stays among its cave's past trips, counted from the end of its last day, as `d.hh:mm:ss` (`365.00:00:00` is a year). Unset keeps a club's published history readable indefinitely; setting it also ends, after that time, an old link's view of who is in the cave now. To end that view sooner **without** ageing the past trips out, use `SILEXGIS__TripTracking__SiblingWindowAfterLapse` above. **Checked at start**: zero or less stops the application — leave it unset for no limit, and use `SILEXGIS__TripPastTracks__Enabled=false` to switch past trips off |
| `SILEXGIS__TripPastTracks__ListSize` | `50` | how many past trips one list carries, newest first. Held to `200` whatever is set here, so a link in an article is never the cheapest way to read a club's whole register; the page says there are older ones and never how many |
| `SILEXGIS__TripPastTracks__PublishMomentPictures` | `true` | whether the replay of a **finished** published trip comes with the photographs hung on its moments. **On unless you switch it off:** a replay is a club's account of what happened in the cave, and the pictures taken while it happened are most of that account. A photograph hung on a moment is nonetheless usually a photograph of somebody at a time, and putting it in the public gallery was a decision about the picture rather than about showing it beside a person's place in a party at the minute it was taken — so set it to `false` if you read that decision narrowly, and a replay goes back to carrying an empty list of photographs whatever the trip holds. On, a replay shows, under its rail, the photographs of the moment the clock has reached. Only photographs an administrator has put in the **public gallery** are sent, and only through the same checks a photograph hung on a station of a published survey passes: a photograph linked together with anything whose position is protected is left out, and the address handed out opens a reduced rendering, never the uploaded file. Which photographs hang on a trip's moments is decided by the accounts that may **edit that trip**: an account that can only read it cannot put one there, by the trip's own page or by a link made elsewhere. A photograph about one person is sent with that person's **number in the party** — the one the page already shows them by, so the page says "Caver 2" or the name it already publishes for that place — and never with anything else about them; a photograph about somebody since taken off the trip is sent as a picture of the moment and of nobody. The caption is the gallery's (failing that the photograph's title); the note typed beside a picture when it was hung on the trip is **not** published. A moment outside the stretch the replay runs over is left out; at most 12 photographs per moment and 200 per trip, from the 200 most recently hung groups. The page of a trip that is still being followed never carries these, and neither list does. It opens nothing about a cave whose coordinates are protected, which cannot be published at all whichever way this is set. Read as each replay is opened, so it applies to links already handed out, in both directions; a replay that carries photographs is read again every few minutes while it is open, so that their short-lived addresses stay good |
| `SILEXGIS__TripPastTracks__PublishReportWords` | `false` | whether the replay of a **finished** published trip says, of each report, what the party was doing and what was noted with it. Off unless you turn it on: a note is free text a coordinator typed about a person, for the people running the trip — whether people without an account read it is yours to decide. A report whose place is withheld carries neither text. Read as each replay is opened, so it applies to links already handed out |
| `SILEXGIS__TripPastTracks__OfferMomentLinks` | `true` | whether a replay of a **finished** published trip offers an address that opens it again at the moment on screen, and honours such a moment when a link gives it one (`at=`, `play=`). **On unless you switch it off:** what somebody wants to pass on about a replay is a moment of it — "this is where they turned back" — and without this the only thing they can send is the trip, leaving whoever opens it to find the moment again by hand. Set it to `false` and no such address is offered and a moment in an address is ignored: the link opens the replay at its beginning, stopped, as a link that named no moment always has. Which past trip to replay, and which team or person to keep the camera on, are not part of this — they are how the archive itself is linked to |
| `SILEXGIS__TripPastTracks__CompactReplayBarInFrame` | `true` | whether a replay's controls split into a single line, with the rest on a sheet opened from it, when the page is drawn inside a frame too small for the whole strip. **On unless you switch it off:** the frame a club's article gives this page is often the width of a phone, and the whole strip in that width either takes the height the drawing needed or wraps into something nobody can press. Set it to `false` and every frame gets the whole strip, as every frame did before the split existed. The controls are the same ones either way; this decides only how they are laid out in a small frame |
| `SILEXGIS__SpeleoLocDev__Allow` | `false` | permits `seed-speleoloc-dev` on a host that is not in development. That command creates a login, so it is refused without this |
| `SILEXGIS__SpeleoLocDev__MemberPassword` | `dev-member-pass-1` | the password `member@dev.local` is created with. The default is printed in this guide, so set your own if you allow the command at all |
| `SILEXGIS__TestData__Allowed` | `true` | whether this deployment offers the **test-data generator**: a page for full administrators (*Administration → Test data*) that fills the database with invented but realistic caves, entrances and areas — and, as it grows, people, trips, documents and files — and removes them again. `false` hides the page, refuses its routes as if they did not exist, and refuses the `generate-test-data` command |
| `SILEXGIS__TestData__Enabled` | `true` | the administrators' half of the generator's switch. **A default only:** the administrator settings page (tab *Test data*) changes it while the application runs, and a saved value wins over this one. The generator works only while this and `Allowed` are both on |
| `SILEXGIS__TestData__MaxCaves` | `20000` | the most caves one run may ask for on this deployment (never more than 50,000) |
| `SILEXGIS__MapSymbols__EntranceSymbol` | `shape:cave` | the marker cave entrances are drawn with on the map, in the 3D view and on shared map links: a symbol file shipped in `client/public/feature_symbols` (`osm_cave.svg`, `qgis_poi_cave.svg`, …) or a drawn shape — `shape:` followed by `circle`, `dot`, `ring`, `square`, `triangle`, `diamond`, `star`, `cross` or `cave`, optionally with a colour as six lower-case hex digits (`shape:triangle:146262`). **A default only:** the administrator settings page (tab *Map symbols*) chooses it from the whole library with a preview while the application runs, and a saved value wins over this one. A value that is not a well-formed symbol is ignored in favour of the default |
| `SILEXGIS__MapSymbols__ApproximateEntranceSymbol` | `shape:cave:d46b08` | the marker of a protected entrance shown only approximately (snapped to the protection grid for a reader without exact view). Same values and the same rules as the line above; choose something a reader can tell from it — a drawn shape is also given a dashed outline here |
| `SILEXGIS__ActivityLog__Profile` | `Basic` | which set of switches the activity log starts from: `Off`, `Basic` (sign-ins, changes, exports, refused attempts, app names), `Standard` (adds background jobs, browser errors, pages opened, sensitive reads, network addresses), `Full` (adds anonymous visits, search words, browser and device details) or `Custom` (each switch below, nothing else). **A default only:** a value saved by an administrator wins |
| `SILEXGIS__ActivityLog__SignIns` | *(the profile's)* | record sign-ins, sign-outs, failed attempts and lockouts |
| `SILEXGIS__ActivityLog__ChangingActions` | *(the profile's)* | record one row per call that changes something, which opens into the change history |
| `SILEXGIS__ActivityLog__Exports` | *(the profile's)* | record exports and downloads |
| `SILEXGIS__ActivityLog__RefusedAttempts` | *(the profile's)* | record calls refused for lack of permission or for asking too often |
| `SILEXGIS__ActivityLog__BackgroundJobs` | *(the profile's)* | record background jobs once they are over: who queued them, what, how long, done or failed; a scheduled pass that found nothing to do is left out |
| `SILEXGIS__ActivityLog__BrowserErrors` | *(the profile's)* | record errors in signed-in browsers |
| `SILEXGIS__ActivityLog__PagesOpened` | *(the profile's)* | record the pages signed-in accounts open |
| `SILEXGIS__ActivityLog__SensitiveReads` | *(the profile's)* | record reads on a named list: an exact position of a protected cave, the audit page, who-read-this lists |
| `SILEXGIS__ActivityLog__AnonymousVisits` | *(the profile's)* | record public and shared pages opened by visitors, by the link's short handle and never its token; one network address is told apart into 20 visitors per ten minutes, and any beyond that are kept as one |
| `SILEXGIS__ActivityLog__SearchWords` | *(the profile's)* | keep the words a signed-in account searched or filtered for, once they stopped changing (200 characters at most) |
| `SILEXGIS__ActivityLog__NetworkAddress` | *(the profile's)* | keep the network address a request came from (the change history keeps its own, whatever this says) |
| `SILEXGIS__ActivityLog__BrowserDetails` | *(the profile's)* | keep the browser, its version, the operating system and the kind of device |
| `SILEXGIS__ActivityLog__AppVersion` | *(the profile's)* | keep the name and version of a phone app that sends them |
| `SILEXGIS__ActivityLog__SendToCollector` | `false` | also hand each row to the telemetry collector (`SILEXGIS__Telemetry__…`); never part of a profile, since the rows name people |
| `SILEXGIS__ActivityLog__KeepSignInsDays` | `365` | days sign-in rows are kept (1–3650) |
| `SILEXGIS__ActivityLog__KeepActionsDays` | `365` | days rows of changes and refused attempts are kept (1–3650) |
| `SILEXGIS__ActivityLog__KeepExportsDays` | `365` | days export and sensitive-read rows are kept (1–3650) |
| `SILEXGIS__ActivityLog__KeepJobsDays` | `365` | days background-job rows are kept (1–3650) |
| `SILEXGIS__ActivityLog__KeepErrorsDays` | `365` | days browser-error rows are kept (1–3650) |
| `SILEXGIS__ActivityLog__KeepPagesDays` | `365` | days page and search rows are kept (1–3650) |
| `SILEXGIS__ActivityLog__KeepVisitsDays` | `365` | days anonymous-visit rows are kept (1–3650) |
| `SILEXGIS__ActivityLog__RefreshSeconds` | `30` | how often each node rereads the switches an administrator saved, so a change made on one node reaches the others; the node it was saved on follows it at once. `0` reads them only at start-up, which is enough for an installation of one node |
| `SILEXGIS__TestLogins__Enabled` | `false` | seeds three demo accounts (full administrator, editor, viewer) and prints their credentials on the sign-in page for anyone who reaches it. For throwaway test installations only — see "Running a test installation" above |
| `SILEXGIS__TestLogins__Password` | `test-login-pass-1` | the one password all three demo accounts share. A change is applied to existing accounts at the next start, so the page never advertises a credential that does not work |
| `SILEXGIS__TestLogins__AllowOnRealData` | `false` | with the test logins switched on, the installation refuses to start when its database holds an account other than the bootstrap administrator and the built-in development accounts, or a cave, trip or document owned by such an account — so an environment file copied from a test host cannot publish an administrator password on a real one. `true` says that is known and wanted |
| `SILEXGIS__Mail__Enabled` / `__Host` / `__Port` | `false` / — / `587` | SMTP server; unset means messages go to the log |
| `SILEXGIS__Mail__Security` | `Auto` | `Auto`, `StartTls`, `SslOnConnect` (465) or `None` |
| `SILEXGIS__Mail__FromAddress` / `__FromName` | — / `SilexGIS` | sender of every message |
| `SILEXGIS__Mail__Username` | — | the account the SMTP server is signed in to with; unset sends without signing in |
| `SILEXGIS__Mail__Password` | — | that account's password. Kept on the server; the settings page never sends it back to a browser |
| `SILEXGIS__Mail__ReplyTo` | — | where replies go, when that is not the sender address |
| `SILEXGIS__Mail__TimeoutSeconds` | `30` | how long one conversation with the SMTP server may take |
| `SILEXGIS__Mail__AcceptInvalidCertificate` | `false` | accept a server certificate that does not validate — for relaying through an internal server with a self-signed certificate. It removes the only protection against somebody intercepting the credentials above, so leave it off wherever the certificate can be made valid |
| `SILEXGIS__Sms__Enabled` / `__Url` | `false` / — | SMS gateway endpoint |
| `SILEXGIS__Sms__BodyTemplate` | `To={to}&From={from}&Body={text}` | request body; `{to}`, `{text}`, `{from}` are escaped for the content type |
| `SILEXGIS__Sms__Method` / `__ContentType` | `POST` / `application/x-www-form-urlencoded` | the request the gateway expects (see *Email and SMS*) |
| `SILEXGIS__Sms__AuthHeader` | — | the whole `Authorization` value sent with every request. Accepted, never shown again |
| `SILEXGIS__Sms__Headers__<name>` | — | any other header the gateway needs, one setting per header, e.g. `SILEXGIS__Sms__Headers__X-Api-Key` |
| `SILEXGIS__Sms__From` | — | the sender id or number, substituted as `{from}` |
| `SILEXGIS__Sms__TimeoutSeconds` | `15` | how long one request to the gateway may take |
| `SILEXGIS__Security__RequireConfirmedEmail` | `false` | refuse sign-in until confirmed (inert with no mail server) |
| `SILEXGIS__Security__SmsTwoFactorEnabled` | `false` | allow texted codes as a second factor |
| `SILEXGIS__Security__TwoFactorCodeLifetimeMinutes` | `5` | how long a delivered code stays valid |
| `SILEXGIS__Security__TwoFactorResendIntervalSeconds` | `60` | the wait between two requests for a delivered code, counted per account |
| `SILEXGIS__Security__AuthenticatorTwoFactorEnabled` / `SILEXGIS__Security__EmailTwoFactorEnabled` | `true` / `true` | allow an authenticator app, and emailed codes, as a second factor |
| `SILEXGIS__Security__SendConfirmationOnRegistration` | `true` | send a confirmation message when an account is created. Every `Security` setting is also editable under **Administration → Installation settings → Sign-in policy**, which replaces these values once saved |
| `SILEXGIS__Protection__RevealProtectedAssociations` | `false` | show a caller without exact-location rights that a document is attached to a position-protected cave. The document itself is served either way; only the pairing is affected, and switching this on never reveals a position — a photo carrying its own capture point stays unpaired regardless |
| `SILEXGIS__Protection__KeepLocationInPhotoFiles` | `true` | hand the stored original of a photo — with the GPS fix, XMP packet and IPTC place names inside it — to a reader who may be told where it was taken. Switched off, every reader is handed the same full-size picture rewritten without that location data (camera, lens and exposure details stay). Either way a reader who may *not* be told where a photo was taken gets the rewritten copy and never the stored file; videos, sound recordings and pictures in formats this application cannot rewrite (anything but JPEG, PNG and WebP) are not handed to such a reader at all, only their previews. That holds whether or not a position was ever read out of the file: a position cleared by hand, or one a phone wrote into a video, is still inside the bytes. **Switched off, the same goes for every reader**: no video, sound recording or picture in one of those other formats is handed to anybody as a file — the owner, administrators and the uploader included — only its previews where there are any, unless `SILEXGIS__Protection__ServeUnstrippableOriginalsToLocationReaders` is on. Documents (PDFs, text, spreadsheets) are not affected by either setting. The stored upload is never changed: the rewritten copy is a cache under `nolocation/` in the file store, made the first time somebody asks for it, as large as the original at most — **in the worst case photo storage nearly doubles** — and safe to delete, since it is made again on the next request. The position recorded beside a photo is governed by the location rules either way. Also editable in **Admin → Installation settings → Location protection** |
| `SILEXGIS__Protection__ServeUnstrippableOriginalsToLocationReaders` | `false` | matters only while `SILEXGIS__Protection__KeepLocationInPhotoFiles` is off. Videos, sound recordings and pictures in formats this application cannot rewrite (anything but JPEG, PNG and WebP) have no copy without their location, so with that switch off nobody is handed them as files. Switched on, a reader who **may** be told where such a file was taken is handed it as stored, location included; a reader who may not is never handed it, whatever this says. Rewritable pictures still go to everyone without their location while the location switch is off. Also editable in **Admin → Installation settings → Location protection** |
| `SILEXGIS__Protection__DescribeLocationFreeCopies` | `false` | tell the SpeleoLoc app the size and SHA-256 of a photo it will receive without its location, beside the download address (`POST /api/v1/sync/files/links`). The copy is made there and then for every such photo the request names — up to 200 rewrites in one request, so those requests get slower, and each copy takes its place in the `nolocation/` cache as soon as it is asked for rather than when it is downloaded. Off, the app is told no size for those photos and checks a download against its length. The phone's photo catalogue never quotes these numbers either way; photos handed over as stored are described there. Also editable in **Admin → Installation settings → Location protection** |
| `SILEXGIS__Access__LocationGridMeters` | `5000` | the size, in metres, of the grid a protected cave's position is coarsened to for somebody who may not see where it is exactly. A smaller number gives more of the position away to everybody at once, so lower it only as a decision, never as tuning |
| `SILEXGIS__Spatial__WorkingSrid` | `32635` (UTM zone 35 north on WGS 84) | the EPSG code of the projected coordinate system distances in metres are computed in — how deep a passage lies under the surface, how close two caves come. Set the UTM zone your area lies in (`32634` for western Romania). **Checked at start**: a code that cannot be resolved stops the application with a message naming this setting |
| `SILEXGIS__Protection__CalendarFeedEnabled` | `false` | let members create secret calendar addresses that a phone or desktop calendar polls without signing in. A feed carries only the titles, dates and links of what that member is on — never a place or a position — and is read through the member's own permissions on every poll. Switching it off again stops every address already handed out. Also editable in **Admin → Installation settings → Location protection** |
| `SILEXGIS__CalendarFeed__RateLimitPerMinute` | `20` | polls one calendar address may make per minute. Keyed on the address, not the caller, because calendar services poll from shared addresses; a calendar application polls every few minutes, so the default is far above any real use |
| `SILEXGIS__Notifications__PollSeconds` | `15` | how often queued notifications are sent; **0 switches sending off entirely, and queued messages keep accumulating** |
| `SILEXGIS__Notifications__DigestHourUtc` | `7` | the hour (UTC) at which daily summaries go out |
| `SILEXGIS__Notifications__RetentionDays` | `365` | how long a notification stays readable in the recipient's list before it is deleted — read or unread alike, and whether or not an email ever went out for it. Values of zero or less are ignored in favour of the default, so a mistyped setting cannot empty the list. This one is also editable in **Admin → Installation settings → Notifications**; a window saved there replaces this value, and an installation that never opens that page keeps whatever is set here |
| `SILEXGIS__Notifications__QuietHoursFrom` | *(empty)* | the wall-clock time, `HH:mm`, at which nothing more may be sent to a member until the window closes. Read in each member's own time zone, so it means the same hour of their night whatever the season. Quiet hours are off unless **both** ends are given; a value that cannot be read as `HH:mm` counts as not given, so a typo leaves sending exactly as it was rather than holding messages back at an hour nobody chose |
| `SILEXGIS__Notifications__QuietHoursTo` | *(empty)* | the wall-clock time the window closes. Earlier than the opening time for the ordinary window that runs across midnight, such as `22:00` to `07:00`. A window whose two ends are equal is ignored rather than read as "every hour", which would silence an account permanently. Messages held by the window become due the moment it closes; the notification itself is in the member's list the whole time, because a list interrupts nobody. Warnings a member may not switch off — about their own account, or a party overdue underground — ignore the window entirely |
| `SILEXGIS__Notifications__TimeZone` | `UTC` | the installation's own IANA zone: whose night is used for a member who has never told the installation theirs (a member's own zone is stored the first time their browser reports it), and whose calendar day decides which occurrences of a repeating event have already happened when the rest of the run is called off |
| `SILEXGIS__Notifications__AnnouncementFanOutLimit` | `50` | how many people an announcement to a caving group may be written to inside the request that sends it. A roster larger than this is recorded once and handed out by a background pass moments later, so a large club does not turn one click into a slow request holding a write transaction open. The number is budgeted from what a caving club is rather than measured — a local club runs to a few dozen, a national federation to several hundred — so raise it if your largest roster is bigger and sending still feels instant |
| `SILEXGIS__Jobs__PollSeconds` | `2` | how often the background workers look for queued work — imports, conversions, readings, sweeps. **0 switches background work off entirely, and queued jobs keep accumulating** |
| `SILEXGIS__Jobs__LeaseSeconds` | `120` | how long a running job stays its worker's without the worker renewing its claim. A job whose claim runs out was lost — the process died under it, or its outcome could not be saved — and is taken back: queued again, or failed once it has had three attempts, so a job that keeps bringing the application down stops doing so on its third start. After a restart, a job the old process was running is picked up again within this plus the sweep interval. Shorter means a lost job resumes sooner; too short, and a busy machine that is late renewing hands a live job to a second runner |
| `SILEXGIS__Jobs__HeartbeatSeconds` | `30` | how often a running job's claim is renewed. A value of zero or less, or more than half the lease, is replaced by a third of the lease, so a renewal can be missed once without the job being taken away |
| `SILEXGIS__Jobs__SweepSeconds` | `60` | how often each worker looks for jobs whose claim has run out, besides once at start. Zero or less means at start only, but for scans: a scan's run whose claim has run out holds up the others, so they are looked for at least every 60 seconds whatever this says |
| `SILEXGIS__Announcements__PaidChannelsEnabled` | `false` | whether an announcement to a caving group may go out by a channel that charges for every message. Off, so an installation opts into spending money rather than inheriting it — and while it is off such a channel is not merely hidden: no member can choose it, no preference for it resolves to anything, and no outbound copy on it is created. Also editable in **Admin → Installation settings → Notifications**; what is saved there replaces this value. The charging channel is the **text message**, so switching this on can put real messages on a real bill: it additionally needs the `SILEXGIS__Sms__*` settings (or **Admin → Installation settings → SMS**) pointing at a working gateway. It is about announcements to a caving group only: alarms about an overdue party do not depend on it and are texted wherever a gateway is configured. A member is texted only if they have confirmed a telephone number on their own security page and chosen text messages for that kind of notification |
| `SILEXGIS__Announcements__DailyPaidMessageCap` | `100` | how much this installation will send in a day on a charging channel before it refuses, counted in the **segments** a gateway bills for rather than in messages — one Romanian diacritic makes a message cost two of them, so this buys a Romanian installation about half as many messages as an English one. Counted over what is already committed today, including copies still waiting to go out, because money committed is money spent. An announcement that has been accepted and not yet handed out is charged what its wording was weighed at when it was accepted — the club's own name in it, in whichever language costs most — so a long club name is projected as the expensive thing it is; anything else queued without being weighed is charged a floor of two segments apiece until it is sent. Values of zero or less are ignored in favour of the default — the switch above is how an installation sends none. Alarms about an overdue party are neither counted here nor stopped by it. Also editable in **Admin → Installation settings → Notifications** |
| `SILEXGIS__Telemetry__OtlpEndpoint` | *(empty)* | the OpenTelemetry collector the application sends traces, metrics and logs to — `http://collector:4317` for gRPC, the base address `http://collector:4318` for HTTP (the per-signal paths are added). Empty turns telemetry off; an address that is not `http://` or `https://` stops the start. See [Telemetry](#telemetry-optional) |
| `SILEXGIS__Telemetry__OtlpProtocol` | `Grpc` | `Grpc` or `HttpProtobuf`, whichever the collector speaks |
| `SILEXGIS__Telemetry__OtlpHeaders` | *(empty)* | headers sent with every export, as `name=value` pairs separated by commas — for a collector that wants a key, e.g. `x-otlp-api-key=…`. Anything that is not such a list stops the start (the message does not repeat it) |
| `SILEXGIS__Telemetry__ServiceName` | `silexgis-api` | the `service.name` every signal carries; give two installations that send to one collector each their own |
| `SILEXGIS__Telemetry__ExportLogs` | `true` | `false` keeps log events on the console only, for a collector that already reads the container's output; traces and metrics are sent either way |
| `SILEXGIS__About__InstanceName` | `SilexGIS` | name used in the messages this installation sends and in the header of photo pages seen without an account |
| `SILEXGIS__About__SourceUrl` | `https://github.com/apgeo/silexgis` | where the source code of what this installation runs can be had; the **About** page links to it. An installation running a modified copy must point this at its own source — that is what section 13 of the licence asks of whoever offers a modified version over a network |
| `SILEXGIS__Interface__PanelDefaults` | `{}` | the arrangement of panels a person starts from until they choose their own, as the browser client's own preferences document (JSON). A default, never a policy: it fills in what somebody has not chosen and never overrides what they have. `{}` means the built-in arrangement; the document's keys belong to the client and change with it, so copy one the client wrote rather than composing it by hand. What is saved through the application replaces this |
| `SILEXGIS__Auth__DefaultPermissionGroups` | *(empty)* | comma-separated permission-group slugs (e.g. `editors`) every new account joins: at registration, at a first external sign-in, or when an administrator makes it. One list for every external provider. What is saved on the installation settings page replaces it, an empty list included |
| `SILEXGIS__Map__CenterlineDetailZoom` | `18` | zoom at which cave centerlines switch from passage outlines to full survey detail |
| `SILEXGIS__Map__CenterlineMaxPaths` | `25000` | line budget per centerline request; over it, outlines are served instead |
| `SILEXGIS__Map__CenterlineMaxPathsLimit` | `100000` | the most a member may raise that line budget to for the browser they are using, under **Settings › Advanced** or in the map's layer list; a request for more is answered as this many. Set it equal to the default to let nobody raise it; a default set above it is held to it |
| `SILEXGIS__Map__CenterlineGateZoom` | `12` | below this zoom a cave whose line work is heavier than the next setting is not drawn at all, and the map says it was withheld — a whole district on screen is not the view to draw one very large survey in |
| `SILEXGIS__Map__CenterlineGatePaths` | `20000` | how many lines make a cave's line work too heavy for such an overview |
| `SILEXGIS__Map__CenterlineSimplifyPixels` | `1.0` | how much line work is thinned for the zoom it is drawn at, in screen pixels: detail smaller than this is dropped. It thins ordinary imported lines and does almost nothing to a survey made of single shots |
| `SILEXGIS__Terrain__Url` | *(empty)* | where the baked elevation tiles are served from, e.g. `/terrain/`. Empty means the 3D view draws a smooth globe, which needs nothing installed. **Set, it wins over anything built inside the application** — a build chosen as the current one is ignored while this has a value, deliberately, so an installation that already had terrain does not change under it. Leave it empty if you intend to use builds. See [Terrain](#terrain-optional) |
| `SILEXGIS__Terrain__HeightDatum` | `Orthometric` | what the tile heights are measured from: `Orthometric` (above sea level) or `Ellipsoidal` (converted when baked). Wrong here puts every cave about 40 m off its hillside |
| `SILEXGIS__Terrain__GeoidHeightM` | `0` | the local geoid undulation in metres, used **only** with `Ellipsoidal`. +39 to +45 over Romanian karst |
| `SILEXGIS__Terrain__Attribution` | *(empty)* | credit the elevation data's licence requires; shown on the 3D scene |
| `SILEXGIS__Terrain__BuildRoot` | `data/terrain/builds` (the compose stack sets `/data/terrain/builds`) | where a terrain build started from inside the application does its work. A build keeps both the rasters it downloaded or was sent and the reprojected raster it makes of each one, until somebody deletes the build — each source is converted once, at its own pixel size and cut down to the rectangle asked for, so budget for roughly twice what those sources occupy. Rasters in a server directory are read where they are and not copied here; only their converted, cut-down copies are. So this wants a disk chosen for size — under Docker it must be a path on a mounted volume, or those tens of gigabytes sit in the container's own writable layer and disappear the next time it is recreated |
| `SILEXGIS__Terrain__PublishRoot` | `data/terrain/published` (the compose stack sets `/data/terrain/published`) | where a finished, checked pyramid is **moved** so the web server can serve it, at `/terrain/builds/<build id>/`. Deliberately a directory of its own, holding nothing but finished tiles: this is the **only** directory a serving rule may be pointed at, because one level up are the rasters the builds were made from and there is no sign-in in front of any of it. Much smaller than the build root — the tiles are a fraction of the sources they came from |
| `SILEXGIS__Terrain__CellTimeoutSeconds` | `1200` (20 min) | how long one cell of elevation may take to arrive before that attempt is abandoned. Values outside 30 s to 2 h are brought back inside that range |
| `SILEXGIS__Terrain__BakeEnabled` | `false` | whether this installation has anything that can turn rasters into tiles. Set by the same deployment that starts the terrain worker; switched on with no worker running, a build waits for a bake nothing will ever do |
| `SILEXGIS__Terrain__SpoolRoot` | `data/terrain/spool` (the compose stack sets `/data/terrain/spool`) | the directory the application and the terrain worker leave files for each other in. Both sides must name the same directory, on a volume they share, and both compose files already do |
| `SILEXGIS__Terrain__BakePickupSeconds` | `300` (5 min) | how long a build waits for the worker to take its bake before deciding nothing is going to. Generous, because an image this size takes a while to start and a request left waiting costs nothing. Values outside 5 s to 1 h are brought back inside that range — `0` does **not** mean "wait indefinitely" and becomes 5 s, which reports a worker that is merely starting as absent |
| `SILEXGIS__Terrain__UploadRetentionHours` | `24` | how long a raster sent through the browser for a terrain build is kept when **no build names it**. The build form sends each raster the moment it is chosen, so one picked and then abandoned would otherwise stay on the terrain volume for ever; an hourly sweep deletes those once they are this old. A raster any build names — queued, running, finished or stopped — is never deleted, whatever its age; deleting the build is what releases it. Values outside 1 hour to a year (8760) are brought back inside that range, so `0` does **not** mean "never" |
| `SILEXGIS__Terrain__BakeTimeoutSeconds` | `43200` (12 h) | how long one bake may run before it is stopped. The queue a build runs on has no limit of its own, so this is the only one there is, and it is meant to catch a bake that has stopped making progress rather than to cap a large one. A bake that reaches it is withdrawn from the worker exactly as a called-off one is, its tiles are discarded, and the build stops as `terrain_build.bake_timed_out` with the time it ran and the limit; raise this and press **Run again** to carry on at the bake. Values outside 60 s to 7 days are brought back inside that range — `0` does **not** mean "no limit" and becomes 60 s, which stops every real bake after a minute |
| `SILEXGIS__Basemap__SelfHosted` | `true` (the compose stack sets `false`, and the basemap overlay `true`) | whether this installation serves a vector basemap of its own. Off, the self-hosted entry is never offered and no region can be downloaded. The packaged stack ties it to the overlay that runs the tile server, so the two cannot disagree |
| `SILEXGIS__Basemap__Directory` | `data/basemap` (the compose stack sets `/data/basemap`) | where the downloaded region is kept: the directory the tile server reads. A country is a gigabyte or so, so under Docker it is the `silexgis-basemap` volume |
| `SILEXGIS__Basemap__SourceUrlTemplate` | `https://build.protomaps.com/{build}.pmtiles` | where a region is cut from, with `{build}` where the build's date goes. The administration page chooses a date and a box, never an address: this is the only source |
| `SILEXGIS__Basemap__BuildsUrl` | `https://build-metadata.protomaps.dev/builds.json` | the list of builds the page offers, and where "the latest" is looked up |
| `SILEXGIS__Basemap__ExtractorPath` | `pmtiles` | the program that cuts the region — the `pmtiles` command-line tool, which the api image carries |
| `SILEXGIS__Basemap__MaxBytes` | `5000000000` (5 GB) | the largest extract accepted. Romania to zoom 15 is about 1.3 GB, Europe about 49 GB |
| `SILEXGIS__Basemap__ExtractStallSeconds` | `900` (15 minutes) | how long the extracting program may print nothing before the download is taken as stalled, stopped, and failed as "the source could not be reached". It prints progress continuously while bytes arrive, so silence means the source stopped answering; without this a stalled download holds the one-at-a-time job lane until cancelled by hand |
| `SILEXGIS__Basemap__InitialRegion` | *(empty)* | a region (`romania`, or `apuseni` for a karst region) downloaded by itself on the first start that finds no basemap and no download ever asked for — for test and showcase installations. Once only |
| `SILEXGIS__MapLayers__CatalogPath` | — (the file shipped in the image) | the XML file listing the tile sources this installation offers. Set it to a path outside the image — that is the only way an edit of yours survives an upgrade. Start from a copy of the shipped `map-layers.xml` |
| `SILEXGIS__MapLayers__ApiKeys__<name>` | — | the access key a catalogue entry names, e.g. `SILEXGIS__MapLayers__ApiKeys__Thunderforest`. An entry whose key is not set is **not offered at all**, rather than offered and broken: a tile address still carrying the placeholder answers 401 for every tile, which on screen looks exactly like a source that is down |
| `SILEXGIS__Reports__MaxMapBytes` | `5242880` (5 MB) | the largest picture of a map a trip's write-up takes when it is downloaded. The page sends one of a few hundred kilobytes (a megabyte or two over photographic imagery); a larger one is refused and the document is downloaded without it. The picture is held for the one answer it came with and stored nowhere. If a reverse proxy sits in front, its body-size cap has to allow this plus about a megabyte |
| `SILEXGIS__Reports__MaxMapPixels` | `8000000` | the most pixels that picture may hold, width times height. Separate from the size in bytes because a picture is held decoded while it is redrawn, and a file of a few kilobytes can declare a size that would take gigabytes; the declared size is read first and anything over this is refused undecoded |
| `SILEXGIS__Reports__PdfTimeoutSeconds` | `60` | how long somebody who asked for a write-up as a PDF is kept waiting for the document converter (see *Showing Word and Excel files*). Only meaningful where the converter is deployed; without one no PDF is offered. Shorter than `SILEXGIS__Conversion__TimeoutSeconds` on purpose — that one is for background work on long uploads, this one is for a person watching a button. Values outside 1 to 300 seconds are brought back inside that range |
| `SILEXGIS__Map__ClusterMaxZoom` | `11` | below this zoom the map shows cave entrances as counts over a fixed grid (clusters) instead of one by one. Raise it for a dense register whose district views are crowded, lower it for a small one; `0` never clusters. Values outside 0 to 24 are refused at start |
| `SILEXGIS__Map__SharedViewData` | `true` | whether a shared map view's link draws data: the cave entrances and surface features that are **themselves public** (the widest level — a cave by its own visibility, its entrances with it; a private cave filed inside a public area is not drawn), **only inside the view's own area** (the saved view on a large screen plus about one screen of margin on each side, at most two zoom levels further out), narrowed by the view's tag filter, as nobody in particular — a protected cave or feature (protected itself or inside something protected) left off entirely, neither drawn approximately nor counted, even where every account may see it exactly; no identifiers. Only overlays the view was saved with switched on are drawn; everything else a view can show stays behind sign-in. `false` makes every link show its background and camera only, at once, without revoking the links — **set it on an installation that holds real data until you have opened one of its links yourself** |
| `SILEXGIS__Map__SharedViewRateLimitPerMinute` | `240` | requests one address may make per minute to a shared view and the data it draws, together. A shared map asks again on every pan, so this is **cost control, not a secret** — the link cannot be guessed. Raise it if many people browse a shared map from behind one connection. **Checked at start** like the other per-minute limits: zero or less stops the application with a message naming the setting |
| `SILEXGIS__Map__MaxPoints` | `10000` | the most points one map layer request answers with. Raise it if you import GPS recordings of tens of thousands of points and want to see all of them at once; the cost is the browser's memory and drawing time, not the server's |
| `SILEXGIS__Filters__MaxRadiusMeters` | `200000` (200 km) | the largest distance a filter's "within" condition may ask about, in metres, on every list and picker that reads a filter. A cost guard, not a protection — every row is measured on the position its reader is shown whatever the radius. Raising it widens the box the database prefilters on, so the widest questions visit more rows and answer more slowly; past a few hundred kilometres an outline ("inside") is usually the better question. Values below 1 or above 1000000 are refused at start |
| `SILEXGIS__Map__KarstIndexMaxAreas` | `500` | the most karst areas and massifs the map's karstification-index layer fills in one view. Past it the layer says some areas are not shown; values below 1 are refused at start |
| `SILEXGIS__Map__SelectionMax` | `200` | the most objects one selection on the map holds: what **Select all found** takes from a list (past it the page says *"first 200 of 1,234"* with this number) and what a Ctrl-click can add up to. **Raising it has a cost, so raise it with care**: every bulk action on a selection writes object by object, so one action becomes that many separate writes and gets slower the larger the selection is, and the selection's summary asks the server about that many objects in one request. From 1 to 500 (the largest page a list serves); anything else is refused at start |
| `SILEXGIS__Map__DensityFixedBands` | `1,5,20` | the fixed bands the **Cave density (grid)** layer can colour by, as the upper bound of each band in caves per km², separated by commas: the default is 0–1, 1–5, 5–20 and more than 20. The layer colours relative to the view unless a reader switches it to fixed bands in its settings; fixed bands mean the same colour in every view, so regions can be compared by colour. Only the colours change — the counts and the cells are the same. Bounds that do not suit the register (much denser or sparser caves) leave a whole region in one colour, so choose them from your own data. One to four positive numbers, each larger than the last; anything else is refused at start |
| `SILEXGIS__ExpeditionMap__MaxPoints` | `2000` | the most cave entrances one camp's map answers with. Past it the map says it was cut short — a yes or no, never how many, because the number would say how many caves the camp reached |
| `SILEXGIS__ExpeditionSurfaceLog__RecentlyClosed` | `2.00:00:00` | how long a trip stays on a camp's **surface log** — the signed-in screen counting who is underground on the camp's trips — after its watch was closed, as `d.hh:mm:ss`. `00:00:00` lists running watches only; a watch nobody closed stays however old it is. Separate from the published page's grace window above on purpose: shortening that one does not shorten this. A negative value is refused at start |
| `SILEXGIS__ExpeditionSurfaceLog__MaxRows` | `50` | the most trips one surface log answers with. Running watches are taken first, then the most recently closed, so a camp over the limit loses its oldest finished trips; the answer says it was cut short — a yes or no, never how many. Between `1` and `500`; anything else is refused at start |
| `SILEXGIS__TripList__MaxExportedTrips` | `2000` | the most trips one spreadsheet export holds. Past it the file says so on its first lines, so a file that stopped at the limit cannot be mistaken for one that ended |
| `SILEXGIS__TripList__MaxGroupedTrips` | `2000` | the most trips the trip list's grouping slices. Past it the answer says it was cut short and the page says so above the groups |
| `SILEXGIS__TripList__MaxOpenFacetValues` | `50` | how many people and how many areas the trip list's filter panel offers, most-reached first; whatever is already chosen is offered on top, and the panel says when more exist |
| `SILEXGIS__Calendar__MaxRows` | `2000` | the most rows one calendar answer carries; the window is what bounds an ordinary answer, and this is a backstop. Past it the answer says how many rows it could not carry and the page says so |
| `SILEXGIS__Map__MeshesInViewMinZoom` | `14` | the zoom from which the 3D view may show the walls of **every** cave in view instead of only the selected one. Below it that mode holds nothing and says so. A wall mesh is fetched whole whatever the view, so this is what keeps a wide view from asking for every cave of a district. This and the next two are what a member starts from: each can set their own for the browser they are using, under **Settings › Advanced** — the zoom anywhere from 1 to 22, the other two up to the ceilings below |
| `SILEXGIS__Map__MeshesInViewMaxCaves` | `12` | the most caves whose walls one such view is answered with, nearest the middle of the view first. The view says how many caves there were in all |
| `SILEXGIS__Map__MeshesInViewMaxCavesLimit` | `60` | the most caves a member may raise that number to for their own browser; a request for more is answered as this many. Every mesh is fetched from this installation, so this is where you keep the last word on how much one view may pull. Set it equal to the default to let nobody raise it; a default set above it is held to it |
| `SILEXGIS__Map__MeshesInViewMaxBytes` | `67108864` (64 MB) | how much wall mesh the 3D view may hold at once in that mode, counted in the bytes the meshes are to download. A browser needs roughly twice that in graphics memory, so raise it with the machines your members use in mind; caves that do not fit are left out and counted on screen, nearest first |
| `SILEXGIS__Map__MeshesInViewMaxBytesLimit` | `536870912` (512 MB) | the most a member may raise that budget to for their own browser — a workstation with a real graphics card can hold far more walls than the default assumes, and a phone far fewer. The budget is spent by the browser, which is told this ceiling and keeps to it. Set it equal to the default to let nobody raise it; a default set above it is held to it. It is also the most wall mesh the server reads into one Blender bundle of a flyby: a cave whose walls would pass it is drawn in the bundle by its survey lines |
| `SILEXGIS__Map__ScansInViewMinZoom` | `14` | the zoom from which the 3D view may show the placed **point clouds** (scans) of every cave in view. A scan's tiles are fetched by level of detail, so a wide view does not cost every point, but every scan shown is a tileset held open, and a district's worth of them is a district's worth of readers. This and the next two are what a member starts from; each can set their own for their browser, the other two up to the ceilings below |
| `SILEXGIS__Map__ScansInViewMaxCaves` | `6` | the most caves whose scan one such view is answered with, nearest the middle of the view first. Fewer than the walls' default because a scan drawn at any detail is far heavier on a browser than a wall mesh. The view says how many caves there were in all |
| `SILEXGIS__Map__ScansInViewMaxCavesLimit` | `30` | the most caves a member may raise that number to for their own browser; a request for more is answered as this many. Every tile is served by this installation, so this is where you keep the last word on how many scans one view may hold open. Set it equal to the default to let nobody raise it; a default set above it is held to it |
| `SILEXGIS__Map__ScansInViewMaxBytes` | `268435456` (256 MB) | how much point-cloud tile data the 3D view may hold at once in that mode, counted in the size of each scan's tileset archive — the most a scan would cost if every tile of it were fetched; a tiles reader usually takes less. Scans that do not fit are left out and counted on screen, nearest first |
| `SILEXGIS__Map__ScansInViewMaxBytesLimit` | `2147483648` (2 GB) | the most a member may raise that budget to for their own browser. The budget is spent by the browser, which is told this ceiling and keeps to it. Set it equal to the default to let nobody raise it; a default set above it is held to it |
| `SILEXGIS__Map__MeshAskAboveBytes` | `52428800` (50 MB) | selecting a cave in the 3D view downloads its walls straight away unless they are larger than this, in which case the view says how large they are and asks first. `0` asks before every download. A member can set their own for the browser they are using, under **Settings › Advanced** |
| `SILEXGIS__Import__MaxCommitItems` | `150000` | the most objects one confirmation of a reviewed import creates, deliberately equal to the review limit below so that what you can see you can confirm in one act. Confirmation runs as a background job, so a large one is a job that takes a while rather than a request that cannot finish; lower it if you would rather your undo units stayed small, since one confirmation reverts as a single thing |
| `SILEXGIS__Import__MaxScanRows` | `150000` | the most rows one upload's review list reads. A bigger file is still imported whole and still drawn as a layer — only the review is bounded, and it says so. The list is paged to the browser, so this buys reviewable rows rather than rows drawn at once; what it costs is the single scan that ranks and de-duplicates them |
| `SILEXGIS__Import__MaxArchiveDatabaseBytes` | `67108864` (64 MB) | the largest device database one review unpacks out of an uploaded export archive. It bounds the unpacked size, counted as the bytes arrive rather than taken from the archive's own claim, and it is repeated on every listing, preview and confirmation — so it is what one uploaded file can make the server write, again and again. Media and map tiles in the archive are never unpacked |
| `SILEXGIS__Import__MaxTripTrackBytes` | `20971520` (20 MB) | the largest GPX file a trip takes its recorded track from, as its own sketch. The file is read whole in the request that uploads it |
| `SILEXGIS__Import__MaxTripTrackPoints` | `100000` | the most points such a track may carry. A longer one is refused rather than thinned, because a line the server simplified is a line nobody recorded |
| `SILEXGIS__Import__AllowCreateWithoutReview` | `false` | let an importer skip the review of a vector import and have the rules create objects directly. It never widens who may create — only removes the step in between |
| `SILEXGIS__Import__DuplicateRadiusMeters` | `50` | how far the review looks around a candidate for something already in the registry |
| `SILEXGIS__Import__DuplicateNameSimilarity` | `0.8` | how alike two names must be, from 0 to 1, before a nearby object is called the same thing rather than merely close |
| `SILEXGIS__Import__PhotoProximityRadiusMeters` | `80` | how far a photograph looks for objects already in the registry — wider than for a vector file, because a picture is taken from where the photographer stood |
| `SILEXGIS__Import__PhotoClusterRadiusMeters` | `25` | how far apart two photographs can be and still be proposed as one place. These five are also editable under **Administration → Installation settings → Vector import**, which replaces them once saved |
| `SILEXGIS__UploadedGeodata__MaxZippedShapefileBytes` | `1073741824` (1 GB) | the most a zipped shapefile's entries may state they expand to, all together; a larger one is refused before it is read |
| `SILEXGIS__UploadedGeodata__MaxKmzDocumentBytes` | `268435456` (256 MB) | the most the KML document inside a KMZ may expand to; counted as it is unpacked, so a document that states less than it holds is refused too. Lower than the shapefile figure because a KML document is read whole into memory |
| `SILEXGIS__UploadedGeodata__MaxFeatures` | `500000` | the most features one uploaded vector file may hold (each part of a multi-part feature counts); a larger file is refused with a request to split it |
| `SILEXGIS__UploadedGeodata__MaxRasterPixelValues` | `6000000000` | the most pixel values (width × height × bands, as the file states them) an uploaded raster map may have — two gigapixels in three bands by default; a larger one is refused before it is converted. Each of these four must be above zero: the server will not start with a ceiling of zero or less, and names the setting. A KMZ's document is unpacked into the `scratch` folder under `SILEXGIS__Files__Root` for the read and removed after it |
| `SILEXGIS__GeoreferencedMaps__CogCompression` | `webp` | how a map sheet's published GeoTIFF is compressed: `webp` (small; lossy below quality 100) or `deflate` (lossless, several times larger) |
| `SILEXGIS__GeoreferencedMaps__CogWebpQuality` | `85` | WebP quality, 1–100; read only with `webp` |
| `SILEXGIS__GeoreferencedMaps__CogDeflateLevel` | `6` | deflate level, 1–9; read only with `deflate` |
| `SILEXGIS__GeoreferencedMaps__DefaultDpiUnplaced` | `300` | the resolution a sheet with no georeferencing of its own is drawn at, unless the person drawing it asks for another |
| `SILEXGIS__GeoreferencedMaps__TargetGroundResolutionMetres` | `0.05` | the ground size of one pixel a georeferenced sheet is drawn for; the resolution follows from the sheet's own scale |
| `SILEXGIS__GeoreferencedMaps__MinDpi` | `72` | lowest drawing resolution anyone may ask for or the rules may choose |
| `SILEXGIS__GeoreferencedMaps__MaxDpi` | `600` | highest drawing resolution |
| `SILEXGIS__GeoreferencedMaps__PixelBudgetMegapixels` | `600` | the largest drawing made of one page, in millions of pixels; past it the resolution is lowered and the map says so |
| `SILEXGIS__GeoreferencedMaps__RenderBudgetMegabytes` | `1024` | the most memory one read of a page may take; a larger drawing is made in strips, each of which reads the document again |
| `SILEXGIS__GeoreferencedMaps__RenderTimeLimitMinutes` | `30` | how long drawing one page may take before the job gives up |
| `SILEXGIS__GeoreferencedMaps__PreviewMaxPixels` | `1024` | the longer side of the picture the placement editor shows while a sheet is being placed |
| `SILEXGIS__GeoreferencedMaps__PreviewConcurrency` | `4` | how many placement previews are worked out at once; more are answered "busy, try again" |
| `SILEXGIS__GeoreferencedMaps__MaxControlPoints` | `200` | the most control points one placement may hold |
| `SILEXGIS__GeoreferencedMaps__MaxAutoDpi` | `300` | the highest resolution the server chooses by itself for a georeferenced document; a small-scale map would otherwise be drawn at `MaxDpi`. A resolution somebody asks for may still go up to `MaxDpi` |
| `SILEXGIS__GeoreferencedMaps__SheetJobsOnHeavyLane` | `false` | run drawing and placing sheets on the heavy job queue beside terrain builds instead of the general one; read when the API starts |
| `SILEXGIS__GeoreferencedMaps__PlacementCrsCodes__0`, `__1`, … | `3844` | national grids, besides WGS 84 and the working system, in which placement coordinates may be typed (EPSG codes the installation can define) |
| `SILEXGIS__Files__Root` | `data/files` | uploaded-files directory |
| `SILEXGIS__Files__MaxUploadBytes` | `536870912` (512 MB) | largest accepted upload. The request-body and multipart limits follow this value automatically; the reverse proxy in front has its own cap that must be at least as large (the bundled web service allows 1 GB unless `SILEXGIS_MAX_BODY_SIZE` raises it) |
| `SILEXGIS_MAX_BODY_SIZE` | `1024m` | the largest request body the bundled web service's proxy passes to the API, as an nginx size (`1024m`, `2g`). It answers before the application, so it must stay above `SILEXGIS__Files__MaxUploadBytes`, the raster limit and `SILEXGIS__SurveyUploads__MaxFileBytes`. Read when the web container starts: `docker compose up -d web`. The container receives it as `SILEXGIS__Web__MaxBodySize`. Not read by a hand-installed nginx, where it is `client_max_body_size` in the nginx file |
| `SILEXGIS_API_UPSTREAM` | `api:8080` | where the bundled web service's proxy finds the API, as `host:port`. Leave it for a stack on its own. When the web service also joins a Docker network shared with other Compose projects (one reverse proxy fronting several installations), set it to the API's container name (`<project>-api-1:8080`): a service called `api` in another project answers to the bare name there too, and every request would fail with 502 while this API reports healthy. Read when the web container starts: `docker compose up -d web`. The container receives it as `SILEXGIS__Web__ApiUpstream` |
| `SILEXGIS__Files__DefaultUserQuotaBytes` | `0` (no limit) | how much stored content one account may own, unless the account is given a figure of its own. Not an allocation: nothing is reserved, and the sum of everybody's quotas may exceed the disk. The packaged stack sets it from `SILEXGIS_USER_QUOTA_BYTES` in `.env` |
| `SILEXGIS__Files__MaxTotalStoreBytes` | `0` (no limit) | how much the whole installation may hold — the limit that actually protects the disk. The packaged stack sets it from `SILEXGIS_MAX_TOTAL_STORE_BYTES` |
| `SILEXGIS__Storage__NoticePercent` | `75` | the percentage of a cap (the installation's, or the point clouds' own) at which administrators get a notice that storage is filling up |
| `SILEXGIS__Storage__WarningPercent` | `90` | the percentage at which they get a warning. Set below the notice percentage, it is raised to it |
| `SILEXGIS__Storage__MinFreeBytes` | `21474836480` (20 GiB) | the free space wanted on the file store's disk and on the point-cloud worker's: under it administrators are warned, under twice it they get a notice. About twice the largest scan run expected (one scan can take 5–10 GB across its original, its intermediate products and its tiles). `0` switches the free-space warnings off; a request that cannot be written at all is refused whatever this says |
| `SILEXGIS__Storage__CheckInterval` | `01:00:00` | how often storage is measured against the caps and the free-space minimum above. The schedule goes by the age of the last check, not by how long the server has been up, so a restart does not delay it. Each threshold crossed upwards since the last pass is told once to every full administrator (category *Storage filling up* in their notification settings); falling back below a threshold is remembered silently, so filling up again is told again. `00:00:00` turns the checks off |
| `SILEXGIS__Storage__ReportInterval` | `1.00:00:00` (daily) | how often the storage report is written: totals by kind of file, by cave and by account, the 50 largest files, growth over the last week and month with the day the cap (or, without one, the disk) is reached at that pace — and, when the point clouds have a cap of their own, their own pace and the day that cap is reached — and what could be deleted — point-cloud products superseded by a newer version of the same scan (never the cave's current scan, the one it is shown by, or one running again), leftover processing work directories, older survey versions' outputs, expired transfers. Uploaded originals are never offered. A report is written when the newest one is older than this, checked hourly, so an installation restarted every day still gets its daily report. Nothing is deleted by the report: a full administrator deletes one group at a time from *Administration › Storage* (the page and its routes are for full administrators only, since the report names caves, files and owners across the whole installation), and each deletion is recorded in the audit trail. `00:00:00` turns the schedule off; the page can still measure on demand |
| `SILEXGIS__Storage__ReportRetentionDays` | `365` | how many days of storage reports are kept; at least 31 are kept whatever this says, since the month's growth is measured against one |
| `SILEXGIS__Files__AcceptedExtensions__0`, `__1`, … | *(none: everything is accepted)* | the only file extensions an upload may have, one per index, with or without the leading dot |
| `SILEXGIS__Files__RefusedExtensions__0`, `__1`, … | *(none)* | extensions refused whatever the list above says; a refusal wins where both name the same one |
| `SILEXGIS__Files__ImportRoots__0`, `__1`, … | *(none: switched off)* | directories **on the server** an administrator may import documents from, and a Full Administrator may name as terrain sources. Under Docker a path is resolved inside the api container, so it must also be mounted into it. A security boundary rather than a convenience: what these name is chosen by whoever deploys the installation, never by whoever is signed in. Mount them read-only where you can |
| `SILEXGIS__Files__MaxArchiveEntries` | `5000` | how many entries an uploaded archive expanded into filed documents may hold before it is refused |
| `SILEXGIS__Files__MaxArchiveExpandedBytes` | `21474836480` (20 GB) | how large such an archive may expand to |
| `SILEXGIS__Keys__Path` | `data/keys` | data-protection keys and the sign-in token certificates (must persist across restarts, and be shared by every API instance of one installation) |
| `SILEXGIS__Conversion__Enabled` | `false` | use a document-conversion service so office documents can be read page by page. Needs the converter overlay running; without it those documents are still stored, searched and downloaded |
| `SILEXGIS__Conversion__Url` | — | where that service is, e.g. `http://convert:3000` |
| `SILEXGIS__Conversion__TimeoutSeconds` | `120` | how long one conversion may take before it is given up on |
| `SILEXGIS__Speologie__ApiKey` | *(empty: switched off)* | the personal key that lets the cave catalogue search speologie.org and import caves from it; obtained from the profile page of an account there. Set on the server only: the application has no screen for it, and an administrator who opens the catalogue page without it is told which variable to set |
| `SILEXGIS__Speologie__Endpoint` | `https://www.speologie.org/api/graphql` | where that register answers |
| `SILEXGIS__Speologie__TimeoutSeconds` / `SILEXGIS__Speologie__MaxRetries` | `20` / `2` | how long one call may take, and how many times one that failed for a reason that may pass is tried again |
| `SILEXGIS__Speologie__MinRequestIntervalMs` | `1000` | the shortest gap between two calls leaving this installation. Calls are made one at a time, so this is a true floor on the rate; slow on purpose, because the register asks for restraint |
| `SILEXGIS__Speologie__MaxPageSize` | `50` | the largest page asked for; held to the register's own ceiling of 100 |
| `SILEXGIS__Speologie__MaxSelection` | `100` | how many caves one import may create or refresh |
| `SILEXGIS__Speologie__MaxDescriptionChars` | `20000` | how much of a cave's description is kept; what is cut is marked as cut |
| `SILEXGIS__Speologie__UserAgent` | `SilexGIS` | what this installation calls itself when it asks |
| `SILEXGIS__Grottocenter__Enabled` | `false` | whether this installation may call grottocenter.org at all, to look a cave up there and keep its identifier. Off until you opt in, because it reaches somebody else's service |
| `SILEXGIS__Grottocenter__Endpoint` / `SILEXGIS__Grottocenter__EntryUrlTemplate` | `https://api.grottocenter.org/api/v1` / `https://www.grottocenter.org/ui/entry/{0}` | where that database answers, and the page a stored identifier opens |
| `SILEXGIS__Grottocenter__TimeoutSeconds` / `SILEXGIS__Grottocenter__MinRequestIntervalMs` | `15` / `1000` | how long one call may take, and the shortest gap between two calls |
| `SILEXGIS__Grottocenter__MaxCandidates` | `10` | how many candidates one lookup offers |
| `SILEXGIS__Grottocenter__UserAgent` | `SilexGIS` | what this installation calls itself when it asks |
| `SILEXGIS__PhotoLibraries__Audience` | `Administrators` | who sees the photographs of a neighbouring photo library: `Administrators` (Full Administrators only) or `SignedIn` (every signed-in account). That library's own rules govern its pictures, not this application's, so opening them to everybody is a decision rather than a default |
| `SILEXGIS__PhotoLibrarySuspension__ImmichSuspended` / `SILEXGIS__PhotoLibrarySuspension__PhotoPrismSuspended` | `false` / `false` | whether a configured library starts out suspended: the map layer, the browsing page, the search and the pictures stop and no request goes to it. Suspending is normally done by an administrator in the installation settings while everything runs, and what is saved there replaces these values; they are only the position before anybody has saved one. A saved decision that cannot be read means both suspended |
| `SILEXGIS__PhotoLibraries__Immich__Enabled` / `__BaseUrl` / `__ApiKey` | `false` / — / — | an Immich library beside this installation (see *Photo libraries*): whether it is deployed, where it answers on the internal network (never sent to a browser — pictures are passed through this application), and the key of an account made for this purpose. Written out: `SILEXGIS__PhotoLibraries__Immich__BaseUrl`, `SILEXGIS__PhotoLibraries__Immich__ApiKey`. The key carries that account's whole reach and does not expire |
| `SILEXGIS__PhotoLibraries__Immich__TimeoutSeconds` / `SILEXGIS__PhotoLibraries__Immich__MaxRetries` | `20` / `1` | how long one call may take, and how often a failed question is asked again. A request for a picture is never retried |
| `SILEXGIS__PhotoLibraries__Immich__PositionCacheSeconds` | `300` | how long one reading of the whole library's photograph positions is used before it is read again. That library cannot be asked what lies inside a rectangle, so every position is held in memory; `0` reads the whole library for every map view |
| `SILEXGIS__PhotoLibraries__Immich__MaxPositions` | `250000` | the most located photographs held in memory (about 32 bytes each). A larger library is refused rather than shown with regions silently missing |
| `SILEXGIS__PhotoLibraries__PhotoPrism__Enabled` / `__BaseUrl` / `__AccessToken` | `false` / — / — | a PhotoPrism library, as above, read with a read-only access token. Written out: `SILEXGIS__PhotoLibraries__PhotoPrism__BaseUrl`, `SILEXGIS__PhotoLibraries__PhotoPrism__AccessToken`. The token lasts a year by default, so it stops working once, silently, a year after installation |
| `SILEXGIS__PhotoLibraries__PhotoPrism__TimeoutSeconds` / `SILEXGIS__PhotoLibraries__PhotoPrism__MaxRetries` | `20` / `1` | as for Immich |
| `SILEXGIS__PhotoLibraries__PhotoPrism__MaxViewportCount` | `2000` | the most photographs asked for in one map view |
| `SILEXGIS__PhotoLibraries__PhotoPrism__MinQuality` | `0` | the lowest quality score asked for; `0` is everything the library holds |
| `SILEXGIS__AccessHistory__Retention` | `365.00:00:00` | how long the record of who downloaded which document is kept. `00:00:00` switches the record off entirely and the next sweep deletes everything already held |
| `SILEXGIS__AccessHistory__CollapseWindow` | `01:00:00` | within this window, the same person fetching the same file again is the same reading and adds no row |
| `SILEXGIS__AccessHistory__SweepInterval` | `1.00:00:00` | how often the pass that deletes expired access-history rows is queued. `00:00:00` turns the schedule off, and nothing is then deleted. Note the leading `1.` — a day is written `d.hh:mm:ss`, and `24:00:00` on its own means twenty-four **days** |
| `SILEXGIS__DocumentRetention__RetentionDays` | `0` | how many days a deleted document or photograph can still be restored before its rows and bytes are removed for good. Deleting removes nothing — it only hides the document everywhere, and anyone who may edit it can restore it from the deleted list. `0` or less, the default, switches the removal off: deleted documents are kept, and stay restorable, until this is set to a number of days. (Before this release `0` meant remove at the next sweep and the default was `30`; an installation that relied on either sets the number it wants.) The packaged stack sets it from `SILEXGIS_RETENTION_DAYS` in `.env` |
| `SILEXGIS__DocumentRetention__SweepInterval` | `06:00:00` | how often the pass that removes documents past that window is queued. Nothing is queued while no window is set |
| `SILEXGIS__FeatureIntegrity__Interval` | `1.00:00:00` | how often a background pass re-checks the map data for internal inconsistencies; findings go to the log and the admin jobs list. Counted from the last pass, not from start-up, and looked at once an hour, so an instance restarted every night is still checked. `00:00:00` turns the schedule off |
| `SILEXGIS__TripCallout__SweepInterval` | `00:15:00` | how often a background pass checks whether a party that said when it would be back is overdue, and tells the people the trip names. This interval is also how late that message can arrive, which is why it is minutes rather than hours. `00:00:00` turns the check off entirely and nobody is told, whatever a trip has recorded. Values above `00:30:00` are treated as `00:30:00`: a trip showing an armed check reports a check that has not run for an hour as *unchecked* and tells the reader to reach the party another way, and a warning every armed trip carries permanently is one nobody reads |
| `SILEXGIS__TripCallout__ReminderLead` | `2.00:00:00` | how far ahead of a trip, or of a club event, the people it concerns are reminded that it is coming up. The same pass sends both, so something put back or called off stops reminding anybody. One setting for the whole installation, not one per reader. `00:00:00` sends no reminders and leaves the overdue check running |
| `SILEXGIS__Trips__DeletedRetentionDays` | `30` | how many days a deleted trip can still be restored. Deleting a trip removes nothing — it only hides the trip everywhere — and a background pass, queued every six hours, removes for good the trips deleted longer ago than this, with their rosters, links and generated write-ups (photographs and hand-uploaded reports stay in the library). Any number of days will do: `365` keeps them for a year. `0` or less keeps them for ever: the pass is switched off, and deleted trips stay restorable until this is set to a number of days again. The window is read when the pass runs, so shortening it shortens it for trips already deleted |
| `SILEXGIS__Features__DeletedRetentionDays` | `0` | how many days a deleted cave, entrance or surface feature can still be restored before it is removed for good. `0` or less, the default, keeps them for ever, restorable, and schedules nothing. With a number of days, a background pass queued every six hours removes what was deleted longer ago, with its own survey models, links, tags and shares; photographs, documents and survey files stay in the library, trips stay without it, and a vector file or map sheet somebody tied to the cave stays for full administrators alone. A deletion goes whole: it waits until everything inside it is past the window too. **Some are kept whatever the number**, because other records are withheld through them or still need them: anything whose location is protected, a cave that an access rule denies to somebody, anything linked to a protected feature, and a cave with a phone's map sheet or recording, or a linked survey repository. The list of deleted caves and features shows those as *Not scheduled*. The window is read when the pass runs, so setting one applies to what is already deleted, back to the first day. A phone is told of a deletion the next time it synchronises; one that stays away for longer than the window is never told, and may send the cave again, so choose a window longer than phones are left unused |

**Photo revisions from phones are kept, and they are the store's real growth.** A phone that sends a
photo again with different bytes — re-cropped, re-encoded, or simply replaced — gives the document a
**new revision**, and every earlier revision is kept: undoing a phone's upload steps back to the one
before, and a revision somebody uploaded in the browser is never thrown away to make room. Nothing
prunes superseded revisions; they go only when somebody deletes them by hand on the document's version
list. Kept revisions are stored content like any other and count towards the storage quotas
(`SILEXGIS__Files__DefaultUserQuotaBytes` and the settings page), so size the file store, its backups
and the quotas for a club's photographs several times over rather than once, and keep an eye on the
store's disk as phones come into use.

### Letting a website embed a live trip

By default **nothing this application serves may be put inside a frame on another site**. That is
what stops a page elsewhere from loading yours invisibly over its own controls and collecting a
signed-in member's clicks — a failure that appears in no log and on no screen.

A published trip is the one exception. When somebody publishes a trip for following, the link they
are handed comes with a paste-in block for a website, and that block shows a blank frame until you
have named the site it will sit on:

| Variable | Default | Meaning |
|---|---|---|
| `SILEXGIS_FRAME_ANCESTORS` | *(empty)* | space-separated **origins** allowed to embed a published trip's survey viewer, e.g. `https://club.example.org https://www.club.example.org`. Empty leaves the embed working from this installation's own pages and nowhere else |

Three things about it are worth knowing before you set it.

**An origin is scheme + host + port.** `https://club.example.org` does **not** cover
`https://www.club.example.org`, and neither covers `http://`. Name every address the site is
actually served on, or half its pages will show an empty box with nothing anywhere to say why.

**It is read by the web front, not by the application.** In the Docker stack put it in `.env` and
run `docker compose up -d web` — no rebuild, and nothing else restarts. In a **non-Docker install
there is no variable at all**: nothing expands one in a configuration file you edit by hand, so
type the origins straight into the `location ~ ^/shared/trips/` block of
`deploy/nginx/silexgis.conf`, which carries an example at the line, then `nginx -s reload`.

**It affects only the two published-trip addresses.** Everything else — the workspace, the sign-in
pages, every other kind of share — goes on refusing to be framed by anybody, and this setting
cannot change that.

**If your site already carried a paste-in block from before 29 September 2026, replace it.** The
block changed on that date: the newer one greets the viewer until the viewer answers, and the viewer
now tells the article what it is showing (`silexgis:ready` and `silexgis:focused` events, with a
`past` member on a replay). A block pasted earlier keeps the old one-shot greeting, so a slow-loading
frame can miss the hello and an article script can never learn whether what it sees is a replay. The
fix is to open the share panel again and paste a fresh block over every older one in the article;
nothing else on the installation needs changing.

**Search engines are told not to index a published trip, and you need do nothing about it.** Both
published addresses are served with `X-Robots-Tag: noindex, nofollow`. That matters because pasting
the block into a public article puts the follow link — which *is* the credential — into a page
crawlers read, and what the page then says is who is on the trip, where each of them was last
reported and who is still underground. Revoking a share closes the live page but cannot take a copy
out of somebody's index, so the page refuses to be indexed in the first place. If you build your own
wrapper page around the frame, give that page the same treatment.

### When a published page, or the article showing it, shows nothing

A published page answers a link that is wrong in *any* way exactly as it answers a link that was
never issued: "Nothing to show for this link", one `404`, one code. That is deliberate — a stranger
holding a guess learns nothing from it — and it means the page cannot tell you why. The server
can, in three places only its operator reads.

**The API log.** Every refused read writes one line, with a reason word and the link's handle:

```
Published trip read refused: route follow, reason revoked, link Jq3x0aBc
```

`route` is which of the four published addresses was asked: `follow` (the link's own party),
`live` (who is in the cave now), `past` (the cave's list of past trips), `past_trip` (one of them,
played back). `link` is the **handle**: the first eight characters of a one-way fingerprint of the
link, never the link itself. It is the same code the request log writes in place of a token and
the **Log code** column of **Administration → Published trips** shows, so a line, a request and a
row can be matched to one another, and none of them opens anything. `docker compose logs api |
grep "read refused"` shows the lines; add `| grep Jq3x0aBc` for one link.

**The counters.** The API counts, for the whole installation and never per link, under the meter
`SilexGis.PublicTrips`: `silexgis.public_trip.reads`, by `route` and `outcome` (`served`, or one
of the reason words below), and `silexgis.public_trip.limited`, by `route` — reads turned away
with `429` before they reached a route. A read answered `304` counts as `served`: a browser that
already holds the answer is told "unchanged" instead of being sent it again, but the answer was
built in full before the two could be compared, so `304` in the request log is a page being read
and not a fault. They are read with Microsoft's `dotnet-counters` from
where it can see the API process: `dotnet-counters ps` lists the processes, then
`dotnet-counters monitor --process-id <pid> --counters SilexGis.PublicTrips`. On a non-Docker
install that is the server itself, as the account the service runs under. The packaged API image
does not carry the tool, so on the Docker stack count the log instead: the refusal lines above,
and `docker compose logs api | grep -c "responded 429"` for the limiter.

**The check from outside.** `deploy/verify-published-trip.mjs` asks an installation what one link
answers, from wherever you run it, and prints a verdict per line — the page and its two headers,
the party, the two lists, the survey drawing, and the handle to search the log for:

```bash
node deploy/verify-published-trip.mjs https://gis.example.org --origin https://club.example.org
```

It asks for the follow link on standard input (or reads it from `SILEXGIS_VERIFY_TOKEN`) and
**never takes it as an argument**: the link is the credential, and a command line is kept in the
shell's history and shown in the process list. Nothing it prints contains the link. A line
beginning `LIMITED` means the server refused the check itself as one request too many from the
address you ran it from — which is not a verdict on the link, and is a finding about that address.
It needs Node.js 24 and nothing else (it uses only Node's own modules, and 24 is the version this repository's tests run it on), so it runs from a laptop as well as from the server.

The causes, most likely first. "Reason" is the word in the log line and the `outcome` of the reads
counter.

| What happened | Reason | How to tell, and what to do |
|---|---|---|
| The link was taken back, or replaced — the old address stops at once | `revoked` | The row on **Administration → Published trips** reads *Taken back*. It cannot be put back: publish again, or use the fresh address *Replace link* showed, and change it in the article |
| The address in the article is not a link of this installation: cut short when pasted, mistyped, copied from another installation or a test one, or its trip has been deleted | `unknown_link` | No row carries that handle. Paste the link again from the trip's publish panel |
| Tracking was closed and the period the page keeps answering afterwards is over | `closed_past_grace`, on route `follow` only | Nothing is wrong. The link's own page is over and the trip is now among its cave's past trips, which the same link opens — the `live` and `past` reads beside it are `served`. `SILEXGIS__TripTracking__ShareGraceAfterClose` is the period |
| Tracking was closed less than that period ago, and somebody expected the trip among the past trips | *(none — every read is `served`)* | Only where a period is set (there is none by default). A just-closed trip is then still on its own page and in *Being followed now*, marked *Just finished*; it moves to the past trips when the period ends |
| Both lists are simply empty: nobody is being followed in that cave, and no finished trip of it is published | *(none — `served`)* | The page says so. An installation that has only ever published trips still running has no past trips to show |
| The link ran out while its trip is not yet a past trip — nearly always tracking nobody closed, still running past the link's lifetime | `expired` | The row says its tracking is still running behind a link that has run out. Close the tracking (the trip then becomes a past trip, and the link opens it as one) or *Replace link*. `SILEXGIS__TripTracking__ShareLifetime` is the lifetime |
| Readers are being turned away as too many requests from one address | *(no reason line)* `silexgis.public_trip.limited` moves; the request log has `responded 429` | Almost always many readers counted as **one**: a proxy in front that the installation was not told about, or a website fetching pages for its readers. See "Your own proxy" under Enabling HTTPS, and the address printed on **Administration → Published trips**. The answer carries `Retry-After`, in seconds; raise `SILEXGIS__TripTracking__PublicRateLimitPerMinute` only when the readers really do share an address |
| The API is down, or answering errors | *(nothing is logged for a request that never arrives)* | `docker compose ps`, `docker compose logs api`. **After an upgrade or an edit of `.env`, look here first**: a published-trip setting that cannot mean anything now stops the application at start, naming the setting — see "Upgrading across the release that checks the published-trip settings at start" |
| Something between the reader and the server is repeating an old answer — a caching proxy, a CDN, a website's relay that keeps what it fetched | *(no reason line: the request was `served` earlier, or never arrives now)* | Run the check from outside against the address the reader uses, then against the installation itself, and compare. Where they differ, the thing in between is holding an answer past its time, and the cure is in its settings, not in this installation |
| The cave's position was protected after the trip was published, or the tracking lost its cave | `cave_withheld` | The row reads *Withheld*. Deliberate: a protected cave is never published, and the page answers again by itself if the protection is lifted |
| Past trips are switched off for the installation | `archive_off` | `SILEXGIS__TripPastTracks__Enabled=false`. The page of published trips says so in a line above its table. On routes `past` and `past_trip` this is the reason for **every** link while the setting is off — a link taken back or mistyped included — because those two answer from the setting without looking the link up; what the link itself is, is the reason on its `follow` and `live` lines |
| The trip is older than past trips are kept | `past_retention` | `SILEXGIS__TripPastTracks__Retention` |
| The link's own trip ended longer ago than an old link is let go on listing who is in the cave now | `past_sibling_window`, on route `live` only | Nothing is wrong, and nothing is lost from the past trips: the `past` reads beside it are `served`, and the cave's past trips go on answering. In place of the list of parties underground now, the page shows a notice that the parties being followed cannot be read through this link any more — worded as a link that has stopped answering, which here means only that list. `SILEXGIS__TripTracking__SiblingWindowAfterLapse` is the period; it is unset by default, so the line appears only on an installation that set it. To show a running camp again, publish one of its trips and put that link in the article |
| The installation does not offer a published page the other parties of its cave | `sibling_watch_off`, on route `live` only | `SILEXGIS__TripTracking__OfferSiblingWatch=false`. Nothing is wrong: the page draws no such section, so nothing on it asks, and this line appears only where something else asked the address directly. It is the reason for **every** caller of that route while the setting is off — a link taken back or mistyped included — because the route answers from the setting without looking the link up. Every other read the same link opens is `served` |
| One past trip was asked for that the link may not read: of another cave, deleted, never published or wholly taken back, or still being followed | `trip_not_in_archive`, on route `past_trip` | Usually an article's link naming a trip id that was right once. Pick the trip again on the full page and copy the address from there |
| Tracking is off on a trip that has a link | `watch_off`, on route `follow` | Not something the application produces: a link is made only while tracking is running, and tracking that has been started is closed, never switched back off. If the line appears, the row was changed outside the application |
| **Only inside a frame on a website**, while the link opens normally on its own | *(nothing — the server answered; the browser refused to draw it)* | The site is not allowed to frame the page: `SILEXGIS_FRAME_ANCESTORS`, above, with every origin the site is served on. The browser's console names the refusal; `--origin` on the check from outside tests it |

Three things about reading these.

**A reason line is not always a fault.** Crawlers and old bookmarks go on asking for links that
ended long ago, and each such request writes its one short line — `closed_past_grace` on a trip
that is correctly in the archive is the commonest line in a healthy log. Look for the handle
somebody is actually asking you about.

**The lines are written at the ordinary level.** An installation that has raised its log level
above `Information` gets none of them; the counters go on counting either way.

**What a reader sees when tracking is closed.** With the defaults a trip becomes a past trip the
moment its tracking is closed: the link that followed the party opens the cave's past trips, with
that trip among them, finished and ready to be played back. So an installation can show its
archive on the day it is set up, and a club that enters a finished expedition's trips afterwards
has them in the archive as soon as each is closed. An installation that would rather have the
followed page itself say "everybody is out" for a while — for the people who were refreshing it
all evening — sets `SILEXGIS__TripTracking__ShareGraceAfterClose` to that period; until it ends,
the trip is on its own page and not yet among the past trips.

Secrets belong only in the environment / `.env`, never in the repository.
