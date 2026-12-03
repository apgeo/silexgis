// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { api } from '../../api/client.ts';

let fullAdmin = false;
vi.mock('../../components/reslinks/permissions.ts', () => ({ useIsFullAdmin: () => fullAdmin }));

const { default: UploadsPage } = await import('./UploadsPage.tsx');

/** An invented directory import, as the server describes it while it walks and once it is done. */
function batch(status: 'running' | 'completed' | 'failed', error: string | null = null) {
  return {
    id: 'batch-1',
    source: 'serverDirectory',
    status,
    label: 'Sample import',
    cabinetId: null,
    tagId: null,
    sourceDescription: null,
    totalCount: 3,
    storedCount: 2,
    skippedCount: 0,
    failedCount: 1,
    error,
    createdAt: '2026-07-15T10:00:00Z',
    completedAt: status === 'running' ? null : '2026-07-15T10:05:00Z',
  };
}

const page = <T,>(items: T[]) => ({ items, page: 1, pageSize: 50, totalItems: items.length });

let current: ReturnType<typeof batch> = batch('running');
/** The cabinets the reader may see, for the tests that name a batch by where it was filed. */
let cabinets: unknown[] = [];
let gets: string[] = [];
/** Paths whose read answers a server error, for the tests about a failed read. */
let failing: string[] = [];
const unhandled: unknown[] = [];
const record = (reason: unknown) => unhandled.push(reason);

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  current = batch('running');
  cabinets = [];
  gets = [];
  fullAdmin = false;
  failing = [];
  unhandled.length = 0;
  process.on('unhandledRejection', record);
  vi.spyOn(api, 'GET').mockImplementation(((path: string) => {
    gets.push(path);
    if (failing.includes(path)) {
      return Promise.resolve({ data: undefined, error: { status: 500 }, response: new Response(null, { status: 500 }) });
    }
    const data =
      path === '/api/v1/upload-batches'
        ? page([current])
        : path === '/api/v1/upload-batches/{id}'
          ? current
          : path === '/api/v1/upload-batches/import-roots'
            ? { roots: ['/srv/import'] }
            : path === '/api/v1/cabinets'
              ? cabinets
              : page([]);
    return Promise.resolve({ data, error: undefined, response: new Response(null, { status: 200 }) });
  }) as never);
});

afterEach(async () => {
  cleanup();
  process.off('unhandledRejection', record);
  vi.restoreAllMocks();
  vi.useRealTimers();
  await i18n.changeLanguage('en');
});

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <App>
        <UploadsPage />
      </App>
    </QueryClientProvider>,
  );
}

const count = (path: string) => gets.filter((p) => p === path).length;
const tick = (ms: number) => act(() => vi.advanceTimersByTimeAsync(ms));

