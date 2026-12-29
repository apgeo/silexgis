# Survey data, other systems and public shares of a linked repository

🇬🇧 **English** · 🇷🇴 [Română](../ro/features/repository-data-and-sharing.md)

[← Feature reference](README.md) · Related:
[Building a survey from a git repository](topodroid-uploads.md#building-a-survey-from-a-git-repository-experimental) ·
[The pipeline file](pipeline-file.md) ·
[Outside addresses and public shares (administrators)](../admin/outside-addresses-and-public-shares.md)

---

A repository linked to a cave builds **releases**, and somebody who holds *Publish* on it publishes a
release: its 3D model becomes the cave's survey model, its drawings become the cave's documents, and so on.
Three more things can follow a publication. **Each does nothing until somebody asks for it**:

| What | Asked for by | Does |
|---|---|---|
| [Survey data](#survey-data) | the repository's settings, or its `silexgis.pipeline.yaml` — and then allowed by a person | Reads the surveyors' names, the survey sessions, and the stations marked as entrances and leads, so that a person can bind them to the roster, the trips and the cave |
| [Telling other systems](#telling-other-systems) | the repository's settings, or its file — naming an address an administrator defined | Sends a short signed message to a club's website or a relay after every build or every publication |
| [Public sharing](#public-sharing) | somebody who may share the repository's caves — and then opened by a full administrator | Gives a public page, and a public address for each file, that serve the newest published files, or keep one published version |

All three live on the cave's **Repositories** card: open a repository's row to see the **Survey data** and
**Public sharing** panels, and its settings for **Other systems**.

---

## Survey data

### What is read

A survey compiled by Therion says who surveyed it and when. When it is asked to, SilexGIS reads that from
two files of the published release:

- **The SQL export** (the compiler's database export, the `sql` output): the surveys and their sessions — a
  session's date, its survey, its title and its length — and the people each session names in its team. Only
  these are kept. The file is read as text and **nothing in it is run**; the stations and shots it also holds,
  with their coordinates, are skipped and never stored.
- **The published 3D model**: the stations the survey marks as an **entrance** and as a **continuation**
  (a lead), by their names. A station so marked that has no name of its own cannot be followed from one
  survey to the next and is left out; the panel says how many were.
- **The list of continuations**, when the target makes the output *List of continuations (HTML)*: the ways on
  that are **drawn on the survey's maps** with a text, and not marked on a station. No drawing is read.

Nothing is read until it is asked for. In the repository's settings, under an output, choose
**Published as → Survey data: names, sessions, stations** on its `sql` output. In the repository's own file,
publish that output to `data`:

```yaml
version: 1
kind: therion-project
targets:
  - id: main
    thconfig: therion/example.thconfig
    outputs:
      - lox
      - id: sql
        export: { type: database, format: sql }
        publish:
          to: data
          bind: { persons: review, sessions: review, entrances: review, leads: review }
```

`bind` is optional: left out, all four are read. `off` stops reading that kind and hides its tab; what was
read of it before is kept and marked as no longer in the survey. `review` — a person decides each one — is the
only other value: a file that asks for `on` or `propose` is refused with *"Binding without review is not in
this version of SilexGIS."* Only one output of a target can be read as data, and only an SQL export can be:
the catalogue's `sql`, or a file of the project's own whose name ends in `.sql`. Entrances and leads come from
the target's published 3D model, so a target that reads data and publishes no model has no stations to show.

### Names with accents

SilexGIS asks the compiler for its own `sql` export in UTF-8, so the names keep their accents and letters.

An export line of the project's own has to ask for it itself. Without an encoding the compiler writes names in
its default character set, and it does not only drop accents: **some letters become `_`**, and matching cannot
recover them. Give the line the encoding:

```
export database -o survey.sql -enc utf-8
```

To have that file read instead of the catalogue's, keep the configuration's own exports and publish the file to
`data`:

```yaml
targets:
  - id: main
    thconfig: therion/example.thconfig
    ownExports: true
    outputs:
      - lox
      - id: survey-data
        from-thconfig: therion/survey.sql
        publish: { to: data }
```

Therion writes a relative output path beside the configuration that names it, so `-o survey.sql` in
`therion/example.thconfig` is `therion/survey.sql`.

A name read earlier without its letters stays as it was until the project is built, published and read again. A
name that only lacked its accents is then corrected where it stands, with whoever it is bound to. A name that
had `_` in it comes back as a new, open name, to be bound again: SilexGIS does not guess which letter the `_`
stood for. The old one goes, or stays marked as no longer in the survey when somebody had decided about it.

### Asked is not allowed

Saving the repository's settings with the survey data chosen is the allowing: the person who saves is the
person who decided. **A `to: data` that arrives in a commit of the repository's own file reads nothing.** The
panel then says only:

> The repository's file asks SilexGIS to read the surveyors' names and sessions of target main from its export.

with **Allow**, for whoever may change the repository. Once allowed, a target stays allowed whatever later
commits say; a file stops the reading with `bind: … off`, or by publishing the output to something else.

### When it is read

After every publication of an allowed target, and when somebody who may change the repository presses
**Read again**. The panel says where each target stands: *being read*, *waiting to be read*, *read from
publication 12 · 3 names and 5 sessions*, or that the last reading failed — and why — with **what was read
before kept**.

| The panel says | Why |
|---|---|
| The export could not be read as the compiler's SQL. | Not valid UTF-8, a string left open, a row with the wrong number of values, a survey tree that loops or names a parent that is not there, or one value longer than 1,000 characters |
| The export is larger than SilexGIS reads. | Over 512 MiB, or more surveys, sessions, people or team rows than a reading takes |
| Reading the export took longer than SilexGIS allows. | Thirty seconds for the whole reading |
| The export holds no survey, session or person. | |
| The export is no longer in the build store. | |

A refused file is not tried again by itself: the same file would fail the same way. Correct it, publish again,
or press **Read again**.

The SQL export covers the whole project, whatever the configuration selects. When the repository has one
target, every session is kept. When it has several and the target also publishes a 3D model, only the sessions
of that model's surveys are kept, and the panel says how many were left out. When it publishes no model, or none
has been read yet, every session is kept, and the panel says beside the figures that they may count the surveys of
other targets too.

A centreline written outside every named survey belongs to the project as a whole. Its sessions are kept like
the others, with **The whole project** in place of a survey's name.

### Nothing is written without a person

What is read is **evidence**: rows of the repository, shown on its card, that change nothing else. Each row
waits until a person binds it, ignores it, or leaves it. The panel's tabs — **People**, **Sessions**,
**Entrances**, **Leads** — each filter by state:

| State | Means |
|---|---|
| **Open** | Nobody has decided yet |
| **Bound** | A person said who or what it is |
| **Ignored** | A person said it is nobody of the roster, or nothing worth a point — it is proposed no more |
| **Gone from the survey** | The latest reading no longer has it. See [Gone from the survey](#gone-from-the-survey) |

> Nothing is ever deleted from here: unbinding leaves the entrance or the lead as it is.

The same holds for people and trips: unbinding a name leaves the roster person, unbinding a session leaves the
trip. Ticking several rows offers **Bind as proposed**.

Every act needs, first, the right to see the repository (to read the panel) and the right to change it (to do
anything in it), and then **what the thing it writes to would ask anyway** — the panel never lets somebody do
to the roster, a trip or the cave what they could not do on that page:

| Act | Also needs |
|---|---|
| **Bind** a name, or **Choose…** a roster person | the right to read the roster, and that person |
| **Add to the roster…** | the right to keep the roster |
| **Find the trip…**, **Bind** a session | to read the trip and change it |
| **Create a trip…** from a session | the right to record trips |
| **Bind to it** — an existing entrance or lead | to see that entrance or lead with its exact position |
| **Add as a new entrance…** | what adding an entrance to the cave needs: the right to change the cave, and its exact position |
| **Add as a lead…** | the same as an entrance, and the right to create features |
| **Move to the survey's position…** | the right to change that entrance, and its exact position; for the cave's main entrance, the right to change the cave too |
| **Not in the roster**, **Ignore**, **Unbind**, **Open again** | nothing more |

An act refused for a right says which one is missing; a button you may not use is shown disabled with the
reason.

#### People

Each row is a name as the survey writes it, with how many sessions name it and in which years. To somebody
who may read the roster, the panel also proposes who it is — **Probably** a person, or **Several people
match** — using the same matching as a tracking import: the whole name, the name in any order, a first name
and an initial, an initial and a surname, a first name alone. Accents do not count when matching. A proposal
from part of the name says so: *Matched on an initial and the surname only*. A reader without the right to
read the roster sees the survey's names and their state, and no proposal.

- **Bind** takes the proposal; **Choose…** searches the roster for somebody else.
- **Add to the roster…** adds a person under a full name you can correct first, and binds the row to them.
  Nobody is added twice: when the roster already holds somebody of exactly that name, nobody is added — to
  somebody who may read the roster, the panel offers to bind to them instead.
- **Not in the roster** ignores the row. **Open again** undoes any of these; the roster person stays.
- **Bind as proposed**, over several ticked rows, binds **only whole-name matches** and leaves the weaker ones
  for you to look at one by one, saying how many.

A binding only *names*: the sessions show the roster person instead of the text, and the trip suggestions
count them. It writes nothing to the roster person, a trip or an account. Two names bound to one person — a
full name and an abbreviation such as *Ion A.* — is the ordinary case. When a bound person is merged into
another, the binding follows the person kept; when a bound person is deleted, the row says *Bound to somebody
who was removed*.

#### Sessions

Each row is one session of one survey: its date, the survey, its length, its team, and the trip it is bound
to — or *Bound to a trip you cannot see*. **Find the trip…** offers, at most ten at a time:

> Only trips that already list this cave, on the session's day, are offered. To bind a session to another
> trip, add the cave to that trip first, on the trip's own page.

A day either side is offered too, and the trips are ordered by how many of the session's bound people were on
them (*3 people in common*). A session with no date is offered the trips that list the cave, newest first.
There is no free search of trips.

When the trip was never recorded, **Create a trip…** opens the ordinary new-trip form with the session's date, this
cave, the people already bound from its team, and a title. **Nothing is recorded until you save the form**; the
session is then bound to the trip. When the survey has other open sessions of the same day, tick the ones the trip
is about: they make one trip. Names nobody is bound to are listed above the form and are not added. If a trip of that
day already lists the cave, the dialog says so first.

**Bind** marks the trip as having surveyed this cave — the cave is listed on the trip under that role, as
every trip page, the cave's trips and the statistics read it. **Nothing else of the trip changes**: not its
dates, its people, its surveyed length; **Bind** creates no trip. **Unbind** reopens the session and leaves the trip
as it is — the trip still says it surveyed the cave, and that is corrected on the trip if it is wrong.

#### Entrances and leads

Each row is a station the published model marks as an entrance, or as a continuation, with what of the cave
is near it:

| The panel says | When |
|---|---|
| *15 m from Intrarea de sus* | An entrance within 15 m of an entrance of the cave; a lead within 5 m of a lead |
| *120 m from Intrarea de sus* | An entrance within 500 m of one of the cave's — probably the same entrance, placed elsewhere |
| *Nothing of the cave is near* | Nothing within those distances |
| *3.4 km from the cave — check the survey's coordinate system* | More than 2 km from the cave's own point and from every entrance: the ordinary sign of a survey fixed in the wrong zone, or with its easting and northing swapped |

The list shows no coordinate, only distances, and only of things you may see with their position.

The **Leads** tab also lists the ways on **drawn on the survey's maps**: Therion's `continuation` points with a text,
read from the output *List of continuations (HTML)* when the target makes it. Each shows its text, how far it was
explored, and the nearest station. The drawing does not say exactly where the point is, so a lead added from it is
placed at that station, and the dialog says so; one with no station near it cannot be added. If the text in the
drawing is changed, it appears as a new lead and the old one shows *No longer on the survey's maps*.

- **Bind to it** binds the station to that entrance or lead. It keeps the position the cave's record holds: **binding
  moves nothing**.
- **Move to the survey's position…**, on a bound entrance, shows where the entrance is now, where the survey has it,
  how far apart they are, and the survey's coordinate system. **Move the entrance** is your edit of that entrance: its
  history says the position came from the survey, and it can be put back from there. More than 2 km asks a second time.
  When it is the cave's main entrance, the cave's own point moves with it. **Later surveys never move it by
  themselves.**
- **Add as a new entrance…** adds an entrance to the cave at the survey's position. **Add as a lead…** adds a
  continuation point under the cave, private, with the cave's owner and club, as an entrance is. Each opens a
  confirm that says what will be written, in whose name, who will see it — *People who can see the cave's
  exact location will see it* — and *The survey places it 85 m from the cave's own point*. For a station more
  than 2 km away a second, explicit confirm asks *Add it there anyway?*. A new entrance is the cave's main
  entrance only when the cave had none.
- A lead added here *appears on an expedition's list of leads once a trip names it*: no trip names it by
  itself.
- **Ignore** — not an entrance of the register, or not a lead worth a point.
- A survey with no coordinate system has no place on the earth: its stations can be bound to what exists, and
  nothing can be added from them.
- When the model the stations came from is no longer published, the panel says so and offers to take them
  from the other model the target publishes, saying first how many bound stations that model does not have.

What an entrance or a lead *is* afterwards — its state, its grade, its note — is edited on the feature itself.

### Gone from the survey

A row the latest reading no longer finds is not deleted when somebody bound or ignored it: it shows **No longer
in the survey**, for a station **No longer marked in the survey**, for a drawn lead **No longer on the survey's
maps**, and what it is bound to stays as it is.
An open row that is gone is simply removed.

A session has no name in Therion, so SilexGIS knows one by its survey, its date and — for two sessions of one
survey on one day — its length, title and team. **A survey renamed or moved, a date corrected**, or one of
those corrected for two sessions of a day, makes the session look new: it appears as an open row, and the old
one as gone from the survey, the trip untouched. Bind the new row and leave the old.

A station marked as a lead in one survey and no longer marked in the next is **evidence that somebody
changed it** — the moment for a person to look. Nothing changes the lead's state by itself.

---

## Telling other systems

A club's website can be told when its survey has a new publication, and rebuild its page, without anybody
copying files by hand. SilexGIS sends **a short signed message** to an outside address:

- **after every build** of the repository's own branch — succeeded, failed or stopped, whatever started it (a
  trial build is not told);
- **after every publication** — by hand or automatic, a rollback included, and also a publication that
  changed nothing, whose files are then listed as unchanged.

**The address itself is defined by an administrator**, once, under *Outside addresses* — with an id, the
repositories it is for (one club's, or every repository of the installation) and its signing secret (see
[Outside addresses](../admin/outside-addresses-and-public-shares.md#outside-addresses)). A repository only
names an address by its id: the address and its secret are never in the repository.

In the repository's settings, **Other systems** has two lists, *After every build, tell* and *After every
publication, tell*, offering the addresses that take this repository. Saving the settings allows what they
name. In the repository's own file, the same two lists are `after-build` and `after-publish`:

```yaml
version: 1
kind: therion-project
inputs: { thconfig: therion/example.thconfig }
after-publish:
  - uses: webhook
    with: { endpoint: example-club-site }
```

Each list holds up to eight steps; `webhook` is the only step there is, and naming one address twice in a list
is refused. Given in the file, a list replaces the template's. A change of either list compiles nothing again
and makes no new release.

### A repository's file asks; a person allows

An address that arrives in a commit of the repository's file sends nothing yet. The settings show it as
**Asked for by the repository's file**, with **Allow**, for whoever may change the repository. **The allowing
covers that address for that one event only**: naming the same address under the other key asks again. This
way a commit alone never makes SilexGIS tell an address something it was not told before.

An id that names no address of this installation, or one that does not take this repository, is not an error
in the file: the settings show it *Not available on this server* and it is never sent to. A file written for
one installation still builds on another.

### What is never sent

> A message never contains a position, a cave's name or a person, and nothing is sent about a repository of a
> cave whose location is protected.

A message carries the repository's id and name, the build's or the publication's numbers, dates, branch and
commit, and — after a publication — the published files' names, sizes, hashes and whether each changed. When a
cave of the repository is protected, the settings say *Nothing is sent: a cave's location is protected*. The
message's form, and how a receiver checks its signature, are on the
[administrators' page](../admin/outside-addresses-and-public-shares.md#what-a-message-says).

---

## Public sharing

A **public share** is a page of one repository that anybody with its address can open without an account: a
title, a text, and up to twenty of the repository's published files, each with **Download**. It is how a club
puts its newest plan and model on its website, or hands them to a newspaper, without signing anybody in.

**Public sharing is off on an installation until its operator switches it on**, and while it is off the panel
is not shown at all. Only drawings and models can be shared — the 3D models (`.lox`, `.3d`), the plans and
extended elevations in PDF and SVG, KML and DXF, and a file of the project's own that is a PDF, an SVG, a
`.lox`, a `.3d` or a KML. **Never** the SQL or CSV export, the survey and continuation lists, a shapefile or an
HTML page: those name every station and person of the project.

### Making a share

**Share files…** on the **Public sharing** panel. It needs *Publish* on the repository and the right to
**share every cave the repository is linked to**, and it is refused while the repository publishes every build by
itself. A cave whose location is protected needs a step more, see
[A cave whose location is protected](#a-cave-whose-location-is-protected). Then: a title, a text shown on
the page, an end date (none, or one up to what the installation allows), **Which version** (see
[Always the newest, or one version](#always-the-newest-or-one-version)), the files — each with a label and
the last part of its address — and the sentences that say what sharing means:

> Anybody who has the address can download these files. They show the cave's passages over a coordinate grid,
> and they name the people who surveyed it.
>
> Withdrawing the share stops new downloads. It cannot take back copies already downloaded.
>
> Every file follows the newest publication: whatever is published later is public at once.
>
> A full administrator looks at the files once, before the share opens: whatever is published later is public
> without a second look. The full administrators are told of each such publication, and the share is marked until
> one of them looks again.
>
> Every file's address contains this share's address: whoever is given one file's link can open the whole
> page, and the address cannot be changed later without breaking links already placed.
>
> The share closes by itself if the location of a cave this repository is linked to becomes protected and nobody
> confirmed that cave, if the repository is linked to other caves, or if it starts publishing every build by
> itself. SilexGIS cannot see what else the drawings show.

and two boxes that must both be ticked: *I have read this*, and *These files show only: Peștera Exemplu. I
have checked that they show no other cave whose location is protected.* — with the names of the caves the
repository is linked to. Who ticked, when, and for which caves is recorded.

### Always the newest, or one version

**Which version** is chosen when the share is made, and cannot be changed later: make another share instead.

- **Always the newest published** follows the publications: whatever is published later is public at once.
- **One published version, which stays the same** goes on serving that version's files after later publications.
  Corrections published later do not reach it. The server keeps those files while the share is open; withdrawing the
  share lets them go. Its page says which release it shows, and when a newer one exists it says so, without a link
  to it.

If somebody deletes or replaces by hand the document of the cave that a kept version made, the file leaves the share,
and publishing again does not bring it back.

### A cave whose location is protected

Files of a protected cave are not shared unless you confirm it **for that cave, by name**. The dialog then shows a red
warning:

> Anybody who has the address learns where this cave is: the drawings and models carry its coordinates. People pass
> addresses on.
>
> A download cannot be taken back. Withdrawing the share, or protecting the cave again, does not remove a copy
> somebody already has.

You need to see exactly where the cave is, and to be allowed to share it. Your name, the time and the caves are
recorded, and the share is marked **Protected cave** for the administrators, who still open every share.

Such a share closes by itself, until somebody confirms it again, when:

- SilexGIS finds that you may no longer see exactly where the cave is, or no longer share it — it looks at every
  visit, and every few minutes without one. A right given back later does not open the share again;
- your account is deleted;
- another cave is linked to the repository, or a cave you did not confirm becomes protected;
- this cave stops being protected and is then protected again.

While your account is only locked the share is closed too, and it opens again by itself with the account. **The public
page never says that a cave is protected, nor why a share is closed.**

### Files made over a cave the repository left

A published version remembers the caves the repository was linked to when it was made. If the repository is not linked
to one of them any more, the dialog names that cave, and you can share the version only when you may share that cave
too. Versions you may not share are not in the list. The administrators see the cave's name beside the share.

### Everything the repository draws becomes public

**SilexGIS checks the caves the repository is linked to. It cannot see what the drawings show.** A repository
linked to Peștera Exemplu whose Therion project also holds the survey of a neighbouring cave draws that cave
too, on the same plan, over the same grid — and SilexGIS has no way to know. That is why the second box exists,
and why a full administrator looks before a share opens: the person who knows the survey is the only check
there is. A share of a repository linked to several caves closes whole when any of them becomes protected and nobody
confirmed that cave.

### A full administrator opens it

A new share does not open by itself. It *opens when a full administrator has looked at it*: the repository's
managers and the installation's full administrators are told that it waits, and a full administrator opens it
from the administrators' page after downloading its files. Until then its address leads nowhere. Adding a file
to a share, or confirming it again for other caves, sends it back to wait for a full administrator.

### Later publications are public without a second look

A share that follows the newest publication serves **the newest published** file of each output, so **every later
publication is public at once**, with nobody looking again. (A share that keeps one version is not touched by later
publications.) What SilexGIS does instead is make each such change seen: every publication
that changes a file of an open share is recorded, the full administrators are told, and the share is marked
**"published since it was opened"**, with the date, on the repository's panel and on the administrators' page,
until a full administrator looks at it again. A change of the share's title, text, end date or a file's name on
its page after it was opened is marked the same way (**"changed since it was opened"**). A mark asks for a second look; it does not close
the share. The Publish dialog says so too: *N public shares follow these files: what you publish is public at
once.*

### What closes a share by itself

A share is checked at every request, page and file alike. It answers nothing — the same *This address does not
lead anywhere* as an address that never existed — while any of these holds:

| The panel says | What brings it back |
|---|---|
| Waiting for a full administrator | A full administrator opens it after looking at the files |
| Closed: a cave's location is protected | **Confirm again…**, naming the protected cave, and then a full administrator; or the cave's location being no longer protected |
| Closed: nobody answers any more for sharing its protected cave | **Confirm again…** — by somebody who sees exactly where the cave is and may share it |
| Closed: something about its caves changed (shown when you cannot see one of its caves) | **Confirm again…** — by somebody who may see every cave of its files |
| Closed: the caves of this repository changed | **Confirm again…** for the caves the repository has now — by somebody who may share them all |
| Closed: a cave of this repository no longer exists | Confirming again; if the published release still names the cave that is gone, publishing again first |
| Closed: the repository publishes by itself | The repository no longer publishing every build by itself |
| Ended | Nothing: its end date passed, or the installation's longest life for a share. Make a new one |
| Withdrawn | Nothing. Make a new one |
| This server no longer shares | The operator switching sharing on again — what was never withdrawn reopens |
| Nothing left to show | Publishing the files again, or changing the share |

One file of a share can drop out while the rest stay: a file *No longer published* (its output was renamed or
removed), and a file *Replaced or deleted by hand in the cave — not served*. A file written into the cave — a
document, the model, a map sheet — is public only while the cave still shows that file, so replacing or
deleting it on the cave's page takes it out of the share; the cave's page says so (*It is also public through a
share…*). **Unlinking the repository** ends its shares with it, and the confirmation says how many.

### Withdrawing

**Withdraw**, on the panel, for whoever holds *Publish* or *Manage* on the repository:

> The address stops working at once and cannot be brought back.

The next request of the page or of any of its files is refused; no download address outlives it. It cannot
take back a copy somebody already downloaded. A full administrator can withdraw every share of the installation
at once.

### The public page

The share's address is `https://<the installation>/p/builds/…`; **Copy address** on the panel gives it, to
whoever may share the repository. The page shows the title, the text as plain text, the caves' names, and each
file: its label, size, *Release 12 · published 20 December 2026*, and **Download**, and the end date when there
is one. A share that keeps one version says so: *This page shows release 12, published 20 December 2026, and does not
change when a newer one is published.*

- **View in 3D**, beside a `.lox` or `.3d` model, draws it on the page. Nothing of the viewer is loaded until somebody
  presses it; a browser that cannot draw in 3D says so, and the download stays.
- **Download everything (zip)** gives all the files at once, when there are two or more and together they are within
  the size the operator allows (1024 MB unless set otherwise). A file that stops being shared during the download is left
  out, and named in `NOT-INCLUDED.txt` inside the zip.

There is no preview of the drawings and no map. **The page says nothing about protection**: it cannot promise
what a drawing does not show. The share's files and the data its page reads ask search engines not to index
them; a link posted publicly can still be found and followed.

### For a club's website

- **Link to a file's address** — the address of its **Download** on the share's page — rather than fetch the
  file for every visitor. In a share that follows the newest publication, that address always gives the newest
  published file, so a button on the club's page never needs changing.
- The installation limits what one address may take: requests a minute, **at most two public files at once**,
  and one answer is cut off after a time limit the operator sets. A site that fetches the files on its own
  server sends every visitor from that one address, so fetch once, keep the copy, and ask again with
  `If-None-Match` — an unchanged file answers *not modified* and costs nothing. A file that is busy answers *too
  many requests* with a *Retry-After*.
- **A script in a visitor's browser cannot read the page's data from another origin.** A plain link works; a
  fetch from the club's own server works; a script on the club's page that reads the share's page does not.
- **A file's address gives away the whole share**: it contains the share's own address. Give it to somebody,
  and they can open the page and every other file of it.
- To refresh the site's copy as soon as something is published, combine the two: an
  [outside address](#telling-other-systems) told after every publication says which files changed.

---

## What none of this does

- It never moves a position by itself: an entrance moves to the survey's place only when a person asks for it. It never
  deletes a person, a trip, an entrance or a lead, and records a trip only when a person saves the form.
- It never reads a survey's data, tells an outside address, or opens a share because a commit asked: a person
  decides each.
- It never sends a position, a cave's name or a person to an outside address, and never tells anything about a
  repository of a cave whose location is protected.
- It never makes a share public before a full administrator has looked at it, never shares the files of a protected
  cave unless a named person confirmed that cave, and never claims, on the public page, that a drawing shows nothing
  protected.

---

[← Feature reference](README.md) · [The pipeline file](pipeline-file.md) ·
[Building a survey from a git repository](topodroid-uploads.md#building-a-survey-from-a-git-repository-experimental) ·
[Outside addresses and public shares](../admin/outside-addresses-and-public-shares.md) ·
[Sharing, QR codes and public pages](sharing-and-public-pages.md)
