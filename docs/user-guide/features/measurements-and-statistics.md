# Measurements and statistics

🇬🇧 **English** · 🇷🇴 [Română](../ro/features/measurements-and-statistics.md)

[← Feature reference](README.md) · Related:
[Surveys and models](surveys-and-models.md) · [Trips](trips.md)

---

The application computes a good deal, and it is unusually careful about saying what a figure
is computed *from* and when it refuses to compute one at all. That refusal is the useful
part: a blank is a statement that nothing said, and a nought would be a statement that
something did.

---

## What a survey measures

On a cave's page, **Survey statistics** — measured from the cave's line work.

| Figure | |
|---|---|
| **Length surveyed** | Total |
| **Length in plan** | Projected to horizontal |
| **Vertical extent** | |
| **Greatest span** | The largest straight-line distance |
| **Verticality / Horizontality** | |
| **Linearity / Sinuosity** | How much the passages wander |
| **Segments / Paths** | |
| **Highest point / Lowest point** | |
| **Length to depth** | |

Plus **sinuosity of the longest passages**, each with its length and its straight-line
distance.

### Where the figures come from, stated

Every set of figures says its own basis:

- *"Measured from the compiled survey, using the surveyor's own flags to decide which shots
  are passage. This is what these figures are defined as."*
- *"Approximated from the stored centerline, because this cave has no compiled survey
  carrying per-shot flags. The shape of the line work stands in for the surveyor's flags."*
- *"Measured from the survey «X»"* — because a cave may hold several uploaded surveys, and
  figures taken from two different ones are not the same measurement.

### No altitudes means no vertical figures

*"This line work carries no altitudes — a plan drawing of a cave is not a flat cave."* Every
vertical figure is left blank rather than shown as nought.

### Computed against declared

The cave's own **morphometry** section holds figures somebody typed in. The statistics show
both:

- *"n computed; nothing written in the record to compare it with."*
- *"n computed, m in the record, a difference of d."*

And when they disagree, a note: **neither is automatically the wrong one.** A typed-in
morphometry is frequently older than the survey; a survey can also be a partial one. The
application flags the disagreement and leaves the judgement to you.

---

## Passage orientation

A **rose diagram** of passage trends over sectors, north up, weighted either **by length** or
**by the number of survey legs**. Each trend is drawn on both sides of the diagram, because a
passage running one way runs the other way too. It reports the **mean trend**.

Alongside it, **inclination** — the steepness of survey legs, with a linear or logarithmic
count axis, and a **mean steepness from level** that ignores whether a leg climbs or
descends.

Two refusals worth knowing:

- **Steepness cannot be worked out** if the line work carries no altitudes. Drawing it anyway
  would show the cave as level everywhere, which is a statement nobody made.
- **No direction can be worked out** if every surveyed leg drops straight down, climbs
  straight up, or is flagged as passage already surveyed on another line.

---

## Measured shape (morphometry)

For a feature drawn as an outline — a doline, a karst depression, a working area:

**Area · Perimeter · Circularity · Long axis · Short axis · Elongation · Long-axis bearing ·
Centre**

Two notes the panel makes itself:

- Figures are **measured in metres in the installation's working coordinate system**, not in
  the degrees the outline is stored in.
- **The long-axis bearing is an alignment, not a direction**: it runs 0°–180°, so 170° and
  350° are the same alignment.

If the outline crosses itself it has no measurable area or shape, and you are told to redraw
it rather than given a number.

---

## Closest approach

How close two caves come to each other. Pick a second cave from the first's page.

You get the **shortest distance**, and its **horizontal** and **vertical** components, and a
**bearing**. The line is drawn on the map (in plan) and in the 3D view (running through the
rock at the depths its two ends were surveyed at).

> The horizontal and vertical figures are **the two parts of that same shortest line** — not
> the shortest distance across and the shortest distance down, which are different pairs of
> points.

It refuses in three cases, each named:

- **You may not place both caves.** A distance between two caves places each of them from the
  other, so it is given only to a reader who may see exactly where both are.
- **At least one has no line work** to measure from.
- **At least one was drawn in plan with no depths recorded**, so there is no honest distance
  in three dimensions.

Comparing two large surveys can take several seconds, so the answer for a pair is **kept**. Under
the figures you see **when it was computed** and **which survey or line** each cave was measured by.
As soon as either cave's line changes, the pair is measured again the next time somebody asks. A
kept answer is shown under the same rule as a new one: only to a reader who may place both caves.

---

## Rock overhead

