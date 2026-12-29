// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../../i18n';
import type { PipelineShareAdminList } from '../../../api/hooks/pipelineShares.ts';

/**
 * Public sharing for a full administrator: the operator's switch said as a fact, the shares that wait
 * with their files and the opening behind a confirmation, a repository the administrator may not see
 * named only as that, and withdrawing everything behind a typed word.
 */

let list: PipelineShareAdminList;
const open = vi.fn();
const revokeAll = vi.fn();

vi.mock('../../../api/hooks/pipelineShares.ts', async () => {
  const actual = await vi.importActual<typeof import('../../../api/hooks/pipelineShares.ts')>('../../../api/hooks/pipelineShares.ts');
  return {
    ...actual,
    usePipelineSharesAdmin: () => ({ data: list, isPending: false, isError: false }),
    useOpenPipelineShare: () => ({ mutateAsync: open, isPending: false }),
    useRevokeAllPipelineShares: () => ({ mutateAsync: revokeAll, isPending: false }),
  };
});

const downloadFile = vi.fn();
vi.mock('../../../api/download.ts', () => ({ downloadFile: (url: string) => downloadFile(url) }));

const { default: PublicSharesAdmin } = await import('./PublicSharesAdmin.tsx');

function show() {
  return render(
    <App>
      <PublicSharesAdmin />
    </App>,
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  open.mockReset().mockResolvedValue({});
  downloadFile.mockReset().mockResolvedValue(undefined);
  revokeAll.mockReset().mockResolvedValue({ revoked: 2 });
  list = {
    switchedOn: true,
    live: 2,
    waiting: 1,
    items: [
      {
        shareId: 's1',
        state: 'waitingForAdministrator',
        createdAt: '2026-12-20T10:00:00Z',
        expiresAt: null,
        projectId: 'p1',
        projectName: 'Invented repository',
        caveId: 'c1',
        protectedCave: false,
        share: {
          id: 's1',
          title: 'Invented share',
          text: null,
          expiresAt: null,
          createdAt: '2026-12-20T10:00:00Z',
          createdBy: null,
          revokedAt: null,
          openedAt: null,
          updatedAt: '2026-12-20T10:00:00Z',
          publishedSinceOpenedAt: null,
          changedSinceOpenedAt: null,
          state: 'waitingForAdministrator',
          address: null,
          confirmedCaves: ['Invented cave'],
          heldCaves: [],
          caveWithheld: false,
          items: [
            {
              slug: 'main-plan',
              label: null,
              targetId: 'main',
              outputId: 'plan',
              state: 'resolves',
              fileName: 'plan.pdf',
              sizeBytes: 10,
              releaseNumber: 2,
              sha256: 'a'.repeat(64),
            },
          ],
          version: null,
          protection: null,
        },
      },
      { shareId: 's2', state: 'open', createdAt: '2026-12-19T10:00:00Z', expiresAt: null, projectId: null, projectName: null, caveId: null, protectedCave: false, share: null },
    ],
  };
});
afterEach(cleanup);

