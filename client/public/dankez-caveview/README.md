# Vendored dankez-caveview builds (trial)

dankez-caveview is LochViewer (https://github.com/dankez/CaveView.js), a React 18 +
react-three-fiber survey viewer that began as a rewrite of CaveView.js (MIT license, see `LICENSE`
in this directory). It is **not** a build of CaveView.js and shares no code or programming
interface with the CaveView.js runtime vendored under `../caveview/`. It is offered as a second
viewer on trial, in a tab of its own beside the embedded viewer. Nothing else in the application
depends on it.

This directory holds it in two forms:

| Folder | What it is | Where it is used |
|---|---|---|
| `lib/v2.5.15-slx.4-preview.1/` | **The library**: a module the page imports and mounts in an element of its own (`src/caveview/loadDankezCaveView.ts`, `src/components/caveview/DankezCaveViewPanel.tsx`) | the page of an upload's results |
| `v2.5.15-slx.3/` | **The application**, whole, shown in a frame or a window and sent the file by message (`src/caveview/dankezCaveView.ts`, `src/components/caveview/DankezCaveViewPane.tsx`) | the survey model window |
| `v2.5.15-slx.2/` | the application, an older build, kept for deployed pages (below) | none in this version |

## The library: `lib/v2.5.15-slx.4-preview.1/`

Release `v2.5.15-slx.4-preview.1` of this project's fork, https://github.com/apgeo/CaveView.js: tag
`v2.5.15-slx.4-preview.1`, branch `modernized/component` at commit `82b76aa1`. The viewer reports
itself as `2.5.15+82b76aa1`. 25 files, 3,963,683 bytes; the JavaScript is about 2.3 MB (0.7 MB
compressed) and the wall texture alone 1.2 MB.

**Vendored unchanged.** The folder is the release's `lib/` byte for byte, and
`lib/v2.5.15-slx.4-preview.1.SHA256SUMS` is the release's own checksum list for it. The client's unit
tests check every file against that list and that the folder holds nothing else, so an edited or
added file fails them. `src/caveview/lochviewer.d.ts` is the folder's `lochviewer.d.ts` with a
header in front; the same tests check it is otherwise identical.

**How it is loaded.** By its address, as a native module, once per page — never through this
application's bundler, which would rewrite its relative addresses and give it this application's
React. It carries React 18 and three.js inside it, draws in a shadow root of the element it is
mounted in, and fetches its own parts, workers, fonts and texture from beside `lochviewer.js`. So:

- the folder is kept whole and served from this application's own origin (module workers start from
  no other, and the library refuses to mount when its file came from elsewhere);
- `.js` goes out as JavaScript, `.woff2` as `font/woff2`, `.png` as `image/png` — the development
  server and nginx's own type map (as checked in the packaged image) both do; the packaged and the native nginx configurations answer
  a missing file under `/dankez-caveview/lib/` with 404 rather than with the application's page, and
  let browsers keep these files, whose release is in their path, for good;
- a page that sets a Content-Security-Policy beyond `frame-ancestors` (this application does not)
  needs `script-src 'self'`, `worker-src 'self'`, `font-src 'self'`, `img-src 'self' blob: data:`,
  `connect-src 'self' blob:` and, until a later release, `style-src 'self' 'unsafe-inline'`.

A hosted library never sends a request off this application's origin: its build has no map, terrain,
proxy, Google or font-service code at all, and the fork's folder check refuses any address outside
an exact allow-list.

