// SPDX-License-Identifier: AGPL-3.0-or-later
/**
 * Module-boundary rules for the client (checked in CI via `npm run lint:deps`):
 * the generated API client stays isolated, map and 3D scene modules stay UI-free,
 * the 3D engine, PDF and charting libraries each stay behind their one module, and page slices
 * don't reach into each other's internals.
 */

// The 3D engine's own files, under src/. The release script reads the same list, so what is checked
// here is what is released.
const sceneEngineFiles = `^src/(${require('./scene3d-engine.files.json')
  .map((file) => file.replaceAll('.', '\\.'))
  .join('|')})$`;

module.exports = {
  forbidden: [
    {
      name: 'no-circular',
      severity: 'error',
      from: {},
      to: { circular: true },
    },
    {
      name: 'generated-schema-only-via-api',
      comment: 'The generated OpenAPI schema is consumed only by the api/ wrapper modules.',
      severity: 'error',
      from: { pathNot: '^src/api/' },
      to: { path: '^src/api/schema\\.d\\.ts$' },
    },
    {
      name: 'map-modules-are-ui-free',
      comment: 'Map and 3D scene modules must not depend on React pages/components (one-way flow).',
      severity: 'error',
      from: { path: '^src/(map|scene3d)/' },
      to: { path: '^src/(pages|components)/' },
    },
    {
      name: 'filter-logic-is-ui-free',
      comment:
        'The filter and selector logic must be usable without the control that draws it: another '
        + 'component, a table, an export dialog or a test may build, serialise and read a filter '
        + 'without mounting anything. Enforced rather than asserted, because "decoupled" is true '
        + 'the day it is written and quietly false six months later — one convenience import of a '
        + 'component is all it takes.',
      severity: 'error',
      from: { path: '^src/filters/' },
      to: { path: '^src/(pages|components)/' },
    },
    {
      name: 'filter-logic-imports-no-view-library',
      comment:
        'The same boundary from the other side: the logic may not reach for React or the component '
        + 'library at all, so it cannot grow a hook or a rendered default that only works inside a '
        + 'tree. Type-only imports count.',
      severity: 'error',
      from: { path: '^src/filters/' },
      to: { path: '^node_modules/(react|react-dom|antd|@ant-design)/' },
    },
    {
      name: 'flyby-logic-is-ui-free',
      comment:
        'A flyby — its document, the arithmetic of its path, its player — must be usable without '
        + 'the panel that puts one together: by whatever makes a movie of it, by another view, by '
        + 'a test with a plain object for a scene. So it may not depend on a page or a component.',
      severity: 'error',
      from: { path: '^src/flyby/' },
      to: { path: '^src/(pages|components)/' },
    },
    {
      name: 'flyby-logic-imports-no-view-library',
      comment:
        'The same boundary from the other side: the flyby logic may not reach for React or the '
        + 'component library, so it cannot grow a hook that only works inside a tree. Type-only '
        + 'imports count.',
      severity: 'error',
      from: { path: '^src/flyby/' },
      to: { path: '^node_modules/(react|react-dom|antd|@ant-design)/' },
    },
    {
      name: 'cesium-only-in-the-3d-scene-module',
      comment:
        'Only src/scene3d/scene3dContext.ts may import the 3D engine library; everything else '
        + 'goes through the Scene3DEngine contract, so the engine stays replaceable and its '
        + 'weight stays out of bundles that show no 3D. Type-only imports count. Test files are '
        + 'excluded from this graph, so a test may import the engine to stand in for it.',
      severity: 'error',
      from: { pathNot: '^src/scene3d/scene3dContext\\.ts$' },
      to: { path: '^node_modules/(cesium|@cesium)/' },
    },
    {
      name: 'scene3d-engine-stands-alone',
      comment:
        'The files that make up the 3D engine are released, unchanged, for other applications to '
        + 'build into their own pages. There they have each other and the 3D library and nothing '
        + 'else, so one import of a store, a translation or another scene module breaks every one '
        + 'of those builds and none of ours. A file the engine really needs joins the set: add it '
        + 'to scene3d-engine.files.json and name it in the notes of the next release. Type-only '
        + 'imports count.',
      severity: 'error',
      from: { path: sceneEngineFiles },
      to: { pathNot: [sceneEngineFiles, '^node_modules/(cesium|@cesium)/'] },
    },
    {
      name: 'pdfjs-only-in-the-pdf-module',
      comment:
        'Only src/pdf/pdfEngine.ts may import the PDF rendering library; everything else goes '
        + 'through PdfView and the small contract beside it, so the library stays replaceable '
        + 'and its weight stays out of bundles that show no PDF. Type-only imports count, and '
        + 'so does its stylesheet. Test files are excluded from this graph, so a test may '
        + 'import the library to stand in for it.',
      severity: 'error',
      from: { pathNot: '^src/pdf/pdfEngine\\.ts$' },
      to: { path: '^node_modules/pdfjs-dist/' },
    },
    {
      name: 'echarts-only-in-the-statistics-components',
      comment:
        'Only the chart components under src/components/statistics/ may import the charting '
        + 'library. It is roughly 190 kB gzipped, and it is paid for by whoever downloads the '
        + 'chunk it lands in: kept behind this one directory it rides in a lazily-loaded '
        + 'route\'s own chunk, and a single import from an eagerly-loaded module would move all '
        + 'of it into the entry bundle every signed-in reader fetches. Keeping the seam in one '
        + 'place also keeps the library replaceable. Type-only imports count, and so does its '
        + 'renderer package. Test files are excluded from this graph, so a test may import the '
        + 'library to stand in for it.',
      severity: 'error',
      from: { pathNot: '^src/components/statistics/' },
      to: { path: '^node_modules/(echarts|zrender)/' },
    },
    {
      name: 'antv-only-in-the-graph-renderer',
      comment:
        'Only the files under src/graph/g6/ may import the graph rendering library. Everything '
        + 'else talks to the GraphRenderer contract in src/graph/renderer.ts, so a second '
        + 'renderer can stand beside the first without the model, the store or the page '
        + 'noticing, and the library\'s weight (several hundred kB gzipped) stays in the lazily '
        + 'loaded route\'s own chunk instead of the entry bundle every signed-in reader '
        + 'fetches. Type-only imports count, and so do the library\'s sub-packages. Test files '
        + 'are excluded from this graph, so a test may import the library to stand in for it.',
      severity: 'error',
      from: { pathNot: '^src/graph/g6/' },
      to: { path: '^node_modules/@antv/' },
    },
    {
      name: 'graph-model-is-library-neutral',
      comment:
        'The graph model (types, merge, view, filters, search, visuals, the renderer contract and '
        + 'the explorer store) must be usable and testable without a canvas, a component tree or '
        + 'a drawing library: a second renderer, a list view or a unit test builds a view from '
        + 'it without mounting anything. So it may not import React, the component library, '
        + 'any @antv package, or any page or component. Enforced rather than asserted, because '
        + '"library-neutral" is true the day it is written and quietly false six months later. '
        + 'Type-only imports count.',
      severity: 'error',
      from: { path: '^src/graph/', pathNot: '^src/graph/g6/' },
      to: { path: ['^node_modules/(react|react-dom|antd|@ant-design|@antv)/', '^src/(pages|components)/'] },
    },
    {
      name: 'graph-renderer-loads-only-on-demand',
      comment:
        'The G6 renderer is reached through renderer.ts\'s dynamic import and nowhere else. A '
        + 'static import of anything under src/graph/g6/ from the model, the store, a component '
        + 'or a page would pull the whole drawing library into the chunk of whoever imported '
        + 'it, which for the store or an eager module is the entry bundle.',
      severity: 'error',
      from: { pathNot: '^src/graph/g6/' },
      to: { path: '^src/graph/g6/', dependencyTypesNot: ['dynamic-import'] },
    },
    {
      name: 'grid-libraries-only-in-their-format-modules',
      comment:
        'Only the national-grid and MGRS format modules may import the projection library '
        + '(proj4) and the MGRS library. Everything else asks for a position by format id '
        + 'through the format registry, so each library has one seam and stays replaceable. '
        + 'The one other seam is the map\'s projection registry (src/map/projections.ts), which '
        + 'hands OpenLayers the definitions a raster\'s coordinate system needs to be placed. '
        + 'Test files are excluded from this graph, so a test may import either library.',
      severity: 'error',
      from: { pathNot: '^src/(geo/formats/(nationalGrids|militaryGrid)|map/projections)\\.ts$' },
      to: { path: '^node_modules/(proj4|mgrs)/' },
    },
    {
      name: 'grid-libraries-stay-out-of-the-entry-bundle',
      comment:
        'The preference stores load with the application itself, on every page including '
        + 'sign-in and public shares, and so does the module that names the coordinate formats '
        + 'and their settings. Neither may reach the projection or MGRS library, by any path: '
        + 'one import of a format writer from a store moved both (about 35 kB gzipped) into the '
        + 'entry bundle every visitor downloads. Stores and settings take format ids, defaults '
        + 'and sanitising from src/geo/formats/settings.ts, which writes no position.',
      severity: 'error',
      from: { path: ['^src/stores/', '^src/geo/formats/settings\\.ts$'] },
      to: { path: '^node_modules/(proj4|mgrs)/', reachable: true },
    },
    {
      name: 'page-slices-stay-isolated',
      comment: 'A page slice may not import another page slice\'s internals.',
      severity: 'error',
      from: { path: '^src/pages/([^/]+)/' },
      to: { path: '^src/pages/', pathNot: ['^src/pages/$1/', '^src/pages/[^/]+\\.(tsx|ts|css)$'] },
    },
  ],
  options: {
    doNotFollow: { path: 'node_modules' },
    tsPreCompilationDeps: true,
    tsConfig: { fileName: 'tsconfig.app.json' },
    exclude: { path: '\\.(test|spec)\\.tsx?$' },
  },
};
