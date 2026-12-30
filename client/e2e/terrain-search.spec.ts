// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import type { components } from '../src/api/schema.d.ts';
import { asPerson } from './arrange.ts';
import { test } from './consoleGuard.ts';
import { gotoRoute, login } from './helpers.ts';

// A search of the elevation, asked for and gone through.
//
// What is real here and what is not. A plain installation has neither elevation nor the
// terrain-analysis program, so no search can be made on one: the first test shows what somebody
// there is told, by the real server. The second gives the pages an invented finished search, to show
// what no server test and no component test can: that the outlines are drawn on a map, that a click
// on one chooses its row, and that a key decides it with the map holding the focus of the page.

type Candidate = components['schemas']['TerrainCandidateDto'];
type Search = components['schemas']['TerrainSearchDto'];

test('an installation that cannot search says so before anything is asked for', async ({ page }) => {
  await login(page);
  const types = await asPerson<{ id: number; code: string }[]>(page, 'GET', '/api/v1/feature-types');
  const karstArea = types.find((type) => type.code === 'karst_area');
  expect(karstArea, 'the karst area kind is seeded').toBeTruthy();
  const name = `E2E search area ${Date.now()}`;
  const [w, s] = [27.91, 46.31];
  const area = await asPerson<{ id: string }>(page, 'POST', '/api/v1/features', {
    kind: 'generic',
    name,
    featureTypeId: karstArea!.id,
    geometry: { type: 'Polygon', coordinates: [[[w, s], [w + 0.01, s], [w + 0.01, s + 0.01], [w, s + 0.01], [w, s]]] },
    description: null,
    properties: null,
    parents: null,
    locationProtected: false,
    cavingGroupId: null,
    visibility: 'authenticated',
  });
  try {
    await gotoRoute(page, '/terrain-searches');
    await page.getByTestId('terrain-search-new').click();
    await page.getByTestId('terrain-search-area').click();
    await page.keyboard.type(name);
    await page.locator('.ant-select-dropdown:visible .ant-select-item-option').filter({ hasText: name }).click();
    await expect(page.getByTestId('terrain-search-unavailable')).toBeVisible();
    await expect(page.getByTestId('terrain-search-start')).toBeDisabled();
  } finally {
    await asPerson(page, 'DELETE', `/api/v1/features/${area.id}`);
  }
});

const ID = '00000000-0000-4000-8000-0000000000d0';

function candidate(number: number): Candidate {
  const west = 25.6 + number * 0.004;
  const [east, south, north] = [west + 0.002, 45.65, 45.652];
  return {
    id: `00000000-0000-4000-8000-00000000000${number}`,
    number,
    parentId: null,
    kind: 'depression',
    outline: {
      type: 'Polygon',
      coordinates: [[[west, south], [east, south], [east, north], [west, north], [west, south]]],
    } as unknown as Candidate['outline'],
    longitude: west + 0.001,
    latitude: 45.651,
    depthM: 10 - number,
    rimElevationM: 900,
    floorElevationM: 890 + number,
    areaM2: 34_000,
    perimeterM: 750,
    roundness: 0.76,
    longAxisM: 222,
    shortAxisM: 156,
    longAxisAzimuthDegrees: 0,
    volumeM3: 90_000,
    steepnessDegrees: 20,
    touchesEdge: false,
    drainedM2: null,
    depthScore: null,
    steepnessScore: null,
    drainageScore: null,
    score: null,
    state: 'new',
    decidedAt: null,
    featureId: null,
    recorded: [],
  };
}

test('the outlines of a search are drawn, chosen on the map and decided by key', async ({ page }) => {
  await login(page);
  const candidates = [candidate(1), candidate(2), candidate(3)];
  const search = (): Search => {
    const standing = (state: Candidate['state']) => candidates.filter((c) => c.state === state).length;
    return {
      id: ID,
      kind: 'depressions',
      areaFeatureId: ID,
      areaName: 'Invented plateau',
      cellMeters: 1,
      parameters: null,
      status: 'ready',
      errorCode: null,
      message: null,
      terrainBuildId: null,
      resolutionM: 1,
      resolutionStated: true,
      coarse: false,
      toolVersion: null,
      foundCount: 3,
      counts: {
        new: standing('new'), accepted: standing('accepted'), rejected: standing('rejected'), unsure: standing('unsure'),
      },
      canUndo: false,
      areaDeleted: false,
      mine: true,
      requestedByName: null,
      computedAt: '2026-12-01T10:00:00Z',
      createdAt: '2026-12-01T10:00:00Z',
    };
  };
  const decided: { candidateIds: string[]; state: string }[] = [];
  await page.route('**/api/v1/terrain-searches', (route) => route.fulfill({ json: [search()] }));
  await page.route(`**/api/v1/terrain-searches/${ID}`, (route) => route.fulfill({ json: search() }));
  await page.route(`**/api/v1/terrain-searches/${ID}/candidates`, (route) =>
    route.fulfill({ json: { candidates, recordedChecked: true, recordedWithinM: 10 } }),
  );
  await page.route(`**/api/v1/terrain-searches/${ID}/review`, (route) => {
    const asked = route.request().postDataJSON() as { candidateIds: string[]; state: Candidate['state'] };
    decided.push(asked);
    const changed = candidates.filter((c) => asked.candidateIds.includes(c.id));
    changed.forEach((c) => (c.state = asked.state));
    return route.fulfill({
      json: {
        changed: changed.length,
        candidates: changed.map((c) => ({ id: c.id, state: c.state, decidedAt: null, featureId: null })),
        search: search(),
      },
    });
  });

  await gotoRoute(page, '/terrain-searches');
  await page.getByTestId('terrain-search-open').click();
  const card = page.getByTestId('terrain-candidate-card');
  await expect(card).toContainText('1');

  // The deepest is chosen first.
  const map = page.getByTestId('terrain-candidate-map');
  await expect(map.locator('canvas').first()).toBeVisible();
  await page.keyboard.press('ArrowDown');
  await page.keyboard.press('ArrowDown');
  await expect(page.locator('tr[aria-selected="true"]')).toContainText('3');
  await page.keyboard.press('ArrowUp');
  await expect(page.locator('tr[aria-selected="true"]').locator('td').first()).toHaveText('2');

  await page.keyboard.press('r');
  await expect.poll(() => decided).toEqual([{ candidateIds: [candidates[1].id], state: 'rejected' }]);
  await expect(page.locator('tr[aria-selected="true"]').locator('td').first()).toHaveText('3');

  // All three are in view, framed on the middle one, and none is so small that the map moved in on
  // it: a press in the middle of the map is a press on the outline of candidate 2.
  await page.locator('[data-testid="terrain-candidates"] tbody tr.ant-table-row').first().click();
  await expect(page.locator('tr[aria-selected="true"]').locator('td').first()).toHaveText('1');
  await expect(async () => {
    const box = (await map.boundingBox())!;
    await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);
    await expect(page.locator('tr[aria-selected="true"]').locator('td').first()).toHaveText('2', { timeout: 1_000 });
  }).toPass();
});
