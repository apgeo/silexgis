# Flybys in the 3D view

🇬🇧 **English** · 🇷🇴 [Română](../ro/features/flybys.md)

[← Feature reference](README.md) · Related: [3D view](3d-view.md) ·
[A movie of a tracked trip](tracking-movie.md)

---

A flyby flies the camera of the 3D view for you: in to a cave and around it, from one cave to
the next, around a mountain, from the survey's plan down to its profile, down a cave's survey,
along a GPS track, or through views you capture yourself. You choose what it is about and which
ready-made flight to use, change any part of it you like, press **Play**, and watch.

It is offered wherever the 3D view is — the **3D view** page, the scene beside the map, and the
scene in a window of its own — to anybody who is signed in.

> **What a flyby can do today.** Play in the view; change the background maps, the layers, the
> caves' colours and the height of the relief during the flight; write a title, captions and an
> end card over it; play on a clean screen for you to record with another program; be written to
> a movie file by SilexGIS itself; and be kept and exchanged as a file.

---

## Opening it

Press **Flyby** among the camera buttons at the right edge of the scene (on a phone it is in
the camera menu). A panel opens on the left, and a bar to play from along the bottom. Press the
button again, or the ✕ of the panel, to close it.

## What to fly around

| Choice | The flyby is about |
|---|---|
| **What is selected** | The cave, the entrance's cave, or the area (a massif, a karst area, a hill) selected on the map or in the scene |
| **Caves in view** | The caves the scene is drawing now, ticked in the order you want them visited. **Add a cave by name** finds any cave you may read and ticks it at the end of the list, whether or not the view shows it. **Refresh the list** reads the view again after you have moved; **Shortest route** puts the ticked caves in the order that makes the camera travel least |
| **Caves a saved filter selects** | The caves one of your saved filters keeps, **at most** the number you give (12 to start with), in the order the filter sorts them. Only filters that can be run are offered |
| **What the view shows** | Whatever the scene is centred on when you press Play — a ridge, a valley, a group of caves — with no need to select anything |
| **An imported file** | A GPX track or a line from a KML or other file imported under **Geodata**, picked from the list of imported files; what *Along a line* follows |

A flyby about a saved filter keeps only the filter and the number — never the caves. Which caves
they are is asked when the flyby is played, for whoever plays it: somebody else opening your
flyby tours the caves the filter keeps for *them*, and a filter refined since is followed. A
filter that keeps no cave the player may see, or can no longer be run, is said so before anything
moves. The *Cave tour* of a filter is written once for all of its caves — the sections list says
"each of the caves of …" — and is flown once per cave.

A cave is found from what the scene draws of it: its survey lines when they are loaded, its
entrances otherwise. A cave that is not drawn at all is looked up, the camera goes to look at
it so the scene loads it, and the flight is built from what is then drawn.

## The ready-made flights

