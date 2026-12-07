// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect, type Page } from '@playwright/test';
// Straight from Playwright this spec would run unwatched: the guard is what records uncaught
// errors, unhandled rejections and console errors across the whole browser context.
import { test } from './consoleGuard.ts';
import { chooseOption, gotoRoute, login, confirmOk, confirmDelete, pressMore } from './helpers.ts';

/**
 * A camp's own page, driven the way somebody arrives at one: by address.
 *
 * The tab is in the address on purpose — so a section of a camp is a place somebody can link to
 * and one that survives a reload — and the map is the tab that has to be told it became visible,
 * because a map built against a pane nobody is looking at measures nothing and draws a blank tile
 * grid that never repairs itself. Both are checked here rather than argued about in a comment.
 */

/**
 * Signs in and hands back the token the running application is holding, captured off a request it
 * made itself: the session lives in memory, so there is no cookie or stored token to borrow.
 */
async function authorizedHeader(page: Page): Promise<string> {
  let authorization: string | undefined;
  page.on('request', (request) => {
    const header = request.headers()['authorization'];
    if (header && request.url().includes('/api/v1/')) {
      authorization = header;
    }
  });

  await login(page);
  await expect.poll(() => authorization, { timeout: 30_000 }).toBeTruthy();
  return authorization!;
}

/**
 * A camp out of the seeded data, with the working area drawn on it.
 *
 * The id is asked for over the API rather than clicked to out of the list, because these tests
 * are about what a camp's own page does and a click path through a filtered list would make each
 * of them depend on that list's ordering as well.
 */
async function seededCamp(page: Page): Promise<{ id: string; name: string }> {
  const authorization = await authorizedHeader(page);

  const response = await page.request.get('/api/v1/expeditions?pageSize=50', {
    headers: { authorization },
  });
  expect(response.ok()).toBe(true);
  const body = (await response.json()) as { items: { id: string; name: string; geom: unknown }[] };
  // The one with a working area: it is what the map tab has to draw for this to prove anything.
  const camp = body.items.find((x) => x.geom !== null) ?? body.items[0];
  expect(camp, 'the seeded data holds no camp to open').toBeTruthy();
  return camp;
}

test('a camp opens at the tab its address names, and keeps it across a reload', async ({ page }) => {
  const camp = await seededCamp(page);

  await gotoRoute(page, `/expeditions/${camp.id}`);
  // The same wait every other check in this file carries, for the same reason: this is the
  // first assertion after a sign-in, and a sign-in here is a redirect out to the authorization
  // server and back. The default few seconds are not enough for that on a loaded machine, and
  // the failure then reads as a camp page that did not draw its name.
  await expect(page.getByTestId('expedition-name')).toHaveText(camp.name, { timeout: 15_000 });
  // No tab in the address is the page's own first tab, and the address stays clean.
  await expect(page.getByTestId('expedition-trips-tab')).toBeVisible({ timeout: 15_000 });

  await page.goto(`/expeditions/${camp.id}?tab=roster`);
  await expect(page.getByTestId('expedition-roster-tab')).toBeVisible({ timeout: 15_000 });

  // A reload is the whole point of the tab living in the address rather than in memory.
  await page.reload();
  await expect(page.getByTestId('expedition-roster-tab')).toBeVisible({ timeout: 15_000 });
  expect(new URL(page.url()).searchParams.get('tab')).toBe('roster');
});

test("a camp's map draws once its tab is the one on screen", async ({ page }) => {
  const camp = await seededCamp(page);

  await page.goto(`/expeditions/${camp.id}?tab=map`);
  await expect(page.getByTestId('expedition-map-tab')).toBeVisible({ timeout: 15_000 });

  // A map that measured nothing renders no canvas of its own and no attribution; a drawn one
  // has both. This is the assertion that would have caught a map built in a hidden pane.
  const canvas = page.getByTestId('expedition-map').locator('canvas');
  await expect(canvas).toBeVisible({ timeout: 30_000 });
  const box = await canvas.boundingBox();
  expect(box!.width).toBeGreaterThan(100);
  expect(box!.height).toBeGreaterThan(100);

  // Said on the screen, not only in the response: the same camp draws differently for two
  // readers, and a map without that sentence gets reported as missing data.
  await expect(page.getByText(/Drawn over the trips you may read/)).toBeVisible();
});

