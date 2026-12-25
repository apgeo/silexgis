# Vendored CaveView.js runtime

Source: https://github.com/apgeo/CaveView.js — this project's fork of
https://github.com/aardgoose/CaveView.js (MIT license, see `LICENSE` in this directory).

Vendored build: distribution version **2.9.0-slx.28**, built from the fork's `silexgis`
branch at commit `1c42a51f` — the upstream **2.9.0 release tag** plus the fork's changes
(each also kept on its own dev-based `feature/*` branch so upstream can take them): the
dispose-handler typo fix, the `crsLookup` configuration option the app uses to resolve
coordinate systems locally instead of via epsg.io, a navigation and hover API
(`focusStation`/`focusSurvey`/`highlightStation` and a `stationHover` event), pictures
held for a station shown over the model, a toolbar of viewer controls for a host to place
outside the scene, markers a host maintains over a loaded model, and touch parity — a tap
reveals what a mouse reveals by hovering, both hover events carry the `pointerType` that
caused them, and controls are sized for whichever pointer is in use. Markers sharing a
station collapse into one, whose label the host chooses, so a party standing together no
longer draws its names on top of each other.

**What slx.7 to slx.9 added over the previously vendored slx.6**, none of which this
application calls yet — the upgrade is to stop the vendored copy drifting behind the fork,
not to take up a feature:

- `focusStation(ref, { keepView: true })` — centre a station by translating the camera
  rather than swinging it round, so a reader who chose a view keeps looking from that
  direction. Off by default, so every existing caller behaves exactly as before.
- `highlightStation(ref, { popup })` — re-assert a station's mark and popup after framing a
  survey section, which otherwise replaces the selection and closes the popup.
- A **trail** primitive — `addTrail`/`updateTrail`/`setTrailProgress`/`removeTrail`, drawing
  a route between named stations by walking the survey's own legs rather than joining the
  points with straight lines through rock, and reporting a pair the survey cannot connect as
  a named gap it draws dashed instead of inventing a path.
- A marker move that can be **timed** (`{ duration }`, zero meaning place rather than send),
  which is what lets a host scrub a replay without each step fighting the previous tween.
- A programmatic reveal, so a host can show what a hover would show without a pointer.
- A marker label's **plate and writing are worked out from the background** the viewer draws
  on, rather than being a fixed colour. A fixed black plate has no edge against the black
  background nearly every viewer uses, so the label it was added to make readable read as text
  floating in space. Measured composited at the default opacity: on black the plate lands at
  `#bebebe` with its writing 11.3:1 against it, and stays past 4.5:1 over survey grey, over a
  bright surface and over white. Both stay configurable — a theme naming a colour gets exactly
  that colour, and `'auto'` is what asks for the derivation.
- **A label's first line is drawn in the colour of the marker it belongs to**, where it has one, so
  an application putting a group on the first line and its members under it has them told apart —
  and two markers' labels no longer read alike. `liveMarkers.labelHeadingFromMarker` turns it off.
