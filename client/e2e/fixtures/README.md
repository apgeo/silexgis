# Fixtures for the browser specs

Everything here is made up for the tests, with one exception.

| File | What it is |
| --- | --- |
| `e2e-*` | Invented for this suite: generated pictures, a synthetic track, a made-up survey sketch, placeholder documents. No real cave, person or place is in any of them. |
| `e2e-sheet.pdf`, `e2e-geo-sheet.pdf` | Generated map sheets for `georeferenced-sheet.spec.ts`: a 600 × 420 pt page of drawn lines with no place of its own, and the same kind of page with a WGS 84 frame near 24.0°E 45.5°N written into it as a geospatial PDF. Lines only — not a map of any real place. |
| `e2e-hdmapping-odometry-defaults.json` | An invented set of HDMapping odometry defaults in the shape the scan worker writes when it starts — a made-up version and a handful of made-up settings, not any real program's values. `scripts/e2e.mjs` puts it in the API's scan hand-off directory, so the processing-profile spec can import a parameter file against it with no worker running. One setting, `filter_points.filter_threshold_xy_inner`, carries HDMapping's real name because the built-in "Cave, narrow passages" profile changes it, and a recording sent with that profile is refused when the defaults do not have it. |
| `e2e-join-project.lox`, `.3d`, `e2e-join-new.lox`, `.3d` | Two small invented surveys compiled with Therion 6.3.4, each in both model formats, for `pipeline-join.spec.ts`: a system of two branches tied at their first station (`system.north` with stations 1, 2, 3, 4, 12, 13 and `system.south` with 1, 2, 3, 12), and a single survey `branch` (stations 0 to 5) inside the survey `upload` that the server compiles an upload in. Legs of 20 m in made-up directions; no coordinates of any place. |
| `e2e-scan.png` | A generated 300 × 200 picture standing in for a scanned map with no place of its own: a frame, a box, a ring and a wavy line drawn by a few lines of code. Not a map of anything. |
| `osm-apuseni-basemap.pmtiles` | Public OpenStreetMap data, not invented: a 230 kB cut, zooms 11 to 13, of a box in the Apuseni mountains (22.66–22.74°E, 46.54–46.60°N) from the Protomaps daily planet build of 24 October 2026, for the vector-background spec. © OpenStreetMap contributors, ODbL; source and checksum in the repository's `NOTICE`. |
| `P8_Master.3d` | A real, published survey: the compiled Survex model of P8 (Jackpot) in the Peak District, England, exactly as the CaveView.js project distributes it for its own demonstration page. Source, licence and credits are in the repository's `NOTICE`. The server's survey-reader tests read this same file. |

One spec reads a survey that is not in this directory: `tracking-therion.spec.ts` uploads
`server/tests/SilexGis.Api.Tests/Fixtures/Cheddar-Whitebeam.lox`, a branch of the compiled Therion
model the same project publishes as its Cheddar demonstration survey, credited in `NOTICE` beside
the one above. It is read from the server's fixtures rather than copied here, because two copies
of a binary file drift into two different caves.

The survey-upload specs (`survey-uploads.spec.ts`, `public-survey.spec.ts`) likewise send
`server/tests/SilexGis.Api.Tests/Fixtures/topodroid/pestera_inventata.zip`, an invented TopoDroid
archive, read from the server's fixtures for the same reason.

A new fixture is invented unless its source is a public one that can be named and credited the
same way. A file that came from somebody's own survey, register or trip does not belong here.