How much rock lies over a cave's passages, along their length. On the cave's page.

The chart runs **distance along the passage** across the bottom and the **thickness of rock
overhead** up the side, with the rock shaded between. Press a point on the curve and the
reading is marked where it was taken — on the map and in the 3D view — and named beneath the
chart: the distance, the thickness, and which piece of line work answered.

> **Distance along is not a walk from the entrance.** A survey is a network, not a route. The
> axis is cumulative length in the order the line work records it.

**A break in the curve is a place nobody has measured the ground for**, not a place where the
passage reaches the surface. Where elevation data does not cover the passage, there is no line
— and the figures beneath the chart (**Thinnest**, **Thickest**, **Mean**) are worked out over
the covered readings only, with the number of them shown, so a partly covered cave is not reported as
shallower than it is.

It says so plainly rather than drawing nothing, in four different cases: the cave has no line
work; the survey was drawn in plan with no depths, so there is nothing to subtract from; no
elevation data has been prepared on this installation at all; or some has, and none of it
reaches this cave. Those are different problems for different people.

A long cave is sampled coarsely rather than answered slowly: readings are spread at an even
interval, never closer than 2 m and never more than 400 of them.

You need permission to read elevation data as well as permission to see exactly where the cave
is. Ask an administrator if the panel does not appear.

**Least rock cover.** Beside the figures, the panel names the place where the cave comes
nearest the surface — the thinnest of the readings, with how far along the passage it lies —
and **Show on the map** marks it on the map and in the 3D view. It is the thinnest of the
readings taken, not the true minimum between two of them. It is a position of the cave, so a
reader who may not see exactly where the cave is gets no panel at all, and there is no list of
these across caves.

### Passages beneath a doline

A doline, a sinkhole or any drawn outline has a **Passages beneath this feature** card on its
page. It lists the caves whose passage lies within a reach you choose (50 m to begin with, up
to 500 m), nearest first, with the plan offset to the nearest passage and the rock overhead
there. Opened on an outline with the reach set to 0, it answers the other way round: which
passages run under this polygon. Only caves and features you may place exactly are considered,
and the list holds at most 25 caves. You need permission to read elevation data, as for the
panel above.

---

## Depth and height across entrances

On the cave's page, before the heights of the passage.

A cave with several entrances is measured between them: the **highest** and **lowest
entrance**, the **height between** them, the **depth** from the highest entrance down to the
lowest point the survey reaches, and the **height** from the lowest entrance up to the highest
point. The **resurgence level** is the lowest spring-cave entrance in the area that contains
the cave, and the **potential depth** is the highest entrance less that level — how deep the cave
could go if it were followed down to where the water leaves the massif. If a potential depth is
typed into the cave's record, it is shown beside the computed one, and a note appears when they
differ.

A survey drawn in plan carries no altitudes, so depth and height show a dash and a sentence
saying why — never a nought, which would describe a cave of no depth.

An entrance you may not place is not used, and is not counted either; you can't tell from the
figures that one was left out. The panel does not appear at all for a cave you may read but not
place.

---

## Entrance altitudes against the ground

A recorded altitude that differs from the ground height by tens of metres nearly always means a
wrong coordinate. Two places show it.

- **On the cave's page**, one row per entrance: the altitude recorded, the height the elevation
  model gives under it, the difference and a result — *agrees*, *disagrees* (more than 20 m
  apart), *no altitude recorded* or *no ground height here*.
- **On an area's page**, the entrances under it, widest gap first.

For an entrance with **no altitude recorded**, the cave's page offers **Fill from ground**. It
writes the model's height, to a tenth of a metre, and only where nothing is recorded. An altitude
somebody measured is **never replaced by the model**; to change one, edit the entrance and type
the number you mean. You need permission to edit the cave to use it.

Counts and order are worked out over the entrances you may place, and over no others, so the
ranking is the same with or without a protected entrance. You need permission to read elevation
data, and the panel does not appear without it. Nothing here is published or exported; it is for
signed-in accounts only.

---

## Depth profile

On the cave's page, after the depth and height across entrances.

The depth profile draws the **altitude of the passages against distance along them**, with the
highest point, the lowest point, the depth between them and the passage length above it. Distance
is the length of passage before each point **in the order the survey records it**, not a walk from
the entrance, so a branch that climbs back shows as a rise. The picture carries no position at all.

A survey drawn in plan carries no altitudes, so the profile shows a sentence saying why and no
curve — never a flat one. The panel does not appear for a cave you may read but not place. It reads
no elevation data, so it needs no permission for that.