- A **Romanian catalogue** (`lib/lang-ro.json`). Vendored since slx.13, when this application
  started passing its interface language to the viewer: the viewer fetches `lib/lang-<code>.json`
  from this directory for any language but English, which is built in. The catalogue is a tracked
  file in the fork's `build/CaveView/lib/` that the build never writes, so it is copied by hand
  when vendoring — and a unit test (`src/caveview/vendoredRuntime.test.ts`) fails when the current
  directory lacks one for an interface language the application offers. Every viewer the
  application builds is given the language by one function (`caveViewerOptions` in
  `src/caveview/loadCaveView.ts`), because the catalogue is one object shared by all the viewers on
  a page: a single viewer built without the option chooses the browser's language and changes it
  under every other. Both vendored copies carry a corrected catalogue: the height colouring reads
  "după înălțime" (it read "după adâncime", the depth colouring's name) and "înălțime" is spelt with
  its "ă" in the terrain chooser and the read-out. The fork's own `lib/lang-ro.json` needs the same
  three lines before the next vendoring, or the correction is lost; `src/caveview/vendoredLangRo.test.ts`
  fails if it is.

**What slx.12 adds over slx.11**, for rendering the viewer into a movie and for labelling people
by their own names:

- A **capture session** — `beginCapture({ width, height, background })`, `captureFrame({ azimuth,
  polar, advance, into })`, `endCapture()` and `capturing`. Frames are drawn synchronously, only
  when asked, at exactly the size given, opaque, and as the container shows the view: everything
  sized in pixels is scaled by `width / container width`, as on a display of that pixel ratio.
  While a session is open the pointer and keyboard move nothing, an auto rotation is suspended,
  camera animation is held, and the markers move only by the milliseconds each frame advances
  them — a move of 600 ms is half-way after 300 of advancing and has arrived after 600, however
  much real time passed. `endCapture()` puts back the size, pixel ratio, clear colour, controls,
  auto rotation and marker clock. The same state gives the same pixels.
- `getCameraAngles()` / `setCameraAngles({ azimuth, polar })`, reading and turning the camera
  at once without animation. The angles are worked out from where the camera is, so they are right
  straight after a move animated to one of the toolbar's views, to a station or to a model's first
  view — the orbit controls' own angles are those of their last update, which such a move does not
  make. A session also brings the viewer to its container's size if the container was restyled
  without a resize, accepts a container whose sides were each rounded to a whole pixel, lets go of a
  station the pointer was over, refuses the animated `azimuthAngle`/`polarAngle` turns, and gives
  the marker labels back the size they had rather than one worked out again.
- The label glyph atlas holds the **accented letters of European names**: Latin-1, the common
  letters of Latin Extended-A, and Romanian `ĂăÂâÎîȘșȚț` with the cedilla forms `ŞşŢţ` it is often
  typed with — 225 glyphs, under the 256 cells of the largest text, so the largest label size is
  still 45. A marker's text is put in its composed form first, so a name typed with combining
  accents draws from the same cells, and a glyph arriving once the atlas is full is drawn as a box
  instead of failing the label.
- `getSnapshot()` now puts the view back as it was: the camera, line widths and resolution,
  entrance dots and scales were left sized to the snapshot image before.

Checked in a real browser (Chromium, software GL) against this directory's bundle with the e2e
fixture model: two captures of one state are byte-identical; a capture at twice the container,
scaled back down, differs from the on-screen frame by a mean of 1.2 of 255 per channel (a
capture turned 30° differs by 7.8); the timed move is at 0.50 of its way after 300 ms of
advancing and arrived after 600; and the on-screen frame after `endCapture()` is byte-identical
to the one before. After each of the toolbar's elevation and plan views, with nothing turning the
camera first, `getCameraAngles()` matches the camera to a millionth of a radian, and a capture
asked for those angles is byte-identical to one asked for none; a container restyled from 640 by
480 to 640 by 360 with no resize captures byte-identically to one resized; a container of
852.48 by 479.52 page pixels (852 by 480 once rounded) is accepted for 1280 by 720; an animated
turn asked for during a session changes no frame and leaves the controls off; and labels of 13.2
set by a pixel ratio of 1.1 are 13.2 again after a capture made at a ratio of 1. Each of those
checks fails against the build this one replaced.

**What slx.13 adds over slx.12** — maintenance the fork had been carrying as debt. The fork's
smoke test (`npm test` there, headless Chromium) had 16 assertions at the time, and several of
them said less than this list does: reduced motion was a property read, the keyboard one text
input, fullscreen a getter, the catalogue nothing. What the test asserts now is listed in the
fork's `test/README.md`, and slx.14 is what it found:

- A late `renderView()`, `resize()` or second `dispose()` after `dispose()` is a no-op rather than
  a `null` dereference, and `getSnapshot()` after it throws a named error.
- The keyboard shortcuts leave a key alone when it was typed into an input, a textarea, a select
  or an editable element — the viewer used to swallow every key while the pointer rested on it.
- A station picture whose load fails is dropped from the strip (`mediaError` event, with a
  `console.warn` naming the address when unhandled) instead of an empty frame.
- `prefers-reduced-motion: reduce` is honoured: flights jump to their target, a flight never
  starts the auto rotation, and `focusStation(ref, { animate: true })` forces the animation.
- `frameLiveMarkers({ margin, animate })` frames the live markers currently placed; `false` when
  there are none.
- A `fullscreenElement` option names the element that goes fullscreen (the container by default),
  and the fullscreen getter reads `document.fullscreenElement` rather than comparing sizes.
- The help page states the viewer's version. `npm run lint` passes in the fork (flat config) and
  its lock file agrees with `package.json`, so `npm ci` works in a clean clone.

**What slx.14 changes over slx.13** — defects in what slx.13 added, and three older ones the
same test turned up once it drove the viewer as a reader does. Only the bundle differs; the
workers, the stylesheet, the logo and the catalogue are byte-identical to slx.13's.

- **The shortcuts work again after one of the viewer's own controls was used.** slx.13 left a key
  alone whenever it was typed into any `input` or `select`. The toolbar's shading chooser is a
  select, and the side panel's settings are tick boxes, sliders and choosers; each keeps the focus
  after use, so no key reached the viewer until the reader clicked outside it. A key is now left to
  its target only for real text entry (a textarea, an editable element, an input whose type takes
  text) and for a chooser or tick box of the host page; a control inside the viewer's container, or
  inside a toolbar wherever the host put it, is the viewer's own.
- **A fullscreen the browser refused is undone.** The class that displays the element large was
  set before the browser was asked, and after a refusal nothing took it off: the state read false,
  every further press asked again, and each left a rejection unhandled. The viewer now reads as
  fullscreen while the class alone is displaying it large, the next press takes the class off,
  `dispose()` does too, and a request made while another element is in fullscreen does nothing.
- **A viewer disposed under a load ends the load silently.** A load completing after `dispose()`
  — the long case is one waiting on `crsLookup` — built a survey from a context already let go of
  and reported the error in an `alert()`; one disposed before the file was read alerted a failure
  to load. Both now return at once, and `dispose()` aborts what is still being fetched or read.
  This application disposes a viewer under a load whenever a panel is closed or pointed at another
  model before the first has arrived.
- **The toolbar's shading chooser follows the language.** It read the mode names once, when built,
  while the catalogue is fetched as the viewer is created and often lands later — so a Romanian
  viewer kept an English chooser. It now writes its list again when the language arrives.
- **A disposed viewer stops listening for a change of language.** Each viewer subscribed to the
  page-wide catalogue and never unsubscribed, so a later viewer changing the language made every
  disposed one rebuild its scales from nothing and throw, and none could be collected.
- **`frameLiveMarkers()` signals its end after it has returned**, including when the move takes one
  frame (all a reduced-motion reader gets) or the camera already takes the markers in. `moved`
  used to be dispatched inside the call, before a host told to wait for it could listen.
- **Framing markers that share one station leaves the zoom a number.** With `margin: 0` under the
  orthographic camera the box had no size, the fit was infinite and the zoom became NaN, which
  nothing recovered.

The fork's test went from 16 assertions to 38 with these: 26 pass and 12 fail against the slx.13
bundle, and all 38 pass against slx.14's.

**What slx.15 changes over slx.14** — defects slx.14 still had, fixed before it left the branch
it was vendored on. Again only the bundle differs.

- **A chooser or a slider of the viewer's own is stepped with the arrow keys again.** slx.14 took
  every key pressed in one of the viewer's own controls for the viewer, so that its shortcuts
  survive a control that keeps the focus — and cancelled each one, wanted or not. A slider of the
  side panel or the toolbar's shading chooser, once pressed, could not be moved with the arrows for
  as long as the pointer was over the viewer. The arrows, Home, End, Page Up and Page Down, which
  the viewer does nothing with, are now left to a chooser, a slider or a radio button of its own.
- **A fullscreen request counts from the moment it is made.** The class that displays the element
  large is set before the browser is asked, and slx.14 knew the class was covering the page only
  once the refusal had arrived: `fullscreen` set to false, or `dispose()`, in the turn of the
  request left the class on an element that went on covering the page, with no viewer to take it
  off. The viewer now reads as fullscreen from the request; taking the request back or disposing
  takes the class off at once; and a fullscreen the browser grants to a request nobody is waiting
  for any more is left as it arrives.
- **A toolbar beside the container follows a refused fullscreen into it.** A bar a host mounted
  outside the viewer's container was moved into it on the document's fullscreen event, which a
  refusal never raises, so the covering container hid the bar and the one button that would have
  uncovered the page. It now moves on the viewer's own report as well. This application mounts its
  bar inside the container, where the case does not arise.

The fork's test went from 38 assertions to 49 with these — four of the new ones hold behaviour
slx.14 already had and nothing checked (a framing's signal given before a focus started in the
same turn, a later real fullscreen taking over from a refused one, `dispose()` taking the class
off, `dispose()` aborting the request of a load): 42 pass and 7 fail against the slx.14 bundle,
and all 49 pass against slx.15's.

**What slx.16 adds over slx.15** — what looking at two surveys of one cave together asks of the
viewer, each of them something a host has to ask for, and four defects met on the way. A viewer
loaded and driven as before behaves as before.

- **A file can be given a name of its own in the survey tree, and a colour.** The viewer reads
  several files into one tree, and nothing in it said which file a survey came from: a `.3d` file
  names its surveys by their paths from the top, so two exports of one cave shared every survey
  and a station of either answered to the same path; a `.lox` file's own top survey was dropped
  and its surveys hung beside everybody else's. `loadCave()` and `loadCaves()` now take, in place
  of a file's name or a `File`, a description — `{ name, label, color }` or `{ file, label, color }`.
  With a label the file's surveys, stations and legs are those of a survey of that name: every
  path in a `.3d` is extended by it, and a `.lox` keeps its top survey under it. The colour is what
  that survey is drawn in under the by-survey shading, with everything in it, and
  `getSectionColor(ref)` answers the colour any survey is drawn in there — given or chosen — so a
  key beside the model never repeats how the viewer chooses. A label that is empty or has a full
  stop in it is refused as the load is asked for. A Compass `.plt` takes no label.
- **A survey of the tree can be hidden and shown again** — `setSectionVisible(ref, visible)`,
  `showAllSections(ref?)`, `getHiddenSections()`, and a `change` event named `hiddenSections`. Until
  now the choice was by kind (legs, splays, stations, walls), by selecting one survey and greying
  the rest, or by cutting the model down to one for good. Everything drawn by survey follows: legs
  of every kind, through the attribute of the line geometry that already left out legs within
  walls; stations and their labels; entrances, rebuilt so that a marker standing for several counts
  only those left; walls and scraps. A hidden station or leg is not found by the pointer, and what
  is hidden is forgotten when another model is loaded.
- **The view can be read, set, and heard changing** — `getViewpoint()` and `setViewpoint(view)`,
  and a `viewpoint` event. A view is the camera's two angles, a zoom that is 1 where the plan of
  the model just fits its container, the point looked at as an offset from the model's centre in
  heights of the container at that zoom, and the projection — units that mean the same for another
  model in a container of another size, which is what lets a second viewer be looked at from where
  the reader turns the first. The event is dispatched for every change the host did not make
  itself: the pointer, the keys, a move the viewer animates, an auto rotation, a change of
  projection. `setViewpoint()`, `setCameraAngles()` and `setView()` dispatch none, so two viewers
  kept in step from each other's events do not answer one another for ever.
- **`getSectionBounds(ref)`** — the least box holding a survey's stations, in the coordinates the
  survey was made in. For a labelled file that is the file's extent, which is how a host tells two
  files that coincide from one made about a point of its own and one in a national grid.
- **Files are drawn in the order they are given.** Each file added its legs as it finished being
  read, so where two files lay over one another, which was seen depended on which arrived last —
  a different one from load to load once each waits on a coordinate system to be looked up. The
  later file of the list is now always the one drawn over the earlier.
- **`CaveViewUI.loadCaves()` works.** It called a static method with `new` and threw on every call.
- **A viewer cleared or disposed with workers at work gives their turns back.** The workers at work
  are counted for the whole page, across every viewer on it; one ended early never reported back,
  so each model replaced while terrain was being fetched took turns from every viewer for good.
- **A disposed user interface leaves nothing in the container.** It rebuilt its side panel as it was
  disposed, and left that behind. This application builds a viewer for each file in an element it
  keeps, so the tabs and panels of every viewer it had let go of lay under the one in use.

Two viewers on one page were what the viewer's reference already promised and this application
already had (a movie's preview over the model behind it); the last three defects are what looking
for state shared between them turned up. Besides the bundle only `plyLoaderWorker.js` differs from
slx.15's — it carries the file reader, which now also takes a described file; the other three
workers, the stylesheet, the logo and the catalogue are byte-identical.

The fork's test went from 49 assertions to 71 with these, on a third page holding two viewers.
Against the slx.15 bundle the 48 assertions of the first two pages pass and the third page stops
at its first step, which calls a method that bundle does not have; all 71 pass against this one.
One of the new assertions was also run against a build without its fix: with the first of two
coinciding files held back so that it is read last, that build draws it over the second.

**What slx.17 and slx.18 add over slx.16** — a viewer that is laid out for the size it is shown at.
(slx.17 was stamped and never vendored: the work of slx.18 was asked for before it left the fork.)

- **`stationLabelScale`** — how large station names and their comments are written, as a multiple of
  the theme's size, in the configuration or set while a model is up. A survey names every station by
  its whole path, and a busy passage at the theme's size is a wall of text. It is the viewer's, kept
  from model to model, and is not among the view settings a reader saves as their default. This
  application offers it as a control on the model and keeps the choice per browser.
- **A size class.** `sizeClass` is `large`, `medium` or `small` by the width of the container (under
  1000px is medium, under 600px small), and `mobile` is true on a screen as narrow as the
  stylesheet's narrow layout; the container carries a class for each. It is a question about the
  container, not the screen: a model in one pane of this application is small on a large monitor.
- **The compass and the inclination dial are drawn smaller where the viewer is** — half their size in
  a medium or small container, a quarter on a mobile screen — about their corner, and are driven
  through regions of the same size. `hudScale` in the configuration says otherwise.
- **A toolbar can be given a strip beside the viewer** (`strip` in its options) and is laid out there,
  in the flow of the page, while the viewer is not large: over a model 400px wide, fifteen controls
  cover a third of the cave. *Not taken up here yet* — the panel still draws the bar over the model
  at every size; the club's website does use it.
- **The pictures of a station stand at the left of the model**, one under the other, at half the size
  they had (32px, 44px under a finger), instead of in a row beside the station where they lay over
  the passages. A caption is the title of its thumbnail. `stationMediaPlacement: 'station'` asks for
  the row. **This changes what every panel showing station pictures looks like.**
- **Markers' labels are set clear of one another.** Markers at one station were already one marker;
  markers at stations a few pixels apart on the screen — two parties at neighbouring stations, the
  whole cave in view — had their labels written over one another. For each frame drawn a label that
  would lie over one already placed is drawn lower, a backed line at a time, and `labelShift` on a
  listed marker says by how much.
- **The tab that closes one of the viewer's own panels is in the viewer's corner on a narrow screen**,
  not fixed to the screen's. This application does not mount those panels.

The fork's test went from 71 assertions to 86, all passing against this bundle from a clean clone
(sha256 of `js/CaveView2.min.js`: `ca37741419983f0f5b699a5a9a7090a08faf5695cf85dbad308830b47e3e8047`).
Besides the bundle only the stylesheet differs from slx.16's; the four workers, the logo and the
catalogue are byte-identical.

**What slx.19 changes over slx.18** — one defect. A window resized while the viewer's container
was not displayed (an inactive tab, a collapsed pane) measured the container at nothing and fitted
the renderer and the cameras to it, which left an orthographic camera with a zoom of 0; the next
resize at a real size turned that into NaN, and the viewer came back with nothing drawn and stayed
so. A resize that measures nothing is now ignored and the last real size kept. This application
already hid its own viewer by `visibility` where it compares two surveys, which keeps the size, so
that path was never affected; a viewer in a tab that is not shown was. The fork's test went from 86
assertions to 87, the new one failing against slx.18's bundle and passing against this one. Only the
bundle differs from slx.18's; the stylesheet, the four workers, the logo and the catalogue are
byte-identical.

**What slx.20 and slx.21 add over slx.19** — where the photographs were taken, marked over the model.
(slx.20 was vendored on a branch and replaced before it was merged: its markers looked stations up
through the survey tree, which spells some differently from the name the strip finds pictures by.)
`setStationMediaMarkers( true )` draws a small camera just above every station of the loaded model
that holds pictures (with how many, where there is more than one); pressing one shows that station's
pictures as a hover does and dispatches `mediaMarker`. Only a Map source names its stations — which
is the source this application hands the viewer; a station is matched by the strip's own name for
it, so every station marked is one whose pictures the strip will show. The fork's test went from 87
assertions to 90. Only the bundle differs from slx.19's.

**What slx.22 and slx.23 add over slx.21** — a host's own mark on a station, a marker at a splay's
far end, and a tap that selects only as it ends. None of it changes what this application does until
it calls the new API, except the last item, which every touch reader meets.

- **`focusStation( ref, { span } )`** — a close-up: the camera is moved as `keepView` moves it, keeps
  its direction, and is only ever brought nearer, to take in `span` metres of survey about the station.
- **`getStationScreenPosition( ref, offset )`** — where a station, or a point offset from it, is drawn
  in pixels of the container, or null where it is off the screen; cheap enough to ask for every frame.
  A host draws a mark of its own there (ThIDE draws a crosshair).
- **`getStationSplays( ref )`** — the far end of each splay shot from a station, as an offset from it,
  so a host can point at one splay of several although a splay has no name.
- **The information page of the side panel** no longer throws for a model loaded through
  `viewer.loadCave()` rather than through the panel's own file selector.
- **A live marker at a splay's far end** — `addLiveMarker( id, { station, offset } )`, offset in
  metres east, north and up or in the form `getStationSplays()` answers in; such a marker is not
  collapsed with the station's own. `CV2.LIVE_MARKER_OFFSETS` says a build accepts it.
- **A station under a finger or a pen is selected as the contact ends as a tap**, not as it begins,
  so turning the model with a finger that happened to start on a station no longer selects it and
  dispatches `station`. A mouse still selects as it is pressed. `CV2.STATION_SELECTED_ON_TAP` says a
  build does this.

slx.22 was vendored only by ThIDE, which shares this fork; slx.23 is the first this application
takes since slx.21. The fork's test went from 90 assertions to 101, all passing against this bundle.
Only the bundle differs from slx.21's; the four workers, the stylesheet, the logo and the catalogue
are byte-identical.

**What slx.24 adds over slx.23** — the crosshair ThIDE drew over a station on its own, moved into
the viewer so every host has it. Nothing here calls it yet, so nothing this application does changes.

- **`markStation( ref, { offset, label } )`** — a crosshair over a station, or over a splay's far end,
  with a label beside it. It follows the station as the model turns, leaves the screen with it, takes
  no pointer events, and goes with `clearStationMark()`, with a name the model does not have, and with
  the next model loaded. `getStationMark()` says what is marked. Colours, font and stacking come from
  `--cv-station-mark-*` custom properties; the crosshair closes in on the station as it is drawn,
  except for a reader who prefers reduced motion.
- **`showStation( ref, { closeUp, span, splay, label, popup } )`** — the one call behind a list of
  places or a link: resolves the name, flies there (a close-up, or centred keeping the view) and marks
  it; a survey section is framed with no mark. It answers what it did (`station`, `survey`, `none`,
  `cancelled`) rather than rejecting.
- **`resolveStationName( ref )`** — the name the model has for a station named against a parent or a
  child survey (one level more or fewer), or null when none fits or more than one does.
- **`matchStationSplay( ref, { length, compass, clino } )`** — the splay of a station that best matches
  one measured from it, and whether it is within 25°.

**What slx.25 and slx.26 change over slx.24** — things a reader sees, all of them in the viewer's own
drawing, so this application's code is unchanged by them.

- **The toolbar's controls are titled from the catalogue**, and titled again when a catalogue arrives
  after the toolbar was drawn, so a Romanian reader no longer hovers English tooltips over the viewer's
  own buttons.
- **A refused fullscreen covers the window** whatever holds the viewer's container. Where a browser
  refuses the fullscreen request (an embedded page, some phones), the viewer is laid over the whole
  window by its class, above the host's own sizing; the stacking order is a custom property a host
  can change.
- **The Romanian catalogue's height-shading corrections are now the fork's own**, so they are no
  longer a local edit that the next vendoring could lose.
- **The dials' read-outs and the inclination key stay inside the view** at any `hudScale`. Before,
  "-90°", "000°" and the last character of the key's labels were drawn past the right edge of a
  narrow viewer, which is how a phone shows it.

`CV2.STATION_MARK` says a build has all of it. The fork's test went from 101 assertions to 110. Only the
bundle differs from slx.23's; the four workers, the stylesheet, the logo and the catalogue are
byte-identical. One older check of the test, a host taking fullscreen after the viewer was refused it,
fails under heavy machine load against slx.23's bundle as well as this one.

**What slx.27 and slx.28 add over slx.26** — a point picked on the walls, and legs coloured by the host.
(slx.27 was never vendored here.)

- **`setLegColors( legs, { dashed } )`** — draws each named leg, given by its two stations, in a colour the
  host gives, and the rest of the line plot dimmed; `null` puts the reader's own shading back. The results
  of the karst analyses are drawn over the model with it. `CV2.LEG_COLORS` says a build has it.
- **`pickSurface( x, y )`**, a `surface` event behind the `surfacePicking` property, and live markers at a
  point given by its coordinates. `CV2.SURFACE_PICKING` says a build has them. Nothing here calls them, and
  the property is off unless a host turns it on.

Only the bundle differs from slx.26's; the four workers, the stylesheet, the logo and the catalogue are
byte-identical.

Not taken: moving the `.3d` and `.lox` readers onto the worker path the `.ply` reader uses. They
write into a shared survey graph (stations shared by identity between legs, a tree with methods,
CRS resolution through the host's `crsLookup` during the parse), so a worker would need a flat
intermediate format and a main-thread rebuild — a redesign of the survey's input contract, not a
move. The fork's `feature/line-shader-r183` branch carries the three-line fix for upstream's r183
line shader; it is offered upstream and not merged into `silexgis`, which stays on r171.

The base is deliberately the release tag, not upstream `dev` HEAD: the two are
source-identical, but `dev` bumps three.js r171 → r183, and a bundle built on r183 fails
to compile the height-shading line shader (`vColor` became a vec4), leaving centerlines
invisible — verified in a real browser before this choice was made. Rebasing onto a
future upstream release re-tests exactly that, and the fork now carries the fix to offer.

CaveView.js is not published on npm; it ships as a prebuilt browser bundle. This
directory contains the runtime subset the app needs, under a directory named by the
distribution version:

- `v2.9.0-slx.28/js/CaveView2.min.js` — the viewer bundle (UMD, exposes the `CV2` global)
- `v2.9.0-slx.28/js/workers/` — web workers the bundle spawns at runtime (paths resolved
  against the viewer's `home` option, which the app points at this directory)
- `v2.9.0-slx.28/css/caveview.css`, `v2.9.0-slx.28/images/logo.svg` — runtime assets
- `v2.9.0-slx.28/lib/lang-ro.json` — the Romanian catalogue, fetched when the interface is Romanian

The version directory exists for cache correctness: these URLs are fetched outside the
app bundle's hashed-asset pipeline, so a new build must arrive under new URLs or
browsers keep running the old viewer. Loaded on demand by `src/caveview/loadCaveView.ts`
(`CAVEVIEW_HOME` names the current version directory) — none of this is part of the app
bundle or its startup cost.

To upgrade: in the fork checkout, update the `silexgis` branch (rebase or merge its
`feature/*` branches onto the wanted upstream state), bump the distribution version in
`src/js/core/constants.js` and `package.json`, run `npm ci && npm run build`, copy the
subset above from `build/CaveView/` into a new `v<version>/` directory here (the workers without
their `.min` twins, which nothing asks for; `lib/lang-*.json` for each interface language), and update
`CAVEVIEW_HOME` and this README in the same commit. **Keep the previous version
directory through one release** — a browser tab loaded before the upgrade still asks for
the old paths when its user first opens the 3D viewer, and deleting them immediately
turns that into a load failure until a full reload — then delete it in the release
after. (Earlier `2.9.0-slx.*` directories were removed rather than kept: none reached a release, so no
browser can be holding it.) Do not edit the vendored files in place.

`v2.9.0-slx.23/` is kept beside the current one under that rule: the club's expedition instance
loads it, so it is the one a browser there can still be holding when that instance is next updated.
`v2.9.0-slx.26/` went with slx.28 for the same reason as the one before it:
`v2.9.0-slx.24/` went with slx.26 without being kept although the demonstration server loads it: only
two directories are kept, and a tab left open on the showcase across its next update costs one
reload. `v2.9.0-slx.18/` went with slx.24: it was kept
while the expedition instance loaded it, and that instance has loaded slx.23 since its update of
2026-11-23. `v2.9.0-slx.21/` went with slx.23 on the same reasoning
that took slx.19 with slx.21: only two directories are kept, slx.18 is the one an installation with
real users loads, and a tab still holding slx.21 across an update costs one reload. `v2.9.0-slx.19/` went with slx.21 although the
demonstration server loads it: only two directories are kept, and a tab left open on the showcase
across its next update costs one reload. `v2.9.0-slx.12/` went with slx.19: it was kept while it was the build the last release
loaded, and no running installation loads it any more. `v2.9.0-slx.16/` went with slx.18 without
being kept, and `v2.9.0-slx.15/` with slx.16, because neither reached a release; `v2.9.0-slx.13/` went with slx.14 without
being kept, because it never reached an installation, and `v2.9.0-slx.14/` went with slx.15 the
same way, replaced on the branch it was vendored on before that branch was merged;
`v2.9.0-slx.9/` went with slx.13 (it had
been kept through slx.12); and `v2.9.0-slx.10/` and `v2.9.0-slx.11/` were each replaced before
reaching a release, so no browser could have been holding either and neither was kept. There are
never more than two version directories here, and a unit test counts them. **A build is never replaced in place, either:** once a version directory has been vendored,
any further change to the fork — a fix found while vendoring included — is a new distribution
version and a new directory. slx.12 was rebuilt in its own directory once, from `563b763b` to
`5f14d910`, before it reached a release; that was the last time.

**This build was verified to reproduce.** `v2.9.0-slx.28/js/CaveView2.min.js` (SHA-256
`fb46ba48118a1af2c4f3e831b83799fd7a0c34c131c014fe6d369fed45c164e3`) is byte-identical to a
fresh `npm ci && npm run build` of commit `1c42a51f` in a clean clone of the fork, made
separately from the build it was copied from — as is every other file vendored here: the four
workers, the stylesheet and the logo, and the catalogue, which is the fork's tracked file
(slx.26's bundle, `196aefd6…`, reproduced the same way from `7b2c1fb2`, slx.24's bundle, `5640a15a…`, reproduced the same way from `ba31839e`, slx.23's bundle, `74be814f…`, reproduced the same way from `d5a593a2`, slx.21's bundle, `8759117a…`, reproduced the same way from `fe653e15`, slx.19's, `64f683e2…`, reproduced the same way from `9baecd09`, slx.18's, `ca377414…`, reproduced the same way from `6b3ef586`, slx.16's, `c38f5f51…`,
from `02abcae5`, slx.15's, `0baf1d80…`, reproduced the same way from `5647a5fd`, slx.14's, `7b6b4024…`,
from `4ff3ecbd`, slx.13's, `31a2d6cd…`, from `f4c94bb2`, and slx.12's, `b12cb7da…`, from
`5f14d910`). (An earlier build, from `ed0322e5`, was checked the same way against the bundle
serving the club's public pages.) That is worth re-checking on the next upgrade: it is the
cheapest evidence that the vendored bytes are the fork's source and not a local accident.