**How it was built** (in the fork, from a clean clone of the tag, Node 24 — a checkout sharing
another's `node_modules` through a link builds without the `vendor-*` chunks):

```
git clone --branch v2.5.15-slx.4-preview.1 https://github.com/apgeo/CaveView.js
cd CaveView.js
npm ci --ignore-scripts
npm run build:library      # into dist-library/; ends by running npm run check:library
```

A new release goes into a new folder named by its release, beside its own `.SHA256SUMS`;
`DANKEZ_CAVEVIEW_LIBRARY` in `src/caveview/loadDankezCaveView.ts` and the copy of its declarations
change with it.

## The application: `v2.5.15-slx.3/`

Vendored build: **`v2.5.15-slx.3`**, built from branch `modernized/component` at commit `1541c6d0`
of this project's fork, https://github.com/apgeo/CaveView.js. The fork keeps LochViewer's code on
branches prefixed `modernized/`, apart from its CaveView.js branches: `modernized/main` follows
upstream's `main`, where its releases are made (here at `96601a9f`, package version 2.5.15), each
change sits on a branch of its own based on it so it can be offered upstream, and
`modernized/component` merges them:

- `modernized/fix-svx3d-reader` — Survex `.3d` files read item by item as the format defines them.
  The upstream reader lost its place in many real files (error-info, cross-section and anonymous
  station items, and every v3–v7 file) and failed with "Offset is outside the bounds of the
  DataView".
- `modernized/fix-base-path` — bundled assets resolved against the build's base path, so a build
  served under a subpath (as here) loads its own texture rather than this site's `/assets/`.
- `modernized/feature-embed-messages` — a host page hands the viewer a file's bytes by
  `postMessage` instead of an address. The survey file is fetched here with its signed URL and only
  the bytes cross over, so the token never appears in the viewer's address, a server log or a
  Referer. Protocol: `src/caveview/dankezCaveView.ts`.
- `modernized/feature-lazy-google-signin` — Google's sign-in script is loaded only when a Drive
  upload is about to happen, instead of on every open.
- `modernized/safety-net` — browser specs that pin down how the viewer behaves (keyboard, sidebar,
  windows, views and their camera moves, measuring, language, embedding, pictures at a fixed
  camera), on Chromium, WebKit and a phone. Tests only.
- `modernized/outbound` — **the viewer sends nothing to other sites when it is hosted.** Its fonts
  (Inter, JetBrains Mono, and a subset of the Material Symbols icon font holding only the icons it
  draws) are bundled with it instead of loaded from Google Fonts, always. A viewer that is hosted —
  shown in a frame or opened in a window by another page, from its first moment and before any
  model arrives (as here, in both the tab and the window), or opened with `?embed` (any value but
  `0` or `false`), handed its model with `?model=`, or sent it by a host page's message — requests
  no map or terrain textures, terrain heights or Mapbox terrain, never goes through a public CORS
  proxy, neither reads nor writes its map-tile cache in IndexedDB and does not write its language
  choice to `localStorage` (both would be this application's own storage), loads no Google sign-in
  and offers no Drive upload or share link. Each map download refuses to start, and stops between
  requests, once the viewer is hosted; a map source named in a hosted address is ignored, and one
  chosen before the host's model arrived is dropped, with any download in flight cancelled. A
  station's card in it shows the station's name, the file's own coordinates and the depths, and no
  latitude, longitude, map links or terrain download. The animation library gsap, whose licence is
  not an open-source one, is replaced by a small tween helper of the fork's own. Browser specs
  press every control of a hosted viewer, on a demo model with a terrain surface as well as on one
  without, take a demo and a map source before a host's message in a frame and in an opened window,
  stop every request that would leave the origin and fail on any, and fail on a link to another
  site but for two named ones (the page's canonical link and the help window's credit line); a
  standalone control shows the same steps do reach the map service.

### Fonts and licences

The bundle carries its own fonts, under `assets/` with hashed names:

| Font | Version | Source | Licence |
|---|---|---|---|
| Inter | 4.1 (font version 4.001) | https://github.com/rsms/inter/releases/tag/v4.1 | SIL Open Font License 1.1 |
| JetBrains Mono | 2.304 | https://github.com/JetBrains/JetBrainsMono/releases/tag/v2.304 | SIL Open Font License 1.1 |
| Material Symbols Outlined (subset, 25 KB) | font version 2.978 | https://github.com/google/material-design-icons, `variablefont/` | Apache License 2.0 |

Their licence texts, and how each file was made from its source, are in the fork under
`src/shared/fonts/`. The earlier builds loaded the same fonts from fonts.googleapis.com on every
open, and carried gsap.

### How it was built

Node 24, from a fresh clone of `modernized/component` with its own `node_modules` (a worktree sharing
another checkout's `node_modules` through a link builds without the `vendor-*` chunks):

```
npm ci --ignore-scripts
npx vite build --config vite.silexgis.config.ts --outDir dist --emptyOutDir
cp public/assets/cave_limestone.png dist/assets/
```

with `vite.silexgis.config.ts` (kept out of the fork's history):

```ts
import { defineConfig, mergeConfig } from 'vite'
import base from './vite.config'
export default mergeConfig(base, defineConfig({ base: '/dankez-caveview/v2.5.15-slx.3/', publicDir: false }))
```

`publicDir: false` leaves out the ~98 MB of demo models, terrain rasters and screenshots the
repository serves from its `public/`; the one texture the viewer loads at runtime is copied by hand.
The `base` is baked into the build, so a new build goes into a new directory and
`DANKEZ_CAVEVIEW_PAGE` in `src/caveview/dankezCaveView.ts` changes with it.

The bundle still holds the code that talks to the map services, the public proxies and Google
sign-in, which only the standalone application runs; a hosted viewer, as here, never calls it.

### Which application directories are kept

The current build, and the one the last deployed release loads: a page served before an update
still names that directory, and without it the frame would show this application's own page.
`v2.5.15-slx.2` (built from `d874290e` of `modernized/silexgis`) is kept for that reason and goes
once the deployed installations run a release that loads `v2.5.15-slx.3`. `v2.3.0-slx.1` is
removed: no deployed release loads it any more.
