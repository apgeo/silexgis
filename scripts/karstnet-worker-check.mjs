// SPDX-License-Identifier: AGPL-3.0-or-later

// Runs the built karstnet worker image, isolated the way the overlay runs it, over a hand-off
// directory with invented jobs and the committed reference network, and reads its answers back.
//
// This is what the unit tests cannot do: deploy/karstnet-worker.test.mjs pins the files to each
// other, and only the image can say that the library loads with no network, on a read-only
// filesystem, as the application's user, and that its figures are the committed reference values.
//
// Usage, from the repository root:
//   node scripts/karstnet-worker-check.mjs [--image silexgis-karstnet:dev] [--build]
import { spawnSync } from 'node:child_process';
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { isDeepStrictEqual } from 'node:util';
import { fileURLToPath } from 'node:url';

const repoRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const at = process.argv.indexOf('--image');
const image = at >= 0 ? process.argv[at + 1] : 'silexgis-karstnet:dev';
const fixtures = join(repoRoot, 'server', 'tests', 'SilexGis.Api.Tests', 'Fixtures', 'Karstnet');

if (process.argv.includes('--build')) {
  const built = spawnSync('docker', ['build', '-t', image, join(repoRoot, 'deploy', 'karstnet')], { stdio: 'inherit' });
  if (built.status !== 0) process.exit(built.status ?? 1);
}

/** A committed node/link pair as the network the application would hand over. */
function network(name) {
  const rows = (suffix) => readFileSync(join(fixtures, name + suffix), 'utf8').trim().split('\n').map((l) => l.trim().split(/\s+/).map(Number));
  return { stations: rows('_nodes.dat').map((r) => r.slice(0, 3)), legs: rows('_links.dat').map(([a, b]) => [a - 1, b - 1]) };
}

const line = { stations: [[0, 0, 0], [3, 4, 0]], legs: [[0, 1]] };
// One station with five passages off it. The leg between the two chosen stations is the only way from
// the one to the other, so nothing but its own length decides the answer.
const star = { stations: [[0, 0, 0], [3, 4, 0], [9, 0, 0], [0, 9, 0], [0, 0, 9], [0, 0, -9]], legs: [[0, 1], [0, 2], [0, 3], [0, 4], [0, 5]] };
const longLine = {
  stations: Array.from({ length: 3000 }, (_, i) => [i * 2, 0, 0]),
  legs: Array.from({ length: 2999 }, (_, i) => [i, i + 1]),
};
// Four hundred short legs around one station and a long one: a walker goes out and back, and is no
// further off after many legs than after two.
const spokes = {
  stations: [[0, 0, 0], ...Array.from({ length: 400 }, (_, i) => [Math.cos(i), Math.sin(i), 0]), [30, 0, 0]],
  legs: Array.from({ length: 401 }, (_, i) => [0, i + 1]),
};
// Two ways between the first and the last station, the one twice as long as the other, and a dead end.
const ring = { stations: [[0, 0, 0], [10, 0, 0], [0, 10, 0], [10, 10, 0], [20, 0, 0]], legs: [[0, 1], [0, 2], [2, 3], [3, 1], [1, 4]] };
// Two knots of passages with one leg between them.
const knots = {
  stations: [[0, 0, 0], [5, 0, 0], [5, 5, 0], [0, 5, 0], [105, 0, 0], [110, 0, 0], [110, 5, 0], [105, 5, 0]],
  legs: [[0, 1], [1, 2], [2, 3], [3, 0], [0, 2], [1, 4], [4, 5], [5, 6], [6, 7], [7, 4], [4, 6]],
};
// A passage four metres wide and two high, its walls shot from the station in the middle.
const walls = { stations: [[0, 0, 0], [10, 0, 0], [20, 0, 0]], legs: [[0, 1], [1, 2]] };
// A star of short legs that nobody marked as wall shots, on a passage that runs back to within three
// metres of its beginning; and a second piece two metres off its far corner.
const untidy = {
  stations: [[0, 0, 0], [50, 0, 0], [50, 50, 0], [0, 50, 0], [0, 3, 0],
    [51, 0, 1], [50, -1, 1], [51, 1, 0], [50, 0, -1], [49, -1, 0], [50, 52, 0], [50, 90, 0], [25, 0, 0]],
  legs: [[0, 12], [12, 1], [1, 2], [2, 3], [3, 4], [1, 5], [1, 6], [1, 7], [1, 8], [1, 9], [10, 11]],
};
// A passage of eighty stations that widens evenly, measured at three stations of every four; the last
// two stations are a piece of their own that nobody measured.
const widening = {
  stations: [...Array.from({ length: 80 }, (_, i) => [i * 5, 0, 0]), [0, 900, 0], [5, 900, 0]],
  legs: [...Array.from({ length: 79 }, (_, i) => [i, i + 1]), [80, 81]],
};
const halfWidth = (i) => Math.exp(i / 40);
const wideningShots = widening.stations.slice(0, 80).flatMap((_, i) => i % 4 === 2 ? []
  : [[i, 0, halfWidth(i), 0], [i, 0, -halfWidth(i), 0], [i, 0, 0, 1 + (i % 3) / 10], [i, 0, 0, -1]]);