---

## Terrain profile along a line

On the map, press the **Terrain profile** button at the left edge (shown to those who may read
elevation), click the points of a line and double-click to finish. The profile opens beside the
button as height against distance, with the length, ascent and descent; **Close** removes it and
the line. A surface profile along a line somebody draws, for approach and rigging planning. The server
resamples the line at evenly spaced points (never closer than 5 m, never more than 400) and reads
the elevation model at each, answering distance, height, and the total ascent and descent. A point
the model does not cover is a **gap**, never a height of nought, and ascent and descent are never
added across a gap.

It knows nothing about caves: the line is only the coordinates you give it, so it cannot be used to
find or trace one. It needs permission to read elevation data.

---

## Entrances and sinkholes against the terrain

On an area's page. For an area with an outline, the **slope class**, the **direction the ground
faces** and the **position on the relief** (hollow, level or rise) of each entrance and sinkhole,
each class set beside the share of the area's own ground in the same class — drawn as paired bars
for slope and position and as a rose for the facing, with a table under each — with the **ratio**
between them. A ratio above 1 means caves sit there more often than the terrain alone would
suggest — where to look next; below 1, less often.

It reads the pictures an administrator has already computed from the terrain page (slope in
degrees, facing, position index). A measure without its picture says so and shows no table, so a
missing picture is never read as "no caves on steep ground". Facing is counted only where the slope
is at least 2°, because flat ground faces nowhere. The area's ground is sampled on a regular grid
over its outline, so shares are estimates, good to a percentage point or so.

A fourth measure, **landform**, sets the same entrances and sinkholes against the ten shapes of the
ground — flat, peak, ridge, shoulder, spur, slope, hollow, footslope, valley and pit — read from the
newest landform picture computed for the active build, as paired bars and a table like the others.
The search distance that picture was drawn at sets the scale of its landforms (the same hillside is
a slope at 100 m and a shoulder at 1 km), so a doline field read at 500 m and at 2 km can tell two
different stories; the picture's settings are in the terrain page's register. Ground the picture
left unclassified, such as the outermost cells of a raster, is not counted. Landform pictures are
drawn by a separate analysis program an installation may not run: where it does not and none was
drawn earlier, the measure says so rather than that no picture has been computed yet.

Only entrances and sinkholes you may place are counted, so the figures do not change when a
protected one is added. You need permission to read elevation data. Nothing here is published or
exported.

---

## Karst distributions

Over the caves on a cave-list page: **Distributions**.

For an area's own statistics, the density and spacing of entrances, the depth of a system, a
cave's passage network and what its shape suggests, see [Karst analyses](karst-analyses.md).

| View | |
|---|---|
| **Length** | Histogram of surveyed length |
| **Length vs depth** | Scatter, with a fit reporting slope and R² |
| **Rank–size** | With a power-law fit and its exponent |
| **By type** | Counts |

On **Length vs depth** a switch chooses what the scatter is drawn on. **Chosen measures** is the
plot above, coloured by the grouping of caves that resemble each other. **Principal axes** groups
the caves over four measures at once — surveyed length, depth, projected extension and
ramification index — and draws each grouped cave on the two directions along which those caves
differ most. Each axis title says how much of the variation it carries (*"Axis 1 (62 % of the
variation)"*), and the note under the chart lists what each axis is made of: a measure with a
large figure of the same sign as another moves with it, one of the opposite sign moves against it.
The sign of a whole axis means nothing — it may be read in either direction. A measure every
grouped cave records identically has nothing to contribute and is named as left out. The axes
exist only where the grouping itself ran; when too few caves record all four measures the page
says so instead of drawing them.

The scope note is the important part: *"Computed from the n of m caves on this page that
carry a surveyed length. **Caves without one are absent rather than counted as zero.**"*

---

## The whole registry, explored

Under **Statistics** in the sidebar, six screens ask questions of the registry itself rather
than of one cave or one page of caves.

