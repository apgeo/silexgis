# Point clouds (LiDAR scans)

🇬🇧 **English** · 🇷🇴 [Română](../ro/features/point-clouds.md)

[← Feature reference](README.md) · Related: [Surveys, centerlines and 3D models](surveys-and-models.md) ·
[3D view](3d-view.md) · [Storage](../admin/storage.md)

---

A laser scanner carried through a cave records millions of points of its walls. SilexGIS keeps
such a **scan** among the cave's surveys, draws it on its own and in the 3D scene, and places it on
the map. It takes a scan in two forms:

- **a finished point cloud** — one `.laz` or `.las` file, made by whatever software processed the
  scanner's recording;
- **a raw recording from a MANDEYE scanner** — the folder the scanner wrote, which the server
  turns into a point cloud itself with **HDMapping**, the open-source mapping software MANDEYE
  recordings are meant for.

Everything here starts on a **cave's page**, on its **3D models** card.

---

## Uploading a point cloud

**Upload point cloud** opens a dialog with two choices: *One cloud file* or *Scanner recording
folder*.

For **one cloud file**, drop a `.laz` or `.las` file and give the scan a title (the file's name is
offered). The dialog says the largest file the server accepts and refuses a larger one, or a file
of another kind, before sending anything. Above the button, a short summary of the
[room left in the store](#room-in-the-store) says whether the file fits.

The file is kept as it is. Its header is read at once; everything else runs on the server, and the
upload's status page shows each stage as it goes: *Reading the header → Estimating and thinning →
Tiling*.

### How much of the cloud to show

A cloud of a few hundred million points is more than a browser can draw. Before tiling, the server
**estimates** what thinning would keep and shows a table, **How much to show**: the whole cloud,
then one point per so many centimetres, each row with its points, its tiles and the time tiling
would take. The finest detail that fits within the installation's thresholds is marked
*Suggested*.

- A cloud under the thresholds is tiled straight away.
- A cloud over them **stops after the estimate** and asks: choose a row, then **Tile with this
  choice**. The whole cloud can still be chosen; the advice says what to expect.
- A scan already tiled can be tiled again with another choice — **Tile again with this choice** —
  without uploading it again.

Thinning changes only what is drawn. The original file stays as it was uploaded.

### The scan card

The status page and the cave's **Surveys** card show a **Point cloud** card: the format, how many
points, what each point carries (colour, intensity, or positions only), the extent in metres,
whether the file names a coordinate system, the software that made it, and how large its tiles are.
**View the scan** opens the [scan on its own](#looking-at-a-scan).

## Raw recordings from a MANDEYE scanner

Choose **Scanner recording folder** and drop the folder the scanner wrote (or click to pick it).
The dialog lists what it will send and how large it is:

- `lidarNNNN.laz` chunks, each with its `imuNNNN.csv` log beside it — **both are required**, in
  pairs;
- optionally the sensors' `.sn` files, a satellite log (`.gnss` or `.nmea`) and `calibration.json`.

**Camera pictures and other folders are left out** and not sent. The dialog says what is wrong
before anything is sent: a chunk with no IMU log, two files of the same name, an empty file, too
many files, or more than the installation's limit (by default 20 GB and 5,000 files per recording).
It also says how much room processing needs on the worker's disk while it runs — about twenty
times the recording — and the title is taken from the folder's name.

Pick an **Odometry profile** — the settings HDMapping runs with (see
[processing profiles](#processing-profiles)). The profile you chose last is preselected, and the
dialog says whether it differs from HDMapping's defaults, and in how many settings.

### What the server does with it

Once the files have arrived the server reads them and fills a **Recording** card: lidar chunks,
sensors, whether a calibration and a satellite log are present, the duration, the number of points
and the size. Then the run goes on in stages:

*Running the odometry → Exporting the point cloud → Checking the export*, and from there exactly as
for an uploaded cloud: estimating, thinning if needed, tiling.

- The **exported cloud** becomes the scan's file, and the **trajectory** the scanner followed is
  kept beside it.
- **Every file of the recording is kept** as uploaded, so it can be processed again later.
- A run can be **started again from a later step** — for instance the odometry with another
  profile — and reuses what the earlier steps produced.
- A run **survives a restart of the server**: it goes on from the step it was in, and finished steps
  are not repeated. When it is the processing worker that was stopped in the middle of a step, the step
  is tried once more; stopped a second time, the run ends as **interrupted** and can be started again.
- A run can be **stopped**: **Stop** on the upload's status page ends one that is waiting its turn at
  once, and one that is working within seconds. What the finished steps made is kept, and **Run again**
  goes on from there; the step that was running starts from its beginning. Whoever may start the
  processing may stop it, and the person who uploaded the scan is told when somebody else did.
- Scans are processed **one at a time**, or two where the installation allows it. A second scan whose
  step needs the same processing worker, or more room than the other leaves it, says on its page that
  it waits, and goes on by itself when the other's step is done.
- **Processing steps**, on the same page, lists what the last run did: each step, how it went, how
  long it took and the program's version. A step kept from an earlier run says so.

Processing a raw recording needs the installation's HDMapping worker, which is optional. Where it is
not running, the upload is kept and ends with a note saying that processing is not available here —
unless you chose to [run the odometry on another computer](#odometry-on-another-computer).

## Processing profiles

**Settings → Scans · Processing profiles** keeps named sets of settings that a processing step runs with:
the HDMapping odometry, and the estimating, thinning and tiling of a cloud.

- **Three scopes.** *Mine* (seen by you alone), a *caving group*'s, or *the whole installation*'s.
  Making and changing group and installation profiles needs rights on the **Scans · Processing
  profiles** domain; a
  personal one needs nothing more than an account.
- **Built-in profiles** ship with the installation — HDMapping's defaults, a fast preview, and a
  profile meant for narrow cave passages whose values are still to be tuned on cave recordings.
  They are read-only; **Duplicate** one to change it.
- **The editor is drawn from the step's own list of settings**, grouped as HDMapping groups them,
  with each default shown and the values you changed highlighted. For HDMapping, the list comes from
  the version actually installed, so a newer HDMapping brings its new settings with it.
- **Import a file** — an HDMapping parameter file (`.toml`) or a profile saved as JSON. Before anything is
  kept, a report says, key by key, what was taken, what was unknown and dropped, what was missing
  and filled from the defaults, and what was refused for being of the wrong kind or out of range;
  it also names a difference of HDMapping version. **Export** writes the profile back out — as
  HDMapping's own `.toml` for the odometry, as JSON for any step.

The profile used for each run is written into that run's record, so a scan can always say which
settings made it.

### Odometry on another computer

The odometry is the heavy step. Where the installation has no HDMapping worker, or you would rather
run it on your own machine, tick **Run the odometry on another computer** in the upload dialog.
The run then stops before the odometry — *Waiting for a step done elsewhere* — and the scan card
offers **Download the inputs**: the recording, the parameters of the chosen profile and a README
with the command to run. Run HDMapping yourself, then send each product back with **Choose the
file…**; whatever the file is called, it is stored under the name the card shows. Once the last
one is received the processing carries on from the export. Only somebody who may edit the cave
sees the panel; anybody else sees one line saying the run waits.

**Refining a finished scan.** HDMapping's desktop programme can improve a session by hand. A
finished scan offers **Download the session** to whoever may see the cave's exact location; refine
it, zip the session folder's contents and use **Send the refined session…**. It arrives as the
scan's **next version** and is processed from the export on, so the earlier version stays as it
was.

### Centreline, plan and profile

After the check the server draws two more things from a recording:

- A **centreline**: the walked trajectory simplified to a line (a vertex only where the path bends
  by more than 0.2 m). **View the scan** draws it in yellow through the cloud, with a
  **Centreline** switch to hide it, and the 3D map draws it with each placed scan. It is not
  written into the cave's survey data.
- A **plan** (a top view) and an extended **profile** (height against the distance walked along
  the centreline), as pictures on the scan card. Each pixel is 5 cm; colour is by the height of
  the floor or by intensity, with a legend under the pictures. A recording too short to give a line
  gets the plan and a note instead of the profile.

## Looking at a scan

**View the scan** draws it **on its own**, in its own metres and not on the map: drag to turn it,
scroll to move closer, **Whole scan** to frame all of it again. **Colour by** offers the recorded
colour, the intensity or the height, and the points are shaded so that the shape of a passage reads
even without colour. **Measure** gives the distance between two points you click.

How finely a scan is drawn is a setting of **this browser**: **Settings → Advanced → Point
clouds → Point detail** (low, normal or high). Finer detail fetches more and holds more in graphics
memory; a phone or tablet starts at low.

### The survey inside the scan

When the cave has a survey and its scan is [placed on the map](#placing-a-scan-on-the-map), the survey is drawn inside
the scan. Untick **Survey** in the bar to hide it, choose another survey when there are several, and click a station to
read its name. When the survey cannot be drawn, the bar says why.

### How far apart the two are

**Compare with the survey**, for somebody who may change the cave, tells how far the scan and the survey are from each
other. The first time, the scan is prepared for it, which can take some minutes; you may close the viewer and come back.
Then a panel beside the scan says:

- **how much of the survey the scan covers**: the stations with scanned rock within 5 m. The others are in no other
  figure, because nothing is known of them;
- **how near those stations are to scanned rock**: half of them, nine of ten, and the worst. With fewer than five such
  stations only the worst is given;
- **how many legs pass through scanned rock**;
- the stations furthest from scanned rock, and the legs through it. The legs of the survey are coloured by it, and a
  press on a station in the list takes you there.

The distances are **to the nearest scanned rock**, whichever rock that is: the true gap can be larger, and a shift along
a straight passage hardly shows. Stations the scan was placed on are near by construction and are listed apart, so look
at the others. When most stations lie much higher or lower than the scan, the panel says so: the two may use different
kinds of height.

If you move the scan or replace the survey, the panel says that the figures are out of date, and the colours go away;
**Compare again** makes them anew. Somebody who may only see the scan and its place reads the figures, and cannot ask for
new ones. A comparison changes nothing: neither the scan nor the survey.

*…no processing worker that can do it is running on this server* means that the installation's scans worker is off, or
older than this feature: tell whoever looks after the installation.

## Placing a scan on the map

A scan is useful on its own, but in the [3D view](3d-view.md#point-clouds-of-the-caves-in-view) it
appears only once it is **placed**. The scan's row on the cave page says how it is placed, and
**Remove placement** takes it off the map again — it stays viewable on its own. Placing or
correcting a scan never tiles it again.

There are four ways, from the least to the most work:

1. **From the file's own coordinates.** When a cloud's header names a coordinate system, the scan
   is placed automatically once it is tiled — *Placed from the file's coordinates*.
2. **From the recording's satellite fixes.** A raw recording with a `.gnss` log and no other
   placement is given a **first placement** from its fixes and the trajectory: where it was and
   which way it was heading, fitted over the walking just before the scanner lost the sky on its
   way in, because the scanner's own track drifts over a long walk. An `.nmea` log alone is not enough, because it cannot be matched to
   the scanner's own clock. *Placed from the recording's satellite fixes* — a starting point that
   control points then refine.
3. **By entrance and bearing.** **Place on the map** puts the scan's own zero point at a position
   and altitude — the cave's main entrance is offered — and turns it so that its own north points
   along a bearing you give, in degrees from true north. *Placed by hand*.
4. **By control points.** **Place by control points** pairs points of the scan with stations of
   the cave's **current line plot**. For each pair press **Pick**, click the point on the scan,
   and name the station it stands on; add at least two pairs. **Fit and place** finds the position
   and bearing that fit the pairs best, and can **also fit a small tilt** (from three pairs). It
   then shows, for every pair, how far the scan's point lands from its station — horizontally,
   vertically and in all — and the RMS of them all. A pair further off than the installation's
   threshold (half a metre unless it says otherwise) is flagged: usually it was paired with the
   wrong station. *Placed by control points · RMS …*.

## Walls from a scan

A placed scan can be turned into **walls** for the cave: on the scan's status page, **Make a
surface…** (under *Surface of the walls*, for somebody who may change the cave) asks the server to
rebuild the walls from the points as a mesh. In the dialog choose:

- a **profile** of the surface step — *Surface defaults*, *Quick surface* (rougher, to see whether
  a scan is worth a full one) or one of your own. Its values are the voxel size the cloud is
  reduced to, the radius over which the way each wall faces is worked out, the depth of the
  reconstruction, the share of least-supported faces trimmed away and the number of triangles the
  mesh is reduced to. The shipped values are first values, not yet tuned on cave scans.
- the **cave** the walls are saved for: this scan's cave, or **another cave** you may change and
  see the exact location of.

The status page follows the run. When it ends, the surface is added to that cave's
[models](surveys-and-models.md) as an `.stl` wall mesh, standing where the scan stands, and the
page links to the cave. It becomes the walls the 3D scene draws only when the cave has none yet;
otherwise **Make current** on the cave's list switches to it. The mesh is a copy: placing the scan
again later moves the scan, not walls already made from it.

## Who sees what

A scan is a picture of a cave's inside, and the scanner's frame is its own: **the tiles are drawn in
the scan's own metres and carry no position**. So:

- The scan card, its figures, the scan on its own, and the download of the processed cloud follow
  the **ordinary rules for the cave's survey files**.
- **Where the scan is** — its placement, the scan in the 3D scene, the trajectory and the
  centreline — and its **plan and profile pictures**, which show the passage's shape to scale, need
  the right to see the cave's **exact location**, like every other path that would give a protected cave's
  position away. So do **the survey drawn inside the scan** and the figures of a comparison.
- An **original that itself carries real coordinates** — a cloud whose header names a coordinate
  system, or a recording with a satellite log — needs the exact-location right to download as well.
  The card says why there is no download link when that is the case.
- A scan has **no public link**: the public page that a survey upload can have shows drawings and
  models a scan does not make, so none is offered for it.

See [Location protection](../admin/location-protection.md) for the mechanism.

## Room in the store

Point clouds and raw recordings are large, and an installation caps how much may be stored: a total,
a separate total for scans if it sets one, and a share per account. The upload dialog, the
estimate and a request to process a scan again all show the **room left** — the whole store, the
point clouds, your account — and what this upload or run would add. What does not fit is refused
before anything is sent or started, naming how much is missing and under which limit. Administrators
are warned as the store fills; see [Storage](../admin/storage.md).

## Not yet

- Joining several recordings into one scan.

---

Related: [Surveys, centerlines and 3D models](surveys-and-models.md) · [3D view](3d-view.md) ·
[Your account and settings](account-and-settings.md)
