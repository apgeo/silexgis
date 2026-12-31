# Caves and entrances

🇬🇧 **English** · 🇷🇴 [Română](../ro/features/caves-and-entrances.md)

[← Feature reference](README.md) · Workflow: [Record a new cave](../workflows/record-a-cave.md)

---

The cave record is the densest thing in the application. This page walks its whole surface.

---

## The cave list

**Cadastre → Caves**, the cave registry. A server-side table you page through. Columns: name,
code, type, region, surveyed length, depth, entrance count and visibility; sort by name, region,
length or depth. A row opens the cave — from the keyboard, **Tab** to its name and press
**Enter**.

Above the table sit its filter controls — **Search name or toponym…**, **All types**,
**Region**, **Length (m)**, **Filter by tag…** — with **Advanced filter…** for anything they
cannot say, and saved filters. The page's address carries the whole question, so a link opens
it again. All of it is described under
[The cave registry's filter](search-and-filters.md#the-cave-registrys-filter).

From here:

| Control | Does |
|---|---|
| **New cave** | Opens an empty cave form |
| **Show these on the map** | Opens the map drawing the caves this filter finds |
| **Select all found (n) on the map** | Makes the result, up to 200 (or the number your installation set), the map's selection |
| **Export** | GeoJSON, GPX, KML, CSV or zipped shapefile — and [KarstLink](#sharing-caves-in-the-interchange-format) — of everything the filter finds, not only this page; each row starts with the cave's id, and the export is [recorded](history-and-audit.md#map-format-exports) |
| **Deleted caves and features** | [Puts back](#deleted-caves-and-features) what you may restore |

Opened from the map's **List the caves in view**, the registry is cut to what the map showed,
and says *"Only caves in the map's view"* with **Show caves everywhere** beside it. See
[Between a list and the map](search-and-filters.md#between-a-list-and-the-map).

There is also a **Distributions** view over the caves on the page — length histogram, length
against depth, rank–size with a power-law fit, and a breakdown by type. See
[Measurements and statistics](measurements-and-statistics.md#karst-distributions).

## The cave form

Seven sections. Only the name is required.

### Identification
Name · Other toponyms · Identification code · Cave type · Description · Website

### Localization
Region · Hydrographic basin · Valley · Tributary river · Closest address ·
Land registry number · Location notes

### Geology
Rock type · Rock age

### Morphometry
Surveyed length · Estimated length · Real extension · Projected extension ·
Positive depth · Negative depth · Potential depth · Altitude · Volume · Area ·
Ramification index · Cave age

> These are the *declared* figures — what somebody typed in. The application also **computes**
> figures from an uploaded survey and shows the two side by side, including when they
> disagree. See [Measurements and statistics](measurements-and-statistics.md).

### Status
Exploration status (unknown / ongoing / finished / abandoned) · Protection class ·
Show cave · Show-cave length

### Discovery
Discovery date · Discoverer · All known entrances are recorded

**Discovery date** is free text. When it names one year, the cave also stands in that year on the
[charts over time](measurements-and-statistics.md#exploration-over-time).

**All known entrances are recorded** has three answers: *Not stated*, *Yes* and *No*. Say *Yes* when
every entrance known for the cave has its own record here. Say *No* when you know of one that has
not. It is there for studies that compare caves by their number of entrances, where a cave whose
list is incomplete has to be left aside. The cave's page shows the answer once there is one.

### Access
**Visibility** — private / caving group / authenticated users / public.
**Protected location** — *"Exact coordinates and precise-location fields are hidden from
users without explicit permission."* See [Location protection](../admin/location-protection.md).

---

## Entrances

A cave has one or more entrances, each a record of its own with its own position.

| Field | Notes |
|---|---|
| **Coordinates** | Longitude and latitude. Draw on the map or type them |
| **Altitude** | Metres |
| **Entrance type** | From a taxonomy your installation owns |
| **Position quality** | Unknown · GPS · From map · Estimated |
| **Surveyed** | When the position was taken |
| **Main** | The principal entrance; several things default to it |

**Position quality is worth being honest about.** It is the difference between "walk here"
and "search this slope", and it is the one field nobody can reconstruct later.

Add an entrance from the cave's page, from the map's *New entrance here* tool, or by
right-clicking the map.

**Who may edit an entrance.** Whoever may edit the cave may edit its entrances. A rule on one entrance (its page,
**Permissions**) decides for that entrance instead, whichever way it says: you can let somebody edit just that one, or
keep somebody away from it although they may edit the cave. Choosing the main entrance, moving it or deleting it always
needs the right to edit the cave as well, because the cave is drawn there.

---

## What a cave's page grows

Beyond the form, the page accumulates sections as you feed it:

| Section | See |
|---|---|
| **Entrances** | Above |
| **Centerlines** | [Surveys and models](surveys-and-models.md#centerlines) |
| **3D survey models** | [Surveys and models](surveys-and-models.md) |
| **Survey sources** | [Surveys and models](surveys-and-models.md#survey-sources) |
| **Survey statistics** | [Measurements](measurements-and-statistics.md#what-a-survey-measures) |
| **Passage against the mapped structure** | [Geology](geology.md) — with the stereonet of the readings around the cave |
| **Photographs and documents** | [Photographs](photographs.md) · [Documents](documents-and-cabinets.md) |
| **Tags** | Free-form, filterable on tables and map layers |
| **Links** | [Links between records](links.md) |
| **Trips** | The trips that named this cave, newest first — filled automatically |
| **Permissions** | [Permissions](../admin/permissions.md) |
| **Share links** | [Sharing](sharing-and-public-pages.md) |
| **Printed codes** | [QR codes](sharing-and-public-pages.md#printed-qr-codes) |
| **History** | [History and audit](history-and-audit.md) |

The summary line counts them: *n entrances · n centerlines · n 3D models · n attachments ·
n trip logs.*

### The Trips section

You do not add trips to a cave. A cave's **Trips** section lists the trips that named it
through their *What this trip did* fields, newest first, counted by the same rule that decides
what the list may show. If a trip named this cave but you cannot read the trip, it is not
there — and the count reflects that.

---

## A cave is a feature

Under the surface a cave is one kind of [feature](surface-features.md), which is why:

- a cave can be **contained** by something (a karst area) and can contain things (its
  entrances), with breadcrumbs to match,
- containment **inherits location protection downwards**,
- a cave can be **linked** to anything at all by a named relation.

---

## Sharing caves in the interchange format

Alongside the map formats, the cave list's **Export** menu offers **KarstLink (JSON-LD)** — a
description of the caves in the shared speleological vocabulary published by the UIS, so somebody
using different software can read them. It exports every cave the registry's filter finds — the
quick controls and the advanced conditions alike — not only the page on screen. While the
registry is cut to the map's view it is unavailable: *"Not while the list is cut to the map's
window — clear the window to export the whole filtered list."* The reason is protection: the
interchange file includes a protected cave whatever its position, so a file cut to a window would
have to decide by that position which protected caves belong in it — and the list of caves in the
file would then hint at where they are. One file holds at most 5,000 caves;
a larger set is refused, and the dialog asks you to narrow the filters and export in parts rather
than handing over a file that stopped at a limit.

**It asks one question first, and it matters.** If any of the caves in the export has a
protected location, the dialog says how many, and asks what the file should
say about them. There are three answers:

- **Include them with no coordinates** — everything else about the cave travels, no coordinates
  at all.
- **Leave them out of the file.**
- **Place them on the protection grid** — the same rounded position the map shows to people who
  may not see the exact one.

**The exact position is not offered, to anybody.** Not to an administrator, and not to the person who
recorded the cave. A file goes on existing after the permissions that produced it have changed, so
this application will not write a protected position into one.

**The file says what was decided.** Each cave states which of the three was applied and, where a
position was rounded, how far it may be from the truth; a header says how many caves are in the file
and how many were deliberately left out — so nobody counting the caves in the file mistakes it for a
count of the register.

Tick **Remember this answer, and stop asking me** and you will not be asked again — the answer
follows your account to every browser. A second menu item, **KarstLink (JSON-LD) — change my
answer…**, lets you change it, and if the server refuses a request the dialog comes back rather than
failing quietly.

Every interchange export is recorded in the [history and audit trail](history-and-audit.md), together
with which caves were exported and how their positions were treated.

---

## Numbers in other registers

A cave often has an entry elsewhere — in [Grottocenter](https://grottocenter.org), the international
community cave database, or in a national cadastre. The cave page has a small section for recording
those numbers, so the link travels with the cave and appears in an interchange export.

If your administrator has turned the Grottocenter lookup on, a button there asks Grottocenter whether
it already knows this cave. **Only the cave's name is sent** — never its position — and only the
number you accept is kept. Most installations will see "your administrator has not set this up", and
nothing leaves the installation in that state.

**One caution.** A Grottocenter entry publishes coordinates. So for a cave whose location is
protected here, the interchange export deliberately leaves the external link out: publishing it would
hand over the position the file is withholding.

---

## Deleting and restoring

**Delete this cave?** — and note that on features generally, *contained features are deleted
with it*: a cave takes its entrances and its survey lines. The confirmation says what is about to
happen: **nothing is removed, and it can be restored from Deleted caves and features.** Deleting
a single entrance from the cave's page says the same. Everything is recorded in the
[history and audit trail](history-and-audit.md).

A deleted cave is **gone from everywhere at once** — the list, the map, search, the trips that
named it — and its own address answers as though it had never existed, to its owner too.

### Deleted caves and features

**Caves → Deleted caves and features** (the same button is on the **Features** list) shows the
deletions **you may undo**, most recent first.

| Column | What it shows |
|---|---|
| **Name** | What was deleted, and under it where it sat — an entrance is told apart by its cave |
| **Kind** | Cave, Entrance, or the feature's type |
| **Deleted** | When |
| **Deleted with it** | What went along — *1 entrance*, *2 entrances, 3 other objects* |
| **Removed for good** | *Not scheduled*, or how long it has left on an installation that removes them — *in 12 days*, *within a day* |

- **One row is one deletion, not one object.** A cave deleted with two entrances is one row that
  says *2 entrances*; restoring it brings all three back. An entrance you had deleted *before*
  deleting its cave is a deletion of its own: it is listed once the cave is back, and stays
  deleted until you restore it too.
- **Whoever may delete something may restore it.** The list is worked out row by row from that
  rule, so somebody who may delete nothing sees an empty one. An entrance can also be restored by
  whoever may edit its cave, since that is who can delete it from the cave's page.
- **The list never says where anything is.** It carries no coordinates at all, and a restored
  cave opens showing exactly the position you could see before — approximate if it was
  approximate for you. You are not shown, or counted, anything you could not read before it was
  deleted.
- **Restore** asks first, brings the cave or feature back with everything deleted along with it,
  and opens it. A **trip that named the cave names it again.**
- Something **inside a deleted cave or area cannot be restored on its own** — the page says what
  to restore first.
- A restored cave whose **name was reused meanwhile** simply stands beside its namesake: names
  are not unique.
- A **survey line** is not restored on its own. It returns with its cave when the two were
  deleted together.
- Deleted caves and features are **kept for ever, unless the person who runs the installation says
  otherwise**. They may set a number of days, after which a deleted cave or feature is no longer
  listed, cannot be restored and is removed for good — see
  `SILEXGIS__Features__DeletedRetentionDays` in the
  [installation guide](../../INSTALL.md#configuration-reference). The confirmation before a delete
  then says after how long.
- When that happens the cave goes with everything deleted along with it and its 3D survey models.
  **Photographs, documents and survey files stay** in the library, and a trip that named it stays
  without it. Something inside that was deleted later holds the whole deletion back until its own
  time runs out.
- **Some are kept all the same** and stay *Not scheduled*: anything whose location is protected or
  that is linked to something protected, a cave that a rule denies to somebody, and a cave that
  still has a phone's map sheet or recording or a linked survey repository. The position of a
  photograph, for one, is withheld because of the protected cave it belongs to, and would no
  longer be if the cave were gone.

---

Workflow: [Record a new cave](../workflows/record-a-cave.md) ·
Related: [Surface features](surface-features.md) ·
[Measurements and statistics](measurements-and-statistics.md)
