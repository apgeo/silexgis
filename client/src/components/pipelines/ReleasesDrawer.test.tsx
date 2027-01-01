// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import type { PipelineProject, PipelinePublication, PipelineRelease } from '../../api/hooks.ts';

/**
 * A repository's releases: which is Live, which is newest, which lost its files; each one's files;
 * Publish… for a release that is not Live, as a rollback when it is older than what is; the
 * comparison; and the publications with what each did.
 */

let releases: PipelineRelease[] = [];
let publications: PipelinePublication[] = [];
const downloadFile = vi.fn();

vi.mock('../../api/download.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/download.ts')>('../../api/download.ts');
  return { ...actual, downloadFile: (url: string) => downloadFile(url) };
});

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return {
    ...actual,
    usePipelineReleases: () => ({ data: { items: releases, page: 1, pageSize: 50, totalItems: releases.length }, isError: false }),
    usePipelineRelease: (_projectId: string, number: number) => ({
      data: {
        summary: releases.find((r) => r.number === number),
        template: null,
        definitionSource: 'project',
        publications: [],
        outputs: [{ targetId: 'main', outputId: 'lox', export: 'lox', fileName: 'cave.lox', sizeBytes: 2048, files: 1, publishTo: 'survey-model', current: true, overlay: null }],
      },
    }),
    usePipelinePublications: () => ({ data: { items: publications, page: 1, pageSize: 50, totalItems: publications.length } }),
    usePipelinePublication: (_projectId: string, number: number) => ({ data: publications.find((p) => p.number === number) }),
    usePipelineReleaseComparison: () => ({ data: undefined, isError: false, isPending: true }),
    usePipelineStages: () => ({ data: [] }),
    useMovePipelineRelease: () => ({ mutateAsync: vi.fn(), isPending: false }),
  };
});

let named: string[] = [];

vi.mock('../../api/hooks/pipelineScans.ts', () => ({
  usePipelineScans: () => ({ data: { named: named.map((name) => ({ name })), available: [], targets: [], mayEdit: false } }),
  useReleaseScans: () => ({ data: [] }),
  useCompareReleaseScan: () => ({ mutate: vi.fn(), isPending: false }),
}));

const { default: ReleasesDrawer } = await import('./ReleasesDrawer.tsx');

function release(number: number, over: Partial<PipelineRelease> = {}): PipelineRelease {
  return {
    number,
    sourceRef: 'refs/heads/main',
    commitSha: String(number).repeat(40).slice(0, 40),
    commitTime: null,
    createdAt: '2026-12-04T10:00:00Z',
    origin: 'build',
    archiveOnly: false,
    filesAvailable: true,
    liveFor: [],
    isNewest: false,
    targets: [{ targetId: 'main', lengthM: 1200, depthM: 85, georeferenced: true }],
    missing: [],
    checks: [],
    stages: [],
    runId: null,
    ...over,
  };
}

function project(over: Partial<PipelineProject> = {}): PipelineProject {
  return {
    id: 'p1',
    can: { publish: true },
    live: { releaseNumber: 3, publicationNumber: 4, publishedAt: null, uniform: true },
    targets: [{ targetId: 'main', inDefinition: true, caveId: 'c1', caveName: null, bound: false, boundCaveGone: false, liveReleaseNumber: 3, livePublicationNumber: 4 }],
    ...over,
  } as unknown as PipelineProject;
}

const onPublish = vi.fn();

function show(p = project()) {
  return render(
    <App>
      <ReleasesDrawer project={p} onPublish={onPublish} onClose={vi.fn()} />
    </App>,
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  releases = [release(5, { isNewest: true }), release(3, { liveFor: ['main'] }), release(2), release(1, { filesAvailable: false, archiveOnly: true })];
  publications = [];
  named = [];
  onPublish.mockReset();
  downloadFile.mockReset().mockResolvedValue(undefined);
});
afterEach(cleanup);

