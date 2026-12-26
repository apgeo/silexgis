# A server to work against

Everything below is one command away from a SilexGIS checkout. The server it starts is a
**throwaway**: its own database container, its own volume, its own ports, seeded from nothing, and
meant to be deleted rather than maintained. Nobody hosts it, nobody backs it up, and its passwords
are printed here.

---

## 1. The one command

```
node deploy/speleoloc-dev.mjs up
```

Run from the root of a SilexGIS checkout. It needs Docker and the .NET SDK on the machine, and
nothing else — the script is plain Node with no packages of its own. §5 is the route for a machine
that has Docker but no .NET SDK.

What it does, in order:

1. Starts a PostGIS container of its own, `silexgis-speleoloc-db`, on `127.0.0.1:5434`, with its own
   named volume.
2. Builds the server and runs it once to migrate the schema and seed the reference data — cave
   types, rock types, map layers, permission groups and the bootstrap administrator.
3. Loads the **demonstration dataset** — six caves, entrances, an area, documents.
4. Adds the **sync development data** — a caving group, a second account that is a plain member of
   it, and the group binding the demonstration dataset leaves off; then what a phone reads beyond
   caves and places: two generated photos with an invented GPS tag, a trip recording, a raster map
   with two pins, three survey models of an invented survey with two places at their stations, the
   people directory, and a third account whose uploads wait for a reviewer. §3
   says why that step is not optional and what each piece is for.
5. Serves the API on `http://127.0.0.1:5205`.
6. **Signs in as the member account, completes the whole authorization-code exchange, and reads
   `/api/v1/sync/capabilities`** before saying a word about success.
7. **Proves, as the member, that the phone-side data is there and protected**: it creates a sync set
   rooted at `DEMO-0001` and `DEMO-0002`, reads its documents stream, its download and its rasters
   stream, and requires one photo announced `original`, the other `locationFree`, and the raster map
   with one of its two pins — the one whose `placeId` is `Demo marker A`'s, as the member's own
   download names it. A single pin on the protected place would be the leak, so the pin is matched by
   place rather than counted, and a download that does not hand over `Demo marker A` is refused rather
   than accepted. Then it reads the survey-models stream from the beginning — again every two seconds,
   for up to three minutes, until the server has read the `.lox` model and it has taken the cave's
   current mark — and requires both `DEMO-0001` models with a size and a sha256, the `.lox` one
   current, `Demo marker A` at `demo.2` without a splay and `Demo marker C` at a splay from `demo.3`,
   and nothing of `DEMO-0002`'s model; it fetches the `.lox` file through `/sync/files/links` and
   checks its length and sha256 against the stream's. The set is deleted again afterwards.

Steps 6 and 7 are the point of the script and not a flourish. Both seeding commands exit *zero* when
they refuse to do anything — they log a reason and return — so a script that trusted an exit code
would happily announce a working server with no accounts in it. Signing in for real is the only
check that fails when the thing it is checking is broken.

Then it prints the base URL, the accounts, the group, the seeded phone-side data, the client id and
the whole sign-in dance as `curl` commands, and stays in the foreground serving. **Ctrl-C** stops the API and leaves the
database running.

Options: `--db-port N` and `--api-port N`, if either default collides with something you are already
running.

## 2. What you get

| | |
|---|---|
| Base URL | `http://127.0.0.1:5205` |
| Sync capabilities | `GET /api/v1/sync/capabilities` — contract version 1; `features` lists `download`, `upload`, `documents`, `documentUpload`, `trips`, `reviews`, `rasters`, `surveyModels`, `surveyModelPlacement` and — because this installation has the people directory on and the member may read it — `people` |
| OpenAPI document | `http://127.0.0.1:5205/openapi/v1.json` (no database needed to render it) |
| Database | `127.0.0.1:5434`, database `silexgis`, user `silexgis`, password `silexgis` |
| Client id | `silexgis-speleoloc` — public, **no secret**, PKCE `S256` required |
| Redirect URIs | `http://127.0.0.1:54321/callback` (any loopback port; the registered entry carries none and the port is excluded from matching) and `speleoloc://auth` |

