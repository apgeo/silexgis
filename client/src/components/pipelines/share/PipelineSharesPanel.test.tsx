// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, render, screen } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../../i18n';
import en from '../../../i18n/locales/en.json';
import ro from '../../../i18n/locales/ro.json';
import type { PipelineProject } from '../../../api/hooks.ts';
import type { PipelineShare, PipelineShares } from '../../../api/hooks/pipelineShares.ts';

/**
 * The shares on a repository's card: shown only where the server shares, to whom it concerns; each
 * share's state with what brings it back; the address only where the server gave it.
 */

let list: PipelineShares | undefined;

vi.mock('../../../api/hooks/pipelineShares.ts', async () => {
  const actual = await vi.importActual<typeof import('../../../api/hooks/pipelineShares.ts')>('../../../api/hooks/pipelineShares.ts');
  return {
    ...actual,
    usePipelineShares: () => ({ data: list, isPending: false, isError: false }),
    useWithdrawPipelineShare: () => ({ mutateAsync: vi.fn(), isPending: false }),
  };
});

const { default: PipelineSharesPanel } = await import('./PipelineSharesPanel.tsx');

function project(can: { share: boolean; manageShares: boolean }, shares: { live: number; waiting: number; fixed?: number } | null): PipelineProject {
  return { id: 'p1', can, shares } as unknown as PipelineProject;
}

function share(over: Partial<PipelineShare>): PipelineShare {
  return {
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
    state: 'open',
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
    ...over,
  };
}

function show(p: PipelineProject) {
  return render(
    <App>
      <PipelineSharesPanel caveId="c1" project={p} />
    </App>,
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  list = undefined;
});
afterEach(cleanup);

