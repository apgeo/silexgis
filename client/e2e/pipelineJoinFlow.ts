// SPDX-License-Identifier: AGPL-3.0-or-later
import { execFileSync } from 'node:child_process';
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { expect, type Locator, type Page, type TestInfo } from '@playwright/test';
import { asPerson, tryAsPerson } from './arrange.ts';
import { gotoRoute } from './helpers.ts';
import { archiveName, archivePath } from './surveyUploads.ts';
import { pressUntil } from './surveyViewerFlow.ts';

/**
 * What the specs of joining a survey to a repository's project share: an invented project in a git
 * repository on this machine, a cave it is linked to, an invented survey sent to that cave, and
 * the join of the two. All of that is the real server's work: reading both surveys, listing their
 * stations, checking a join and writing its files need no compiler.
 *
 * What does need one — the models and a trial — is answered here, with the reason named where it
 * is: the installation the suite runs against has no Therion. The models are the same two surveys
 * compiled beforehand (`fixtures/e2e-join-*`), so a station pressed in them is looked for among
 * the stations the real server read from the very same lines.
 */

const PROJECT = `encoding utf-8
survey system -title "Invented system"
  survey north -title "Invented north"
    centreline
      data normal from to tape compass clino
      1 2 20 0 0
      2 3 20 45 -5
      3 4 20 90 10
      4 12 20 135 0
      12 13 20 180 -10
    endcentreline
  endsurvey
  survey south -title "Invented south"
    centreline
      data normal from to tape compass clino
      1 2 20 200 0
      2 3 20 240 5
      3 12 20 280 0
    endcentreline
  endsurvey
  equate 1@north 1@south
endsurvey
`;

const BRANCH = `encoding utf-8
survey branch -title "Invented branch"
  centreline
    data normal from to tape compass clino
    0 1 20 10 0
    1 2 20 60 10
    2 3 20 110 0
    3 4 20 160 -10
    4 5 20 210 0
  endcentreline
endsurvey
`;

export const NEW_STATIONS = ['0', '1', '2', '3', '4', '5'].map((station) => `${station}@branch`);

const fixture = (name: string) => readFileSync(path.join(path.dirname(fileURLToPath(import.meta.url)), 'fixtures', name));

export interface JoinParts {
  caveId: string;
  projectId: string;
  uploadId: string;
  surveyTitle: string;
  /** The path of the page of the survey's upload. */
  surveyPage: string;
}

/** What a spec made, taken away again by {@link removeParts}. */
export const made: JoinParts[] = [];

export async function removeParts(page: Page) {
  await page.unrouteAll({ behavior: 'ignoreErrors' });
  for (const parts of made.splice(0)) {
    await tryAsPerson(page, 'DELETE', `/api/v1/pipeline-projects/${parts.projectId}`);
    await tryAsPerson(page, 'DELETE', `/api/v1/caves/${parts.caveId}`);
  }
}