test('a camp is found in the search box and opens on its own page', async ({ page }) => {
  const camp = await seededCamp(page);

  await gotoRoute(page, '/map');
  // The name is typed the way somebody looking for a camp types it: the leading word of it,
  // not an id. What this proves that a unit test cannot is that the section the server grew and
  // the section the box renders are the same one — they are registered in two hand-written
  // places with nothing tying them together.
  // By its placeholder rather than by role: the first combobox on this page is the language
  // selector, which is readonly and would swallow the typing.
  const box = page.getByPlaceholder(/Search features, trips or places/);
  await box.click();
  await box.pressSequentially(camp.name.slice(0, 18), { delay: 30 });
  const option = page.getByText(camp.name, { exact: false }).last();
  await expect(option).toBeVisible({ timeout: 20_000 });
  await option.click();

  // A camp is not a feature, so a hit routed like one would ask the resolver about a place that
  // does not exist and leave the reader on an error message.
  await expect(page).toHaveURL(new RegExp(`/expeditions/${camp.id}`), { timeout: 20_000 });
  await expect(page.getByTestId('expedition-name')).toHaveText(camp.name);
});

test('the camp list narrows by name and by how far along a camp is', async ({ page }) => {
  const camp = await seededCamp(page);

  await gotoRoute(page, '/expeditions');
  const rows = page.locator('.ant-table-tbody tr.ant-table-row');
  await expect(rows.first()).toBeVisible({ timeout: 20_000 });
  const before = await rows.count();

  // Typed the way somebody narrows a list they are looking at, and debounced on the way to the
  // server: the assertion has to wait for the settled request rather than the keystroke, which is
  // why it polls instead of reading the table once.
  await page.getByTestId('expedition-search').locator('input').fill(camp.name.slice(0, 12));
  await expect.poll(() => rows.count(), { timeout: 20_000 }).toBeLessThanOrEqual(before);
  await expect(page.getByRole('cell', { name: camp.name, exact: true })).toBeVisible({
    timeout: 20_000,
  });

  // The state filter is the second hand-rolled narrowing, and it is the one that would silently
  // do nothing if the query string it writes and the one the server reads ever drifted apart.
  // Every row left has to carry the state that was asked for — checking only "some row matched"
  // would pass against a filter the server ignored entirely.
  await page.getByTestId('expedition-search').locator('input').fill('');
  // A state the seeded data actually holds. Filtering on one nothing carries would settle to an
  // empty table, and a loop over no rows asserts nothing at all. Taken by keyboard and read back:
  // a click into a list still sliding open chooses nothing.
  await chooseOption(page, page.getByTestId('expedition-state-filter'), 'Confirmed');
  // The previous rows stay on screen while the narrowed request is in flight, so the settled
  // answer has to be waited for rather than read once: a snapshot taken now would be the
  // unfiltered table. Polling on "some row, and every row, says Confirmed" is both the wait and
  // the assertion — it cannot be satisfied by the stale table or by an empty one.
  const stateCells = page.locator('.ant-table-tbody tr.ant-table-row td:nth-child(3)');
  await expect
    .poll(
      async () => {
        const states = await stateCells.allTextContents();
        return states.length > 0 && states.every((state) => state.includes('Confirmed'));
      },
      { timeout: 20_000 },
    )
    .toBe(true);
});

