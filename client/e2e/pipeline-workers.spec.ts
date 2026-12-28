// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect, type Page } from '@playwright/test';
import { test } from './consoleGuard.ts';
import { asPerson, registerAccount, signedInElsewhere, tryAsPerson } from './arrange.ts';
import { confirmOk, gotoRoute, login } from './helpers.ts';

// The build workers' page against the real server: an administrator issues a worker, sees its token
// once, vouches for its set-up, lets it have protected caves, replaces its token and withdraws it; and
// somebody who may only read the settings sees the same list with nothing to press. No worker calls
// in here and the suite's server offers builds to none, which the page says. What a worker is sent, and
// what each account may change, are the server's tests.

/** The question on top, by its title; an answered one may still be fading out under it. */
const question = (page: Page, title: string | RegExp) =>
  page.locator('.ant-modal-confirm').filter({ has: page.locator('.ant-modal-confirm-title', { hasText: title }) });

async function tokenOnce(page: Page, name: string): Promise<string> {
  const shown = page.getByRole('dialog', { name: `The token for “${name}”` });
  const token = shown.getByTestId('pipeline-worker-token');
  await expect(token).toContainText(/^sgw_/);
  const value = (await token.textContent())!.trim();
  await expect(shown).toContainText('After you close this nobody can read it again');
  return value;
}

test('an administrator issues a build worker, sees its token once, trusts it with more and withdraws it', async ({ page }) => {
  test.setTimeout(180_000);
  const name = `e2e-machine-${Date.now().toString(36)}`;
  await login(page);
  await page.getByRole('menuitem', { name: /Administration$/ }).click();
  await page.getByRole('menuitem', { name: 'Build workers' }).click();
  await expect(page).toHaveURL(/\/admin\/pipeline-workers$/);
  // Moved off the rail, whose menu stays open over the page for as long as the pointer is on it.
  await page.getByRole('heading', { level: 1, name: 'Build workers' }).hover();
  await expect(page.getByTestId('pipeline-workers-off')).toContainText('SILEXGIS__Pipeline__Workers__Enabled=true');

  await page.getByTestId('pipeline-worker-issue').click();
  const form = page.getByRole('dialog', { name: 'Issue a build worker' });
  await form.getByTestId('pipeline-worker-form-name').fill(name);
  // Nothing is trusted by itself: neither the set-up nor protected caves start switched on.
  await expect(form.getByTestId('pipeline-worker-form-sandbox')).not.toBeChecked();
  await expect(form.getByTestId('pipeline-worker-form-protected')).not.toBeChecked();
  await form.getByTestId('pipeline-worker-form-save').click();

  const first = await tokenOnce(page, name);
  await expect(page.getByTestId('pipeline-worker-command-settings')).toContainText(
    `SILEXGIS__Worker__Server=${new URL(page.url()).origin}`,
  );
  // The commands are for copying to another machine, and none of them carries the token.
  for (const command of await page.locator('.pipeline-worker-command').allTextContents()) {
    expect(command).not.toContain(first);
  }
  await page.getByTestId('pipeline-worker-token-close').click();
  await expect(page.getByTestId('pipeline-worker-token')).toHaveCount(0);
  await expect(page.locator('body')).not.toContainText(first);
  const trust = page.getByTestId(`pipeline-worker-trust-${name}`);
  await expect(trust).toContainText('Set-up not vouched for');
  await expect(trust).toContainText('No protected caves');
  await expect(page.getByTestId(`pipeline-worker-state-${name}`)).toContainText('Never called');

  // Vouching asks first, and is not a reason to make a new token.
  await page.getByTestId(`pipeline-worker-edit-${name}`).click();
  const drawer = page.getByRole('dialog', { name: `Change “${name}”` });
  await drawer.getByTestId('pipeline-worker-form-sandbox').click();
  const vouch = question(page, 'State that this machine runs the shipped set-up?');
  await expect(vouch).toContainText('The server cannot check this.');
  await confirmOk(page, { name: 'I state it', scope: vouch });
  await expect(drawer.getByTestId('pipeline-worker-form-sandbox')).toBeChecked();
  await drawer.getByTestId('pipeline-worker-form-save').click();
  await expect(trust).toContainText('Set-up vouched for');
  await expect(drawer).toBeHidden();
  const offer = page.getByTestId(`pipeline-worker-opened-${name}`);
  await expect(offer).toHaveCount(0);

  // Protected caves: refusing the question leaves the switch as it was.
  await page.getByTestId(`pipeline-worker-edit-${name}`).click();
  const protectedCaves = drawer.getByTestId('pipeline-worker-form-protected');
  const letHave = question(page, 'Let this machine have protected caves?');
  await protectedCaves.click();
  await expect(letHave).toContainText('Files it has received cannot be taken back.');
  await confirmOk(page, { name: 'Cancel', scope: letHave });
  await expect(letHave).toHaveCount(0);
  await expect(protectedCaves).not.toBeChecked();
  await protectedCaves.click();
  await confirmOk(page, { name: 'Let it have them', scope: letHave });
  await expect(protectedCaves).toBeChecked();
  await drawer.getByTestId('pipeline-worker-form-save').click();
  await expect(trust).toContainText('Protected caves too');
  await expect(drawer).toBeHidden();

  // The token that was handed out now opens more, so a new one is offered; it is made only when asked.
  await expect(offer).toContainText('The survey files of protected caves.');
  await page.getByTestId(`pipeline-worker-opened-renew-${name}`).click();
  const replace = question(page, `A new token for “${name}”?`);
  await expect(replace).toContainText('The machine stops working until the new token is put on it.');
  await confirmOk(page, { name: 'Make a new token', scope: replace });
  const second = await tokenOnce(page, name);
  expect(second).not.toBe(first);
  await expect(page.getByTestId('pipeline-worker-command-restart')).toBeVisible();
  await page.getByTestId('pipeline-worker-token-close').click();
  await expect(page.locator('body')).not.toContainText(second);
  await expect(offer).toHaveCount(0);

  await page.getByTestId(`pipeline-worker-withdraw-${name}`).click();
  const withdrawing = page.getByRole('dialog', { name: `Withdraw “${name}”?` });
  await expect(withdrawing.getByRole('checkbox')).not.toBeChecked();
  await withdrawing.getByTestId('pipeline-worker-withdraw-confirm').click();
  await expect(page.getByTestId(`pipeline-worker-state-${name}`)).toContainText('Withdrawn');
  await expect(page.getByTestId(`pipeline-worker-edit-${name}`)).toHaveCount(0);
  await expect(trust).toHaveText('Nothing: it was withdrawn.');

  // Thought of afterwards: what it built is stopped from being reused, once.
  await page.getByTestId(`pipeline-worker-stop-reuse-${name}`).click();
  await page.getByTestId('pipeline-worker-stop-reuse-confirm').click();
  await expect(page.getByTestId(`pipeline-worker-stop-reuse-${name}`)).toHaveCount(0);

  // A fresh load of the page has neither token on it: only its beginning, to tell it apart by.
  await gotoRoute(page, '/admin/pipeline-workers');
  await expect(page.getByTestId(`pipeline-worker-state-${name}`)).toBeVisible();
  await expect(page.locator('body')).not.toContainText(first);
  await expect(page.locator('body')).not.toContainText(second);
});

