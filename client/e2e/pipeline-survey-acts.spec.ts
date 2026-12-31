// SPDX-License-Identifier: AGPL-3.0-or-later
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { expect, type Page, type TestInfo } from '@playwright/test';
import { asPerson } from './arrange.ts';
import { test } from './consoleGuard.ts';
import { gotoRoute, login, confirmOk } from './helpers.ts';

/**
 * What a person makes of a repository's survey data beyond binding it: a trip from its sessions,
 * a lead from a way on drawn on one of its maps, and an entrance moved to the survey's position.
 *
 * The cave, the people and what the acts make are the whole server's. The installation the suite
 * runs against has no Therion compiler, so no build of it writes the survey data itself: the
 * routes that read it are fulfilled in the browser, and what the card sends to them is read from
 * the requests it made. Every name and place is invented.
 */

/** A git repository of an invented Therion project, made on this machine for the spec. */
function inventedRepository(directory: string): string {
  mkdirSync(directory, { recursive: true });
  writeFileSync(path.join(directory, 'thconfig'), 'encoding utf-8\nsource cave.th\nexport database -o cave.sql\n');
  writeFileSync(
    path.join(directory, 'cave.th'),
    'encoding utf-8\nsurvey invented_cave\n  centreline\n    data normal from to length compass clino\n    1 2 10.0 0 0\n  endcentreline\nendsurvey\n',
  );
  const git = (...args: string[]) =>
    execFileSync(
      'git',
      ['-c', 'user.name=Test Author', '-c', 'user.email=author@t.local', '-c', 'commit.gpgsign=false', ...args],
      { cwd: directory, env: { ...process.env, GIT_CONFIG_NOSYSTEM: '1' } },
    );
  git('init', '--quiet', '--initial-branch', 'main');
  git('add', '--all');
  git('commit', '--quiet', '-m', 'invented survey');
  return pathToFileURL(directory).href;
}

const TARGET = {
  targetId: 'main',
  asked: false,
  allowed: true,
  kinds: ['persons', 'sessions', 'entrances', 'leads'],
  exportStatus: 'ready',
  errorCode: null,
  publicationNumber: 1,
  readAt: '2026-01-01T00:00:00Z',
  surveys: 1,
  sessions: 2,
  people: 2,
  hasModel: true,
  stationsFromOutput: 'lox',
  stationsModelGone: false,
  stationsOtherOutputs: [],
  unnamedStations: 0,
  stationsReadAt: '2026-01-01T00:00:00Z',
  refreshing: false,
  georeferenced: true,
  mayIncludeOtherSurveys: false,
  leftOut: 0,
  drawnLeads: 'read',
  drawnLeadsError: null,
  drawnLeadsUnreadable: 0,
};

function listOf(items: unknown[]) {
  return { items, page: 1, pageSize: 50, totalItems: items.length };
}

interface Act {
  method: string;
  path: string;
  body: unknown;
}

/**
 * A cave with a linked repository, its data panel open on the cave's page. `answer` says what a
 * data route answers — by its path after `/data`, its query and the method — and undefined is a
 * route that is not there; every write is kept in `acts`.
 */
async function openData(
  page: Page,
  testInfo: TestInfo,
  arrange: (caveId: string) => Promise<(rest: string, query: URLSearchParams, method: string) => unknown>,
) {
  await login(page);
  const caveTypes = await asPerson<{ id: number }[]>(page, 'GET', '/api/v1/cave-types');
  const caveName = `E2E Survey Cave ${Date.now()}`;
  const cave = await asPerson<{ id: string }>(page, 'POST', '/api/v1/caves', {
    name: caveName,
    caveTypeId: caveTypes[0].id,
    visibility: 'authenticated',
    locationProtected: false,
    explorationStatus: 'unknown',
    isShowCave: false,
  });
  const answer = await arrange(cave.id);
  await gotoRoute(page, `/caves/${cave.id}`);

  const card = page.getByTestId('cave-repositories');
  await expect(card).toBeVisible({ timeout: 30_000 });
  await card.getByTestId('pipeline-add').click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Name', { exact: true }).fill('Invented repository');
  await dialog.getByLabel('Repository address').fill(inventedRepository(testInfo.outputPath('repository')));
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();
  const projectId = (await card.locator('[data-testid^="pipeline-build-"]').first().getAttribute('data-testid'))!.replace('pipeline-build-', '');

  // The card's list, as the server answers it, with the data summary a reading would have left.
  await page.route(
    (url) => url.pathname === `/api/v1/caves/${cave.id}/pipeline-projects`,
    async (route) => {
      if (route.request().method() !== 'GET') {
        await route.fallback();
        return;
      }
      const projects = (await (await route.fetch()).json()) as { id: string; can: Record<string, unknown> }[];
      await route.fulfill({
        json: projects.map((project) =>
          project.id === projectId
            ? { ...project, data: { asked: 0, allowed: 1, openItems: 2 }, can: { ...project.can, bindData: true } }
            : project,
        ),
      });
    },
  );

  const acts: Act[] = [];
  const data = `/api/v1/pipeline-projects/${projectId}/data`;
  await page.route(
    (url) => url.pathname.startsWith(data),
    async (route, request) => {
      const url = new URL(request.url());
      const rest = url.pathname.slice(data.length);
      if (request.method() !== 'GET') acts.push({ method: request.method(), path: rest, body: request.postDataJSON() });
      const json = rest === '' ? { targets: [TARGET] } : answer(rest, url.searchParams, request.method());
      await (json === undefined
        ? route.fulfill({ status: 404, json: { code: 'pipeline_data.not_found' } })
        : route.fulfill({ json }));
    },
  );

  await page.reload();
  await card.getByRole('button', { name: /expand row/i }).click();
  const panel = card.getByTestId('pipeline-data-panel');
  await expect(panel).toBeVisible({ timeout: 15_000 });
  return { cave: { id: cave.id, name: caveName }, panel, acts };
}