test('a camp turns up in what happened lately and opens from there', async ({ page }) => {
  // The feed merges camps with trips and features and then keeps only the most recent few, so a
  // seeded camp may sit below the cut through no fault of the registry. A camp made here is the
  // newest thing there is, which turns "is a camp in the feed" into a question with one answer.
  const authorization = await authorizedHeader(page);
  const name = `Feed camp ${Date.now()}`;
  const created = await page.request.post('/api/v1/expeditions', {
    headers: { authorization },
    data: { name, startDate: '2026-03-02', visibility: 'authenticated' },
  });
  expect(created.ok(), await created.text()).toBe(true);
  const { id } = (await created.json()) as { id: string };

  await gotoRoute(page, '/dashboard');
  // The feed and the search box are two separate hand-written registries with nothing tying them
  // to each other; a camp missing from either is the kind of gap that gets reported as a bug
  // rather than noticed here. This drives the feed's own row, not the API behind it.
  const row = page.locator('.silex-list-item', { hasText: name });
  await expect(row).toBeVisible({ timeout: 30_000 });
  // The row says what kind of thing it is, which is the half of the registration that lives in
  // the client: a kind the client has no label for renders a blank where the word should be.
  await expect(row).toContainText('Camp');

  // A camp is not a feature, so a row routed through the feature resolver would land on an error
  // message instead of the camp — the reason the feed answers this kind before its fallthrough.
  await row.click();
  await expect(page).toHaveURL(new RegExp(`/expeditions/${id}`), { timeout: 20_000 });
  await expect(page.getByTestId('expedition-name')).toHaveText(name);
});

test("a camp's leads board is a tab of its own and says whose board it is", async ({ page }) => {
  const camp = await seededCamp(page);

  await page.goto(`/expeditions/${camp.id}?tab=leads`);
  await expect(page.getByTestId('expedition-leads-tab')).toBeVisible({ timeout: 15_000 });

  // The board is either a list of leads or the sentence explaining there are none to show;
  // whichever it is, the caveat that this is one reader's answer is on the screen. Asserting
  // only "the tab rendered" would pass against a pane that failed to load its own contents.
  const board = page.getByTestId('expedition-leads-count');
  const empty = page.getByTestId('expedition-leads-empty');
  await expect(board.or(empty)).toBeVisible({ timeout: 15_000 });
  await expect(page.getByText(/Read as visible to you/)).toBeVisible();

  // The tab lives in the address like every other one, so a board somebody found is a board
  // they can send to the person who has to go back and push it.
  await page.reload();
  await expect(page.getByTestId('expedition-leads-tab')).toBeVisible({ timeout: 15_000 });
  expect(new URL(page.url()).searchParams.get('tab')).toBe('leads');
});

/**
 * A camp's whole life, driven from the list: made, renamed, announced, its permissions opened,
 * its pictures asked for, written up and filed, and deleted again.
 *
 * One flow rather than six because each step is the next one's subject, and a camp made here is
 * deleted here, so nothing depends on the seeded data holding a camp in any particular state.
 */
