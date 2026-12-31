// SPDX-License-Identifier: AGPL-3.0-or-later
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { expect, type Request, type Route } from '@playwright/test';
import { asPerson } from './arrange.ts';
import { test } from './consoleGuard.ts';
import { gotoRoute, login, confirmOk } from './helpers.ts';

/**
 * A git repository of an invented Therion project, made on this machine for the spec. Kept here
 * rather than shared with the other repository specs: a support file under the specs' folder is
 * read as shared by every spec, so sharing it would put the whole browser suite behind any change
 * to it.
 */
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
  sessions: 1,
  people: 1,
  hasModel: true,
  stationsFromOutput: 'lox',
  stationsModelGone: false,
  stationsOtherOutputs: [],
  unnamedStations: 2,
  stationsReadAt: '2026-01-01T00:00:00Z',
  refreshing: false,
  georeferenced: true,
  mayIncludeOtherSurveys: false,
};

const PERSON = {
  id: '00000000-0000-4000-8000-000000000001',
  given: 'Ion',
  surname: 'Inventat',
  sessions: 1,
  firstYear: 2024,
  lastYear: 2024,
  match: null,
  matchRung: null,
  state: 'open',
  present: true,
  proposed: null,
  bound: null,
  boundGone: false,
  updatedAt: '2026-01-01T00:00:00Z',
};

const SESSION = {
  id: '00000000-0000-4000-8000-000000000002',
  surveyPath: 'invented_cave',
  surveyTitle: 'Invented cave',
  title: null,
  topoDate: '2024-08-03',
  lengthM: 10,
  team: [{ text: 'Ion Inventat', role: null, bound: null }],
  state: 'open',
  present: true,
  trip: null,
  tripHidden: false,
  updatedAt: '2026-01-01T00:00:00Z',
};

function station(id: string, kind: 'entrance' | 'lead', name: string, extra: Record<string, unknown>) {
  return {
    id,
    targetId: 'main',
    kind,
    stationName: name,
    surveyPath: 'invented_cave',
    present: true,
    state: 'open',
    verdict: 'new',
    nearest: null,
    distanceM: null,
    caveDistanceM: 20,
    bound: null,
    boundGone: false,
    updatedAt: '2026-01-01T00:00:00Z',
    ...extra,
  };
}

const NEAREST_ENTRANCE = { id: '00000000-0000-4000-8000-0000000000e1', name: 'Invented entrance' };
const ENTRANCE = station('00000000-0000-4000-8000-000000000003', 'entrance', 'ent.1', {
  verdict: 'near',
  nearest: NEAREST_ENTRANCE,
  distanceM: 111,
  caveDistanceM: 111,
});
const LEAD = station('00000000-0000-4000-8000-000000000004', 'lead', 'lead.1', { caveDistanceM: 20 });

function listOf(items: unknown[]) {
  return { items, page: 1, pageSize: 50, totalItems: items.length };
}

/**
 * A repository's survey data on its card, through the four tabs and an act in each: a name kept
 * out of the roster, a session's trip looked for, an entrance station bound to the entrance near
 * it, and a continuation station added as a lead behind the confirm that says where.
 *
 * The cave and its repository are the whole server's. The installation the suite runs against has
 * no Therion compiler, so no build of it writes the export or the model the survey data is read
 * from; the card's data summary and every data route are therefore fulfilled in the browser, and
 * what the card sends is read from the requests it made. Every name and id is invented.
 */
