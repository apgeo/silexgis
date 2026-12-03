// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { test } from './consoleGuard.ts';

// The pages a mail link opens — confirming an address, choosing a password, opting out of a kind of
// message — are read on a phone more often than anywhere else, by somebody with no account open.
// Each is one fixed-width card in the middle of the screen, and a fixed width wider than a phone
// makes the whole page scroll sideways. The sign-in page was mended for that once on its own and
// these three, built the same way, kept the defect; so all of them are opened here at the width of
// a small phone. No link is followed through: the card is the same whatever the link holds, and an
// incomplete link answers without asking the server anything.
const pages = [
  { path: '/reset-password?email=someone%40example.test&token=not-a-real-token', heading: 'Choose a new password' },
  { path: '/reset-password?email=someone%40example.test&token=not-a-real-token&invite=1', heading: 'Choose your password' },
  { path: '/confirm-email', heading: 'Confirm your address' },
  { path: '/unsubscribe', heading: 'Notification settings' },
];

test('the pages a mail link opens fit a phone screen without a sideways scroll', async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 740 });
  for (const { path, heading } of pages) {
    await page.goto(path);
    await expect(page.getByRole('heading', { name: heading }), path).toBeVisible({ timeout: 30_000 });
    const overflow = await page.evaluate(
      () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
    );
    expect(overflow, `${path} fits a phone screen`).toBeLessThanOrEqual(0);
    // And the card itself is inside the screen on both sides: a card too wide for a centred row
    // spills past the left edge as well, where no scrollbar can reach it.
    const card = await page.locator('.ant-card').first().boundingBox();
    expect(card, `${path} shows its card`).not.toBeNull();
    expect(card!.x, `${path} card starts on screen`).toBeGreaterThanOrEqual(0);
    expect(card!.x + card!.width, `${path} card ends on screen`).toBeLessThanOrEqual(360);
  }
});

// Sign in, the reset mail and a new account were drawn at two widths, and on a phone the new-account
// card ran to the screen edge while the other two kept a margin. They share one frame now.
test('the sign-in, reset-mail and new-account cards are one width, with a margin on a phone', async ({ page }) => {
  for (const width of [390, 1440]) {
    await page.setViewportSize({ width, height: 800 });
    const widths: number[] = [];
    for (const path of ['/login', '/forgot-password', '/register']) {
      await page.goto(path);
      const card = page.locator('.ant-card').first();
      await expect(card, path).toBeVisible({ timeout: 30_000 });
      const box = (await card.boundingBox())!;
      widths.push(Math.round(box.width));
      if (width === 390) {
        expect(box.x, `${path} keeps a margin on the left`).toBeGreaterThanOrEqual(12);
        expect(width - (box.x + box.width), `${path} keeps a margin on the right`).toBeGreaterThanOrEqual(12);
      }
    }
    expect(new Set(widths).size, `one card width at ${width}px: ${widths.join(', ')}`).toBe(1);
  }
});

// After an empty submit the error lines pushed "Forgot your password?" down until it touched the
// Sign in button. The gap between them holds whatever the form says above them.
test('the forgot-password link keeps its gap from Sign in after an empty submit', async ({ page }) => {
  for (const width of [390, 1440]) {
    await page.setViewportSize({ width, height: 800 });
    await page.goto('/login');
    const signIn = page.getByRole('button', { name: 'Sign in', exact: true });
    await expect(signIn).toBeVisible({ timeout: 30_000 });
    await signIn.click();
    await expect(page.locator('.ant-form-item-explain-error').first()).toBeVisible();
    const link = (await page.getByRole('link', { name: 'Forgot your password?' }).boundingBox())!;
    const button = (await signIn.boundingBox())!;
    expect(button.y - (link.y + link.height), `gap under the link at ${width}px`).toBeGreaterThanOrEqual(12);
  }
});