function repositoryIn(directory: string): string {
  mkdirSync(directory, { recursive: true });
  writeFileSync(path.join(directory, 'thconfig'), 'encoding utf-8\nsource system.th\nexport model -o system.lox\n');
  writeFileSync(path.join(directory, 'system.th'), PROJECT);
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

/** A cave with the invented project linked to it and the invented survey sent to it. */
export async function caveWithProjectAndSurvey(page: Page, testInfo: TestInfo): Promise<JoinParts> {
  const mark = `${Date.now()}-${testInfo.workerIndex}`;
  const caveTypes = await asPerson<{ id: number }[]>(page, 'GET', '/api/v1/cave-types');
  const cave = await asPerson<{ id: string }>(page, 'POST', '/api/v1/caves', {
    name: `E2E Join Cave ${mark}`,
    caveTypeId: caveTypes[0]!.id,
    visibility: 'private',
    locationProtected: false,
    explorationStatus: 'unknown',
    isShowCave: false,
  });
  const project = await asPerson<{ id: string }>(page, 'POST', `/api/v1/caves/${cave.id}/pipeline-projects`, {
    name: `Invented system ${mark}`,
    repositoryUrl: repositoryIn(testInfo.outputPath('repository')),
    branch: 'main',
    username: null,
    token: null,
    clearToken: false,
    watching: false,
    definition: { version: 1, kind: 'therion-project', targets: [{ id: 'main', thconfig: 'thconfig', outputs: ['lox'] }] },
  });
  const surveyTitle = `Invented branch ${mark}`;
  // An upload is a device's archive with, beside it, the survey the device wrote for Therion. A join
  // reads the second; the first is what makes it an upload.
  const files = [
    { name: archiveName, bytes: readFileSync(archivePath), role: 'archive' },
    { name: 'branch.th', bytes: Buffer.from(BRANCH, 'utf8'), role: 'therionSource' },
  ];
  const upload = await asPerson<{ id: string; statusPageUrl: string }>(page, 'POST', '/api/v1/survey-uploads', {
    source: 'topodroid',
    client: { name: 'TopoDroid', version: '6.5.34' },
    cave: { id: cave.id },
    surveyTitle,
    surveyName: 'branch',
    files: files.map(({ name, bytes, role }) => ({ name, size: bytes.length, role })),
    pipeline: { compile: false },
  });
  const parts = { caveId: cave.id, projectId: project.id, uploadId: upload.id, surveyTitle, surveyPage: new URL(upload.statusPageUrl, 'http://route.invalid').pathname };
  made.push(parts);
  for (const { name, bytes } of files) {
    await asPerson(page, 'PUT', `/api/v1/survey-uploads/${upload.id}/files/${encodeURIComponent(name)}`, bytes, {
      'Content-Type': 'application/octet-stream',
    });
  }
  await asPerson(page, 'POST', `/api/v1/survey-uploads/${upload.id}/complete`);
  await expect
    .poll(async () => (await asPerson<{ status: string }>(page, 'GET', `/api/v1/survey-uploads/${upload.id}`)).status, {
      timeout: 90_000,
      message: 'the upload never ended its run',
    })
    .toMatch(/^(succeeded|failed)$/);
  return parts;
}

/** A join of the two, begun, and read by the server. Answers its id. */
export async function begunJoin(page: Page, parts: JoinParts): Promise<string> {
  const join = await asPerson<{ id: string }>(page, 'POST', '/api/v1/pipeline-joins', {
    uploadId: parts.uploadId,
    projectId: parts.projectId,
    targetId: null,
  });
  await expect
    .poll(async () => (await asPerson<{ state: string }>(page, 'GET', `/api/v1/pipeline-joins/${join.id}`)).state, {
      timeout: 90_000,
      message: 'the project and the survey were never read',
    })
    .toBe('ready');
  return join.id;
}

export async function openJoin(page: Page, joinId: string) {
  await gotoRoute(page, `/pipelines/joins/${joinId}`);
  await expect(page.getByRole('heading', { name: 'Join a survey to a project' })).toBeVisible({ timeout: 30_000 });
  await expect(page.getByRole('combobox', { name: 'Station of the new survey' })).toBeEnabled({ timeout: 90_000 });
}

/** Chooses a station by keyboard alone: into the field, a part of the name typed, Enter on the row it brings. */
export async function typeStation(page: Page, field: Locator, part: string, name: string) {
  await field.focus();
  await page.keyboard.type(part);
  // The rows are named by what they choose; the first one is the one Enter takes.
  await expect(page.getByRole('option', { name, exact: true })).toBeAttached({ timeout: 15_000 });
  await expect(field).toHaveAttribute('aria-expanded', 'true');
  await expect(page.locator('.ant-select-item-option-active').filter({ hasText: name })).toBeVisible({ timeout: 15_000 });
  await page.keyboard.press('Enter');
}

const BUILD_ID = '00000000-0000-4000-8000-00000000e2e1';
const ARTEFACT_ID = '00000000-0000-4000-8000-00000000e2e2';
const NEW_MODEL_URL = '/api/v1/files/e2e-join-new-model/content?token=e2e';

/**
 * Gives the two surveys of a join their models, which the server would have made had it a compiler:
 * the upload's among what its run produced, the project's as the build of the commit that was read.
 */
export async function withModels(page: Page, parts: JoinParts, joinId: string, files: { new: string; project: string }) {
  await page.route(`**/api/v1/survey-uploads/${parts.uploadId}`, async (route) => {
    const response = await route.fetch();
    const body = await response.json();
    const bytes = fixture(files.new);
    body.artefacts = [
      ...body.artefacts,
      {
        kind: files.new.endsWith('.lox') ? 'lox' : '3d', name: files.new, sizeBytes: bytes.length, contentUrl: NEW_MODEL_URL, surveyModelId: null,
        documentId: null, surveySourceId: null, viewUrl: null, modelStatus: null, error: null,
      },
    ];
    await route.fulfill({ response, json: body });
  });
  await page.route(`**${NEW_MODEL_URL}`, (route) =>
    route.fulfill({ status: 200, contentType: 'application/octet-stream', body: fixture(files.new) }),
  );
  await page.route(`**/api/v1/pipeline-joins/${joinId}`, async (route) => {
    if (route.request().method() !== 'GET') {
      await route.fallback();
      return;
    }
    const response = await route.fetch();
    const body = await response.json();
    body.before = { runId: BUILD_ID, commit: body.commit, sameCommit: true, modelArtefactId: ARTEFACT_ID, modelFileName: files.project };
    await route.fulfill({ response, json: body });
  });
  await page.route(`**/api/v1/pipeline-runs/${BUILD_ID}/artefacts/${ARTEFACT_ID}*`, (route) =>
    route.fulfill({ status: 200, contentType: 'application/octet-stream', body: fixture(files.project) }),
  );
}

/**
 * Presses the drawing until a station is named under it. A press on a shot between two stations asks
 * which of its ends is meant; the first one is taken. Answers the station's name as the lists have it,
 * which is only shown when the name the viewer gave is exactly one station the server read.
 */
export async function pressedStation(page: Page, drawing: Locator, scope: Locator): Promise<string> {
  const named = scope.getByTestId('join-picked');
  const ends = scope.getByTestId('join-pick-leg');
  const bar = scope.getByTestId('join-pick-bar');
  await drawing.scrollIntoViewIfNeeded();
  await pressUntil(page, drawing, async () => {
    await page.waitForTimeout(250);
    return (await named.count()) > 0 || (await ends.count()) > 0 || (await bar.getByRole('status').count()) > 0;
  });
  if ((await ends.count()) > 0) {
    await ends.getByRole('button').first().click();
  }
  await expect(named, 'no station of the model was found among those the server read').toBeVisible({ timeout: 15_000 });
  return (await named.textContent())!.trim();
}