| Screen | What it answers |
|---|---|
| **Distributions** | How one measurement is spread — intervals, range, percentiles, and two fits |
| **Correlations** | How two measurements move together — slope, R², and the correlation itself |
| **Regions** | How many caves stand under each region |
| **Categories** | How one measurement compares across cave types, or across rock types |
| **Over time** | Caves, trips, depth and surveyed passage by year — [below](#exploration-over-time) |
| **Compare caves** | How up to twelve caves you choose look beside each other |

The first four take the same narrowings: an **area**, the **cave type**, the **rock type** and the
**region**. The area is one of the areas on your map, and it holds the caves placed under it. Beside
each cave type, rock and region stands a number: how many caves you may read would be left if you
picked it, with your other choices as they are. The number beside a region counts only the caves you
may place exactly, so it can be smaller than what you see after picking it. A region that is not in
the list can still be typed; it has to match exactly. The whole question lives in the address, so a
link reproduces exactly what you were looking at. The first three save what they are currently
showing as a spreadsheet; the file is the same answer, not a second one.

**Categories** draws one box per group: *"Each box runs from the 25th to the 75th percentile,
with the median across it and whiskers to the 10th and 90th."* Not the least and greatest —
those are single caves' own figures. Every group is listed in the table with how many caves it
holds and how many of them record the measurement, caves with no type recorded included under
**None recorded**. A group measured on fewer than six caves keeps its counts and has no box —
*Too few measured caves to draw* — because its percentiles would be its caves' own figures near
enough to read off. It is kept rather than dropped, so the counts still add up to the caves in
scope.

The list of measurements has three parts:

- **From the cave's record**: what somebody typed in, such as the surveyed length and the depth.
- **Passage network**: what the survey says about how the passages join, such as the independent
  loops, the junctions and how evenly the passages point in every direction. The **fractal
  dimension** and the **conductance exponent** are here too; they exist only for a cave where
  somebody ran that analysis ([Karst analyses](karst-analyses.md)), and only a run with the values
  the form first offers is counted, because figures worked out with different values cannot be
  compared.
- **Measured from the survey**: the length and the vertical extent of the survey, how steep, flat or
  straight the cave is, and the middle width, height and cross-section of its passages. A cave whose
  position is closed to you is counted as one without these measurements, because its own page does
  not show you them either. A cave with only a drawn centerline has none of them here.

**Compare caves** is for a few caves you already have in mind. Choose up to twelve and you get a small
diagram of which way the passages of each one run, and a table with every measurement of each. All the
diagrams are drawn against the same rings, so a longer petal in one cave really is a larger part of
its passage than a shorter one in another; one switch turns them all from length to number of legs. A
dash in the table is a measurement the cave does not have or that you may not see. The address holds
the chosen caves, so you can send the comparison to somebody else. They see what their own access
allows, and the page says how many of the caves it could not show them.

Read the sentences these screens print, because they are doing real work:

- **A joined interval says so.** Where too few caves fall in one interval to show it on its own,
  it is *joined to its neighbour* rather than hidden — and the axis says which ones were joined,
  with a count underneath. A wide bar is a joined bar, not a real feature of the distribution.
- **A missing relationship is stated, not drawn.** If there are too few pairs to fit anything, or
  no range to fit across, you get a sentence saying which of those it was and no chart at all. A
  line through two points is not a relationship.
- **The correlation chart draws the caves behind the line.** Each point is a cave you may read that
  has both measurements; point at one to see its name and its two figures. The line runs from the
  first of them to the last. On a very large registry only 5,000 points are drawn, picked evenly,
  and the page says so. The line and its figures are still taken over every cave.
- **A fit over part of the caves says so.** The two fits beside a distribution are taken over at most
  20,000 caves, picked evenly. Where there are more, the page and the saved file say how many were
  used. Everything else on the page is over every cave.
- **The regional breakdown does not add up, on purpose.** The total counts caves you may read;
  the rows count caves you may also *place*. When the rows fall short, a sentence says by how many
  — and which regions those caves stand under is precisely what is being withheld. There is no
  "elsewhere" row and no percentage column, because either would invite you to close a gap that
  is meant to stay open.
- **The counts travel with the figures.** A percentile over eleven caves and one over eleven
  hundred look identical on a chart, so every screen prints what it was computed over.

Sorting is by region name only. Ordering the table by its counts would give away the relative
sizes of the very thing the answer declined to state.

### Exploration over time

**Statistics → Over time** draws five charts, one above the other. In each, the bars are what
happened in a year and the line is where things stood by the end of it.

| Chart | Where the year comes from |
|---|---|
| **Caves by year of discovery** | The cave's **Discovery date**, when it names one year |
| **Caves by year of registration** | The day the cave was entered here, by hand or by import |
| **Trips per year** | The day the trip started |
| **Greatest depth reached** | The depth written on each trip |
| **Passage surveyed, by survey date** | The dates inside the cave's current survey |

Choose above the charts whether they are about the **whole registry**, **one area**, **one cave**
or **one caving group**. For a group they count the caves filed under it and the trips it
organised. For one cave there are no charts of caves.

**Discovery and registration are two charts, and nothing here adds them up.** Most registers were
filled in long after the caves were found. A cave with no discovery date is not put in the year it
was typed in; it is counted under the chart as having no year.

**What counts as a discovery year.** The field on the cave is free text and stays that way. The
year is read from it when it names exactly one: *1952*, *1952-07*, *14.07.1952*, *July 1952*,
*VII.1952*. Anything less certain — *the 1970s*, *about 1960*, *1970–1975*, or a year still to
come — is in no year, and the page says how many caves that is. To move a cave onto the chart,
write a year in its discovery date.

A few things to know when reading them:

- **Years with fewer than three caves are joined** with the years beside them and drawn in another
  colour, so that a bar never describes one or two particular caves.
- **Only trips that took place are counted**: drafts, confirmed, done and published trips up to
  today. Proposed, planned, delayed and cancelled trips are left out.
- **Surveyed passage is counted only for caves whose exact position you may see**, because the
  dates are part of the survey itself. Legs measured twice, legs above ground and shots to the
  walls are left out. Passage whose survey has no dates is given in metres under the chart.
- For **one area**, caves whose exact position you may not see are left out of every chart.

---

## Trip statistics

A person, a cave, a caving group and a camp each get their totals:

**Trips · People · Places · First visits · Hours underground · Surveyed · Rope · Survey
stations · Trips with an incident · Photographs · Tracked trips · Hours underground, from
tracking**

Read the caveats it prints:

- **"Counted over the trips you may read."** Somebody with different access sees different
  totals for the same subject, **and both are right**.
- **"Hours cover the n of m times somebody went where entry and exit times were written
  down."**
- **"The hours from tracking are a second count … They are not added to the hours underground
  above."** Shown once any trip counted was [tracked](live-tracking.md).

**The two hours figures are two sources, and nobody adds them.** *Hours underground* comes from
the entry and exit times typed on the trip and its people. *Hours underground, from tracking*
comes from the tracking log: each person's *entered* report paired with the *exited* report
that followed it, across midnight if it ran that long. Where a trip has both, they describe the
same hours — so the sum of the two is not a figure. An entry nobody closed with an exit adds
**nothing**: not nought, and not "still underground". Where no log has a completed stay the
tile shows a dash rather than *0 h*, and the sentence says how many of the times somebody went
the figure rests on. *Tracked trips* counts the trips with anything at all in their log.

Nothing is stored. Hours are worked out from the times recorded, over however many days the
trip really ran. A **first visit** is simply the earliest trip that took somebody somewhere —
so typing up an older trip from the archive *corrects* the figures rather than leaving a
stale flag behind.

**Not every subject shows all twelve:**

| Whose totals | Left out | Why |
|---|---|---|
| A person's | *People* | How many were on somebody's trips is a fact about their company, not about them |
| A cave's | *Places* · *First visits* | Every trip counted for a cave went to that cave — so *Places* could only ever read one, and *First visits* could only repeat *People*. A figure that cannot differ from its neighbour still reads as a second fact |
| A caving group's, a camp's | nothing | |

Any of them can be **saved as a spreadsheet**, carrying exactly what the screen carried — the
same figures left out — and saying whose totals they are, because a file gets forwarded and
read months later.

> **You cannot ask for one person's trips by name.** That is a question about a person,
> assembled out of records the asker may never be allowed to read. Your own trips are under
> *Trip logs → My trips*, worked out from whoever is signed in.

### Trip insights

**Insights**, above the trip list, adds up the trips the list is showing — it carries the
list's filter with it. Four charts: *Trips per year*, *What they were for*, *Where they went*
and *Who was on them*. Every chart's title says how many trips it was drawn over, and
**The current filter · All trips** switches between the filter you arrived with and
everything you may read, so a narrowed view has something to be compared against.

The first chart draws a line over its bars: how many distinct areas the counted trips had
reached by the end of each year. *"Still climbing means new ground is being found; flattening
under bars that are not means the same places are being revisited."*

> **"New" means new among the trips being counted, not new to the whole archive.** An area
> that a trip outside them had already reached counts as new the first time one of them gets
> there. So narrowing the list to one year starts the line again from nothing, and narrowing
> it to one purpose credits the survey trips with ground an exploration trip reached first.
> The page says this under the line, and names the trips it means — the same ones the chart's
> title names.

Like every total here, these are counted over the trips you may read.

---

Related: [Surveys and models](surveys-and-models.md) · [Trips](trips.md) ·
[Caves and entrances](caves-and-entrances.md)