// The same cave with a short measured piece numbered before it, as in a file that lists an outlying hole first.
const holeFirst = {
  stations: [[0, -900, 0], [5, -900, 0], ...widening.stations],
  legs: [[0, 1], ...widening.legs.map(([a, b]) => [a + 2, b + 2])],
};
const holeShots = [[0, 0, 1, 0], [0, 0, -1, 0], [0, 0, 0, 1], [0, 0, 0, -1], ...wideningShots.map(([n, ...shot]) => [n + 2, ...shot])];
// Every measured station alike, in a size whose logarithm is no round number.
const alikeShots = wideningShots.map(([n, , y, z]) => [n, 0, 0.35 * Math.sign(y), 0.35 * Math.sign(z)]);
const analysis = (step, parameters, over = network('Huttes')) => ({ request: { step, parameters }, network: over });
const jobs = {
  fractal: analysis('fractal-dimension', { maxRadius: 10, seed: 1 }),
  walk: analysis('random-walk-dimension', { walks: 2000, seed: 1, maxSteps: 1000 }),
  // A line of short legs far longer than a walk may go, which would otherwise be answered with every step.
  'long-walk': analysis('random-walk-dimension', { walks: 100, seed: 1, maxSteps: 1000 }, longLine),
  'no-trend': analysis('random-walk-dimension', { walks: 2000, seed: 1, maxSteps: 1000 }, spokes),
  exponent: analysis('conductance-exponent', { pairs: 1000, conductance: 'length', seed: 1 }),
  'exponent-again': analysis('conductance-exponent', { pairs: 1000, conductance: 'length', seed: 1 }),
  between: analysis('equivalent-conductance', { from: 0, to: 1, conductance: 'length' }, star),
  flow: analysis('flow', { from: 0, to: 1, conductance: 'length' }, ring),
  sectors: analysis('sectors', { sectors: 2, conductance: 'length', seed: 1 }, knots),
  size: analysis('passage-size', { wallShots: [[1, 0, 2, 0], [1, 0, -2, 0], [1, 0, 0, 1.5], [1, 0, 0, -0.5]] }, walls),
  'no-shots': analysis('passage-size', {}, walls),
  // The same shots at the middle of a shaft, and shots to one side only.
  shaft: analysis('passage-size', { wallShots: [[1, 0, 2, 0], [1, 0, -2, 0], [1, 2, 0, 0], [1, -2, 0, 0]] },
    { stations: [[0, 0, 0], [0, 0, -10], [0, 0, -20]], legs: [[0, 1], [1, 2]] }),
  'one-side': analysis('passage-size', { wallShots: [[0, 0, 2, 0], [0, 0, 0, 1], [1, 0, 2, 0], [1, 0, -2, 0]] }, walls),
  estimate: analysis('passage-size-estimate', { seed: 1, wallShots: wideningShots }, widening),
  'estimate-again': analysis('passage-size-estimate', { seed: 1, wallShots: wideningShots }, widening),
  'estimate-few': analysis('passage-size-estimate', { seed: 1, wallShots: wideningShots.slice(0, 40) }, widening),
  'estimate-hole-first': analysis('passage-size-estimate', { seed: 1, wallShots: holeShots }, holeFirst),
  'estimate-alike': analysis('passage-size-estimate', { seed: 1, wallShots: alikeShots }, widening),
  // Long and unbranched: the hardest shape to group.
  'long-sectors': analysis('sectors', { sectors: 6, conductance: 'length', seed: 1 }, longLine),
  untidy: analysis('clean-up', { joinWithinM: 15 }, untidy),
  'too-small': analysis('fractal-dimension', { maxRadius: 10, seed: 1 }, line),
  huttes: { request: { step: 'reference-figures' }, network: network('Huttes') },
  'one-leg': { request: { step: 'reference-figures' }, network: line },
  'bad-leg': { request: { step: 'reference-figures' }, network: { ...line, legs: [[0, 7]] } },
  'bad-step': { request: { step: 'anything-else' }, network: line },
  'too-slow': { request: { step: 'reference-figures', timeoutSeconds: 0.001 }, network: network('Huttes') },
  'called-off': { request: { step: 'reference-figures' }, network: line, cancel: true },
};