test('a camp is made from the list, renamed, announced, opened for its permissions, written up and deleted', async ({
  page,
}) => {
  await login(page);

  await gotoRoute(page, '/expeditions');
  await page.getByTestId('expedition-new').click();
  const name = `E2E camp ${Date.now()}`;
  await page.getByTestId('expedition-form-name').fill(name);
  // The days default to today and the audience to the caving group: a camp entered without
  // touching either is a one-day camp today, which is all this flow needs of it.
  await confirmOk(page);

  // Saving opens the camp, and a new camp is a draft that says so to whoever could announce it.
  await expect(page).toHaveURL(/\/expeditions\/[0-9a-f-]{36}$/, { timeout: 20_000 });
  await expect(page.getByTestId('expedition-name')).toHaveText(name, { timeout: 15_000 });
  await expect(page.getByTestId('expedition-draft-notice')).toBeVisible();
  const campUrl = page.url();

  // Renamed through the same form, filled in; the heading follows the save.
  await page.getByTestId('expedition-edit').click();
  const nameBox = page.getByTestId('expedition-form-name');
  await expect(nameBox).toHaveValue(name);
  const renamed = `${name} renamed`;
  await nameBox.fill(renamed);
  await confirmOk(page);
  await expect(page.getByTestId('expedition-name')).toHaveText(renamed, { timeout: 15_000 });

  // Published. Confirmed first, as a trip's is, in the camp's own words — nobody is notified —
  // and the move shows twice over: the draft notice goes, and the state tag reads the new state.
  await page.getByRole('button', { name: /Publish/ }).click();
  // The question's OK now reads "Publish" like the header button, so it is found inside the question.
  await confirmOk(page, { scope: page.locator('.ant-popconfirm:visible'), name: 'Publish', exact: true });
  await expect(page.getByText('Published.', { exact: true })).toBeVisible({ timeout: 15_000 });
  await expect(page.getByTestId('expedition-draft-notice')).toBeHidden({ timeout: 15_000 });
  await expect(page.locator('.ant-tag', { hasText: 'Published' }).first()).toBeVisible();

  // The permissions dialog opens from the header, on the camp itself.
  await pressMore(page, 'expedition-more', 'expedition-permissions');
  const permissions = page.getByRole('dialog', { name: 'Permissions' });
  await expect(permissions).toBeVisible({ timeout: 15_000 });
  await permissions.getByRole('button', { name: 'Close' }).click();
  await expect(permissions).toBeHidden();

  // The pictures tab asks the gallery the camp question. A camp made a moment ago has none, and
  // the sentence saying so admits that it is one reader's answer.
  await page.goto(`${campUrl}?tab=photos`);
  await expect(page.getByTestId('expedition-photos-tab')).toBeVisible({ timeout: 15_000 });
  await expect(page.getByText(/No photographs are filed against this camp/)).toBeVisible({
    timeout: 15_000,
  });

  // The write-up: the camp arranged to be read, headed by its name, then filed against it. The
  // filing is waited on by its own response rather than by a message on the screen, because an
  // earlier confirmation can still be up and would answer for it.
  await page.goto(campUrl);
  await pressMore(page, 'expedition-more', 'expedition-open-report');
  await expect(page.getByTestId('expedition-report')).toBeVisible({ timeout: 15_000 });
  await expect(page.getByTestId('expedition-report-name')).toHaveText(renamed);
  const filed = page.waitForResponse(
    (response) =>
      response.request().method() === 'POST' &&
      /\/api\/v1\/expeditions\/[^/]+\/report/.test(response.url()),
    { timeout: 30_000 },
  );
  await page.getByTestId('expedition-report-keep').click();
  expect((await filed).status()).toBe(200);

  // Filed on the camp, in the slot its files live in, named as a write-up of the camp.
  await page.goto(`${campUrl}?tab=files`);
  await expect(page.getByTestId('expedition-name')).toHaveText(renamed, { timeout: 15_000 });
  await expect(page.getByText(/expedition-report-[0-9a-f]{8}-\d{8}\.docx/).first()).toBeVisible({
    timeout: 15_000,
  });

  // And gone: the camp goes, and the list is where that leaves the reader.
  await pressMore(page, 'expedition-more', 'expedition-delete');
  await confirmDelete(page);
  await expect(page).toHaveURL(/\/expeditions$/, { timeout: 15_000 });
});

/**
 * What a camp says to the readers of its published trips: one field of its form, and the only one
 * people with no account ever read.
 *
 * Driven through the form both ways because the form sends the field on every save. Written, it
 * has to be on the camp's own page afterwards — that is where somebody checks what the camp's
 * trips are saying to strangers — and still there after a reload, which is the server's copy and
 * not the form's. Emptied, it has to be gone rather than kept as it was: a form that left an empty
 * field out of the save would leave a sentence published that its author had taken back.
 */