test('somebody who may only read the settings sees the build workers and nothing to change them with', async ({ page, browser }) => {
  test.setTimeout(180_000);
  const stamp = Date.now().toString(36);
  const name = `e2e-listed-${stamp}`;
  const reader = await registerAccount(page.request, 'worker-reader');
  await login(page);
  const group = await asPerson<{ id: string }>(page, 'POST', '/api/v1/permission-groups', {
    name: `E2E settings readers ${stamp}`,
    description: null,
  });
  let workerId: string | undefined;
  let elsewhere: Awaited<ReturnType<typeof signedInElsewhere>> | undefined;
  try {
    await asPerson(page, 'PUT', `/api/v1/permission-groups/${group.id}/entries`, {
      entries: [
        { effect: 'allow', domain: 'settings', actions: 'read', scopeKind: 'all', scopeId: null, featureKind: null, featureTypeId: null },
      ],
    });
    await asPerson(page, 'POST', `/api/v1/permission-groups/${group.id}/members`, { memberKind: 'user', memberId: reader.id });
    const issued = await asPerson<{ token: string; worker: { id: string } }>(page, 'POST', '/api/v1/admin/pipeline-workers', {
      name,
      capabilities: ['therion'],
      operatorUserId: null,
      onDemand: false,
      maxConcurrent: 1,
      sandboxAttested: false,
      sandboxNote: null,
      exactLocations: false,
    });
    workerId = issued.worker.id;

    elsewhere = await signedInElsewhere(browser, reader);
    await gotoRoute(elsewhere.page, '/admin/pipeline-workers');
    const seen = elsewhere.page.getByTestId('pipeline-workers-page');
    await expect(seen.getByTestId(`pipeline-worker-trust-${name}`)).toContainText('No protected caves');
    await expect(seen.getByTestId('pipeline-worker-issue')).toHaveCount(0);
    await expect(seen.getByRole('switch')).toHaveCount(0);
    for (const action of ['edit', 'renew', 'off', 'withdraw']) {
      await expect(seen.getByTestId(`pipeline-worker-${action}-${name}`)).toHaveCount(0);
    }
    await expect(elsewhere.page.locator('body')).not.toContainText(issued.token);
  } finally {
    await elsewhere?.context.close();
    if (workerId) {
      await tryAsPerson(page, 'DELETE', `/api/v1/admin/pipeline-workers/${workerId}`);
    }
    await tryAsPerson(page, 'DELETE', `/api/v1/permission-groups/${group.id}`);
  }
});