test("a repository's survey data is bound through its four tabs", async ({ page }, testInfo) => {
  test.setTimeout(120_000);
  await login(page);
  const caveTypes = await asPerson<{ id: number }[]>(page, 'GET', '/api/v1/cave-types');
  const cave = await asPerson<{ id: string }>(page, 'POST', '/api/v1/caves', {
    name: `E2E Data Cave ${Date.now()}`,
    caveTypeId: caveTypes[0].id,
    visibility: 'authenticated',
    locationProtected: false,
    explorationStatus: 'unknown',
    isShowCave: false,
  });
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
      const answer = (await (await route.fetch()).json()) as { id: string; can: Record<string, unknown> }[];
      await route.fulfill({
        json: answer.map((project) =>
          project.id === projectId
            ? { ...project, data: { asked: 0, allowed: 1, openItems: 4 }, can: { ...project.can, bindData: true } }
            : project,
        ),
      });
    },
  );

  // Every data route, answered here; each act is kept to be read back.
  const acts: { path: string; body: unknown }[] = [];
  const data = `/api/v1/pipeline-projects/${projectId}/data`;
  const answer = async (route: Route, request: Request) => {
    const url = new URL(request.url());
    const rest = url.pathname.slice(data.length);
    if (request.method() !== 'GET') {
      acts.push({ path: rest, body: request.postDataJSON() });
      const row = rest.startsWith('/stations/') ? (rest.includes(ENTRANCE.id) ? ENTRANCE : LEAD) : {};
      await route.fulfill({ json: { ...row, state: 'bound' } });
      return;
    }
    if (rest === '') return route.fulfill({ json: { targets: [TARGET] } });
    if (rest === '/people') return route.fulfill({ json: listOf([PERSON]) });
    if (rest === '/sessions') return route.fulfill({ json: listOf([SESSION]) });
    if (rest === `/sessions/${SESSION.id}/trips`) return route.fulfill({ json: [] });
    if (rest === '/stations') return route.fulfill({ json: listOf(url.searchParams.get('kind') === 'lead' ? [LEAD] : [ENTRANCE]) });
    return route.fulfill({ status: 404, json: { code: 'pipeline_data.not_found' } });
  };
  await page.route((url) => url.pathname.startsWith(data), (route, request) => answer(route, request));

  await page.reload();
  await card.getByRole('button', { name: /expand row/i }).click();
  const panel = card.getByTestId('pipeline-data-panel');
  await expect(panel).toBeVisible({ timeout: 15_000 });
  await expect(panel.getByTestId('pipeline-data-state-main')).toContainText('read from publication 1');

  // People: a name kept out of the roster.
  await expect(panel.getByText('Ion Inventat')).toBeVisible();
  await panel.getByRole('button', { name: 'Not in the roster' }).click();
  await expect.poll(() => acts.length).toBe(1);
  expect(acts[0]).toEqual({ path: `/people/${PERSON.id}`, body: { action: 'ignore', caverId: null, fullName: null } });

  // Sessions: the trip looked for, and only trips that list the cave offered.
  await panel.getByRole('tab', { name: 'Sessions' }).click();
  await panel.getByRole('button', { name: 'Find the trip…' }).click();
  const trips = page.getByRole('dialog', { name: 'The trip this session was surveyed on' });
  await expect(trips.getByText('No trip that lists this cave on that day.')).toBeVisible();
  await confirmOk(page, { scope: trips, name: 'Close' });

  // Entrances: what is near in a distance and a name, never a position; bound to it.
  await panel.getByRole('tab', { name: 'Entrances' }).click();
  const entrances = panel.getByTestId('pipeline-data-entrances');
  await expect(entrances.getByText('2 flagged stations have no name of their own and were left out.')).toBeVisible();
  await expect(entrances.getByText('111 m from Invented entrance')).toBeVisible();
  await entrances.getByRole('button', { name: 'Bind to it' }).click();
  await expect.poll(() => acts.length).toBe(2);
  expect(acts[1]).toEqual({
    path: `/stations/${ENTRANCE.id}`,
    body: { action: 'bind', featureId: NEAREST_ENTRANCE.id, name: null, confirmFar: null },
  });

  // Leads: added behind a confirm that says whose it is, who sees it and how far from the cave.
  await panel.getByRole('tab', { name: 'Leads' }).click();
  const leads = panel.getByTestId('pipeline-data-leads');
  await leads.getByRole('button', { name: 'Add as a lead…' }).click();
  const create = page.getByRole('dialog', { name: 'Add as a lead of the cave' });
  await expect(create.getByText(/in your name, at the survey's position/)).toBeVisible();
  await expect(create.getByText("The survey places it 20 m from the cave's own point.")).toBeVisible();
  await create.getByLabel('Name').fill('Invented way on');
  await create.getByRole('button', { name: 'Add and bind' }).click();
  await expect.poll(() => acts.length).toBe(3);
  expect(acts[2]).toEqual({
    path: `/stations/${LEAD.id}`,
    body: { action: 'create', name: 'Invented way on', confirmFar: false, featureId: null },
  });
  await expect(create).toBeHidden();
});
