# Location protection

🇬🇧 **English** · 🇷🇴 [Română](../ro/admin/location-protection.md)

[← Administration](README.md) · Related: [Permissions](permissions.md)

---

The mechanism that lets an installation say **"this cave exists and you may read about it,
but you may not know where it is."**

It is the speleology-specific reason this application exists rather than a general-purpose
GIS being used instead, and it is worth understanding properly even if you never administer
anything.

---

## The idea

**That a cave exists** and **where a cave is** are different facts with different audiences.

A cave marked with **Protected location** stays readable: its name, code, description,
history, documents, the trips that named it. What is withheld is the **exact position** —
and everything from which the exact position could be reconstructed.

Seeing an exact protected position is its own permission action: **Exact location**
(`ViewExactLocation`). It is granted like any other action, at any scope. See
[Permissions](permissions.md).

## Setting it

On a cave or feature, in the **Access** section: **Protected location**.

> *"Exact coordinates and precise-location fields are hidden from users without explicit
> permission."*

It can also be set:

- on the map's **New entrance** form (*Protect the exact location*),
- in bulk during a [GPS import](../features/geodata.md) — *Mark everything created as a
  protected location*,
- **by inheritance**: containment passes protection **downwards**, so protecting a karst area
  protects the features inside it.

---

## Every path it covers

This is the important table, because a protection that covers the map and not the export is
not a protection.