Three accounts:

| Account | Password | What it is |
|---|---|---|
| `member@dev.local` | `dev-member-pass-1` | **Sign in as this one.** A plain member of the caving group who owns nothing, so what it can see is decided by the permission and protection rules rather than by ownership. |
| `review@dev.local` | `dev-member-pass-1` | The member's twin — a Viewer in the same group, owning nothing — except that **its uploads wait for a reviewer**. An upload from it without `clientFeatures: ["held"]` is refused whole with `409 sync.client_update_required`; with it, every row comes back `held` (`01-protocol.md` §14). It signs in with the member's password. |
| `admin@dev.local` | `dev-admin-pass-1` | The bootstrap administrator. A full administrator: it sees every coordinate exactly and owns every demonstration object, so it demonstrates none of the behaviour a client has to handle. |

Caving group: **Demo Caving Club** (`demo-caving-club`). All three accounts are members; the
administrator owns it.

## 3. The data, and what the member account sees

The demonstration dataset alone cannot show a single rule this API exists for: every object in it
belongs to the administrator, who is also a full administrator, so every signed-in caller sees every
position exactly, and there is no caving group at all. The second seeding step is what makes the
rules observable from outside.

| Code | Cave | Visibility | What `member@dev.local` gets |
|---|---|---|---|
| `DEMO-0001` | Peștera Demo Mare | Public | Everything, exact. Two entrances, the seeded places `Demo marker A` and `Demo marker C`, and three centrelines — one read from each of its survey models. Its other seeded place, `Demo marker B (protected)`, is a protection root of its own and is **absent** — the per-row case of the rule below. |
| `DEMO-0002` | Avenul Demo Protejat | Authenticated | **Its exact position is protected.** The cave and its entrance are **absent from the sync download entirely** — not delivered blurred. See below. |
| `DEMO-0003` | Peștera Demo Mică | Public | Everything, exact. |
| `DEMO-0004` | Peștera Demo Ursului | Public | Everything, exact. |
| `DEMO-0005` | Avenul Demo Vântului | Authenticated | Everything, exact. |
| `DEMO-0006` | Peștera Demo Izvorului | Caving group | Visible **because** the account is in Demo Caving Club. Drop the membership and it disappears. |

`DEMO-0002` is the row worth writing tests against. Create a sync set whose roots are all six caves
and download it:

- as `member@dev.local` the page carries **16 rows** — five caves, six entrances, three centrelines
  and `Demo marker A` and `Demo marker C` — and `Avenul Demo Protejat`, its `Shaft` entrance, the
  centreline read from its survey model and `Demo marker B (protected)` are simply not among them: no
  row, no geometry, no placeholder;
- as `admin@dev.local` the same selection carries **20 rows**, those four included, with exact
  coordinates.

The three centrelines of `DEMO-0001` exist only once the server has read the cave's survey models,
which its worker does in the first seconds after it starts; `up` waits for that before it reports
success, so a download made after `up` has printed its summary sees all of them.

That difference, against the same selection on the same server, is the protection rule working, and
it is the cheapest thing to point a first client test at. (Creating the set needs both
`rootFeatureIds` and a `settings` object — an empty one is fine; `01-protocol.md` §2 has the shape.)

Note the member's page **does** carry `Peștera Demo Izvorului`, the group-only cave. Visibility and
location protection are two different rules and the download applies both: the group membership is
what lets that cave through, and the protection flag is what keeps the other one out.