/**
 * Two sessions of one day make one trip: ticked together, the trip form filled in with the day, the
 * person bound to a name and the cave, a name nobody is bound to said and not added, the trip
 * recorded only when the form is saved, and both sessions then bound to it.
 */
test('a trip is made from the sessions of one day', async ({ page }, testInfo) => {
  test.setTimeout(120_000);
  const fullName = `Invented Caver ${Date.now()}`;
  const session = (id: string, surveyTitle: string) => ({
    id,
    surveyPath: surveyTitle.toLowerCase(),
    surveyTitle,
    title: null,
    topoDate: '2024-08-03',
    lengthM: 10,
    team: [{ text: 'Ion Inventat', role: null, bound: null }],
    state: 'open',
    present: true,
    trip: null,
    tripHidden: false,
    updatedAt: '2026-01-01T00:00:00Z',
  });
  const upper = session('00000000-0000-4000-8000-0000000000a1', 'Upper series');
  const lower = session('00000000-0000-4000-8000-0000000000a2', 'Lower series');

  const { cave, panel, acts } = await openData(page, testInfo, async (caveId) => {
    const caver = await asPerson<{ id: string }>(page, 'POST', '/api/v1/cavers', { fullName });
    const draftOf = (each: typeof upper, people: unknown[], notFilledIn: string[]) => ({
      id: each.id, surveyPath: each.surveyPath, surveyTitle: each.surveyTitle, title: null, lengthM: 10, people, notFilledIn,
    });
    return (rest, _query, method) => {
      if (rest === '/people') return listOf([]);
      if (rest === '/sessions') return listOf([upper, lower]);
      if (rest === `/sessions/${upper.id}/new-trip`) {
        return {
          date: '2024-08-03',
          cave: { id: caveId, name: 'Invented survey cave' },
          titleMayNameCave: true,
          tripsThatDay: 0,
          sessions: [draftOf(upper, [{ id: caver.id, label: fullName }], []), draftOf(lower, [], ['Dan Inventat'])],
        };
      }
      return method === 'PUT' ? { ...upper, state: 'bound' } : undefined;
    };
  });

  await panel.getByRole('tab', { name: 'Sessions' }).click();
  await panel.getByRole('button', { name: 'Create a trip…' }).first().click();
  const together = page.getByRole('dialog', { name: 'A new trip from the survey' });
  await expect(together.getByRole('checkbox', { name: /Upper series/ })).toBeChecked();
  await expect(together.getByRole('checkbox', { name: /Lower series/ })).toBeChecked();
  await confirmOk(page, { scope: together, name: 'Fill in the trip' });

  const note = page.getByTestId('new-trip-from-survey');
  await expect(note).toContainText('Filled in from 2 survey sessions', { timeout: 15_000 });
  await expect(note).toContainText('Dan Inventat');
  const form = page.getByRole('dialog').filter({ has: note });
  await expect(form.getByLabel('Title')).toHaveValue('Surveying Invented survey cave');
  await expect(form.getByText(fullName).or(form.locator(`input[value="${fullName}"]`)).first()).toBeVisible();
  expect(acts).toHaveLength(0);

  const recorded = page.waitForResponse((r) => new URL(r.url()).pathname === '/api/v1/trip-logs' && r.request().method() === 'POST');
  await form.getByRole('button', { name: 'Create', exact: true }).click();
  const trip = (await (await recorded).json()) as { id: string; tripDate: string; caveIds: string[]; participants: { caverId?: string }[] };
  expect(trip.tripDate).toBe('2024-08-03');
  expect(trip.caveIds).toEqual([cave.id]);
  expect(trip.participants).toHaveLength(1);

  await expect.poll(() => acts.length).toBe(2);
  expect(acts).toEqual(
    [upper, lower].map((each) => ({
      method: 'PUT',
      path: `/sessions/${each.id}`,
      body: { action: 'bind', tripLogId: trip.id },
    })),
  );
  await expect(form).toBeHidden();
});

/** A station row as the server answers it. */
function stationRow(id: string, extra: Record<string, unknown>) {
  return {
    id,
    targetId: 'main',
    source: 'station',
    text: null,
    exploredM: null,
    surveyPath: 'invented_cave',
    present: true,
    state: 'open',
    verdict: 'new',
    nearest: null,
    distanceM: null,
    caveDistanceM: 40,
    bound: null,
    boundGone: false,
    move: null,
    updatedAt: '2026-01-01T00:00:00Z',
    ...extra,
  };
}