test("a camp's note to its readers is written in its form, shown on its page and taken back by emptying it", async ({
  page,
}) => {
  const authorization = await authorizedHeader(page);
  const stored = async (id: string) => {
    const response = await page.request.get(`/api/v1/expeditions/${id}`, { headers: { authorization } });
    expect(response.ok()).toBe(true);
    return ((await response.json()) as { publicNote: string | null }).publicNote;
  };

  await gotoRoute(page, '/expeditions');
  await page.getByTestId('expedition-new').click();
  const name = `E2E camp with a note ${Date.now()}`;
  // Two lines, and room around them: the page keeps the line break, and the server keeps neither
  // the leading nor the trailing space.
  const note = 'E2E figures up to the last day.\nThe survey is still being drawn.';
  await page.getByTestId('expedition-form-name').fill(name);
  await page.getByTestId('expedition-form-public-note').fill(`  ${note}  `);
  await confirmOk(page);

  await expect(page).toHaveURL(/\/expeditions\/[0-9a-f-]{36}$/, { timeout: 20_000 });
  await expect(page.getByTestId('expedition-name')).toHaveText(name, { timeout: 15_000 });
  const campId = /\/expeditions\/([0-9a-f-]{36})$/.exec(page.url())![1];
  const shown = page.getByTestId('expedition-public-note');
  await expect(shown).toHaveText(note, { useInnerText: true, timeout: 15_000 });
  expect(await stored(campId)).toBe(note);

  // A reload reads the camp again from the server.
  await page.reload();
  await expect(shown).toHaveText(note, { useInnerText: true, timeout: 30_000 });

  // The form opens on what is stored, and an emptied field is a note taken back.
  await page.getByTestId('expedition-edit').click();
  const field = page.getByTestId('expedition-form-public-note');
  await expect(field).toHaveValue(note);
  await field.fill('');
  await confirmOk(page);
  await expect(shown).toHaveCount(0, { timeout: 15_000 });
  expect(await stored(campId)).toBeNull();
  // The rest of the camp is as it was: the save that emptied the note carried the name with it.
  await expect(page.getByTestId('expedition-name')).toHaveText(name);

  await pressMore(page, 'expedition-more', 'expedition-delete');
  await confirmDelete(page);
  await expect(page).toHaveURL(/\/expeditions$/, { timeout: 15_000 });
});

/**
 * A camp's roster kept from its own tab: somebody the club's directory does not hold is named on
 * a stay, the stay appears, and the person is in the directory afterwards — once.
 *
 * The camp is made here rather than borrowed from the seeded data, so the roster this flow writes
 * into is its own: the other checks in this file read the seeded camp, and none of them should
 * come to depend on a stay this one left behind.
 */