describe('the releases drawer', () => {
  it('marks the Live, the newest, the archive-only release and the one whose files are gone', () => {
    show();
    expect(screen.getByTestId('release-live-3').textContent).toBe('Live');
    expect(within(screen.getByTestId('release-row-5')).getByText('Newest')).toBeTruthy();
    const gone = screen.getByTestId('release-row-1');
    expect(within(gone).getByText('Files removed')).toBeTruthy();
    expect(within(gone).getByText('Archive only')).toBeTruthy();
    expect((screen.getByTestId('release-files-1') as HTMLButtonElement).disabled).toBe(true);
  });

  it('offers Publish… for a newer release, Roll back… for an older one, and nothing for the Live one or one without its files', () => {
    show();
    fireEvent.click(screen.getByTestId('release-publish-5'));
    expect(onPublish).toHaveBeenLastCalledWith(5, false);
    expect(screen.getByTestId('release-publish-2').textContent).toBe('Roll back…');
    fireEvent.click(screen.getByTestId('release-publish-2'));
    expect(onPublish).toHaveBeenLastCalledWith(2, true);
    expect(screen.queryByTestId('release-publish-3')).toBeNull();
    expect(screen.queryByTestId('release-publish-1')).toBeNull();
  });

  it("opens a release's scans, and offers none where the repository names none or the release holds no survey", async () => {
    show();
    expect(screen.queryByTestId('release-scans-5')).toBeNull();
    cleanup();
    named = ['old'];
    show();
    expect(screen.queryByTestId('release-scans-1')).toBeNull();
    fireEvent.click(screen.getByTestId('release-scans-5'));
    expect(await screen.findByText('Release 5 and the scans')).toBeTruthy();
  });

  it('marks a release of sources alone Live when the link says it is, and offers no publishing of it', () => {
    releases = [release(2, { isNewest: true, archiveOnly: true, targets: [] }), release(1, { archiveOnly: true, targets: [] })];
    show(project({ targets: [], live: { releaseNumber: 2, publicationNumber: 3, publishedAt: null, uniform: true } } as Partial<PipelineProject>));
    expect(screen.getByTestId('release-live-2').textContent).toBe('Live');
    expect(screen.queryByTestId('release-publish-2')).toBeNull();
    expect(screen.queryByTestId('release-live-1')).toBeNull();
    expect(screen.getByTestId('release-publish-1').textContent).toBe('Roll back…');
  });

  it('marks a release its checks hold back, and shows nothing of one that passed', async () => {
    const check = { check: 'quality.therion-log', targetId: 'main', reason: null, holdsBack: false };
    releases = [
      release(5, { checks: [{ ...check, outcome: 'failed', holdsBack: true, findings: [{ kind: 'errors', level: 'fail', found: 2, limit: 0 }] }] }),
      release(4, { checks: [{ ...check, outcome: 'passed', findings: [] }] }),
    ];
    show();
    expect(screen.queryByTestId('release-checks-4')).toBeNull();
    fireEvent.click(screen.getByTestId('release-checks-5'));
    expect((await screen.findByTestId('build-checks')).textContent).toContain('Errors: 2 (at most 0 allowed)');
  });

  it('offers no publishing to somebody who may not publish', () => {
    show(project({ can: { publish: false } } as Partial<PipelineProject>));
    expect(screen.queryByTestId('release-publish-5')).toBeNull();
  });

  it("lists a release's files and downloads one with the account's token", async () => {
    show();
    fireEvent.click(screen.getByTestId('release-files-5'));
    fireEvent.click(await screen.findByTestId('release-file-main-lox'));
    await waitFor(() => expect(downloadFile).toHaveBeenCalledWith('/api/v1/pipeline-projects/p1/releases/5/outputs/lox?target=main'));
  });

  it('opens the comparison of a release with another', async () => {
    show();
    fireEvent.click(screen.getByTestId('release-compare-5'));
    expect(await screen.findByTestId('release-compare')).toBeTruthy();
  });

  it('lists the publications, and opens one to what it did and why an output was withheld', async () => {
    publications = [
      {
        number: 4,
        releaseNumber: 3,
        previousReleaseNumber: 2,
        kind: 'rollback',
        mode: 'manual',
        status: 'applied',
        queued: false,
        errorCode: null,
        publishedBy: { id: 'u5', name: 'Invented Publisher' },
        startedAt: '2026-12-03T10:00:00Z',
        finishedAt: '2026-12-03T10:00:05Z',
        targets: ['main'],
        acknowledged: [],
        caveRecord: [],
        actions: [
          { targetId: 'main', caveId: 'c1', caveName: null, outputId: 'outline', role: 'vector-layer', outcome: 'withheld', code: 'pipeline_publish.not_georeferenced', entityId: null, changedByHand: false, changedSinceRelease: null, notes: null, stationLinksLost: null, readingFailed: null, notOnCaveDocuments: false, onlyForPlacers: false, readByFewer: false },
        ],
      },
    ];
    show();
    fireEvent.click(screen.getByTestId('releases-publications-tab'));
    const table = await screen.findByTestId('publications-table');
    expect(within(table).getByText('Invented Publisher')).toBeTruthy();
    expect(within(table).getByText(i18n.t('pipelines.releases.kinds.rollback'))).toBeTruthy();
    fireEvent.click(within(table).getByRole('button', { name: /expand row/i }));
    expect((await screen.findByTestId('publication-result-4')).textContent).toContain(i18n.t('pipelines.publishCodes.pipeline_publish.not_georeferenced'));
    expect(screen.queryByTestId('publication-tag'), 'none for a repository that gets no tags').toBeNull();
  });

  it.each([
    [{ name: 'silexgis/live/0123abcd/00004', writtenAt: '2026-12-03T10:01:00Z', errorCode: null }, 'Tag in the repository: silexgis/live/0123abcd/00004'],
    [{ name: 'silexgis/live/0123abcd/00004', writtenAt: null, errorCode: null }, 'Its tag is being written into the repository.'],
    [
      { name: 'silexgis/live/0123abcd/00004', writtenAt: null, errorCode: 'pipeline_publish.tag_retrying' },
      'Its tag could not be written into the repository yet. It is tried again.',
    ],
  ])('says what became of the tag a publication leaves in its repository', async (tag, said) => {
    publications = [
      { number: 4, releaseNumber: 3, kind: 'publish', mode: 'manual', status: 'applied', targets: ['main'], acknowledged: [], tag } as unknown as PipelinePublication,
    ];
    show();
    fireEvent.click(screen.getByTestId('releases-publications-tab'));
    expect((await screen.findByTestId('publication-tag')).textContent).toBe(said);
    expect(screen.getByTestId('publications-table').textContent).toContain('Applied');
  });
});