/**
 * A way on drawn on a map, listed beside the marked stations with what the drawing says of it, and
 * added only after the dialog said that its place is the nearest station's.
 */
test('a way on drawn on a map is added as a lead at its nearest station', async ({ page }, testInfo) => {
  test.setTimeout(120_000);
  const drawn = stationRow('00000000-0000-4000-8000-0000000000b1', {
    kind: 'lead',
    source: 'drawing',
    stationName: 'upper.7',
    text: 'Invented low crawl',
    exploredM: 12,
  });
  const marked = stationRow('00000000-0000-4000-8000-0000000000b2', { kind: 'lead', stationName: 'upper.3' });
  let added = false;
  const { panel, acts } = await openData(page, testInfo, () =>
    Promise.resolve((rest: string, _query: URLSearchParams, method: string) => {
      if (rest === '/sessions' || rest === '/people') return listOf([]);
      const row = added || method === 'PUT' ? { ...drawn, state: 'bound', bound: { id: drawn.id, name: 'Invented low crawl' } } : drawn;
      if (method === 'PUT') {
        added = true;
        return row;
      }
      return rest === '/stations' ? listOf([row, marked]) : undefined;
    }),
  );

  await panel.getByRole('tab', { name: 'Leads' }).click();
  const row = panel.getByRole('row').filter({ hasText: 'Invented low crawl' });
  await expect(row).toContainText('near station upper.7: the place is approximate', { timeout: 15_000 });
  await expect(panel.getByRole('row').filter({ hasText: 'upper.3' })).not.toContainText('approximate');
  await row.getByRole('button', { name: 'Add as a lead…' }).click();
  const dialog = page.getByRole('dialog').filter({ hasText: 'It will be placed at station upper.7' });
  await expect(dialog.getByLabel('Name')).toHaveValue('Invented low crawl');
  expect(acts).toHaveLength(0);
  await confirmOk(page, { scope: dialog, name: 'Add and bind' });

  await expect(dialog).toBeHidden();
  expect(acts).toEqual([
    {
      method: 'PUT',
      path: `/stations/${drawn.id}`,
      body: { action: 'create', name: 'Invented low crawl', confirmFar: false, featureId: null },
    },
  ]);
  await expect(row.getByRole('button', { name: 'Unbind' })).toBeVisible();
});

/**
 * A bound entrance some distance from where the survey has it: the dialog shows both places, one far
 * apart is asked about twice, and only then is the move sent, naming the places that were shown.
 */
test("an entrance is moved to the survey's position", async ({ page }, testInfo) => {
  test.setTimeout(120_000);
  const id = '00000000-0000-4000-8000-0000000000c1';
  const bound = stationRow(id, {
    kind: 'entrance',
    stationName: 'ent.1',
    state: 'bound',
    bound: { id: '00000000-0000-4000-8000-0000000000c2', name: 'Invented entrance' },
    distanceM: 5560,
    move: 'available',
  });
  let moved = false;
  const { panel, acts } = await openData(page, testInfo, () =>
    Promise.resolve((rest: string, _query: URLSearchParams, method: string) => {
      if (rest === '/sessions' || rest === '/people') return listOf([]);
      if (method === 'PUT') moved = true;
      const row = moved ? { ...bound, distanceM: 0 } : bound;
      if (method === 'PUT') return row;
      if (rest === '/stations') return listOf([row]);
      return rest === `/stations/${id}/move`
        ? {
            from: { longitude: 25.4321, latitude: 45.4321, altitudeM: null },
            to: { longitude: 25.4321, latitude: 45.4821, altitudeM: 1000 },
            distanceM: 5560,
            epsg: 32635,
            isMain: true,
            far: true,
            seen: 'as-shown',
          }
        : undefined;
    }),
  );

  await panel.getByRole('tab', { name: 'Entrances' }).click();
  const row = panel.getByRole('row').filter({ hasText: 'ent.1' });
  await expect(row).toContainText("5.6 km from the survey's position", { timeout: 15_000 });
  await row.getByRole('button', { name: "Move to the survey's position…" }).click();
  const places = page.getByTestId('pipeline-data-move');
  await expect(places).toContainText('EPSG:32635');
  await expect(places).toContainText('1000.0 m altitude');
  await expect(places).toContainText('far apart');
  await page.getByRole('button', { name: 'Move the entrance' }).click();
  await expect(page.getByText('The entrance would move 5.6 km.')).toBeVisible();
  expect(acts).toHaveLength(0);
  await page.getByRole('button', { name: 'Move it anyway' }).click();

  await expect(places).toBeHidden();
  expect(acts).toEqual([{ method: 'PUT', path: `/stations/${id}/move`, body: { seen: 'as-shown', confirmFar: true } }]);
  await expect(row.getByRole('button', { name: "Move to the survey's position…" })).toBeHidden();
  await expect(row.getByRole('button', { name: 'Unbind' })).toBeVisible();
});
