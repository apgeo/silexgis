// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { chooseOption, gotoRoute, login } from './helpers.ts';

/**
 * The registry explorers, checked on what no server test can reach.
 *
 * The server proves the figures are right and proves the file says what the screen was told. What
 * it cannot prove is that any of it arrives: a chart that mounts empty, a sentence that never
 * renders, a table whose rows stop at the fetch, and an export button wired to a second question
 * of its own all leave every server test green. So nothing here re-checks arithmetic. What is
 * asserted is that the figures reach the reader, that the one thing the registry says about its
 * own reticence — an interval joined because it was too thin to publish — is visible as joined
 * rather than drawn as an ordinary interval, and that the file is asked for with the screen's own
 * question and no other.
 *
 * Nothing asserts a number the seed happens to hold. Where a particular shape of answer is needed
 * it is asked for through the address, which is a control the reader has, so the assertion holds
 * on any registry rather than on this one.
 */

/** The query the browser asked a route, as a plain map, whichever of the two surfaces asked it. */
function asked(url: string): URLSearchParams {
  return new URL(url).searchParams;
}

test('shows a distribution, names the intervals it joined, and exports the same question', async ({
  page,
}) => {
  await login(page);

  // The floor is raised to the highest the registry accepts and the range is cut in two, which is
  // the state most likely to leave an interval too thin to publish on its own. It is not certain
  // on every registry, and the precondition is checkable: the registry joins an interval holding
  // between one cave and the floor, so a set recording fewer caves than the floor certainly has
  // one — while a set of a hundred split evenly across two intervals certainly has none. The
  // counts sentence on the page says which of the two this registry is, so the assertion is made
  // where it holds and named where it cannot be.
  await gotoRoute(page, '/statistics/distribution?bins=2&minimumBinCaveCount=50');

  // The figures arrive: the counts the distribution was taken over, and the registry's own
  // sentence about which caves those were.
  const counts = page.getByTestId('registry-distribution-counts');
  await expect(counts).toBeVisible();
  await expect(counts).toContainText(/\d/);
  await expect(page.getByTestId('registry-distribution-basis')).not.toBeEmpty();

  // The joined intervals are named as joined — once under the chart, and once on the axis itself,
  // which is the half that matters: a wider bar with nothing said reads as a real feature of the
  // caves rather than as the registry declining to publish a count too small to publish.
  const joined = page.getByTestId('registry-distribution-joined');
  const chart = page.getByTestId('chart-registry-distribution');
  const measured = Number(
    /over the (\d+) of/.exec((await counts.textContent()) ?? '')?.[1] ?? '0',
  );
  if (measured > 0 && measured < 50) {
    await expect(joined).toBeVisible();
    await expect(chart.locator('text').filter({ hasText: /joined/i }).first()).toBeVisible();
  } else {
    // Not the state this assertion needs, and saying so is better than asserting something
    // weaker under the same name: a registry this size may legitimately have joined nothing.
    test.info().annotations.push({
      type: 'precondition',
      description: `${measured} caves record this measurement, which is not fewer than the floor of 50, so no interval is certainly joined`,
    });
    // Whatever the answer is, the two halves of it agree: an axis naming a joined interval and a
    // summary saying none was joined would be the screen disagreeing with itself.
    const named = await chart.locator('text').filter({ hasText: /joined/i }).count();
    expect(named > 0).toBe(await joined.isVisible());
  }

  // The file is the same answer. Not "an export happened" — the question it carried is compared,
  // key for key, against the question the address is currently asking.
  const exported = page.waitForResponse(
    (response) =>
      response.url().includes('/stats/registry/distribution/export') && response.status() === 200,
  );
  await page.getByTestId('registry-distribution-export').click();
  const fileQuery = asked((await exported).url());
  const screenQuery = asked(page.url());
  expect(fileQuery.get('bins')).toBe(screenQuery.get('bins'));
  expect(fileQuery.get('minimumBinCaveCount')).toBe(screenQuery.get('minimumBinCaveCount'));
});