| Preset | What the camera does |
|---|---|
| **Around a cave** | Flies in, circles the cave and, if asked, goes underground to its lowest point and back |
| **Cave tour** | Visits each cave in turn — over to it, around it — and ends above all of them |
| **Around several caves** | One circle wide enough to hold all of them |
| **Around a mountain** | Circles the area from above its ridges, looking in |
| **Plan to profile** | Starts straight above, as on the survey's plan, tilts down to the side view and turns |
| **Descent** | Over the cave's highest drawn point, then down its survey to its deepest point, the camera a little behind and above the point it follows, looking along the passage; a moment at the bottom, and back up |
| **Along a line** | Comes down to the start of an imported file's track and follows it at a height above the ground, looking ahead, then rises to show all of it |
| **My own views** | Flies through views you capture from the scene yourself, in the order you list them — see [My own views](#my-own-views) |

Only the presets that fit what you chose are offered: a tour needs at least two caves, a descent
a cave, a flight along a line an imported file. *My own views* is always offered.

**Descent** follows the survey lines the scene draws, found when you press Play: nothing of the
survey is written into the flyby. It goes the shortest way along the lines from the highest
point to the deepest. If the cave's survey is not drawn, carries no depths, or its highest and
deepest points are on lines that do not meet — the scene draws only part of it, or a part was
never tied in — the camera dives straight down to the deepest point instead, and the panel says
so once the flyby has been prepared.

## Options

| Option | Does |
|---|---|
| **Turns around each** | How many times the camera goes round |
| **Seconds per turn** | How long one full circle takes |
| **Direction** | Clockwise or counter-clockwise, seen from above |
| **Go underground to the cave's lowest point** | Adds a descent below the surface and the way back up (for *Around a cave* and *Cave tour*) |
| **Stop at each cave for** | A *Cave tour* stops still over each cave for that many seconds after circling it (0: no stop) |
| **Write over the picture** | While a tour stops at a cave: nothing (the default), the cave's name, or its name with its length and depth. The name and the figures are read from the server when the flyby is prepared, as you are allowed to see them; they are not written into the flyby |
| **Start from far away, at the scale of the country** | Any ready-made flight opens high above — the whole country in the picture — and comes down to where it would otherwise have started, looking straight down while it is far and tilting only once it is near |
| **Speed of the whole flyby** | ×0.25 to ×4: the same flight in more or less time |
| **Load the route first** | Before playing, the camera visits the flight's key points and waits for the map and the caves to load at each, so the flight itself does not show them arriving. It takes a little while and is worth it; switch it off for a quick look |

Above the ground the camera keeps a clearance over the terrain, so a circle around a cave on a
slope does not pass through the hillside. That limit is lifted only for the underground part.

## Sections

Open **sections** to see the flight as a list — approach, circle, over to the next cave, down
into it, back up — each with its length. Every section has its own **seconds** and its own
**speed** (×0.25 to ×4), so one part can be slowed without touching the rest. The section being
flown is highlighted while the flyby plays.

Under each section, buttons to **edit** what it does, **move** it up or down, **duplicate** it
and **remove** it (a flyby keeps at least one). At the foot of the list, pick a kind and press
**Add a section** to add one at the end. A section removed takes its changes of the look and its
caption with it; a section moved keeps them.

**Edit** opens what the section does. Each value is either set here or left **as before** —
empty — and then the camera keeps what the section before left it:

| Field | Does |
|---|---|
| **Kind** | What the section is called; *over to* (another subject) is flown up and over in an arc, *down the survey* and *along the line* follow a line, the others are moves |
| **About** | Which of the flyby's subjects the camera is about during it, or all of them together |
| **Turn by** | How far the camera goes round, in degrees or in turns; negative is the other way |
| **Facing** | For a section that says which way to face rather than how far to turn (a captured view) |
| **Angle below the horizon** | −90 looks straight down |
| **Distance** | In sizes of what it is about: 2 is twice as far as the cave is large. A section that follows a track says its distance in metres instead |
| **Looks at** | The middle of what it is about, its highest point, or its lowest |
| **Raised by** | Lifts the point looked at, in halves of its height |
| **Above the ground** | At least so many metres above the ground, or **may go underground** |
| **Write over the picture** | Nothing, the name, or the name, length and depth of what it is about, along the bottom for the whole section |
| **Come to rest at its end** | The camera stops instead of flying on into the next section |

A value outside what is allowed is said in red beside the section. Changing what the flyby is
about, its preset or its options builds the sections again, and the panel says when the sections
on screen are ones you opened or changed by hand.

## My own views

Choose **My own views** as the preset for a flight that no ready-made one gives. Move the scene
to a picture you want and press **Add this view**; do it again for the next picture, and the
next. The flyby flies from each view to the next as one smooth flight and comes to rest on the
last.

Each view after the first has the **seconds** the flight to it takes. A view can be **taken
again** from the camera as it is now, moved up or down, or removed. A view taken from under the
ground — inside a cave — lets the flight go underground to reach it; between views taken above
the ground the camera keeps above it.

A view is kept as the point it looked at and how far and which way the camera stood from it, so
**a flyby of your own views holds places**: the panel says so, and a file of it says where those
places are. The middle of the picture has to show ground when you press **Add this view**.

## How the scene looks, and what is written over it

Below the sections, four more parts of the panel. None of them changes your own layer settings:
what a flyby shows is shown in the scene alone, the flat map beside it is not touched, and when
the flyby stops the scene is exactly as you had it.

**Look at the start** — how the scene looks when the flyby begins. Each setting is either set
here or left **as you have it**.

| Setting | Does |
|---|---|
| **Background map** | The background the flyby opens on; only those the 3D view can draw are offered |
| **Set how strongly the background is drawn** | Below 100 % the ground fades and the caves under it show through |
| **Sky colour** | The scene draws no sky of its own — above the horizon is black. A flyby built from a preset opens with a soft blue sky; untick it for black |
| **Colour the cave walls** | The walls mixed with one colour, by a strength; their shading is kept |
| **Survey lines in one colour** | Instead of their colours by depth |
| **Ground over the caves** | Drawn over the caves, or cut away above the cave |
| **Set the lens** | How wide the picture is, from 10° to 100° across its wider side (the scene's own is 60°). A narrow lens from far off flattens a mountain into a wall behind the cave; a wide one takes in a valley from close by |
| **Set the vertical exaggeration** | The relief drawn this many times taller than true, from ×0.5 to ×5 — the ground, the caves and the camera together, as the **Relief** setting of the layers panel does. Left as you have it, the flyby opens at your own setting (or at the one of a saved view you opened) |

**Ready-made changes** — sets of timed changes written in one press. Adding a set again replaces
the one added before rather than doubling it.

| Set | Does |
|---|---|
| **Cycle the backgrounds** | The backgrounds you pick, one after another for so many seconds each, cut or cross-faded, starting again from the first until the flyby ends |
| **See through the ground while circling** | During each circle the background fades to the strength you give and back |
| **Colour the caves** | From the start of the section you pick, the walls and the survey lines in one colour |
| **Old map, new map** | A georeferenced map fades in over the background during a section and out again |
| **Light the cave being visited** | Every cave opens dimmed — walls and survey lines in the second colour — and at each stop of a tour the cave being visited lights up in the first colour as the camera heads for it, and dims again as it leaves. In a tour of a saved filter's caves, each of them in turn |
| **Features in turn** | Layers of features shown one after another: the filter layers on the map's list, and the flyby's own (below). All of them are hidden when the flyby opens |
| **Grow the relief** | During each circle — or during the one section you pick — the relief rises to the factor you give and falls back before the section ends, to the factor the flyby opened at: its own when you set one, otherwise whatever the person playing it keeps |

**Features the flyby shows** — layers of features the flyby draws itself, without your adding a
filter layer to the flat map first. Each is chosen **by kind** — one or more kinds of feature from
the catalogue — or **by a saved filter**, and has a colour and a symbol of its own, from the same
palette as the map's filter layers. Such a layer is drawn only in the 3D scene and only while the
flyby plays; your own list of layers is never changed, and when the flyby stops the layer is gone.
It is shown from the start unless the look at the start hides it, and can be shown, hidden and
faded at chosen moments like any other layer. What it shows is asked of the same routes as the
map's filter layers, under the rights of whoever plays the flyby. Removing one removes the
changes that showed or hid it.

Under **Layers**, every layer of this installation — the scene's own, the tile overlays, the
georeferenced maps, the imported files, the filter layers — can be **shown**, **hidden** or left
**as you have it** when the flyby starts, and at a strength of its own or yours.

**Changes** — every change as a line in words: what it does, the section it belongs to, the
seconds into that section it starts, and how long it lasts. Correct the numbers or remove a
change. **Add a change** writes one by hand: what changes (the background map, its strength, a
layer shown or hidden, a layer's strength, the walls' colour, the survey lines' colour, the
ground over the caves, the sky, the lens — a zoom while the camera stays where it is —, the relief,
eased from the factor in force to the one you give or **back to how the flyby opened**), what to,
during which section, how many seconds into it, and how long it takes. A change belongs to its section, so making a section slower or faster moves its changes
with it. Survey lines and the ground over the caves change at a single moment, not gradually. Two
changes of the same thing at the same time are marked, and the flyby will not play until one is
moved.

**Texts over the picture** — a **title** (with a second line) shown from the first moment, a
**caption** for any section, shown along the bottom while it is flown, an **end card** shown to
the last moment, and the picture rising out of black at the start and sinking into it at the
end. A **north arrow** in the top right corner turns as the camera turns, and **a line of text
in the corner** — a club's name, a date — stays at the top left for the whole flyby. While the
relief is drawn other than at its true height — by the flyby, or by your own setting — the top
left corner also says so, small: *Relief ×2*. A stretched hillside looks like a real one, so a
picture of it says it is stretched; untick **Say “Relief ×2” in a corner while the relief is
stretched** to leave it out. They are
drawn over the scene in proportion to its size, they are part of what the clean screen shows, and
they are in every frame of a movie.

Dragging the position backwards undoes what the flyby changed after that moment, exactly as
playing forwards made it.

## Playing

| Control | Does |
|---|---|
| **Play / Pause** | Starts the flyby, or holds it where it is |
| **Stop** | Ends the flyby and puts the camera back where it was before |
| **Position** | Drag it to any moment, forwards or backwards, playing or not |
| **Repeat** | Plays again from the start when it ends |
| **Clean screen** | See below |
| **Make a movie** | See [Making a movie](#making-a-movie) |

While the flyby is getting ready the bar says what it is doing — *Finding the caves*, *Loading
the route* — and **Stop** cancels it.

**Pressing or scrolling on the scene pauses the flyby**: the camera is yours again. **Play**
puts it back on its path and goes on.

While a flyby has the camera:

- the layers button is held, and so are the choices the flyby is built from — stop it to change them;
- the flat map beside the scene does not follow the camera, and the address bar keeps the
  position you had before, so a link copied during a flyby is not a link to a moment of it.

When you stop the flyby or close the tool, the camera returns to where you had it.

## Clean screen — for recording with another program

**Clean screen** shows the scene alone: no buttons, no panel, no notices — only the map credits,
which the map sources' licences require on any picture of their tiles. The view takes the whole
screen where the browser allows it. After a three-second countdown the flyby plays from its
start, so you can start your screen recorder first.

- **Space** pauses and resumes.
- **Escape** returns to the ordinary view, with the flyby held where it was.
- Pressing on the scene does nothing here, so a stray click cannot spoil a recording.
- The scene is boxed to the shape of the movie frame last chosen under **Make a movie** (16:9
  until you choose another), with dark bars round it, so a recording of the screen has the shape
  you want.

## Making a movie

**Make a movie** (the camera button on the bar) writes the flyby to an **MP4**, **WebM** or
**GIF** file in the browser — nothing is sent to the server. The flyby panel gives way to the
movie panel, and the scene is **boxed to the shape of the movie's frame** beside it, with dark
bars round it: what you see is what the file will hold. You can still play the flyby and drag its
position to look at any moment.

Every frame is drawn for its own moment of the flyby and handed to the file with its exact time,
so the movie runs smoothly however slowly your computer draws the scene. A slow computer makes a
slow export, never a jerky movie. The one exception is **Live recording**, below, which you choose
when you would rather have the file in the flyby's own time.

| Setting | Does |
|---|---|
| **Ready-made files** | *HD video* (1280 × 720, 30 frames a second — MP4 where the browser writes it, WebM otherwise), *Reels / TikTok* (1080 × 1920 MP4), *Square post* (1080 × 1080 MP4), *For a chat* (a small GIF). A ready-made file sets the format, size, rate and quality only |
| **Format** | MP4, WebM or GIF — only what this browser can write is offered. A browser with no video encoder makes GIFs only, and says so |
| **Frame size**, **Frames a second**, **Quality** | The same sizes and rates as the movie of a tracked trip. A GIF is at most 800 pixels wide and 600 frames long |
| **How each frame is taken** | **Quick**: each frame is taken as soon as it is drawn, as the live view would show it, map tiles still arriving included. **Fine**: before each frame the scene finishes loading what it shows — no half-loaded ground in any frame, but seconds a frame on a computer without a graphics card. **Fine, larger than the screen**: as Fine, and the scene is drawn at the movie's own size even when that is larger than the box on the screen — the sharpest file, and the slowest. Quick and Fine draw the scene no larger than the box and scale the frame up. **Live recording** — offered only in browsers with a recorder of their own (Chrome, Edge, Firefox, Safari) — see [Live recording](#live-recording) |
| **Draft** | Half the size, 8 frames a second (10 for a GIF), taken quickly: to check the timing of a flyby in a fraction of the time |
| **What to film** | The whole flyby, or a stretch of it from one second of the flyby's clock to another |
| **Still at the end** | Holds the last moment for that many seconds |

Under the settings the panel says how many frames the movie will have, how long it runs and
roughly how large the file will be, and the name it will be saved under: the flyby's name when
it has one (`silexgis-<name>-<date>`), otherwise `silexgis-flyby-<date>`.

**Export** makes the file. The panel shows how far it has got and roughly how long is left;
**Cancel export** stops it, and nothing is saved. Closing the panel, or pressing Escape, while a
movie is being made asks first whether to stop it. However the export ends, the camera and the
scene are put back as they were.

After a **Fine** export the panel says how many frames were made, how long it took, and how many
frames — if any — had to be taken before the scene had finished loading, because a map server
was too slow.

A long video (more than about 256 MB) is written straight to a file you choose, as it is made,
in browsers that allow it (Chrome, Edge); elsewhere it is made in memory and then downloaded.

### Live recording

**Live recording** plays the flyby in real time and has the browser's own recorder film it,
texts and map credits included. It takes exactly as long as the flyby — no longer, however slow
the computer — but the file holds **what the screen showed, at the speed this computer drew it**:

- On a slow computer the movie stutters. A frame the computer could not draw in time is simply
  not in the file. After the recording the panel says how many frames were recorded and how many a
  second that came to, and warns when it is well below the rate you chose.
- **Frames a second** is the most the recording takes, not a promise.
- In some browsers (Chrome among them) the file has no length and no seek points: players show
  it without a total time and may not let you jump about in it.
- The file is MP4 where the browser records MP4, otherwise WebM. GIF is not offered, and **Draft**
  makes a frame-exact draft instead.
- The scene is drawn no larger than its box on the screen, and the frame is scaled up to the
  movie's size.

For a smooth file whatever the computer, use **Quick** or **Fine**.

- **The map credits are in every frame** and cannot be switched off: the map sources' licences
  require them on any picture of their tiles.
- **The movie shows where these caves are.** The panel says so beside Export, always: the file
  outlives the check that let you see them, so share it only with people who may see that.

### A bundle for Blender

Beside MP4, WebM and GIF the **Format** row offers **Blender bundle (.zip)**. It is not a movie:
it is everything [Blender](https://www.blender.org/) needs to render the flyby itself — the
camera's path, the caves and a small player — in one zip. **Nothing is rendered here.** You unpack
the zip on your own computer and render it there with Blender 4.2 or newer; Blender lights the
cave with a lamp on the camera and a sun, and draws its walls as rock, which the 3D view cannot do.

What goes into it:

- **The camera at every frame**, exactly as the flyby flies it here, at **25 frames a second**
  (a bundle has one rate, whatever the movie's is set to), for the whole flyby or the stretch you
  chose, at the frame size and quality you chose.
- **The flyby's own caves with their walls**, and the other caves drawn in the view by their
  **survey lines** alone. A cave of the flyby that has no walls is drawn by its lines.
- **Walls the view did not download**: where the view is still waiting for your yes about a large
  set of walls, the panel asks again — *Include the walls of N caves that were not downloaded into
  the view*, with their size. Ticked, they go straight into the bundle; nothing more is downloaded
  into the view.
- **What the flyby changes while it plays**: a relief that grows or flattens — the caves are
  stretched and the camera lifted by the same numbers, frame for frame —, the colour over the
  walls and each cave coloured apart (*Light the cave being visited* included), the survey lines
  in one colour or by depth, the walls and the lines shown, hidden and faded, and the colour of
  the sky. A change is written into the bundle as two keys that Blender eases between the way the
  flyby does, so you can move them in Blender afterwards — a colour crossing into another too,
  mixed as the screen mixes it; a change the clip stops in the middle of, whose second key then
  lies after the last frame; and one a stretch begins in the middle of, whose first key lies
  before the first frame, so the stretch opens part of the way through the change or the fade.
- **The texts**: title, captions, end card, the corner line, "Relief ×N" as it changes, the north
  arrow and the fades, drawn in Blender's own lettering.
- **What the view points out**: the **entrances** and the **features that are points** — of the
  *Entrances* and *Surface features* layers, of each layer you draw from a saved filter and of
  each layer of features the flyby draws itself — as glowing markers, each layer in its own
  colour, where the flyby shows that layer at some moment of the clip. A layer comes, goes and
  fades in the bundle as it does in the flyby. An entrance of one of the flyby's own caves has
  its **name** written above it. What is taken is what those layers hold about the caves the
  view is drawing: within their bounds widened by half their larger side, and by a quarter of a
  kilometre at least; at most 1,000 markers.
- **The photographs taken at stations** of the flyby's own caves — the ones the *Station
  photographs* layer marks for the selected cave, here for every cave of the flyby — where the
  flyby shows that layer. Each goes in **as the picture itself**, standing above its station
  with a line down to it, and is shown **while the camera is near**. One photograph a station
  (the first of the newest link), at most 40 a bundle — the ones the camera passes nearest. How
  many, how large and for how long can be changed under *Station photographs*; see below.
- **The caves appearing part by part**, if you tick *Let the caves appear part by part* —
  from their entrances, or by survey date; see below.

What does not: the panel lists it under **Not in the bundle** before you make the file, and the
bundle's own `README.txt` says the same. Always the ground and the map drawn on it — the caves
stand in empty space under a plain sky, and a background that changes goes with the ground — and,
where your flyby has them: the opening cut in the ground, the outlines of surface features that
are lines or areas, scans, map overlays, georeferenced maps and the lines of imported files. The
bundle is made anyway.

A few things are carried a little differently from what the 3D view draws:

- A change **begins and ends on a frame** of the bundle's 25 a second, so it can start up to a
  fiftieth of a second off the moment the flyby gives it.
- **Walls fade** in Blender as the flyby asks; the 3D view can only switch them on and off. A
  cave that is half faded shows its far walls through its near ones.
- **The sun and the sky go out underground.** The 3D view has neither a sun nor a dark; Blender
  has both. The lamp on the camera is always on. The sun and the sky fade out over a second from
  the frame the camera goes **under the ground** — the ground this 3D view has at the place the
  camera is over, whether or not the flyby cuts it open above a cave — and are back on the frame
  it comes out, having risen over the second before. A dip under the ground shorter than a second
  changes nothing; a stay shorter than two is half fading and half coming back. So inside a hill
  the picture is lit by the lamp alone, and what stands behind the cave is black instead of the
  sky — under the ground there is no sky to see. **The lamp reaches as far as the nearest wall**:
  as the daylight goes, its strength is turned up by the square of the distance from the camera
  to the nearest wall of the bundle, so walls the camera looks at from a hundred metres away
  under the ground are lit as walls three metres from it are. Walls farther off than the nearest
  are darker, as by any lamp, and in whole daylight the lamp is the small one it always was. To
  keep the daylight on, remove three tracks from the bundle's `scene-plan.json`; its `README.txt`
  names them.
- **Survey lines need no light.** They are drawn in their own colours — one colour, or the
  colours by depth in bands that change at once where a band begins — whatever the light: as
  bright in the dark as under the sun, as the 3D view draws them, and without the shading a sun
  would give them. A line does not light the walls beside it.
- **A marker has a size in metres.** The 3D view draws an entrance as an icon of one size on the
  screen however far the camera is; a render has no such thing. Each marker is a ball as large as
  an icon of the view would be at **the nearest the camera comes to it** (across, a little under
  a fiftieth of that distance), so it reads at that moment and is smaller from farther away. A
  name's letters are two and a half times the ball's radius. A group of entrances the view counts
  into one circle from far away is its entrances, one by one.
- **A marker stands where this view's ground has it**, and the bundle has no ground: an entrance
  floats at the height the terrain has there, beside the cave. Where the terrain and the survey
  disagree about how high the entrance is, the marker is not at the cave's mouth by that much —
  as on the screen.
- **A photograph is a picture, not an icon.** With the settings as they come, it is as wide as a
  fifth of the nearest the camera comes to its station, fades in when the camera is within twelve
  and a half of its widths (two and a half times that nearest distance) and out when it is
  farther. Where the camera flies past a station it is made larger — for two fifths of how far the
  camera is a second before and after — so that every photograph is up for **two seconds at
  least**. So in a flight round a
  cave from outside every photograph of that cave may be up at once, large and overlapping; in
  a flight down the passages each comes up as the camera reaches it. The layer itself is switched
  at once, as in the view. The pictures are in the bundle's `photos` folder as JPEG files no
  longer than 2,000 pixels on a side, made from the rendering SilexGIS shows — **without the
  camera's own data, its position included** — and named `photo-001.jpg` and so on: neither a
  photograph's title nor its file name goes in, unless you ask for the titles (below).
- The quick draft (`--draft`) draws no materials: it shows a colour over the walls in its own
  flat colours, a fade as fewer of the walls' faces, a photograph as a mosaic of its colours and
  a reveal as a cut along the faces. The full render shows them as they are.

#### How the station photographs are shown

Under **Station photographs**, folded away below the reveal, are the numbers a bundle shows the
photographs by. As they come, a bundle is made as it always was; **Back to the defaults** puts
them back. They are chosen for each bundle and are not kept with the flyby, and they mean
something only where the flyby shows the *Station photographs* layer.

| Setting | As it comes | From – to | What it does |
|---|---|---|---|
| Most photographs (the nearest first) | 40 | 1 – 100 | How many go in at most: one a station, the ones the camera passes nearest first. |
| Longest side of a picture (px) | 2,000 | 320 – 2,400 | How large each JPEG file is. 2,400 is the largest rendering SilexGIS makes of a picture. |
| Shown while the camera is within (picture widths) | 12.5 | 2 – 50 | How near the camera is while a photograph is up, in widths of that photograph. |
| Shown for at least (s) | 2 | 0 – 30 | The least time each is up: one the camera flies past is made larger to be near enough for this long. |
| Fade in and out (s) | 0.5 | 0 – 5 | How long a photograph takes to appear and to go; 0 is at once. |
| Width (% of the nearest distance) | 20 | 5 – 100 | How wide a photograph is, as a share of the nearest the camera comes to it. |
| Write each photograph's title above it | off | | Its title, on one line and cut at 80 characters, just over the picture, coming and going with it. |

A larger width with the same nearness keeps a photograph up from farther away, and a longer least
time makes a photograph the camera flies past larger still. A photograph is never narrower than
30 cm or wider than 150 m, whatever the settings. **A title may name a place**: with titles
written, the bundle says whatever the titles say. The bundle's `README.txt` gives the numbers the
bundle was made with, and the titles have their own role in the scene plan,
`station-photo-title`, to hide or change them all at once.

#### The caves appearing part by part

Ticked, the caves of the bundle appear while the clip runs, with a soft glowing edge. It starts
when the title has gone (at the first frame without one) and the caves are whole when four
fifths of the flight to the end card are over, so the last fifth shows them complete. Below the
tick you choose what they appear by.

**From the entrances** (the first choice): **every cave grows from its entrances inwards** —
what is nearer to an entrance, measured **along the passages**, appears first. Every cave takes
the same time, whatever its length.

- The entrances are the stations **the survey itself marks as entrances**. A cave whose survey
  marks none starts at the first station of its first leg, and a part of a cave joined to no
  entrance at its own first station.
- A cave that has walls but no survey to measure along is there from the first frame.

**By survey date**: the caves appear **in the order they were explored**. Each survey leg
appears on the day it was surveyed, and **all the caves run on one clock of years**, from the
earliest day of any of them to the latest, with **the year counted at the lower left** of the
picture. Two caves explored twenty years apart appear twenty years apart on that clock.

Two more choices go with a reveal by survey date:

- **What the counter shows.** *Count the years* (the first choice) writes the year, `2019`;
  *Count the months (2019-03)* writes the year and the month the reveal has got to, the same in
  every language.
- **How the time is shared out.** *Years evenly* (the first choice) gives every year the same time,
  so twenty years with nobody surveying take as long as twenty busy ones. *Skip the years with no
  survey* gives **every survey date the same time** instead — the dates of all the caves together,
  on their one clock — so the years nobody surveyed in pass in a moment. With fewer than two dates,
  or a reveal of a single frame, the years run evenly after all.

- **Where the days come from.** A Survex `.3d` file says on which day each leg was surveyed, and
  SilexGIS keeps that day with the leg when it reads the file. A Therion `.lox` file has no such
  dates. When SilexGIS compiles a Therion survey itself — a survey upload from TopoDroid — it
  writes a `.3d` of the same survey beside the `.lox`, and the `.lox` legs take their days from it
  (therion puts each centreline's `date` on its legs there). A `.lox` you upload by hand takes no
  days from anything: upload the `.3d` of the same survey instead if you want them.
- **A leg with no date** is there from the start of the reveal. So is **a cave with no date at
  all**.
- **A cave none of whose legs has a date, but whose survey model has one date** — the *Surveyed*
  date on the model's row — **appears whole on that date**.
- After the download the panel counts the legs with no date, the caves that appeared whole on
  their survey's date and the caves with no date at all; the bundle's `README.txt` says the same.
- A survey uploaded **before this version** holds its legs without their days, and its row in the
  cave's list says **Read by an earlier version**. **Read again** on that row gives it its days; an
  administrator reads every such survey again at once, with the survey-dates sweep — see
  [Maintenance sweeps](../admin/maintenance.md#survey-dates). Until then those caves appear as a
  cave with no leg dates does.
- A date says when a passage was surveyed, not where it is. It travels with the legs, so a cave
  you may not see the exact place of has neither in the bundle.

Either way, to see the caves whole after all, remove the `reveal` and `revealFront` members from
`changes` in the bundle's `scene-plan.json` (and, by date, the `reveal-counter` item from
`texts`); the README says so.

**Download the bundle** gets the flyby ready as for a careful movie, reads the camera and asks
the server for the zip, which is saved as `<the flyby's name>-blender.zip`. Afterwards the panel
says how many caves went in with their walls and how many by their lines, and how many markers
and photographs. A cave you may not see, or may not see the exact place of, is not in the bundle,
and neither is one with no survey; the panel says only how many are missing. The same holds for
what is pointed out: an entrance or a feature becomes a marker only if you may see it **and its
exact place** — one the map shows you moved to the protection grid is left out, because a marker
stands at a distance from the caves and would say where they lie on that grid — and the panel
gives one count of those missing, with no reason. A photograph goes in only if you may see it
and its cave is drawn; one you may not see is not counted and not mentioned.

In the unpacked folder, `README.txt` says how to render: `sh render.sh` on Linux and macOS,
`render.cmd` on Windows, and `--draft` after either for a quick look first. The movie is written
into the folder's `out`. The README is in Romanian when you have SilexGIS in Romanian and in
English otherwise, and also says how the scene is laid out, how it is lit and what it leaves out.

- **The bundle holds the shapes of these caves and how they lie to one another — no coordinates,
  no terrain, no map.** Markers and photographs are pinned to points of the caves' own models,
  so they add how entrances, features and stations lie to the caves, and nothing about where
  that is. It should still go only to people who may see these caves — and a photograph shows
  whatever it shows; the panel says so beside the button, always.
- A flyby about no cave — one round "what the view shows", or along an imported file — cannot be
  made a bundle of, and neither can one whose look hides walls and survey lines alike. A bundle
  holds at most 20,000 frames (a little over thirteen minutes).
- The player in the bundle is part of ThIDE and comes under its own licence (MPL-2.0); the
  bundle's `LICENSE` and `NOTICE` say so.

#### Rendering on the server

Where the installation has a **render node** — a machine of the club's, usually one with a
graphics card, on which an administrator runs ThIDE's render worker — the bundle can also be
rendered there instead of on your own computer. The section **Render on the server** appears under
the bundle's choices only while a node has called in the last few minutes; with none, it is not
offered.

- Choose **Draft** (half the frame size and fewer samples — a quick look) or **Full**, and the
  film's format (MP4, WebM or MKV), then **Render on the server**. The bundle is made as for the
  download — the same caves, under the same rules about who may see what — and handed to the node;
  nothing else of SilexGIS goes to it.
- **Nothing under location protection goes to a node.** The node is another machine, which renders
  every member's bundles, so a bundle for it leaves out every cave, entrance and feature whose place
  is protected — even the ones you may see. Once the render is queued, the panel lists what the
  bundle holds and how many protected caves and places it left out. To render them, download the
  bundle and render it on a machine of your own. The flyby's name and texts still go with it.
- The panel follows it: *waiting for a render node*, then what the node is doing — downloading the
  bundle, rendering frame by frame with the time left, sending the film back. **Stop** ends a
  waiting render at once and a running one within a minute, when the node next says how far it got.
- When it is done, **Download the film** — and Blender's log beside it. The film is yours alone
  and is kept on the server for two weeks (the panel says until when), then deleted, and it stays in
  the panel when no node is calling. If a cave, a place or a photograph in the film is closed to you
  in the meantime, the film can no longer be downloaded. You also get a notification when a render
  finishes or fails.
- One render of yours runs at a time. A render that fails because of the node (it stopped
  answering, its disk was full, Blender crashed) is tried again, on that node or another, a few
  times; one that fails because of the scene is not, and the panel says why — and what the node
  said, marked as the node's. A render no node takes within a week, or one that runs a day without
  finishing, is ended.

## Keeping a flyby

| Control | Does |
|---|---|
| **Name** and **Save** | Keeps the flyby in this browser under that name; saving under a name already used replaces it. Up to 50 are kept |
| **Open a saved flyby** | Brings one back, with its sections, speed, repeat setting, look, changes and texts |
| **Delete** | Removes the kept flyby whose name is in the name field |
| **Save to file** / **Open from file** | Writes the flyby as a small `.flyby.json` file, and reads one — to move a flyby to another browser or send it to somebody |

A flyby names its caves, areas and files by reference, not by position — except the views you
captured for *My own views*, which are places, and which the panel marks as such. Opened by somebody else, it
flies around what *they* are allowed to see: a cave they cannot read is reported as not found,
and a cave whose exact place is protected is flown around at the approximate place they are
shown. Flybys are kept in the browser, not on the server; clearing the browser's data for the
site removes them, which is what the file is for.

## Things worth knowing

- **Walls.** The walls shown are the ones the scene would show anyway: of the selected cave,
  or of every cave in view if that is switched on in the layers. A tour of caves you have not
  selected shows their survey lines. A flyby can show or hide the walls, the scans and the
  station photographs, but not fade them: they appear and go at once.
- **A colour for one cave.** *Colour the caves* gives all the caves in the scene one colour;
  *Light the cave being visited* gives the cave of each stop a colour of its own over that. Its
  changes are listed like the others, and can be corrected or removed; they are not written by hand.
- **Large walls.** Walls large enough that the view asks before downloading them are asked about
  once, before the flyby plays, for every cave on its route: how many and how big. **Download
  them** fetches them; **Play without them** plays the flyby without, and the view does not ask
  again while it plays. Only the selected cave's walls ever wait for a yes: the walls of every
  cave in view are held to a budget instead.
- **A slow machine.** A flyby plays in real time. On a machine without a graphics card the
  scene draws only a few frames a second and the flight looks like it — the camera is always in
  the right place for the moment, it is just seen less often.
- **The relief during a flight.** A change of the relief redraws everything that has a height —
  the ground, the walls, every survey line — on every frame while it lasts. On the demonstration
  data a live rise of the relief drew as many frames a second as the same flight without it; a
  scene full of large surveys may draw fewer while the relief changes. A movie is not affected:
  each of its frames is drawn for its own moment. When the flyby stops, the relief goes back to
  your own setting — the flyby never changes it.
- **A long tour.** Preparing visits every cave that is not yet drawn, then the route. Twelve
  caves with the route loaded can take a couple of minutes before the first frame.
- **Following a line.** A section that follows a survey or a track first flies to where the line
  begins, then sets off along it, gathering speed, and slows to a stop at its end. The line is
  smoothed over about the camera's own distance from it, so a zigzag survey or a jittery GPS
  track is not flown leg by leg. Its length is the section's: lengthen the section for a long
  track. A file with no line in it is flown to straight, and the panel says so.
- **Cave names over the picture** are written only when you ask for them, and only as you may
  read them; a flyby file names its caves by reference, never by name.