describe('UploadsPage', () => {
  it('names a batch nobody named by when it arrived and where it was filed, under a Batch heading', async () => {
    cabinets = [
      { id: 'c-1', name: 'Club archive', parentId: null, ancestorIds: ['c-1'] },
      { id: 'c-2', name: 'Shelf two', parentId: 'c-1', ancestorIds: ['c-1', 'c-2'] },
    ];
    current = { ...batch('completed'), label: null as never, cabinetId: 'c-2' as never };
    show();

    expect(await screen.findByRole('columnheader', { name: 'Batch' })).toBeInTheDocument();
    expect(screen.getByRole('columnheader', { name: 'Filed into' })).toBeInTheDocument();
    const when = new Date('2026-07-15T10:00:00Z').toLocaleString('en', { dateStyle: 'medium', timeStyle: 'short' });
    expect(await screen.findByText(`${when} → Club archive / Shelf two`)).toBeInTheDocument();
    expect(screen.queryByText('Upload')).toBeNull();
  });

  it('follows a running batch file by file, and stops asking once it has settled', async () => {
    show();
    fireEvent.click(await screen.findByText('Sample import'));
    await tick(100);
    const itemsAtOpen = count('/api/v1/upload-batches/{id}/items');

    // While the walk runs, the per-file report grows: it is asked for again, not read once.
    await tick(4100);
    expect(count('/api/v1/upload-batches/{id}/items')).toBeGreaterThan(itemsAtOpen);

    // Settled: one last look at what it did, then silence.
    current = batch('completed');
    await tick(2100);
    await tick(2100);
    const batchSettled = count('/api/v1/upload-batches/{id}');
    const itemsSettled = count('/api/v1/upload-batches/{id}/items');
    await tick(10000);
    expect(count('/api/v1/upload-batches/{id}')).toBe(batchSettled);
    expect(count('/api/v1/upload-batches/{id}/items')).toBe(itemsSettled);
  });

  it('names the counts column on its own and words a batch failure instead of showing its code', async () => {
    current = batch('failed', 'archive.unreadable');
    show();

    expect(await screen.findByRole('columnheader', { name: 'Files' })).toBeInTheDocument();
    // The failure is worded, never the bare code the server records.
    const table = screen.getByRole('table');
    expect(within(table).getByText(/The archive could not be opened/)).toBeInTheDocument();
    expect(within(table).queryByText(/archive\.unreadable/)).not.toBeInTheDocument();

    fireEvent.click(screen.getByText('Sample import'));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('The archive could not be opened')).toBeInTheDocument();
    expect(within(dialog).queryByText('archive.unreadable')).not.toBeInTheDocument();
  });

  it('writes the start time in the language the app is shown in', async () => {
    await i18n.changeLanguage('ro');
    show();
    const when = new Date('2026-07-15T10:00:00Z').toLocaleString('ro');
    expect(await screen.findByText(when)).toBeInTheDocument();
  });

  it('says the uploads could not be read, rather than that there are none', async () => {
    failing = ['/api/v1/upload-batches'];
    show();

    expect(await screen.findByTestId('upload-batches-load-failed')).toBeInTheDocument();
    expect(screen.queryByText(i18n.t('uploads.batchesEmpty'))).not.toBeInTheDocument();
  });

  it('says where the batches were filed could not be read, rather than that they were filed nowhere', async () => {
    failing = ['/api/v1/cabinets'];
    current = { ...batch('completed'), label: null as never, cabinetId: 'c-2' as never };
    show();

    expect(await screen.findByTestId('upload-cabinets-load-failed')).toBeInTheDocument();
    expect(screen.getByText(i18n.t('uploads.filedIntoUnread'))).toBeInTheDocument();
    expect(screen.queryByText('—')).toBeNull();
  });

  it('says the import directories could not be read, rather than that none are configured', async () => {
    fullAdmin = true;
    failing = ['/api/v1/upload-batches/import-roots'];
    show();
    fireEvent.click(await screen.findByRole('button', { name: new RegExp(i18n.t('uploads.importDirectory')) }));
    const dialog = await screen.findByRole('dialog');

    expect(await within(dialog).findByTestId('import-roots-load-failed')).toBeInTheDocument();
    expect(within(dialog).queryByText(i18n.t('uploads.importNoRoots'))).not.toBeInTheDocument();
  });

  it('keeps a directory import with no path open, marks the field and starts nothing', async () => {
    fullAdmin = true;
    const post = vi.spyOn(api, 'POST');
    show();
    fireEvent.click(await screen.findByRole('button', { name: new RegExp(i18n.t('uploads.importDirectory')) }));
    const dialog = await screen.findByRole('dialog');
    // The roots arrive before the start is offered; pressing it with the path empty is the case here.
    expect(await within(dialog).findByText('/srv/import')).toBeInTheDocument();
    const ok = within(dialog).getByRole('button', { name: /OK/i });
    await waitFor(() => expect(ok).toBeEnabled());
    fireEvent.click(ok);

    const path = within(dialog).getByLabelText(i18n.t('uploads.importPath'));
    await waitFor(() => expect(path.getAttribute('aria-invalid')).toBe('true'));
    // Long enough for a rejection with no handler to be reported.
    await tick(50);
    expect(post).not.toHaveBeenCalled();
    expect(unhandled).toEqual([]);
  });
});