test('shows a relationship with what it is worth, and exports the pair on screen', async ({
  page,
}) => {
  await login(page);
  await gotoRoute(page, '/statistics/correlation');

  // A slope is never alone on this page: the goodness of the fit and the number of caves the fit
  // was taken over are the two things that say whether it is worth reading.
  await expect(page.getByTestId('registry-correlation-slope')).toBeVisible();
  await expect(page.getByTestId('registry-correlation-r2')).toBeVisible();
  await expect(page.getByTestId('registry-correlation-count')).toContainText(/\d/);
  await expect(page.getByTestId('registry-correlation-basis')).not.toBeEmpty();

  // Change the vertical measurement, so the export is asked after the screen has moved: an export
  // wired to the question the page opened with would pass a test taken on the opening question.
  // Moved to a measurement other than the one shown, whichever row of the list that is: choosing
  // the one already chosen changes nothing, and which row comes first is a fact about the list.
  const vertical = page.getByTestId('registry-correlation-y');
  const shownBefore = ((await vertical.textContent()) ?? '').trim();
  await vertical.click();
  const offered = page.locator('.ant-select-dropdown:visible .ant-select-item-option');
  await expect(offered.first()).toBeVisible();
  const other = (await offered.allTextContents())
    .map((label) => label.trim())
    .find((label) => label !== shownBefore);
  await page.keyboard.press('Escape');
  expect(other, 'a second vertical measurement to move to').toBeDefined();
  await chooseOption(page, vertical, other!);
  await expect(page).toHaveURL(/[?&]y=/);

  // The file is offered only for the answer on screen, so the button stands disabled while the new
  // answer is on its way, and a press made then is a press on nothing. It is pressed once the
  // screen has caught up, as the person reading it would.
  const exportButton = page.getByTestId('registry-correlation-export');
  await expect(exportButton).toBeEnabled({ timeout: 15_000 });
  const exported = page.waitForResponse(
    (response) =>
      response.url().includes('/stats/registry/correlation/export') && response.status() === 200,
  );
  await exportButton.click();
  const fileQuery = asked((await exported).url());
  const screenQuery = asked(page.url());
  expect(fileQuery.get('y')).toBe(screenQuery.get('y'));
  expect(fileQuery.get('x')).toBe(screenQuery.get('x') ?? 'surveyedLength');
});

test('breaks the registry down by region and exports the narrowing on screen', async ({ page }) => {
  await login(page);
  await gotoRoute(page, '/statistics/regions');

  // The rows arrive, and so does the set they were taken from — a breakdown without the total
  // behind it is a list of numbers whose scale nobody can judge.
  const table = page.getByTestId('registry-regions-table');
  await expect(table).toBeVisible();
  await expect(table.locator('tbody tr')).not.toHaveCount(0);
  await expect(page.getByTestId('registry-regions-counts')).toContainText(/\d/);
  await expect(page.getByTestId('registry-regions-basis')).not.toBeEmpty();

  // Narrow it, so the file is taken off a screen that has moved away from its opening question.
  const region = page.getByTestId('registry-regions-region');
  const firstRegion = ((await table.locator('tbody tr td').first().textContent()) ?? '').trim();
  await region.fill(firstRegion);
  await region.press('Enter');
  await expect(page).toHaveURL(/[?&]region=/);
  // The address moves the moment Enter is pressed and the table follows it a moment later; the
  // file is asked for once the screen shows the narrowing, as the person reading it would. A
  // region is matched whole, so the narrowed table is that one region's row.
  const rows = table.locator('tbody tr.ant-table-row');
  await expect(rows).toHaveCount(1, { timeout: 15_000 });
  await expect(rows.locator('td').first()).toHaveText(firstRegion);

  const exported = page.waitForResponse(
    (response) =>
      response.url().includes('/stats/registry/regions/export') && response.status() === 200,
  );
  await page.getByTestId('registry-regions-export').click();
  const fileQuery = asked((await exported).url());
  expect(fileQuery.get('region')).toBe(asked(page.url()).get('region'));
});

test('breaks the registry down by category, one row for every group the server answered', async ({ page }) => {
  await login(page);
  const answered = page.waitForResponse(
    (response) => new URL(response.url()).pathname === '/api/v1/stats/registry/categories',
    { timeout: 60_000 },
  );
  await gotoRoute(page, '/statistics/categories');
  const response = await answered;
  expect(response.ok(), `the categories breakdown answered ${response.status()}`).toBeTruthy();
  const { groups } = (await response.json()) as { groups: unknown[] };

  await expect(page.getByRole('heading', { name: 'The registry by category' })).toBeVisible();
  // What the page shows is what the server said: its rows, or its "nothing here" when there were
  // none — never one standing in for the other.
  if (groups.length > 0) {
    await expect(page.getByTestId('registry-categories-table').locator('tbody tr.ant-table-row'))
      .toHaveCount(groups.length);
  } else {
    await expect(page.getByText('No caves in this scope.')).toBeVisible();
  }
});

