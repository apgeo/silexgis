// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import en from '../../i18n/locales/en.json';
import { ApiError } from '../../api/client.ts';
import type { PublicBuildShare } from '../../api/hooks/pipelineShares.ts';

/**
 * The page behind a public share: the title and text as text, the caves' names, each file with its
 * release and a plain download link, one sentence for every refusal, and nothing said about
 * protection.
 */

let share: PublicBuildShare | undefined;
let failure: unknown;

vi.mock('../../api/hooks/pipelineShares.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks/pipelineShares.ts')>('../../api/hooks/pipelineShares.ts');
  return {
    ...actual,
    usePublicBuildShare: () => ({ data: share, error: failure, isPending: !share && !failure, refetch: vi.fn() }),
  };
});

const { default: PublicBuildSharePage } = await import('./PublicBuildSharePage.tsx');

function show() {
  return render(
    <App>
      <MemoryRouter initialEntries={['/p/builds/abc']}>
        <Routes>
          <Route path="/p/builds/:token" element={<PublicBuildSharePage />} />
        </Routes>
      </MemoryRouter>
    </App>,
  );
}

const invented = (over: Partial<PublicBuildShare> = {}): PublicBuildShare => ({
  title: 'Invented share',
  text: 'Invented text',
  caves: ['Invented cave'],
  expiresAt: null,
  items: [
    {
      slug: 'main-plan',
      label: 'Invented plan',
      fileName: 'plan.pdf',
      sizeBytes: 2048,
      sha256: 'a'.repeat(64),
      releaseNumber: 12,
      publishedAt: '2026-12-20T10:00:00Z',
      url: 'https://silex.example/api/v1/public/builds/abc/files/main-plan',
    },
  ],
  ...over,
});

beforeEach(async () => {
  await i18n.changeLanguage('en');
  share = undefined;
  failure = undefined;
});
afterEach(cleanup);

describe('the public page of a share', () => {
  it('shows the title, the caves, each file with its release and a plain download link', () => {
    share = invented();
    show();
    expect(screen.getByTestId('public-build-share-title').textContent).toBe('Invented share');
    expect(screen.getByTestId('public-build-share-caves').textContent).toContain('Invented cave');
    const download = screen.getByTestId('public-build-share-download-main-plan');
    expect(download.getAttribute('href')).toBe('https://silex.example/api/v1/public/builds/abc/files/main-plan');
    expect(download.getAttribute('rel')).toBe('noopener noreferrer');
    expect(download.getAttribute('download')).toBe('plan.pdf');
    expect(screen.getByTestId('public-build-share-item-main-plan').textContent).toContain('Invented plan');
    expect(screen.getByTestId('public-build-share-item-main-plan').textContent).toContain('Release 12');
  });

  it('shows a title or text with markup as the characters that were typed', () => {
    share = invented({ title: '<b>bold</b>', text: '<img src=x onerror=alert(1)>' });
    const { container } = show();
    expect(screen.getByTestId('public-build-share-title').textContent).toBe('<b>bold</b>');
    expect(screen.getByTestId('public-build-share-text').textContent).toBe('<img src=x onerror=alert(1)>');
    expect(container.querySelector('b')).toBeNull();
    expect(container.querySelector('img')).toBeNull();
  });

  it('says nothing about protection', () => {
    share = invented();
    const { container } = show();
    expect(container.textContent?.toLowerCase()).not.toContain('protect');
    expect(Object.keys(en.publicBuilds).some((key) => key.toLowerCase().includes('protect'))).toBe(false);
  });

  it('asks the browser to send no referrer while it is shown', () => {
    share = invented();
    const { unmount } = show();
    expect(document.head.querySelector('meta[name="referrer"]')?.getAttribute('content')).toBe('no-referrer');
    unmount();
    expect(document.head.querySelector('meta[name="referrer"]')).toBeNull();
  });

  it('says the one sentence for every refusal', () => {
    failure = new ApiError(404, 'pipeline_share.not_found');
    show();
    expect(screen.getByTestId('public-build-share-unavailable').textContent).toContain(i18n.t('publicBuilds.notFound'));
  });
});
