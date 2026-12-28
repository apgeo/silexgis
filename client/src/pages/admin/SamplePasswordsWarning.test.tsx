// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';

/**
 * The notice that a published password is still in use: shown for the database and for the
 * administrators named, absent when there is nothing to say, and never asked for on behalf of
 * somebody the server would refuse.
 */

const get = vi.fn();
let isFullAdmin = true;

vi.mock('../../api/client.ts', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../api/client.ts')>()),
  api: { GET: (...args: unknown[]) => get(...args) },
}));

vi.mock('../../api/hooks.ts', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../api/hooks.ts')>()),
  useCapabilities: () => ({ data: { isFullAdmin, domains: {} } }),
}));

const { default: SamplePasswordsWarning } = await import('./SamplePasswordsWarning.tsx');

const t = i18n.getFixedT('en');

function show(found: { database: boolean; administrators: string[] }) {
  get.mockResolvedValue({ data: found, error: undefined, response: new Response(null, { status: 200 }) });
  render(
    <QueryClientProvider client={new QueryClient()}>
      <SamplePasswordsWarning />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  isFullAdmin = true;
  get.mockReset();
});
afterEach(cleanup);

describe('SamplePasswordsWarning', () => {
  it('names the administrators who kept it', async () => {
    show({ database: false, administrators: ['Ion A.', 'Ana B.'] });
    expect(
      await screen.findByText(t('admin.samplePasswords.administrators', { names: 'Ion A., Ana B.' })),
    ).toBeInTheDocument();
    expect(screen.queryByText(t('admin.samplePasswords.database'))).toBeNull();
  });

  it('says it of the database', async () => {
    show({ database: true, administrators: [] });
    expect(await screen.findByText(t('admin.samplePasswords.database'))).toBeInTheDocument();
  });

  it('says nothing when no sample password is in use', async () => {
    show({ database: false, administrators: [] });
    await waitFor(() => expect(get).toHaveBeenCalled());
    expect(screen.queryByTestId('sample-passwords-warning')).toBeNull();
  });

  it('is not asked for by anybody but a full administrator', () => {
    isFullAdmin = false;
    show({ database: true, administrators: ['Ion A.'] });
    expect(get).not.toHaveBeenCalled();
    expect(screen.queryByTestId('sample-passwords-warning')).toBeNull();
  });
});