describe("a repository's public shares", () => {
  it('is not shown where the server does not share', () => {
    const { container } = show(project({ share: true, manageShares: true }, null));
    expect(container.textContent).toBe('');
  });

  it('tells somebody who may not manage them only how many exist, and nothing when there are none', () => {
    show(project({ share: false, manageShares: false }, { live: 2, waiting: 0 }));
    expect(screen.getByTestId('pipeline-shares-count-p1').textContent).toBe(i18n.t('pipelines.share.exists', { count: 2 }));
    cleanup();
    const { container } = show(project({ share: false, manageShares: false }, { live: 0, waiting: 0 }));
    expect(container.textContent).toBe('');
  });

  it("shows each share's state with what brings it back, and offers to confirm one whose caves changed", () => {
    list = {
      count: 2,
      cannotShare: null,
      shares: [
        share({ id: 's1', state: 'closedCavesChanged' }),
        share({ id: 's2', state: 'waitingForAdministrator', address: 'https://silex.example/p/builds/t' }),
      ],
    };
    show(project({ share: true, manageShares: true }, { live: 2, waiting: 1 }));
    expect(screen.getByTestId('pipeline-share-state-s1').textContent).toBe(i18n.t('pipelines.share.state.closedCavesChanged'));
    expect(screen.getByText(i18n.t('pipelines.share.remedy.closedCavesChanged'))).toBeTruthy();
    expect(screen.getByTestId('pipeline-share-edit-s1').textContent).toBe(i18n.t('pipelines.share.confirmAgain'));
    expect(screen.getByTestId('pipeline-share-edit-s2').textContent).toBe(i18n.t('pipelines.share.edit'));
    expect(screen.queryByTestId('pipeline-share-copy-s1')).toBeNull();
    expect(screen.getByTestId('pipeline-share-copy-s2')).toBeTruthy();
  });

  it('marks a share of a protected cave with who confirmed it, offers to confirm one that lapsed, and shows a version kept', () => {
    list = {
      count: 2,
      cannotShare: null,
      shares: [
        share({
          id: 's1',
          state: 'closedConfirmationLapsed',
          protection: {
            caves: ['Invented cave'],
            confirmedBy: { id: 'u1', name: 'Invented Person' },
            confirmedAt: '2026-12-20T10:00:00Z',
            lapsedAt: '2026-12-21T10:00:00Z',
          },
        }),
        share({ id: 's2', version: { publication: 4, releaseNumber: 2, publishedAt: '2026-12-20T10:00:00Z', newerExists: true } }),
      ],
    };
    show(project({ share: true, manageShares: true }, { live: 2, waiting: 0, fixed: 1 }));
    const mark = screen.getByTestId('pipeline-share-protected-s1').textContent ?? '';
    expect(mark).toContain(i18n.t('pipelines.share.protected.mark'));
    expect(mark).toContain('Invented Person');
    expect(mark).toContain(i18n.t('pipelines.share.protected.lapsed', { date: new Date('2026-12-21T10:00:00Z').toLocaleDateString('en') }));
    expect(screen.getByTestId('pipeline-share-edit-s1').textContent).toBe(i18n.t('pipelines.share.confirmAgain'));
    expect(screen.queryByTestId('pipeline-share-protected-s2')).toBeNull();
    expect(screen.getByTestId('pipeline-share-version-s2').textContent).toContain(i18n.t('pipelines.share.versionNewer'));
  });

  it('names the caves its files were made over beside its own, and says of one that cannot be seen only that there is one', () => {
    list = {
      count: 3,
      cannotShare: null,
      shares: [
        share({ id: 's1', heldCaves: ['Invented older cave'] }),
        share({ id: 's2', caveWithheld: true, state: 'closed' }),
        share({ id: 's3' }),
      ],
    };
    show(project({ share: true, manageShares: true }, { live: 3, waiting: 0 }));
    expect(screen.getByTestId('pipeline-share-held-s1').textContent).toBe(i18n.t('pipelines.share.heldMark', { caves: 'Invented older cave' }));
    expect(screen.getByTestId('pipeline-share-held-s2').textContent).toBe(i18n.t('pipelines.share.withheldMark'));
    expect(screen.getByTestId('pipeline-share-state-s2').textContent).toBe(i18n.t('pipelines.share.state.closed'));
    expect(screen.queryByTestId('pipeline-share-held-s3')).toBeNull();
  });

  it('says why somebody who manages the shares may not make one, in the refusal’s own sentence', () => {
    list = { count: 0, cannotShare: 'pipeline_share.cave_protected', shares: [] };
    show(project({ share: false, manageShares: true }, { live: 0, waiting: 0 }));
    expect(screen.queryByTestId('pipeline-share-make-p1')).toBeNull();
    expect(screen.getByTestId('pipeline-shares-cannot-p1').textContent).toContain(i18n.t('pipelines.share.refusals.cave_protected'));
  });

  it('marks a file replaced by hand and offers nothing on a withdrawn share', () => {
    list = {
      count: 1,
      cannotShare: null,
      shares: [
        share({
          id: 's3',
          state: 'withdrawn',
          items: [
            { slug: 'main-plan', label: null, targetId: 'main', outputId: 'plan', state: 'changedByHand', fileName: null, sizeBytes: null, releaseNumber: null, sha256: null },
          ],
        }),
      ],
    };
    show(project({ share: true, manageShares: true }, { live: 0, waiting: 0 }));
    expect(screen.getByText(/Replaced or deleted by hand/)).toBeTruthy();
    expect(screen.queryByTestId('pipeline-share-withdraw-s3')).toBeNull();
    expect(screen.queryByTestId('pipeline-share-edit-s3')).toBeNull();
  });

  it('marks an open share whose file was published, or whose words changed, since a full administrator looked', () => {
    list = {
      count: 2,
      cannotShare: null,
      shares: [
        share({ id: 's4', publishedSinceOpenedAt: '2026-12-21T09:00:00Z', changedSinceOpenedAt: '2026-12-22T09:00:00Z' }),
        share({ id: 's5' }),
      ],
    };
    show(project({ share: true, manageShares: true }, { live: 2, waiting: 0 }));
    expect(screen.getByTestId('pipeline-share-state-s4').textContent).toBe(i18n.t('pipelines.share.state.open'));
    expect(screen.getByTestId('pipeline-share-mark-published-s4').textContent).toBe(
      i18n.t('pipelines.share.marks.published', { date: new Date('2026-12-21T09:00:00Z').toLocaleDateString() }),
    );
    expect(screen.getByTestId('pipeline-share-mark-changed-s4')).toBeTruthy();
    expect(screen.queryByTestId('pipeline-share-marks-s5')).toBeNull();
  });

  it('names every state and item state the server answers, and every remedy it shows, in both locales', () => {
    const states = ['open', 'waitingForAdministrator', 'withdrawn', 'ended', 'closedProtected', 'closedConfirmationLapsed', 'closedCaveGone', 'closedCavesChanged', 'closedAutomatic', 'closed', 'switchedOff', 'empty'];
    const items = ['resolves', 'notPublished', 'notShareable', 'changedByHand'];
    const remedies = ['waitingForAdministrator', 'empty', 'closedProtected', 'closedConfirmationLapsed', 'closedCaveGone', 'closedCavesChanged', 'closedAutomatic', 'closed'];
    for (const locale of [en, ro]) {
      expect(Object.keys(locale.pipelines.share.state).sort()).toEqual([...states].sort());
      expect(Object.keys(locale.pipelines.share.item).filter((key) => key !== 'latest').sort()).toEqual([...items].sort());
      expect(Object.keys(locale.pipelines.share.remedy).sort()).toEqual([...remedies].sort());
    }
  });
});