describe('public shares for a full administrator', () => {
  it("says whether the server shares, as the operator's switch", () => {
    list = { ...list, switchedOn: false };
    show();
    expect(screen.getByTestId('public-shares-switch').textContent).toContain(
      i18n.t('admin.pipelines.shares.switch', { state: i18n.t('admin.pipelines.shares.switchOff') }),
    );
  });

  it('opens a waiting share only after the confirmation that says what was and was not checked', async () => {
    show();
    expect(screen.getByTestId('public-share-download-s1-main-plan')).toBeTruthy();
    fireEvent.click(screen.getByTestId('public-share-open-s1'));
    expect(await screen.findByText(i18n.t('admin.pipelines.shares.openHelp'))).toBeTruthy();
    expect(open).not.toHaveBeenCalled();
    fireEvent.click(screen.getByText(i18n.t('admin.pipelines.shares.openConfirm')));
    await waitFor(() => expect(open).toHaveBeenCalledWith(list.items[0].share));
  });

  it('sends what the page showed of the share with its opening', async () => {
    const { seenOf } = await import('../../../api/hooks/pipelineShares.ts');
    expect(seenOf(list.items[0].share!)).toEqual({
      updatedAt: '2026-12-20T10:00:00Z',
      items: [{ slug: 'main-plan', sha256: 'a'.repeat(64) }],
    });
  });

  it('lists an open share published since its opening with the waiting ones, marked, for a second look that keeps it open', async () => {
    const first = list.items[0];
    list = {
      ...list,
      items: [
        {
          ...first,
          state: 'open',
          share: { ...first.share!, state: 'open', openedAt: '2026-12-20T11:00:00Z', publishedSinceOpenedAt: '2026-12-21T09:00:00Z' },
        },
      ],
    };
    show();
    expect(screen.getByTestId('public-share-waiting-s1')).toBeTruthy();
    expect(screen.getAllByTestId('pipeline-share-mark-published-s1').length).toBe(2);
    fireEvent.click(screen.getByTestId('public-share-open-s1'));
    expect(await screen.findByText(i18n.t('admin.pipelines.shares.lookAgainHelp'))).toBeTruthy();
    fireEvent.click(screen.getByText(i18n.t('admin.pipelines.shares.lookAgainConfirm')));
    await waitFor(() => expect(open).toHaveBeenCalledWith(list.items[0].share));
  });

  it('does not list an open share nobody changed since its opening with the waiting ones', () => {
    const first = list.items[0];
    list = { ...list, items: [{ ...first, state: 'open', share: { ...first.share!, state: 'open', openedAt: '2026-12-20T11:00:00Z' } }] };
    show();
    expect(screen.queryByTestId('public-share-waiting-s1')).toBeNull();
    expect(screen.getByText(i18n.t('admin.pipelines.shares.noneWaiting'))).toBeTruthy();
  });

  it('names a repository the administrator may not see only as that', () => {
    show();
    expect(screen.getAllByText(i18n.t('admin.pipelines.shares.hiddenProject')).length).toBeGreaterThan(0);
    expect(screen.getByTestId('public-share-state-s2').textContent).toBe(i18n.t('pipelines.share.state.open'));
  });

  it('withdraws everything only once the word is typed', async () => {
    show();
    fireEvent.click(screen.getByTestId('public-shares-revoke-all'));
    const confirm = () => screen.getByTestId('public-shares-revoke-all-confirm') as HTMLButtonElement;
    expect(confirm().disabled).toBe(true);
    fireEvent.change(screen.getByTestId('public-shares-revoke-all-word'), { target: { value: 'withdraw' } });
    expect(confirm().disabled).toBe(true);
    fireEvent.change(screen.getByTestId('public-shares-revoke-all-word'), { target: { value: i18n.t('admin.pipelines.shares.revokeAllWord') } });
    expect(confirm().disabled).toBe(false);
    fireEvent.click(confirm());
    await waitFor(() => expect(revokeAll).toHaveBeenCalledTimes(1));
  });

  it('marks a share of a protected cave, also of a repository it cannot see, and warns before it is opened', async () => {
    list.items[0]!.protectedCave = true;
    list.items[0]!.share!.protection = {
      caves: ['Invented cave'],
      confirmedBy: { id: 'u1', name: 'Invented Person' },
      confirmedAt: '2026-12-20T10:00:00Z',
      lapsedAt: null,
    };
    list.items[1]!.protectedCave = true;
    show();
    expect(screen.getByTestId('public-share-protected-s1').textContent).toBe(i18n.t('pipelines.share.protected.mark'));
    expect(screen.getByTestId('public-share-protected-s2')).toBeTruthy();
    expect(screen.getByTestId('pipeline-share-protected-s1').textContent).toContain('Invented Person');
    fireEvent.click(screen.getByTestId('public-share-open-s1'));
    const warning = await screen.findByTestId('public-share-open-protected');
    expect(warning.textContent).toContain('Invented cave');
    expect(warning.textContent).toContain('Invented Person');
    expect(screen.getByText(i18n.t('admin.pipelines.shares.openHelp'))).toBeTruthy();
  });

  it('names, in the list and before it is opened, a cave the files were made over and the repository left since', async () => {
    list.items[0]!.share!.heldCaves = ['Invented older cave'];
    show();
    const listed = screen.getAllByTestId('pipeline-share-held-s1').length;
    expect(listed).toBeGreaterThan(0);
    fireEvent.click(screen.getByTestId('public-share-open-s1'));
    await waitFor(() => expect(screen.getAllByTestId('pipeline-share-held-s1')).toHaveLength(listed + 1));
    expect(screen.getAllByTestId('pipeline-share-held-s1').at(-1)!.textContent).toContain('Invented older cave');
  });

  it('gives the administrator the file the share would serve: of the version it keeps, or the newest', () => {
    show();
    fireEvent.click(screen.getByTestId('public-share-download-s1-main-plan'));
    expect(downloadFile).toHaveBeenLastCalledWith('/api/v1/pipeline-projects/p1/latest/plan?target=main');
    cleanup();
    list.items[0]!.share!.version = { publication: 7, releaseNumber: 2, publishedAt: '2026-12-20T10:00:00Z', newerExists: true };
    show();
    fireEvent.click(screen.getByTestId('public-share-download-s1-main-plan'));
    expect(downloadFile).toHaveBeenLastCalledWith('/api/v1/pipeline-projects/p1/releases/2/outputs/plan?target=main');
  });
});