**Where the withholding does and does not reach.** It bounds the sync channel, not the server. The
same member account, with the same token, reaches a **grid-snapped** position for `DEMO-0002` through
`/api/v1/caves`, `/api/v1/features` and `/api/v1/export`, which are unchanged and are not part of
this contract — that cave comes back from the cave list with `approximateLocation: true` and a
coordinate on a grid, rather than not at all. The grid is **5 km** on this installation
(`SILEXGIS__Access__LocationGridMeters`, default `5000`), and the position is rounded to the nearest
intersection on both axes, so the snapped point is typically kilometres from the true one: for
`DEMO-0002`'s entrance the answer is `25.19763, 45.49946`, about **2.4 km** away. Read it as "somewhere
in this massif", never as a position anybody can walk to, and do not write a client test asserting a
tighter bound — the server does not promise one, and an installation may set that grid wider still. The sync channel is stricter than the rest of the installation on purpose: a phone
keeps what it downloads, in cleartext, and re-shares it over offline archives, so an approximate
position delivered there would be permanent. Do not read the sync behaviour as a statement about
what the account may see anywhere else.

### What a phone reads beyond caves and places

All of it is owned by the administrator, because owning a row is one of the ways the exact-location
rule is short-circuited, and an account that owned what it is meant to be refused would demonstrate
nothing. Every picture is drawn by the seeder; the GPS position stamped into the photos is invented
and lies near the invented demo caves.

| What | Where | What `member@dev.local` gets |
|---|---|---|
| Photo `Demo photo — open cave` | on `DEMO-0001` alone | In the documents stream with `reach: "original"`: the file as stored, GPS tag included. |
| Photo `Demo photo — open and protected caves` | on `DEMO-0001` **and** `DEMO-0002` | `reach: "locationFree"`: a copy without the position, because the protected cave is part of where the camera may have been. The administrator is handed the same photo as `original`. (`01-protocol.md` §11.) |
| Raster map `Demo plan` | `DEMO-0001`, two pins | In the rasters stream with **one** pin, on `Demo marker A`; the pin on `Demo marker B (protected)` is withheld with the place it hangs on. The administrator gets both. (`01-protocol.md` §15.) |
| Trip recording `Demo trip recording` | `DEMO-0001`, one scan of `Demo marker A` | In the trips stream; it is visible to the caving group, which the member is in. (`01-protocol.md` §13.) |
| Survey model `demo-sync-survey` (`.lox`) | `DEMO-0001`, **current**; an invented survey of four stations, `demo.1` … `demo.4` | In the survey-models stream with `format: "lox"`, `isCurrent: true`, and the `sizeBytes` and `sha256` of the file `/sync/files/links` hands over for its `documentId`. It was seeded asking to take the cave's current mark from the demonstration dataset's own model, and takes it when the server has read it — as an upload that asks does. (`01-protocol.md` §16.1.) |
| Survey model `demo-sync-survey-export` (`.3d`) | `DEMO-0001`, the same survey as a Survex file | Listed with `format: "3d"`, `isCurrent: false`. The demonstration dataset's own model of the cave (`pestera-demo-mare-invented`, `.3d`) is listed beside it, not current either. |
| Places at stations | `Demo marker A` at `demo.2`; `Demo marker C` at a splay `[1.5, -0.5, 0.25]` from `demo.3`, both of `demo-sync-survey` | In the same stream's `placeStations`: one row without `splay`, one with it. Written as the member's phone writes them. The member may read both places but may not change them, so an upload moving either is answered `sync.row_forbidden`. (`01-protocol.md` §16.2.) |
| Survey model `demo-protected-survey` (`.3d`) | `DEMO-0002` | **Never listed** to the member: the cave's exact position is closed to it. A set that has `DEMO-0002` among its roots tells the model's id among the stream's `tombstones` — the same answer a model that stopped being handed over gets — and `/sync/files/links` refuses its document. The administrator gets it as a row. |
| People directory | on | `GET /api/v1/sync/people` lists `Demo Caver`, a club member with no account, and links the phone user `democaver` — reported by the member's phone — to that person. (`01-protocol.md` §12.) |

To see the two photo reaches and the withheld pin side by side, create one sync set rooted at
`DEMO-0001` as each account and read `GET /api/v1/sync/sets/{id}/documents` and
`…/rasters`; `up` does exactly that as the member before it reports success.

`review@dev.local` (§2) is there for the review hold: sign in as it and send any upload to see the
`sync.client_update_required` refusal, then send `clientFeatures: ["held"]` to see rows come back
`held` and the reviews stream (`GET /api/v1/sync/sets/{id}/reviews`) report what a reviewer did with
them. A reviewer decides in the browser, signed in as the administrator — or from the command line,
below.

