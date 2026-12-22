// SPDX-License-Identifier: AGPL-3.0-or-later
import { expect } from '@playwright/test';
import { ownContext, test } from './consoleGuard.ts';

/**
 * The page behind a public share of a repository's published files, opened by somebody who is not
 * signed in.
 *
 * The first test runs against a fulfilled answer, named here with its reason: the installation the
 * suite runs against has no Therion compiler, so no release of it holds a file that may be shared
 * publicly, and no share of it could ever open. The answer carries markup in its title and text,
 * which the page must show as the characters typed. The second drives the real route: an address
 * no share has is the page's one sentence, whatever the server's sharing switch says.
 */
test('a public share opens without signing in and shows its files, and its text as text', async ({ browser, consoleErrors }) => {
  consoleErrors.allow(
    /\/api\/v1\/public\/builds\/[^/?:\s]+(\?|:|$)/,
    'a token that names no share is answered 404, which the page turns into its own sentence',
  );
  const visitor = await ownContext(browser);
  try {
    const anonymous = await visitor.newPage();
    // Fulfilled: no release of the suite's server holds a shareable file (it has no compiler).
    await anonymous.route('**/api/v1/public/builds/stub-token', (route) =>
      route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({
          title: 'Invented share <b>bold</b>',
          text: 'Invented text <img src=x>',
          caves: ['Invented stub cave'],
          expiresAt: '2027-01-31T00:00:00Z',
          items: [
            {
              slug: 'main-plan',
              label: 'Invented plan',
              fileName: 'plan.pdf',
              sizeBytes: 2048,
              sha256: 'a'.repeat(64),
              releaseNumber: 12,
              publishedAt: '2026-12-20T10:00:00Z',
              url: 'http://127.0.0.1:1/api/v1/public/builds/stub-token/files/main-plan',
            },
          ],
        }),
      }),
    );

    await anonymous.goto('/p/builds/stub-token');
    await expect(anonymous.getByTestId('public-build-share')).toBeVisible({ timeout: 30_000 });
    expect(new URL(anonymous.url()).pathname).toBe('/p/builds/stub-token');
    await expect(anonymous.getByTestId('public-build-share-title')).toHaveText('Invented share <b>bold</b>');
    await expect(anonymous.getByTestId('public-build-share-text')).toHaveText('Invented text <img src=x>');
    await expect(anonymous.locator('[data-testid="public-build-share"] b')).toHaveCount(0);
    await expect(anonymous.getByTestId('public-build-share-caves')).toContainText('Invented stub cave');
    await expect(anonymous.getByTestId('public-build-share-item-main-plan')).toContainText('Release 12');
    const download = anonymous.getByTestId('public-build-share-download-main-plan');
    await expect(download).toHaveAttribute('href', 'http://127.0.0.1:1/api/v1/public/builds/stub-token/files/main-plan');
    await expect(download).toHaveAttribute('rel', 'noopener noreferrer');
    await expect(anonymous.locator('meta[name="referrer"]')).toHaveAttribute('content', 'no-referrer');
    await expect(anonymous.getByText(/protect/i)).toHaveCount(0);

    // The real route: a token no share has.
    await anonymous.goto('/p/builds/no-such-share-token-of-forty-three-characters');
    await expect(anonymous.getByTestId('public-build-share-unavailable')).toBeVisible({ timeout: 30_000 });
    await expect(anonymous.getByTestId('public-build-share-unavailable')).toContainText('This address does not lead anywhere.');
  } finally {
    await visitor.close();
  }
});
