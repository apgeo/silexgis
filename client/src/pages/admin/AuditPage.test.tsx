// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';

/**
 * The audit trail: what it lists, a read that did not land (named, with a way to ask again) and a
 * read the server refused (named as that, with no Retry that would only be refused again). It
 * writes nothing. Every entry below is invented.
 */

const t = i18n.getFixedT('en');
const get = vi.fn();

vi.mock('../../api/client.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/client.ts')>('../../api/client.ts');
  return { ...actual, api: { GET: (...args: unknown[]) => get(...args) } };
});

const phone = vi.hoisted(() => ({ on: false }));
vi.mock('../../hooks/useIsMobile.ts', () => ({ useIsMobile: () => phone.on }));

const { default: AuditPage } = await import('./AuditPage.tsx');

const entries = {
  page: 1,
  pageSize: 50,
  totalItems: 1,
  items: [
    {
      id: 'e1',
      at: '2026-11-01T10:00:00Z',
      userName: 'ana.invented',
      action: 'created',
      entityType: 'InventedThing',
      entityId: 'thing-1',
      changes: null,
      recordName: null,
    },
  ],
};

const answered = (data: unknown) => ({ data, error: undefined, response: new Response(null, { status: 200 }) });
const refused = (status: number, code: string) => ({
  data: undefined,
  error: { code },
  response: new Response(null, { status }),
});

function show() {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter>
        <App>
          <AuditPage />
        </App>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  get.mockReset();
  phone.on = false;
});

afterEach(cleanup);

describe('the audit page', () => {
  it('draws each entry as a card of its own on a phone, every value named, and a table on a wide screen', async () => {
    get.mockResolvedValue(answered(entries));
    phone.on = true;
    show();

    const user = await screen.findByText('ana.invented');
    expect(user.closest('.table-stacked-on-phone')).not.toBeNull();
    expect(user.closest('td')).toHaveAttribute('data-label', 'User');
    cleanup();

    phone.on = false;
    show();
    expect((await screen.findByText('ana.invented')).closest('.table-stacked-on-phone')).toBeNull();
  });

  it('names the kind of record in words, and an automatic change as the system\'s', async () => {
    get.mockResolvedValue(
      answered({
        ...entries,
        items: [{ ...entries.items[0], userName: null, userId: null, entityType: 'Feature:CaveEntrance' }],
      }),
    );
    show();

    expect(await screen.findByText('Entrance')).toBeInTheDocument();
    expect(screen.getByText('System')).toBeInTheDocument();
  });

  it('names a record the reader may read, as a link to its page, and shows none for one withheld', async () => {
    get.mockResolvedValue(
      answered({
        ...entries,
        totalItems: 2,
        items: [
          { ...entries.items[0], id: 'e1', entityType: 'TripLog', entityId: 'trip-1', recordName: 'Invented trip' },
          { ...entries.items[0], id: 'e2', entityType: 'TripLog', entityId: 'trip-2', recordName: null },
        ],
      }),
    );
    show();

    const link = await screen.findByRole('link', { name: 'Invented trip' });
    expect(link).toHaveAttribute('href', '/trip-logs/trip-1');
    expect(screen.getByText('trip-2')).toBeInTheDocument();
    expect(screen.getAllByRole('link')).toHaveLength(1);
  });

  it('lists who changed what', async () => {
    get.mockResolvedValue(answered(entries));
    show();

    expect(await screen.findByText('ana.invented')).toBeInTheDocument();
    // A kind nobody has worded is still spelt as words rather than as the type's own name.
    expect(screen.getByText('Invented thing')).toBeInTheDocument();
    expect(screen.queryByTestId('audit-load-failed')).toBeNull();
  });

  it('names a read that did not land, offers to ask again, and lists the entries once it does', async () => {
    get.mockResolvedValueOnce(refused(503, 'unavailable'));
    get.mockResolvedValue(answered(entries));
    show();

    const failed = await screen.findByTestId('audit-load-failed');
    expect(failed).toHaveTextContent(t('audit.loadFailed'));
    fireEvent.click(screen.getByRole('button', { name: t('common.retry') }));

    expect(await screen.findByText('ana.invented')).toBeInTheDocument();
    expect(screen.queryByTestId('audit-load-failed')).toBeNull();
  });

  it('names a refused read as a refusal and offers no retry', async () => {
    get.mockResolvedValue(refused(403, 'auth.forbidden'));
    show();

    const failed = await screen.findByTestId('audit-load-failed');
    expect(failed).toHaveAttribute('data-refused', 'true');
    expect(failed).toHaveTextContent(t('common.readRefused'));
    expect(screen.queryByRole('button', { name: t('common.retry') })).toBeNull();
  });
});