| Path | What a reader without the right gets |
|---|---|
| **The map** | An approximate position, labelled *"Approximate location — exact coordinates are protected"*, or *"Location withheld"* for a geometry |
| **Tables and lists** | Precise-location fields withheld |
| **Exports** (GeoJSON, GPX, KML, CSV, shapefile) | The same protection as the screen |
| **Share links and shared views** | The same protection. Sharing is not a route around it. A [shared view's link](../features/saved-views-and-windows.md#saved-views) goes further: it draws **no protected cave or feature at all** — not approximately, not counted in a cluster — even where every account may see it exactly, because nothing granted to accounts follows a link |
| **Photographs** | A photo whose capture point would place the cave is handed over as the **full-size picture with its location data taken out**, marked *Location removed*; the stored file is never changed. Only where no such copy can be made (a video, a format that cannot be rewritten) is the original refused. The rendering is always shown |
| **Trip pages and reports** | Caves you may not open are **not named**; you are told *how many* are not named. A trip's generated write-up withholds a station and a depth the same way — but see the limit below for a write-up **already filed** |
| **Notification emails** | **Never name a cave.** Not trip mail, not the overdue-party alarm |
| **The calendar** | A row **never names a cave**, nor a count of caves left out |
| **Change history** | A protected value reads *"Value hidden (protected location)"* |
| **Closest approach** | Refused unless you may place **both** caves |
| **Rock overhead (overburden)** | Refused **whole** unless you may place the cave — not a blank curve, nothing at all. The curve is the passage's position drawn against the ground above it. It also needs permission to read elevation data |
| **Depth and height across entrances** | Refused **whole** unless you may place the cave. An entrance you may not place is left out of every figure and every count, and the resurgence level is taken only from springs you may place |
| **Entrance altitudes against the ground** | Counted and ranked over the entrances you may place and no others, so the order and totals do not change when a protected entrance is added. No position is returned. A single cave is refused whole unless you may place it, and the fill action answers a withheld entrance as *not found*. Also needs permission to read elevation data |
| **Depth profile** | Refused **whole** unless you may place the cave, answered as *not found*. Altitude against distance along the passages; no position is returned |
| **Terrain profile along a line** | Knows nothing about caves: the line is only the coordinates you give it. Needs permission to read elevation data |
| **Entrances and sinkholes against the terrain** | Counted over the entrances and sinkholes you may place and no others, so no count, share or ratio changes when a protected one is added. No position is returned. Needs permission to read elevation data |
| **Cave-potential maps** | A run reads only the features its account may place; one it may not is **left out**, never drawn approximately. A map weighed from recorded positions is then shown only to accounts that may place **every** feature it was computed from — asked afresh at each reading, of the member who ran it as of anyone else — and to the rest it does not exist. A model that **learns from known entrances** counts only entrances its account may place, and its map, weight tables and curves are held the same way, the list asked about including every entrance it learnt from or kept back; nothing shown is an entrance, a position or a figure for one entrance. Never exported, never on a shared link. See [Cave potential](../features/cave-potential.md#who-can-see-what) |
| **Water-flow runs and catchments** | Made from elevation alone. A run is shown only to accounts that may read the terrain **and** place its area exactly; to the rest it does not exist. The catchment outline of a feature ends at that feature, so it is given only to an account that may place it; for anyone else the answer is the one for a feature that does not exist. An outline saved from a protected feature starts protected itself. Never exported, never on a shared link. See [Water flow](../features/water-flow.md#who-can-see-what) |
| **Sinkhole searches** | A search reads the elevation and the area's outline, never where anything is recorded, so its candidates are the same whoever asks. Only the member who asked and full administrators can read it, and only while they may read terrain and place the area exactly. A candidate is marked **Recorded** only for a sinkhole or entrance the reader may place exactly, worked out afresh at each reading. A protected one the reader may not place gives no mark, removes no candidate and changes no count, and accepting a candidate on top of it says nothing about it |
| **Where an imported feature came from** | Who imported it, when, and from which kind of source. The values of its source row are withheld, because a row often holds the coordinates. For a cave they are given only to a reader who may place the cave **and** each of its entrances |
| **Import duplicate checking** | Only objects whose exact position you may see are measured against — a protected cave you cannot locate is not silently used as a match |
| **A `.stl` origin** | The pre-filled origin says it is deliberately approximate and asks for the true point |
| **Point clouds (laser scans)** | The scan, its figures and its own viewer: the ordinary survey-file rules, because its tiles are drawn in the scan's own metres and carry no position. Its **placement**, the scan **in the 3D scene**, its **trajectory** and centreline, its **plan and profile pictures**, the **survey drawn inside the scan** and the comparison of the two, and the download of an **original that carries real coordinates** (a cloud whose header names a coordinate system, a recording with a satellite log): not given at all. See [Point clouds](../features/point-clouds.md#who-sees-what) |
| **Map sheets linked to a cave** | Shown only to people who may place that cave exactly; for the rest the sheet does not exist. The document its files are kept in is withheld with it: a member who may otherwise read every document does not get it. Whoever uploaded the sheet keeps their own file, and whoever they give a rule on the document to reads it; the placement editor warns that sharing the original document shares the cave's location |
| **Plans and map sheets a linked repository publishes** | One drawing can show every cave of the repository, so the document and the sheet are shown only to people who may place **every protected** cave the repository covers, asked afresh at each reading; for the rest they do not exist, on the page of an open cave too, whatever audience they have. See [Who sees a published plan or map sheet](../features/pipeline-file.md#who-sees-a-published-plan-or-map-sheet) |
| **Vector layers made of a cave** | A layer a linked repository publishes draws the cave's outline and passages, so it is shown only to people who may place **every** cave the repository covers, asked afresh at each reading; for the rest it does not exist — not in a list, a count, the map, a search or an export — whatever audience the layer has. See [A map as a layer](../features/pipeline-file.md#a-map-as-a-layer) |
| **Build workers** (other computers that compile a cave's repository) | Sent nothing of a protected cave unless a full administrator lets that one machine have protected caves, and then only what the person who answers for it could download. Every download is recorded. See [Build workers](build-workers.md#what-it-is-sent-and-what-it-is-not) |
| **Public shares of a linked repository** | Refused for a protected cave, unless a person who sees its exact position and may share it confirms that cave by name; a full administrator then still has to open the share. **From then on anybody with the address learns where the cave is.** The share closes when that person loses either right, and its public page never says that a cave is protected. See [A cave whose location is protected](../features/repository-data-and-sharing.md#a-cave-whose-location-is-protected) |
| **QR landing pages** | No cave, no place, no position — for anybody, account or not |
| **The phone sync API** | A position you may not have is **simply absent** |
| **Links** | A link shows each reader only the ends they may see |
| **Published trips** | A protected cave **cannot be published at all**, and protecting it later closes the links already handed out. One limit: a survey file filed under an unprotected cave can also draw a protected neighbour, and nothing can see that inside the file — the application only [warns by position](../features/live-tracking.md#protected-cave-nearby) |

**None of this is done by the client.** The withholding happens on the server. A modified
browser, a direct API call and a scraped page all get the same answer.

### One limit worth knowing: a write-up already filed on a trip

**A write-up filed before a cave was protected can still name that cave's stations to everybody
who may read the trip. Protecting the cave does not take such a copy back, and the way to remove
it is to delete the filed copy.**

A trip can be [followed from the surface](../features/live-tracking.md), and a club's own write-up
layout can print the tracking journal, or the survey's station list, into the trip's write-up. A
copy **filed on the trip** is a file: it printed the stations any account could be told on the day
it was made, and it goes on saying so afterwards. Every live surface — the map, the tracking tab,
an export, a fresh write-up — asks again on every read and withholds the place correctly; only a
file already filed cannot.

So when you protect a cave that has been followed from the surface:

1. Open the trips followed in it (the cave's page lists them) and look at what is filed on each.
2. Delete any filed write-up whose layout printed tracking or the station list.
3. Write the trip up again if the club wants a copy there — the new one names no station.

Taking those copies off the trips automatically was built and then switched off: it had to run
much wider than the problem (a file records nothing about whether its layout ever printed a place,
so every generated write-up of every trip ever followed in the cave would have gone, deleted
trips included), and the judgement was that the logic cost more than the hole it fills. **The
decision is to be looked at again**, and this page will say so when it changes.

---

## What is *not* withheld

Deliberately:

- **That the cave exists**, its name and its code.
- **Its documents.** A protected cave's documents are always served — they are never hidden
  or stripped out.
- **That a list is short.** You get *"n not shown to you"* rather than a quietly incomplete
  list. Hiding the count would be its own kind of leak.

### The attachment-association setting

There is one deliberate exception, and it is a switch:

**Administration → Installation settings → Location protection → "Show attachments of protected caves to
everyone who can read them."**

Off by default. Location protection normally withholds *the fact that a document points at
that particular cave*, while keeping the document itself readable. Turning this on discloses
the association.

> **Turning it on never reveals a position.** Following the link still gives the protected
> view.

### The calendar feed setting

The second switch on the same tab — **"Let members subscribe to their calendar from outside"** —
is here for the same reason: it decides how far the club's dates may travel.

Off by default. On, each member can create secret addresses that a phone or desktop calendar
polls without signing in ([Subscribing to your calendar](../features/calendar-feed.md)). A feed
carries **only the titles, dates and links** of what that member is on — never a place, a
position or a participant — and is read through the member's own permissions every time it is
polled, so a protected cave is no more reachable through a feed than through the calendar page.
Switching it off again stops every address already handed out.

### The photo-file settings

Three more switches on the same tab decide what travels *inside* a photograph file. None of them
changes who may be told a photograph's position — that follows the rules above.

- **Keep the location inside photo files.** On by default. *On:* someone who may see where a
  photo was taken downloads it exactly as it was uploaded, GPS included. *Off:* everyone downloads
  the full-size picture with its location data removed (GPS, the embedded XMP block and the place
  names in IPTC; camera and exposure details stay). Either way, someone who may *not* see where it
  was taken only ever gets the copy without its location. The copy is made the first time it is asked
  for and kept beside the thumbnails; the stored file is never touched.
- **With the location switch off, still let people who may see the location download videos,
  recordings and pictures that cannot be rewritten.** Off by default, and it matters only while the
  switch above is off. Videos, recordings and pictures in formats the application cannot rewrite
  (anything but JPEG, PNG and WebP) have no copy without a location, so with the switch above off
  nobody could download them. Turning this on lets readers who may see the location have them as
  stored.
- **Tell phones the size and fingerprint of photos sent without their location.** When the phone
  app asks to download a photo it will receive without its location, the server makes that copy then
  and there and tells the app its size and SHA-256 fingerprint, so the app can show the size and check
  that the download arrived whole. Those requests are slower (up to 200 photos can be rewritten in
  one), and each copy uses disk space.

A photograph handed over this way is marked **Location removed** wherever it is shown or offered for
download.

---

## Things that are deliberately *not* approximated

**A line or an area drawn on a trip or a camp.** Everyone who may read the trip or the camp sees
it exactly as drawn, whatever protection the caves it names carry. The form says so beside the
map.

**Tell your members about this one.** A line that ends at a protected entrance, or a small area
drawn tightly around it, is the most likely way that entrance gets disclosed in practice.

## Points drawn on a trip or a camp

A **point** — a trip's sketch, a trip's meeting point, a camp marked by a point — follows the
caves. It is shown exactly to:

- whoever recorded the trip or the camp, and full administrators;
- a reader who may see the exact position of **every** place the trip names (for a camp: every
  place its trips name);
- where the trip names no place at all, a reader who may see the exact position of every
  protected cave you have.

Everyone else sees it **moved to the coarse grid**, marked *approximate* — on the trip's page, in
its write-up, on every map and on the calendar map. That includes people invited to the trip and
people who may edit it: somebody who edits a trip they see approximately and saves it leaves the
exact position as it was, unless they draw another one.

Two consequences worth knowing:

- A trip that names no cave shows its meeting point approximately to ordinary members as soon as
  your installation holds one protected cave. The application does not say "this point is near a
  protected cave" by treating it differently from the others. **Naming the caves the trip goes to
  is what makes the point exact** for the people who may place them.
- The rule looks at the caves the trip **names**. A point put on the entrance of a protected cave
  by a trip that names only another, unprotected one is shown exactly.

---

## Deciding your club's policy

The application gives you the mechanism. The policy is yours, and it is worth writing down:

- **When is a location protected?** By protection class? By landowner request? By exploration
  status? A rule you can apply consistently beats case-by-case judgement.
- **Who holds *Exact location*, and at what scope?** Everything, a feature set, one subtree?
- **What happens when somebody is invited on a trip to a cave they cannot place?** The
  application tells the cave's owner and the full administrators, and says explicitly that
  nobody else was told. Somebody has to act on that message — decide who.

---

Related: [Permissions](permissions.md) ·
[Sharing and public pages](../features/sharing-and-public-pages.md) ·
[Trips](../features/trips.md)
