# Surveys, centerlines and 3D models

🇬🇧 **English** · 🇷🇴 [Română](../ro/features/surveys-and-models.md)

[← Feature reference](README.md) · Related: [3D view](3d-view.md) ·
[Measurements and statistics](measurements-and-statistics.md)

---

SilexGIS displays surveys; it does not compile them. You bring the output of Therion or
Survex, and the application draws it, measures it, projects it on the map, and keeps the
sources you made it from.

Everything here lives on a **cave's page**.

---

## 3D survey models

**Upload model.** Accepted: **Therion `.lox`**, **Survex `.3d`**, or **cave walls as a binary
`.stl`** — up to 100 MB.

A **laser scan** goes in through the same card — **Upload point cloud** takes a `.laz` / `.las`
file or a raw MANDEYE scanner recording — and has a page of its own:
[Point clouds (LiDAR scans)](point-clouds.md).

State: *Waiting its turn → In progress → Ready*, or *Could not be processed*.

A model is drawn in the **survey viewer** (CaveView.js) and, for walls, in the
[3D scene](3d-view.md). Walls are either a `.stl` you upload or, where the survey itself holds
enough to build them, [made from the `.lox` or `.3d`](#walls-from-a-lox-or-3d).

**The viewer lays itself out for the size it is shown at**, which is a question about the pane
it is in and not about your screen. In a pane under about 1000 pixels wide the compass and the
inclination dial are drawn at half their size, and on a phone at a quarter, so that they do not
stand over the cave they are there to orient. The **pictures of a station** stand in a column at
the left edge of the model, at half the size they used to have beside the station, where they
cover none of the passages; a picture's caption is shown when you point at it and in the viewer
it opens in. Where several people of a tracked trip are at stations that are close together on
screen, their name labels are set one under the other instead of over each other.

**Where the photographs were taken is marked over the model.** A photograph has no position of its
own underground — there is no satellite fix in a cave — so its place is the station it is linked
to: link a photograph to a station (click the station, then **Link this…**) and a small camera stands just
above that station, with how many photographs where there is more than one. Press the camera to
show that station's pictures; press one of them to open it. A photograph linked to a passage or to
a whole survey rather than to a station is not marked, because it has no single place.

**The size of station names is yours to set.** With the viewer's toolbar comes a small **Aa**
control in the model's top right corner: 40 %, 60 %, 80 %, 100 %, 125 % or 150 % of the viewer's
own size. A survey names every station by its whole path, and a busy passage at full size is a
wall of text; make it smaller until it is not. The choice is kept in your browser and applies to
every model you open.

### The current model

A cave keeps every model ever uploaded — uploads are never overwritten, so a corrected re-export
is a second model beside the first. One of them carries the **Current** mark, per kind: the
current **line plot** (`.lox` / `.3d`) is what the map's extracted centerline and the
[measurements](measurements-and-statistics.md) read; the current **walls** (`.stl`) are what the
3D scene draws — and where a cave has no current `.stl`, the scene draws the walls built from its
current line plot instead. The **first** model of a kind is current and stays so until you choose
another — a second upload may be a corrected re-export or a survey of one side passage, and only
you know which — so use **Make current** on the model that should take over, once it has finished
processing. For a line plot the choice also makes its centerline the cave's shape on the map, and
making a survey's centerline the default does the same from the other side: the map and the
figures always describe the same survey. Deleting the current model passes the mark to the newest
one left.

**Choosing it while you upload.** When the cave already has a current model of the kind you are
uploading, the upload dialog offers to make the new file the current one **once it has been read**
(for walls, once converted). Until then the model the cave has stays current — there is nothing to
measure or draw from a file that has not been read — and the list moves the mark by itself when the
reading ends. Two things leave the mark where it is: a file that cannot be read, and somebody choosing
another model while yours was being read, because theirs is the later choice. Reading a model again
later does not make it current again; use **Make current** for that.

### Reading a survey into rows

A compiled survey is not left as a file the browser draws. It is **read into its stations and
shots**, which is what makes the [statistics](measurements-and-statistics.md) possible. The
plot can be viewed while that is happening; the list updates itself when the reading is done.

A model is read once, when it arrives. **Read again** on its row asks for the stored file to be
read a second time, and what the last reading produced — stations, shots, the extracted centerline,
the walls built from the plot — is replaced by what this one produces. Nothing is uploaded, the
model stays the same model, and trips tracked on it stay on it. It is there for two cases: a
reading that **failed** for a reason that has since gone, and an **upgrade** that reads surveys
better than the version that read yours. You need to be able to edit the cave; it is not offered
while a reading is already waiting or running. An administrator can ask the same of every line plot
at once — see [Maintenance sweeps](../admin/maintenance.md).

A model that has been read stays **Ready** while it is read again, with **Being read again**
beside it: the cave keeps its figures and a trip tracked on the model keeps its drawing, from the
earlier reading, until the new one replaces it in one step. If the new reading fails, the model
keeps the reading it had and whoever asked is notified why. Only a model that holds nothing — one
whose reading failed — goes back to **Waiting its turn**. A wall mesh (`.stl`) can be converted
again the same way, and its earlier conversion is replaced.

A line plot read by an earlier version of SilexGIS than the one now running says **Read by an
earlier version** beside **Ready**. Every model records which version of the reader produced its
stations and legs, and a later one may keep more of the file — the day each leg was surveyed, for
one. The model is in use as it is; **Read again** gives it what the present version keeps, and an
administrator does that for every such model at once with the survey-dates sweep — see
[Maintenance sweeps](../admin/maintenance.md#survey-dates).

**Stations the file gives no name.** A compiled survey can hold a station its file wrote no name
for — only a number, the place the station has in that file. It is a station like any other and is
read like any other. What it is called follows the drawing, so that a station pressed in the model
and the same station among the rows carry one name:

| Survey | A nameless station is called | On the drawing |
| --- | --- | --- |
| Therion (`.lox`) | its number in square brackets — `[42]`, after the part of the survey it belongs to | Yes, under that same label; it can be pressed and reported at |
| Survex (`.3d`) | its number behind a hash sign — `#42` | No; the drawing leaves a station without a label out, so the name exists only among the rows |

This is not the far end of a shot fired at the passage wall, which a survey writes as `-` or `.`:
that is no station at all, and none is kept for it.

Two things follow from the number being **the file's and not the cave's** — the next export of the
survey hands it to another station:

- [What a depth means](live-tracking.md#what-a-caves-depths-mean) is declared for the cave and
  outlives any one model, so **a depth cannot be declared at a nameless station**; and a reported
  depth is never placed on a station the drawing cannot show.
- A Therion model read by a version older than this naming holds its nameless stations under
  another spelling, which no press on the drawing matches. **Read again** puts that right; a
  report refused for that reason says so. A position that was already recorded at such a station
  under the old spelling is not rewritten: it stays on the trip's log under the name it was
  recorded with, which no station answers to any more, so it is not drawn. Correct it on its row
  in the trip's tracking tab if it matters. Every station the file names keeps its name, and
  positions recorded at those are untouched.

### Where a survey sits in the world

This is the part people get wrong, so the forms are explicit about it.

- **A `.lox` file has no field for a coordinate system**, so it never says where it is. You
  must say what its numbers mean, or the survey cannot be placed.
- **A `.3d` file states its own** only when the survey was compiled with one. If it does,
  that is used and what you say is ignored.

### Coordinate systems come from the installation, not the internet

When you give an EPSG code — for a `.stl`, or for a survey whose file does not state its own —
the definition is resolved **from the coordinate-system database that ships with the
application**, not fetched from a public web service.

Two things follow:

- **An installation with no route out still georeferences surveys correctly.** Nothing makes an
  outbound request at the moment a survey is read.
- **National grids work.** Romanian Stereo70 (EPSG:31700) is the obvious case: it is not
  hard-coded in the viewer, and on an installation that had to fetch definitions it would lose
  its georeferencing or fail to load at all. It is placed with the Romanian seven-parameter datum
  shift — the same one the map and the [coordinate formats](coordinates.md) use — so a Stereo 70
  survey in the viewer sits where the map puts the cave, not a hundred-odd metres beside it.

If you are used to surveys quietly losing their position on a self-hosted system, this is why
that does not happen here.

### Precision lost before arrival

If the coordinates in a file were too large for the numbers it stores them in, the survey
arrives coarser than it was surveyed. The application detects this and says so:
*"The file lost precision before it arrived."* Re-exporting about a local origin recovers it.

### Comparing two surveys

A cave that was surveyed twice keeps both line plots, and the survey viewer can show them
together. Open one of them — **View in 3D**, beside the map, or in a window of its own — and,
when the cave has another `.lox` or `.3d`, **Compare with…** appears above the model. Choose the
other survey and how the two are shown. You can change between the two ways while comparing, and
**Stop comparing** returns to the one survey you opened.

- **Overlaid** draws both surveys in one view, each in a colour of its own — blue for the survey
  you opened, orange for the one it is compared with — under a key that names which is which. A
  passage that was resurveyed lies on its earlier self, so what was added or moved is what stands
  out in one colour alone. Where the two coincide exactly only one colour can show, and it is the
  orange of the survey being compared with, which is drawn over the one you opened: hide that part
  of it to see the blue beneath.
- **Side by side** gives each survey a view of its own, under its name — one above the other
  where there is no room across. **Link views**, on to begin with, makes turning, tilting, zooming
  or moving one model do the same to the other; turn it off to look at each on its own.

**Showing and hiding parts.** Under the models is a list for each survey of the named surveys it
is made of, with a tick box each and **Show all**. With **Sync** on, ticking or unticking a part
does the same to the part of the same name in the other survey; a part only one of them has is
shown or hidden on its own. With it off, each list acts on its own survey only. It works the same
overlaid and side by side, and what you hid stays hidden when you change between them. The list is
the first level of a survey's structure that offers a choice — a survey exported as a single piece
is listed as that one piece.

**Two surveys in different coordinates can only be compared side by side.** The viewer draws every
file where its own numbers put it. Two surveys measured from the same fixed point, or exported in
the same grid, land on one another. If one is in metres from a point of its own and the other in a
national grid — or each from a different point — they are drawn hundreds of kilometres apart, and a
picture of that is not a comparison of anything. So before laying one over the other the
application checks that the two lie in the same place; if they do not, it says so and offers them
side by side, where each survey is framed on its own and nothing has to line up. The check cannot
see a small misplacement: two surveys measured from points a few metres apart are overlaid, and are
off by those few metres. For an overlay you can trust, export both from the same fixed point or in
the same coordinate system.

Comparing is a way of looking. Nothing about it is saved, and it does not change which model is
current.

### Scanned maps beside the model

A survey's drawn plan or profile — a scan or a photograph of the sheet, filed as an image
[document](documents-and-cabinets.md) — can be shown beside its model. In the window a model opens
in, the strip above the viewer holds a **3D** tab and one tab per map. **Add map**, the **+** at
the end of the strip, declares one: choose the **Map image document** and its **View** — **Plan**,
**Profile** or **Other view**. **Map settings** changes the view, or **Remove map from this
model**: only the declaration goes, and the document and its points stay.

The picture needs no coordinates. What ties it to the survey is its **points**. Press
**Define points**, then press a station in the 3D view or find it by name — the strip says
*Placing A12 — click its point on the map* — and click where that station is drawn on the sheet.
A station that already has a point asks before it gets a second one (**Move it here**); press a
point to **Move** or **Delete** it, and **Done** when you have finished. A point belongs to the
exact scan it was placed on: after a newer scan of the same map is uploaded, the old points are not
drawn on the new picture — the tab says *Points placed on an older scan of this map: N*, and while
defining they are listed to **Re-place**. Changing a map needs the right to edit its document, and
a point made by a link you may not edit says *You may not correct this point*.

**A tracked trip uses the points.** On a trip's tracking panel and on a published trip's page,
each declared sheet is a tab beside the 3D view, and the party is drawn on it at every station that
has a point, through the same replay. Somebody at a station with no point on that sheet is not
placed on it by a guess: their card says *No point on this map*, and the 3D view still shows them.

A georeferenced sheet — one that has a position on the earth — is a different thing, drawn on the
map itself: see [Georeferenced raster maps](georeferenced-maps.md).

### A second viewer on trial

The window a model opens in (**View in 3D**) has, beside its **3D** tab, a **LochViewer (trial)**
tab: the same file, shown by a second survey viewer that is being tried out. It is loaded only when
you open that tab, and it is a separate application — its settings, measurements and sharing are its
own and nothing done in it is saved here. Where the tab stays empty, your installation does not let
it be shown inside the page; **Open in a new window** shows it on its own.

---

## Cave walls (`.stl`)

An `.stl` file is bare triangles. Nothing in it says which coordinate system its numbers are
in — read as the neighbouring zone it would land kilometres away. So you declare it:

**Metres from a point** — the usual export. The numbers are metres east, north and up from
one point. Give that point's **longitude and latitude**, and the **altitude of the file's
zero level**.

> The form pre-fills the origin from **this cave's main entrance**, which is where a local
> export usually starts. If no entrance position is recorded, or if the position shown to
> *your* account is deliberately approximate because the cave's location is protected, it
> says so and asks you to enter the true point.

**A projected coordinate system** — the numbers are eastings and northings in a national or
UTM grid. Give the **EPSG code**.

Also note: the heights in these files are measured from the export's own origin, not from sea
level.

### When the placement is wrong

If you choose the wrong option, SilexGIS notices when it reads the file, as long as the cave
has a position on record. It catches two mistakes:

- **A projected file uploaded as metres from a point.** The reading fails and says the numbers
  are far too large to be metres from a point.
- **The wrong EPSG code**, for example the neighbouring UTM zone. The survey is read, but the
  model's row says how many kilometres from the cave it landed.

In both cases SilexGIS also tries the UTM zone the cave is in, the two zones beside it, and the
common European national grids, Stereo70 among them. If one of them places the survey at the
cave, the row names it, for example *Read as EPSG:32634, it lands 0.5 km from the cave*, and
offers a button to use it. If the numbers are small enough to be metres from a point, the button
offers that instead. Either button opens the placement form already filled in. Check the
altitude, then confirm, and the stored file is read again. You don't need to upload it again.

**Change placement** (the pin icon on any model's row) opens the same form, so you can change a
model's declaration even when nothing was found wrong with it.

Once converted, the walls are drawn in the [3D scene](3d-view.md#walls-of-the-selected-cave)
for the selected cave only. The model list shows the converted mesh's size in megabytes beside
its triangle count, and the scene names the size while it fetches — and, above a set size,
[asks before it fetches](3d-view.md#walls-of-the-selected-cave) — so a fifty-megabyte mesh on a
metered connection is a choice rather than a surprise.

---

## Walls from a `.lox` or `.3d`

You do not have to export an `.stl` to see walls. When a line plot is read, walls are built for
that same model out of what the file itself holds, and out of nothing else:

- **A `.lox` with scraps** — the wall surfaces Therion modelled from your drawings — is drawn with
  exactly those surfaces. Therion writes surfaces only for the passages you drew. A passage that
  was surveyed but never drawn, and whose dimensions were measured, gets a tube as described in
  the next point. Its walls then sit beside the drawn ones instead of being left out of the model.
  A leg counts as drawn when a drawn wall passes within its widest measured dimension, plus 3 m,
  of the leg's middle.
- **A `.lox` without scraps, or a `.3d`**, gets a tube along every leg whose **passage dimensions**
  (left, right, up, down) were measured at both of its ends. Each measured station becomes a ring
  through its four measured points — left and right laid level across the passage, up and down
  plumb above and below the station — and consecutive rings are joined. On a leg steeper than 60°
  the ring is laid across the leg instead, so a pitch is not drawn as a ribbon.

**A leg nobody measured gets no walls.** There is no default passage size. A leg with no
dimensions, or with dimensions at one end only, stays a bare line; a single distance that was not
taken is drawn as no distance at all rather than guessed. Splays get no tube either — they are
measurements *of* the wall, not passages. A survey with neither scraps nor dimensions simply has
no walls: that is not an error, and the model is still **Ready**.

### Passages without a measured size

The reading counts the passage it could give no walls to — legs with no drawn wall within 5 m of
their middle and no cross-section with any width — and the model's row says how much there is:
*"2.9 km of passage (legs: 694) has no measured size … It is shown only as survey lines."*

If you would rather see those passages at a guessed size than not at all, press **Draw at an
estimated size…** on that row. The dialog opens with a warning, and the warning is the point:

> **These passage sizes are not real.** Every passage without a measured size is drawn as a tube
> of the one diameter you set — a squeeze and a chamber alike. In the 3D model they look like
> surveyed passages. Use them to see where the cave goes, never to judge how big a passage is.

You choose the **diameter** (0.2–30 m, 1 m by default) and the **colour** they are built in, and
the stored file is read again; nothing is uploaded. The estimated tubes are built **apart from the
walls**, as a separate part of the model in their own colour, so they can never be mistaken for
walls in the file and the 3D view can hide or recolour them. Once drawn, the row says so in warning
colour: *"Not measured: 694 legs are drawn at an estimated size of 1 m. These sizes are invented,
not surveyed."* The button then reads **Estimated passages…**, where you can change the size or
colour, or switch them off again. Nothing is estimated unless somebody asks, and splays and legs
flagged as surface or duplicate are never estimated.

The model list shows the triangle count and the size on the plot's own row, with the note *"Walls
built from this survey's own scraps and passage dimensions"*. A very large system is drawn with
four-sided rings instead of eight-sided ones; one too large even for that — more than two million
triangles — gets no built walls, and an exported `.stl` is then the way to show it.

**Which walls the 3D scene draws.** An uploaded `.stl` marked **Current** still wins: it is walls
somebody made on purpose. Without one, the scene draws the walls of the **current line plot**;
failing that, the newest model of the cave that has walls at all.

---

## Centerlines

A cave's line work, projected onto the map surface and drawn at depth in 3D.

**Upload centerline**, or let one be **extracted** from a compiled survey — the *Source*
column says which.

Each centerline shows its **length** and its number of **paths**. An uploaded centerline's length is
measured along the passage, not along the shots fired at the walls, which in a survey export can
add up to many times the passage; one uploaded before its length was measured this way keeps the
length it was given until it is uploaded again. One can be made the cave's
**default shape**, which is what other things use when they need "the shape of this cave".

On the map, centerlines are the expensive layer and have their own detail and budget
controls — see [Map workspace](map-workspace.md#centerline-detail).

A centerline with no surveyed altitudes is drawn **on the surface** in 3D, and the scene says
how many are in that state — rather than drawing it at depth zero as if the cave were flat.

---

## Survey sources

The material the compiled surveys were made from. **Archive a source**, up to 100 MB:

| Kind | |
|---|---|
| **Therion source** | `.th`, `.th2` |
| **Therion `.thconfig`** | |
| **Compilation log** | `.log` |
| **Survex source** | `.svx` |
| **Survey app export** | a `.zip` |

Each carries a size, a revision and a description, and can be downloaded.

> **Only one kind is read, and only for what it says about the compilation.** A compilation
> log is opened for the loop errors it reports (see *Survey closure* below); everything else is
> kept as bytes and never interpreted. That is the whole purpose: in ten years the `.lox` may be
> unreadable and the `.th` will not be. Nothing here is ever written back to.

The file's contents are checked against what its name claims — a `.svx` that is not a `.svx`
is refused rather than archived under a lie.

Removing a source from the cave's archive keeps the stored file itself.

### Survey closure

When a compilation log is archived, the installation reads what the compiler printed about that
run and shows it on the cave page — under the compiler's own headings, so a figure here and a
figure in your own log are visibly the same number.

For each closed loop the compiler reported: its **relative error** (`REL-ERR`, a ratio) and its
**absolute error** (`ABS-ERR`, a distance in metres), the loop's length, how many stations it
runs through, the per-axis components, and the station chain itself. **Both error measures are
shown together and neither is presented as the other** — they disagree about which loop is
worst, and the table always says which of them its current order uses.

Beside the table: the compiler and its version, the compiler's release date, when this
installation read the log, and which revision of the archived file was read. A corrected log
uploaded as a new revision of the same file is read again, and the previous run's figures are
cleared rather than left standing under the new revision.

The wording distinguishes cases that look alike and are not: a log nobody could open, a
compilation that stopped part-way, a survey with no closed loops, and a log that printed no loop
table at all.

Closure figures follow the survey record they belong to: a reader who may not be told a cave's
exact position is not shown them, on the map, in the panel or in the cave's history.

---

## What the survey then tells you

Reading a survey into stations and shots is what feeds:

- **Survey statistics** on the cave page — length, plan length, vertical extent, greatest
  span, verticality, sinuosity, highest and lowest points, and the computed figures against
  the declared ones,
- the **passage orientation rose** and inclination,
- **closest approach** between two caves,
- centerlines on the map and in 3D.

All of that is on [Measurements and statistics](measurements-and-statistics.md).

---

Related: [3D view](3d-view.md) · [Caves and entrances](caves-and-entrances.md) ·
[Measurements and statistics](measurements-and-statistics.md) ·
[A movie of a tracked trip](tracking-movie.md) — the camera button on a survey's row