test('a stay names somebody new, appears on the roster, and puts them in the directory once', async ({
  page,
}) => {
  const authorization = await authorizedHeader(page);
  const stamp = Date.now();
  const made = await page.request.post('/api/v1/expeditions', {
    headers: { authorization },
    data: {
      name: `Roster camp ${stamp}`,
      startDate: '2026-07-18',
      endDate: '2026-08-01',
      visibility: 'authenticated',
    },
  });
  expect(made.ok(), await made.text()).toBe(true);
  const { id } = (await made.json()) as { id: string };

  await gotoRoute(page, `/expeditions/${id}?tab=roster`);
  const roster = page.getByTestId('expedition-roster-tab');
  await expect(roster).toBeVisible({ timeout: 15_000 });
  await expect(roster).toContainText('Nobody has been recorded');

  // Each save is waited on by its own response rather than by a message on the screen: the
  // confirmation of the first is still up when the second is pressed, and would answer for it.
  const recorded = () =>
    page.waitForResponse(
      (response) =>
        response.request().method() === 'POST' &&
        /\/api\/v1\/expeditions\/[^/]+\/roster/.test(response.url()),
      { timeout: 30_000 },
    );

  // ---- somebody the directory does not hold, typed in and not chosen
  const person = `E2E camp cook ${stamp}`;
  await page.getByTestId('expedition-stay-add').click();
  const dialog = page.getByRole('dialog', { name: 'Add a stay' });
  await expect(dialog).toBeVisible({ timeout: 15_000 });
  await dialog.getByTestId('expedition-stay-person').fill(person);
  // The box says what a typed name is before it is saved, rather than leaving it to be found out.
  await expect(dialog.getByTestId('caver-name-typed')).toContainText('saved as a name');

  const first = recorded();
  await dialog.getByRole('button', { name: 'OK' }).click();
  expect((await first).status()).toBe(201);
  await expect(dialog).toBeHidden({ timeout: 15_000 });

  // The row appears, for the whole camp — which is what a stay nobody dated starts out as — and
  // the head count is the server's.
  const stays = roster.locator('.silex-list-item');
  await expect(stays).toHaveCount(1, { timeout: 15_000 });
  await expect(stays.first()).toContainText(person);
  await expect(stays.first()).toContainText('Member');
  await expect(page.getByTestId('expedition-roster-people')).toContainText('People at this camp: 1');

  // ---- the same person again, chosen from the directory this time, in a second role
  await page.getByTestId('expedition-stay-add').click();
  await expect(dialog).toBeVisible({ timeout: 15_000 });
  // The first letters of the name, the way somebody looks a person up. The directory has to
  // offer the person the last save made: a list that still read as it did before would have
  // them typed in a second time.
  await dialog.getByTestId('expedition-stay-person').pressSequentially(person.slice(0, 12), {
    delay: 30,
  });
  const offered = page.locator('.ant-select-item-option', { hasText: person });
  await expect(offered).toBeVisible({ timeout: 20_000 });
  await offered.click();
  await expect(dialog.getByTestId('expedition-stay-person')).toHaveValue(person);
  await expect(dialog.getByTestId('caver-name-picked')).toBeVisible();

  await dialog.getByTestId('expedition-stay-role').click();
  await page.getByTitle('Cook', { exact: true }).click();

  const second = recorded();
  await dialog.getByRole('button', { name: 'OK' }).click();
  expect((await second).status()).toBe(201);
  await expect(dialog).toBeHidden({ timeout: 15_000 });

  // Two stays and one person: a roster row is somebody in a role, and counting rows would report
  // a camp bigger than it was.
  await expect(stays).toHaveCount(2, { timeout: 15_000 });
  await expect(page.getByTestId('expedition-roster-people')).toContainText('People at this camp: 1');

  // ---- somebody who has not left: said by a choice of its own, and read back in words
  // A stay with no last day is not a stay of one day. The first row is corrected to say the
  // person is still there, and the roster then says so rather than printing the day they came.
  const corrected = page.waitForResponse(
    (response) =>
      response.request().method() === 'PUT' &&
      /\/api\/v1\/expeditions\/[^/]+\/roster\/\d+/.test(response.url()),
    { timeout: 30_000 },
  );
  await stays.first().locator('[data-testid^="expedition-stay-edit-"]').click();
  const editing = page.getByRole('dialog', { name: 'Edit stay' });
  await expect(editing).toBeVisible({ timeout: 15_000 });
  await expect(editing.getByTestId('expedition-stay-still-there')).not.toBeChecked();
  await editing.getByTestId('expedition-stay-still-there').check();
  await editing.getByRole('button', { name: 'OK' }).click();
  expect((await corrected).status()).toBe(200);
  await expect(editing).toBeHidden({ timeout: 15_000 });
  await expect(stays.first()).toContainText('still there', { timeout: 15_000 });
  // The other stay kept both of its days: the choice was about one row.
  await expect(stays.nth(1)).toContainText('–');
  await expect(stays.nth(1)).not.toContainText('still there');

  // ---- and in the directory, once: the name made one entry and the second stay made none
  await gotoRoute(page, '/cavers');
  await page.getByPlaceholder('Search by name…').fill(person);
  const entries = page.getByRole('row', { name: new RegExp(person) });
  await expect(entries).toHaveCount(1, { timeout: 15_000 });
  await expect(entries.first()).toContainText('No account');
});
