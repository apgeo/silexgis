# Vendored dankez-caveview library

dankez-caveview is LochViewer (https://github.com/dankez/CaveView.js), a React 18 +
react-three-fiber survey viewer that began as a rewrite of CaveView.js (MIT license, see `LICENSE`
in this directory). It is **not** a build of CaveView.js and shares no code or programming
interface with the CaveView.js runtime vendored under `../caveview/`. It is the second of the two
survey viewers a reader can switch between where a survey is shown — the survey model window, the
pane beside the map, the pop-out 3D window and the page of an upload's results — mounted in the
page as a library (`src/caveview/loadDankezCaveView.ts`, `src/caveview/secondViewerHost.ts`,
`src/components/caveview/SecondViewerPanel.tsx`). CaveView.js stays the default.

## The library: `lib/v2.5.28-slx.14/`

Release `v2.5.28-slx.14` of this project's fork, https://github.com/apgeo/CaveView.js: tag
`v2.5.28-slx.14` at commit `047064b7`, based on upstream LochViewer 2.5.28. The viewer reports itself as
`2.5.28+047064b7`. 31 files, 3,499,240 bytes; the
JavaScript is about 2.5 MB (0.8 MB compressed) and the wall texture 0.3 MB. Since `v2.5.15-slx.6`
the viewer speaks Romanian, and for `.lox` and `.3d` files it lists exactly the stations CaveView.js
lists for the same file; since `v2.5.15-slx.7` a click on one of those stations reports it whether or
not the station squares are shown, as CaveView.js picks stations with its stations layer off. Since
`v2.5.15-slx.8` its compact strip can offer "Open the full viewer" (the host opens the window and mounts
the whole interface there), and a hosted viewer keeps the reader's view when it is resized or its
projection is switched. Since `v2.5.15-slx.9` a host can leave out groups of the full interface's controls
(this application leaves them all in). Since `v2.5.15-slx.10` the viewer says which build it is — an
"About this viewer" control on its strip and in its full interface, and `build` in what it reports when
it is ready — and its full interface offers the same six colourings of the survey legs as its strip. Since
`v2.5.15-slx.11` the About control gives way on a strip too narrow even for both menus, as on a phone, so
the layers menu stays in reach. Since `v2.5.19-slx.12` its help guide can be used from the keyboard and its
compass is a button. Since `v2.5.28-slx.13` it is based on upstream 2.5.28: a `.lox` model's walls are built
off the page's thread, a terrain surface is shaded by slope with seven other styles to choose from, contour
lines start switched off, the reader can choose the background's colour, and the texture panel is laid out
anew; upstream's online map pictures and surface export are the standalone application's and are not in this
folder. This release adds the slim toolbar: the strip's last control switches to a toolbar with every view,
more layers, measuring between two stations, a depth slice and a "More" panel (the slow turn, the size and
content of the labels, the rotation gizmo), and its own last control switches back. The strip stays what
the viewer opens with; this application passes no choice of its own, so the reader's switch lasts until
the viewer is mounted again.

**Vendored unchanged.** The folder is the release's `lib/` byte for byte, and
`lib/v2.5.28-slx.14.SHA256SUMS` is the release's own checksum list for it. The client's unit
tests check every file against that list and that the folder holds nothing else, so an edited or
added file fails them. `src/caveview/lochviewer.d.ts` is the folder's `lochviewer.d.ts` with a
header in front; the same tests check it is otherwise identical.

**What is known of it ahead of loading it** — its address, what it reports it can do, and the
formats whose station names it has been shown to spell as CaveView.js does — is in
`src/caveview/secondViewerRelease.ts`, held to the vendored files by
`e2e/survey-viewer-conformance.spec.ts`.

**How it is loaded.** By its address, as a native module, once per page — never through this
application's bundler, which would rewrite its relative addresses and give it this application's
React. It carries React 18 and three.js inside it, draws in a shadow root of the element it is
mounted in, and fetches its own parts, workers, fonts and texture from beside `lochviewer.js`. So:

- the folder is kept whole and served from this application's own origin (module workers start from
  no other, and the library refuses to mount when its file came from elsewhere);
- `.js` goes out as JavaScript, `.woff2` as `font/woff2`, `.webp` as `image/webp` — the development
  server and nginx's own type map (as checked in the packaged image) both do; the packaged and the native nginx configurations answer
  a missing file under `/dankez-caveview/lib/` with 404 rather than with the application's page, and
  let browsers keep these files, whose release is in their path, for good;
- a page that sets a Content-Security-Policy beyond `frame-ancestors` (this application does not)
  needs `script-src 'self'`, `worker-src 'self'`, `font-src 'self'`, `img-src 'self' blob: data:`,
  `connect-src 'self' blob:` and `style-src 'self'` — no `'unsafe-inline'`.

A hosted library never sends a request off this application's origin: its build has no map, terrain,
proxy, Google or font-service code at all, and the fork's folder check refuses any address outside
an exact allow-list.

**How it was built** (in the fork, from a clean clone of the tag, Node 24 — a checkout sharing
another's `node_modules` through a link builds without the `vendor-*` chunks):

```
git clone --branch v2.5.28-slx.14 https://github.com/apgeo/CaveView.js
cd CaveView.js
git checkout 047064b7
npm ci --ignore-scripts
npm run build:library      # into dist-library/; ends by running npm run check:library
```

A new release goes into a new folder named by its release, beside its own `.SHA256SUMS`;
`src/caveview/secondViewerRelease.ts` (its address and what it reports) and the copy of its declarations
change with it.

## Fonts and licences

The library carries its own fonts, under `assets/` with hashed names, and their licence texts
under `licenses/`. The same folder holds `THIRD-PARTY-NOTICES.txt`, the notices of every package
compiled into the library's parts and workers (generated by its build), and `LICENSE-Apache-2.0.txt`
for the one such package that ships no licence text of its own.

| Font | Version | Source | Licence |
|---|---|---|---|
| Inter | 4.1 (font version 4.001) | https://github.com/rsms/inter/releases/tag/v4.1 | SIL Open Font License 1.1 |
| JetBrains Mono | 2.304 | https://github.com/JetBrains/JetBrainsMono/releases/tag/v2.304 | SIL Open Font License 1.1 |
| Material Symbols Outlined (subset, 25 KB) | font version 2.978 | https://github.com/google/material-design-icons, `variablefont/` | Apache License 2.0 |

How each file was made from its source is in the fork under `src/shared/fonts/`.