### Deciding a held upload without the browser

```
node deploy/speleoloc-dev.mjs review list
node deploy/speleoloc-dev.mjs review accept <reviewId> [--note "…"]
node deploy/speleoloc-dev.mjs review reject <reviewId> [--note "…"]
```

Run beside `up`, against the server it serves (`--api-port` as for `up`). Each signs in as the
administrator and calls the routes the browser's review screens call, so a phone's live test can take
a held upload all the way to `accepted` or `rejected` on the reviews stream with no browser:

- `list` prints one line per row still waiting, oldest upload first: its `reviewId` (the id the
  upload answered the row with), the section it came in, and the row's id — `-` where the server
  shows none (a document link waits under an id of its own, not the document's).
- `accept` and `reject` decide the one row, and print one line per row the decision decided —
  accepting also accepts the waiting rows it depends on, rejecting also rejects the ones that depend
  on it: the `reviewId`, the outcome (`accepted`, `rejected`, or `failed` with the code the upload
  would have answered), and nothing else. `--note` is what the uploader reads on the reviews stream.
- A refusal exits `1` and prints `refused: <status> <code>` — `404 review.item_not_found` for an id
  that waits nowhere, `409 review.not_pending` for one already decided, `409 review.changed_since`
  for an edit whose row changed on the server since it was sent (accept it in the browser, over the
  row as it stands, or reject it). The codes are the review routes', listed in `04-errors.md`.

The same thing with curl, once a token for the administrator is in `$ADMIN_TOKEN` (the sign-in of
§4, as `admin@dev.local`) and the base URL `up` printed in `$BASE`:

```
# waiting uploads, then the lines of one of them ("decision": "pending" is waiting)
curl -sS "$BASE/api/v1/review/batches?page=1&pageSize=100" -H "Authorization: Bearer $ADMIN_TOKEN"
curl -sS "$BASE/api/v1/review/batches/$BATCH_ID" -H "Authorization: Bearer $ADMIN_TOKEN"

# decide one line; the answer's "decided" lists every line the decision decided
curl -sS -X POST "$BASE/api/v1/review/items/$REVIEW_ID/accept" -H "Authorization: Bearer $ADMIN_TOKEN" \
  -H 'Content-Type: application/json' -d '{}'
curl -sS -X POST "$BASE/api/v1/review/items/$REVIEW_ID/reject" -H "Authorization: Bearer $ADMIN_TOKEN" \
  -H 'Content-Type: application/json' -d '{"note":"Not this one"}'
```

## 4. Signing in

The script prints the whole sequence with the port it actually served on filled in. It is the same
dance `03-auth.md` describes, and the two must agree — if they ever do not, the printed one is the
one that ran. In outline:

1. `POST /api/v1/auth/login` with `{"email": …, "password": …}` → a `silexgis.session` cookie. The
   authorization endpoint consumes that cookie and this is the only thing that produces one.
2. `GET /connect/authorize?…` carrying the cookie, **without following redirects**. The code is in
   the `Location` header and the response has no body.
3. `POST /connect/token`, form-encoded, no client secret, with the PKCE verifier from step 2. The
   `redirect_uri` must be byte-identical to the one in step 2, port included.
4. `GET /api/v1/sync/capabilities` with `Authorization: Bearer …`.

Ask for `offline_access` in the scope or step 3 returns no refresh token, and the device is back at
the password prompt every fifteen minutes.

## 5. Without the .NET SDK

The same stack, with the server as an image:

```
docker compose -f deploy/docker-compose.speleoloc-dev.yml --profile api up -d --build
```

The first build pulls the .NET SDK and ASP.NET runtime images and compiles the server: roughly 3 GB
of image storage and several minutes. Image layers do **not** land on the Docker named-volume disk —
they go wherever the container runtime keeps its content store, which on a split-disk machine is
usually the smaller one, so watch that rather than the volume disk.

This route migrates and seeds the reference data at startup, but the demonstration dataset and the
sync development data are commands that run and exit, so they are two more invocations:

```
docker compose -f deploy/docker-compose.speleoloc-dev.yml run --rm api seed-demo
docker compose -f deploy/docker-compose.speleoloc-dev.yml run --rm api seed-speleoloc-dev
```

The image's entrypoint already invokes the server assembly, and `run` replaces the *command*, not
the entrypoint — so `seed-demo` on its own is the whole argument. Naming the runtime and the
assembly again passes them to a process that is already running them.

Same accounts, same ports, same everything else. Confirm it the same way the script does — sign in
and read the capabilities — rather than trusting that the containers came up.

## 6. Stopping, and starting over

```
node deploy/speleoloc-dev.mjs down     # stops the database; the volume and its data survive
node deploy/speleoloc-dev.mjs reset    # removes the container AND its volume, and the stored files
```

The stored files — the seeded photos and raster image, and anything a client uploads — and the
API's signing keys live in `.speleoloc-dev/` at the root of the checkout (git ignores it), because
both settings otherwise default to a folder relative to where the server is started. `reset` removes
it together with the volume, so the database never names a file that is not there.

After `reset`, the next `up` starts from an empty database and reseeds everything, which is how you
get back to the table in §3 after an afternoon of writing rows into it. Both seeders are idempotent,
so running `up` again over an existing database tops up what is missing and changes nothing else —
with one exception: a database last migrated by a build from before 2026-10-21, when the server's
migrations were folded into one baseline, cannot be carried forward. The API then exits at start with
`migrations.before_baseline` in its log and `up` reports that it exited before answering; `reset`, then
`up`, is the remedy, and costs nothing but the rows you wrote.

## 7. The app's live tests against this checkout, in one command

```
node deploy/speleoloc-e2e.mjs --app <SpeleoLoc checkout> [--runs-dir <dir>]
```

This is the check either side runs after a change that touches the wire. It resets this stack,
brings it up from the checkout the script sits in (so the server under test is exactly that commit,
with whatever is uncommitted in it), runs every test file in the app's `test/` that reads
`SPELEO_LOC_SILEXGIS_LIVE` with that switch on and `SPELEO_LOC_SILEXGIS_URL` pointed at the server,
stops the server and the database, and writes a report named for the time and the commit pair —
`<time>Z-silexgis-<commit>-speleoloc-<commit>.md` — with the counts and each failed test's name and the
first line of its error. The whole server log and test output are kept under `.speleoloc-e2e/logs/`
(git ignores it).

- Exit code `0`: at least one live test ran and none failed. `1`: a test failed, or **no live test
  ran** — a live test that does not see its switch registers a passing placeholder, and the report
  counts those separately rather than as passes. `2`: the server never came up; the report says why.
- It refuses to run while anything already answers on the API port, rather than testing a server it
  did not start.
- `--tests a,b` names the app's test files instead; `--keep-data` skips the reset; `--flutter`
  names the Flutter command; `--db-port` and `--api-port` work as for `up`. `--help` lists them.
- A live test opts in by reading the switch. It should create what it needs and remove it again, and
  never assume another live test ran first: the files are run one at a time against one server, but
  in no promised order.

## 8. Two things it deliberately does not do

**It never touches the shared development database.** A SilexGIS checkout also carries
`deploy/docker-compose.dev.yml`, which is the database the web application's own developers run,
published on every interface. Migrating and seeding that one would rewrite somebody else's working
data, and it would look exactly like a successful run of this script right up until their session
broke. This stack has its own project name, its own container, its own volume and its own ports, and
the script passes `docker compose` exactly one file — its own.

**Nothing it publishes leaves the machine.** Both ports are bound to `127.0.0.1`. That is not
belt-and-braces: this installation's passwords are printed in a public document, and a container
port published without an address is reachable from the network even on a host whose firewall says
otherwise, because published ports are inserted ahead of the host's own rules. If you need to reach
it from another machine, tunnel to it; do not rebind it.