test('draws the registry over time, and says how many caves have no year of discovery', async ({ page }) => {
  await login(page);
  const answered = page.waitForResponse(
    (response) => new URL(response.url()).pathname === '/api/v1/stats/registry/timeline',
    { timeout: 60_000 },
  );
  await gotoRoute(page, '/statistics/timeline');
  const response = await answered;
  expect(response.ok(), `the timeline answered ${response.status()}`).toBeTruthy();
  const { discovered, registered } = (await response.json()) as {
    discovered: { caveCount: number; withoutDateCount: number; unclearDateCount: number; periods: unknown[] };
    registered: unknown[];
  };

  await expect(page.getByRole('heading', { name: 'Exploration over time' })).toBeVisible();
  // Discovery and registration are two charts, each there when the server had years for it.
  await expect(page.getByTestId('chart-timeline-discovered')).toHaveCount(discovered.periods.length > 0 ? 1 : 0);
  await expect(page.getByTestId('chart-timeline-registered')).toHaveCount(registered.length > 0 ? 1 : 0);
  const missing = discovered.withoutDateCount + discovered.unclearDateCount;
  if (missing > 0) {
    await expect(page.getByTestId('registry-timeline-discovered'))
      .toContainText(`${missing} of the ${discovered.caveCount} caves are in no year`);
  }

  // Changing what it is about puts the question in the address and asks which one first.
  await page.getByTestId('registry-timeline-scope').getByText('One cave', { exact: true }).click();
  await expect(page).toHaveURL(/about=cave/);
  await expect(page.getByText('Choose what to show above.')).toBeVisible();
});

test('narrows by a choice whose number says how many caves it leaves', async ({ page }) => {
  await login(page);
  const counted = page.waitForResponse(
    (response) => new URL(response.url()).pathname === '/api/v1/stats/registry/facets' && response.ok(),
    { timeout: 60_000 },
  );
  await gotoRoute(page, '/statistics/distribution');
  const { caveTypes } = (await (await counted).json()) as { caveTypes: { id: number; caveCount: number }[] };
  expect(caveTypes.length, 'a cave type some cave has').toBeGreaterThan(0);

  // The number beside a choice is a promise about the next screen, so it is held against it.
  const type = page.getByTestId('registry-cave-type');
  await type.click();
  const rows = page.locator('.ant-select-dropdown:visible .ant-select-item-option');
  const offered = rows.filter({ hasNotText: /\D0$/ }).first();
  await expect(offered).toBeVisible();
  const promised = Number(/([\d.,\s]+)$/.exec((await offered.textContent()) ?? '')![1].replace(/\D/g, ''));
  const answered = page.waitForResponse((response) => {
    const url = new URL(response.url());
    return url.pathname === '/api/v1/stats/registry/distribution' && url.searchParams.has('caveTypeId');
  });
  await offered.click();
  await expect(page).toHaveURL(/[?&]caveTypeId=/);
  expect(((await (await answered).json()) as { caveCount: number }).caveCount).toBe(promised);
});

test('draws the caves a line was fitted through', async ({ page }) => {
  await login(page);
  const listed = page.waitForResponse(
    (response) => new URL(response.url()).pathname === '/api/v1/stats/registry/correlation/pairs' && response.ok(),
    { timeout: 60_000 },
  );
  await gotoRoute(page, '/statistics/correlation');
  const { count, pairs } = (await (await listed).json()) as { count: number; pairs: unknown[] };

  // The list and the figures beside it are two answers about one set of caves.
  await expect(page.getByTestId('registry-correlation-count')).toContainText(String(count));
  if (count >= 2) {
    const chart = page.getByTestId('chart-registry-correlation');
    await expect(chart.locator('path[fill-opacity="0.45"]')).toHaveCount(pairs.length);
  } else {
    await expect(page.getByTestId('registry-correlation-absent')).toBeVisible();
  }
});

test('sets two caves side by side from the address, and takes one out again', async ({ page }) => {
  await login(page);
  const listed = page.waitForResponse(
    (response) => new URL(response.url()).pathname === '/api/v1/stats/registry/correlation/pairs' && response.ok(),
    { timeout: 60_000 },
  );
  await gotoRoute(page, '/statistics/correlation');
  const { pairs } = (await (await listed).json()) as { pairs: { caveId: string }[] };
  expect(pairs.length, 'two caves with a length and a depth').toBeGreaterThan(1);

  await gotoRoute(page, `/statistics/compare?caves=${pairs[0].caveId},${pairs[1].caveId}`);
  await expect(page.getByTestId('registry-compare-cave')).toHaveCount(2);
  await expect(page.getByTestId('registry-compare-table')).toBeVisible();

  await page.getByTestId('registry-compare-cave').first().getByRole('button').click();
  await expect(page).toHaveURL(new RegExp(`caves=${pairs[1].caveId}$`));
  await expect(page.getByTestId('registry-compare-cave')).toHaveCount(1);
});