const root = mkdtempSync(join(tmpdir(), 'silexgis-karstnet-check-'));
const failures = [];
const expect = (ok, what) => {
  console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`);
  if (!ok) failures.push(what);
};
try {
  for (const [name, job] of Object.entries(jobs)) {
    const dir = join(root, 'jobs', name);
    mkdirSync(dir, { recursive: true });
    writeFileSync(join(dir, 'network.json'), JSON.stringify(job.network));
    if (job.cancel) writeFileSync(join(dir, 'cancel'), 'now');
    writeFileSync(join(dir, 'request.json'), JSON.stringify(job.request));
  }
  const user = typeof process.getuid === 'function' ? ['--user', `${process.getuid()}:${process.getgid()}`] : [];
  const run = spawnSync('docker', ['run', '--rm', ...user, '--network', 'none', '--read-only', '--cap-drop', 'ALL',
    '--security-opt', 'no-new-privileges:true', '--pids-limit', '64', '--memory', '2g', '--tmpfs', '/tmp:size=64m',
    '-v', `${root}:/data/karstnet`, image, '--once'], { encoding: 'utf8' });
  expect(run.status === 0, `the worker ends well${run.status === 0 ? '' : `: ${run.stdout}${run.stderr}`}`);

  const answer = (name) => JSON.parse(readFileSync(join(root, 'jobs', name, 'result.json'), 'utf8'));
  const capabilities = JSON.parse(readFileSync(join(root, 'capabilities.json'), 'utf8'));
  expect(capabilities.steps.some((s) => s.id === 'reference-figures' && s.version === '2.0.2'), 'it announces karstnet 2.0.2 and its step');

  const golden = JSON.parse(readFileSync(join(fixtures, 'huttes.golden.json'), 'utf8'));
  delete golden.network;
  const huttes = answer('huttes');
  expect(huttes.status === 'ok' && isDeepStrictEqual(huttes.data.figures, golden), 'the reference network gives the committed reference values, digit for digit');

  const single = answer('one-leg');
  expect(single.status === 'ok' && single.data.figures.completeGraph.edgeCount === 1 && single.data.figures.branches.maxLengthM === 5, 'a survey of one leg is measured');
  for (const [name, low, high] of [['fractal', 1, 2], ['walk', 2, 4], ['exponent', 0.5, 1.5]]) {
    const { status, data } = answer(name);
    expect(status === 'ok' && data.low < data.value && data.value < data.high && data.value > low && data.value < high && data.curve.points.length > 3,
      `the ${name} analysis of the reference network gives a figure in its range, its interval and its curve`);
  }
  expect(isDeepStrictEqual(answer('exponent').data, answer('exponent-again').data), 'the same seed gives the same answer');
  expect(answer('between').status === 'ok' && Math.abs(answer('between').data.value - 0.2) < 1e-12, 'neighbouring stations with other passages around them are joined by their own leg alone');
  const flowed = answer('flow').data;
  const shares = Object.fromEntries(flowed.elements.legs.map(([a, b], i) => [`${Math.min(a, b)}-${Math.max(a, b)}`, flowed.elements.legValues[i]]));
  expect(Math.abs(shares['0-1'] - 0.75) < 1e-9 && Math.abs(shares['2-3'] - 0.25) < 1e-9 && shares['1-4'] === 0 && flowed.legsCarrying === 4,
    'the flow divides between two ways by their length, and a dead end carries none');
  const parted = answer('sectors').data;
  expect(parted.value === 2 && parted.joiningLegs === 1 && new Set(parted.elements.stationValues.slice(0, 4)).size === 1 && parted.elements.stationValues[0] !== parted.elements.stationValues[4],
    'two knots of passages joined by one leg are two sectors');
  const sized = answer('size').data;
  expect(sized.value === 4 && sized.medianHeightM === 2 && sized.stationsUsed === 1, 'a passage is as wide and as high as its wall shots say');
  const oneSide = answer('one-side').data;
  expect(answer('shaft').status === 'impossible' && answer('shaft').reason === 'no_measurable_station',
    'wall shots that give no width are told apart from no wall shots');
  expect(oneSide.stationsUsed === 1 && oneSide.unmeasured === 1 && oneSide.junctions === 0,
    'a station whose shots give only one of width and height is counted as left out');
  const estimated = answer('estimate').data;
  expect(estimated?.estimated === 20 && estimated.outOfReach === 2 && estimated.stationsUsed === 60
    && estimated.elements.stations.every((n, i) => n % 4 === 2 && Math.abs(estimated.elements.widthsM[i] / (2 * halfWidth(n)) - 1) < 0.1)
    && estimated.elements.widthsM.every((w, i) => estimated.elements.widthRangesM[i][0] <= w && w <= estimated.elements.widthRangesM[i][1])
    && estimated.widthEstimate.typicalErrorPercent < estimated.widthEstimate.plainErrorPercent,
    'the width between measured stations is estimated from them, each in its range, and a piece nobody measured is left out');
  expect(isDeepStrictEqual(estimated, answer('estimate-again').data), 'the same seed gives the same estimate');
  expect(answer('estimate-few').status === 'impossible' && answer('estimate-few').reason === 'too_few_sizes', 'a handful of measured stations is too few to estimate from');
  const holed = answer('estimate-hole-first').data;
  expect(holed?.stationsUsed === 61 && holed.widthEstimate.variogram.points.length === estimated.widthEstimate.variogram.points.length
    && holed.widthEstimate.typicalErrorPercent < holed.widthEstimate.plainErrorPercent,
    'a short piece listed first does not decide how far the cave is looked along');
  expect(answer('estimate-alike').status === 'impossible' && answer('estimate-alike').reason === 'same_size_everywhere', 'measured sizes that are all alike have nothing to estimate from');
  const long = answer('long-sectors').data;
  expect(long.sectors.length === 6 && long.joiningLegs === 5, 'a long unbranched cave falls into as many stretches as asked for');
  expect(answer('no-shots').status === 'impossible' && answer('no-shots').reason === 'no_wall_shots', 'a survey without wall shots has no passage size to give');
  const tidied = answer('untidy').data;
  expect(tidied.likelyWallShots === 5 && tidied.missingJoints === 1 && tidied.possibleLoops === 1
    && isDeepStrictEqual(tidied.elements.joints, [{ from: 2, to: 10, distanceM: 2 }]) && isDeepStrictEqual(tidied.elements.loops, [{ from: 0, to: 4, distanceM: 3 }]),
    'unmarked wall shots, a gap between two pieces and an almost closed loop are pointed out');
  expect(answer('no-trend').status === 'impossible' && answer('no-trend').reason === 'no_trend', 'a walk that gets nowhere is no dimension');
  const walked = answer('long-walk').data;
  expect(walked !== undefined && walked.curve.points.length <= 202 && walked.curve.points.at(-1).x === 1000 && walked.curve.fitTo <= walked.curve.points.length,
    'a long walk stops at its limit and its curve is thinned');
  expect(answer('too-small').status === 'impossible' && answer('too-small').reason === 'too_few_points', 'a network too small for an analysis is told apart from a failure');
  expect(answer('bad-leg').status === 'refused', 'a leg to a station that is not there is refused');
  expect(answer('bad-step').status === 'refused', 'a step the worker does not have is refused');
  expect(answer('too-slow').status === 'failed' && /time limit/.test(answer('too-slow').reason), 'a job past its time limit is stopped');
  expect(answer('called-off').status === 'cancelled', 'a job called off beforehand is not run');
  if (process.argv.includes('--verbose')) console.log(run.stdout, JSON.stringify(single, null, 1));
} finally {
  rmSync(root, { recursive: true, force: true });
}
console.log(failures.length === 0 ? '\nThe karstnet worker image works.' : `\n${failures.length} check(s) failed.`);
process.exit(failures.length === 0 ? 0 : 1);
