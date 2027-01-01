// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { App } from 'antd';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { PipelineProject, PipelinePublication, PublishAction, PublishPreview } from '../../api/hooks.ts';
import type { PipelineReleaseScan } from '../../api/hooks/pipelineScans.ts';

/**
 * Publishing a release: the server's preview, each power the release needs asked once and unticked,
 * Publish held back until every one is ticked, and the publication followed to its end.
 */

let preview: { data?: PublishPreview; isPending: boolean; isError: boolean; error?: unknown };
const previewAsked = vi.fn();
const publish = vi.fn();
let publication: PipelinePublication | undefined;

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return {
    ...actual,
    usePublishPreview: (projectId: string, release: number, options: { targets: readonly string[] | null; rollback: boolean }) => {
      previewAsked(projectId, release, options);
      return preview;
    },
    usePublishPipelineRelease: () => ({ mutateAsync: publish, isPending: false }),
    usePipelinePublication: (_projectId: string, number: number | null) => ({ data: number != null ? publication : undefined }),
  };
});

let scans: PipelineReleaseScan[] = [];

vi.mock('../../api/hooks/pipelineScans.ts', () => ({ useReleaseScans: () => ({ data: scans }) }));

const { default: PublishDialog } = await import('./PublishDialog.tsx');

const project = { id: 'p1', name: 'Invented repository' } as PipelineProject;

function action(over: Partial<PublishAction> = {}): PublishAction {
  return {
    targetId: 'main',
    caveId: 'c1',
    caveName: null,
    outputId: 'lox',
    role: 'model',
    outcome: 'update',
    code: null,
    entityId: 'm1',
    changedByHand: false,
    changedSinceRelease: null,
    notes: null,
    stationLinksLost: null,
    readingFailed: null,
    notOnCaveDocuments: false,
    onlyForPlacers: false,
    readByFewer: false,
    ...over,
  };
}

function answer(over: Partial<PublishPreview> = {}): PublishPreview {
  return {
    releaseNumber: 5,
    live: [{ targetId: 'main', releaseNumber: 3 }],
    rollback: false,
    refusal: null,
    actions: [action()],
    caveRecord: [],
    powersAsked: [],
    ...over,
  } as PublishPreview;
}

function show(rollback = false, onClose = vi.fn(), shown: PipelineProject = project) {
  return render(
    <MemoryRouter>
      <App>
        <PublishDialog caveId="c1" project={shown} release={5} rollback={rollback} onClose={onClose} />
      </App>
    </MemoryRouter>,
  );
}

const confirm = () => screen.getByTestId('publish-confirm') as HTMLButtonElement;

/** Ticks a checkbox by its test id, wherever antd put the id: on the input or around it. */
function tick(testId: string) {
  const element = screen.getByTestId(testId);
  fireEvent.click(element.tagName === 'INPUT' ? element : within(element).getByRole('checkbox'));
}

/** Figures within what was asked for, of most of the survey. */
const near: NonNullable<PipelineReleaseScan['figures']> = {
  cellM: 0.1, stations: 40, covered: 31, nineOfTenM: 0.3, worstM: 0.4, worstStation: 'made.up.7', legs: 39, legsThrough: 0,
  placedOnStations: 0, fittedStations: 0, heightShiftM: null,
};

const scanLine = (name: string): PipelineReleaseScan => ({
  name, targetId: 'main', fromFile: true, warnOver: 0.5, warned: false, status: 'done', errorCode: null, figures: near, age: 'current',
  mayCompare: false, finishedAt: null,
  scan: {
    caveFeatureId: 'c1', caveName: 'Invented cave', caveSurveyId: 's1', scanModelId: 'm1', title: 'Invented scan', scannedAt: null,
    addedAt: '2026-06-01T00:00:00Z',
  },
});

beforeEach(async () => {
  await i18n.changeLanguage('en');
  preview = { data: answer(), isPending: false, isError: false };
  previewAsked.mockReset();
  publish.mockReset().mockResolvedValue({ number: 9 });
  publication = undefined;
  scans = [];
});
afterEach(cleanup);

describe('the publish dialog', () => {
  it('says how far the survey is from a scan that warned, and lets the release be published all the same', () => {
    const line = (name: string, over: Partial<PipelineReleaseScan>) =>
      ({ ...scanLine(name), figures: { ...near, nineOfTenM: 0.82 }, ...over });
    scans = [
      line('old', { warned: true }),
      line('old', { warned: true, fromFile: false }),
      line('low', { figures: near }),
      line('other', { warned: true, targetId: 'second' }),
      line('free', { warnOver: null, status: 'refused', errorCode: 'scan_comparison.far_apart', figures: null }),
    ];
    show();
    expect(screen.getByTestId('publish-note-scan-file-main-old').textContent).toBe(
      'Nine of ten stations are within 0.82 m of the scan “old” (31 of 40 stations have scanned rock near them), and a warning was asked for over 0.5 m. You can publish all the same.',
    );
    // The file's scan and one a person named may be called the same: a note each.
    expect(screen.getByTestId('publish-note-scan-added-main-old')).toBeTruthy();
    // Every target is published, so the second one's is said too; one within the limit and one without a limit are not.
    expect(screen.getByTestId('publish-note-scan-file-second-other')).toBeTruthy();
    expect(screen.getAllByTestId(/^publish-note-scan-/)).toHaveLength(3);
    expect(confirm().disabled).toBe(false);
  });

  it.each<[string, Partial<PipelineReleaseScan>, string]>([
    ['elsewhere', { status: 'refused', errorCode: 'scan_comparison.far_apart', figures: null }, 'They do not lie in the same place.'],
    ['at another height', { status: 'refused', errorCode: 'scan_comparison.heights_apart', figures: null }, 'more than 50 m apart in height'],
    ['shifted in height', { figures: { ...near, heightShiftM: 12 } }, 'Most stations lie about 12 m lower than the scan.'],
    ['hardly covered', { figures: { ...near, covered: 3, nineOfTenM: null } }, 'Too few stations have scanned rock near them to say it of the survey (3 of 40 stations have scanned rock near them).'],
    ['of a scan moved since', { age: 'scanMoved' }, 'Made before the scan was moved.'],
    ['refused before the scan was placed', { status: 'refused', errorCode: 'scan_comparison.not_placed', figures: null, age: 'scanMoved' }, 'may no longer hold'],
    ['not prepared', { status: 'refused', errorCode: 'scan_comparison.outline_missing', figures: null }, 'The scan is not prepared for comparing.'],
    ['broken off', { status: 'failed', errorCode: 'scan_comparison.failed', figures: null }, 'The comparison could not be made.'],
    ['waiting', { status: 'pending', figures: null }, 'It is being measured now.'],
    ['never measured', { status: null, figures: null }, 'Not measured yet.'],
    ['of no scan here', { scan: null, status: null, figures: null }, 'No such scan was found'],
  ])('says that it is not known how far a survey is when a distance was asked for: %s', (_, over, reason) => {
    scans = [{ ...scanLine('old'), ...over }];
    show();
    const note = screen.getByTestId('publish-note-scan-file-main-old').textContent;
    expect(note).toContain("It is not known whether this release's survey is within 0.5 m of the scan “old”. You can publish all the same.");
    expect(note).toContain(reason);
    expect(confirm().disabled).toBe(false);
  });

  it('asks each power once, however many outputs ask it, and holds Publish back until every one is ticked', async () => {
    preview.data = answer({
      actions: [action(), action({ outputId: '3d' }), action({ outputId: 'plan-pdf', role: 'map-sheet', outcome: 'create' })],
      powersAsked: [
        { name: 'current-model', takenFrom: null, repositoryName: null, caveProtected: false },
        { name: 'current-model', takenFrom: 'person', repositoryName: null, caveProtected: false },
        { name: 'new-map-sheet', takenFrom: null, repositoryName: null, caveProtected: false },
      ],
    });
    show();
    const powers = screen.getByTestId('publish-powers');
    expect(within(powers).getAllByTestId('publish-power-current-model')).toHaveLength(1);
    // Of the repeats, the one that takes from a person is the one shown.
    expect(screen.getByTestId('publish-power-note-current-model').textContent).toBe(i18n.t('pipelines.publish.power.currentModelFromPerson'));
    expect(confirm().disabled).toBe(true);
    tick('publish-power-current-model');
    expect(confirm().disabled).toBe(true);
    tick('publish-power-new-map-sheet');
    expect(confirm().disabled).toBe(false);
    fireEvent.click(confirm());
    await waitFor(() => expect(publish).toHaveBeenCalledTimes(1));
    expect(publish.mock.lastCall![0]).toEqual({ release: 5, targets: null, rollback: false, acknowledge: ['current-model', 'new-map-sheet'] });
  });

  it("says, under writing the cave record, that a protected cave's readers who are not shown where it is will see the figures", () => {
    preview.data = answer({ powersAsked: [{ name: 'cave-record', takenFrom: null, repositoryName: null, caveProtected: true }] });
    show();
    expect(screen.getByTestId('publish-power-note-cave-record').textContent).toBe(i18n.t('pipelines.publish.power.caveRecordProtected'));
  });

  it('says why an output is withheld, in the reader\'s words', () => {
    preview.data = answer({ actions: [action({ outcome: 'withheld', code: 'pipeline_publish.not_georeferenced', role: 'vector-layer', outputId: 'outline' })] });
    show();
    const row = screen.getByTestId('publish-action-main-outline');
    expect(row.textContent).toContain(i18n.t('pipelines.publish.outcome.withheld'));
    expect(row.textContent).toContain(i18n.t('pipelines.publishCodes.pipeline_publish.not_georeferenced'));
  });

  it("says a protected cave's plan is not added to the cave's documents, and where those who may place the cave find it", () => {
    preview.data = answer({ actions: [action({ outputId: 'plan-pdf', role: 'document', outcome: 'create', notOnCaveDocuments: true })] });
    show();
    expect(screen.getByTestId('publish-action-main-plan-pdf').textContent).toContain(
      "Not added to the cave's documents, because the cave's location is protected. People allowed to see where the cave is get it from the repository's card.",
    );
    cleanup();
    preview.data = answer({ actions: [action({ outputId: 'plan-pdf', role: 'document', outcome: 'create' })] });
    show();
    expect(screen.getByTestId('publish-action-main-plan-pdf').textContent).not.toContain("Not added to the cave's documents");
  });

  it('says before publishing who will see a layer of a repository with a protected cave, and offers it', () => {
    preview.data = answer({ actions: [action({ outputId: 'outline', role: 'vector-layer', outcome: 'create', entityId: null, onlyForPlacers: true })] });
    show();
    expect(screen.getByTestId('publish-action-main-outline').textContent).toContain(
      'Only people allowed to see exactly where every cave of this repository is will see this layer, whatever audience you give it later. For everybody else it does not exist.',
    );
    expect(confirm().disabled).toBe(false);
    cleanup();
    preview.data = answer({ actions: [action({ outputId: 'outline', role: 'vector-layer', outcome: 'create', entityId: null })] });
    show();
    expect(screen.getByTestId('publish-action-main-outline').textContent).not.toContain('will see this layer');
  });

  it.each([
    ['document', 'this document, on the cave\'s page too, whatever audience you give it later'],
    ['map-sheet', 'this map sheet, whatever audience you give it later'],
  ])('says before publishing who will see a %s that may draw a protected cave, and offers it', (role, what) => {
    preview.data = answer({ actions: [action({ outputId: 'plan-pdf', role, outcome: 'create', entityId: null, onlyForPlacers: true })] });
    show();
    expect(screen.getByTestId('publish-action-main-plan-pdf').textContent).toContain(
      `Only people allowed to see exactly where every protected cave of this repository is will see ${what}. For everybody else it does not exist.`,
    );
    expect(confirm().disabled).toBe(false);
    cleanup();
    preview.data = answer({ actions: [action({ outputId: 'plan-pdf', role, outcome: 'create', entityId: null })] });
    show();
    expect(screen.getByTestId('publish-action-main-plan-pdf').textContent).not.toContain('Only people allowed to see exactly');
  });

  it('says before publishing who will see a layer of a repository with a cave fewer people may read', () => {
    preview.data = answer({ actions: [action({ outputId: 'outline', role: 'vector-layer', outcome: 'create', entityId: null, readByFewer: true })] });
    show();
    const row = screen.getByTestId('publish-action-main-outline').textContent;
    expect(row).toContain('Only people who may read every cave of this repository will see this layer, whatever audience you give it later.');
    expect(row).not.toContain('Only people allowed to see exactly');
    expect(confirm().disabled).toBe(false);
  });

  it('shows a refusal and offers no Publish', () => {
    preview.data = answer({ refusal: 'pipeline_publish.in_progress' });
    show();
    expect(screen.getByTestId('publish-refusal').textContent).toContain(i18n.t('pipelines.publishCodes.pipeline_publish.in_progress'));
    expect(confirm().disabled).toBe(true);
  });

  it('says why the preview could not be read', () => {
    preview = { data: undefined, isPending: false, isError: true, error: new ApiError(409, 'pipeline_publish.definition_changed') };
    show();
    expect(screen.getByTestId('publish-preview-error').textContent).toContain(i18n.t('pipelines.publishCodes.pipeline_publish.definition_changed'));
  });

  it('lets fewer targets be chosen, asks again for those, and asks the powers again', async () => {
    preview.data = answer({
      live: [
        { targetId: 'main', releaseNumber: 3 },
        { targetId: 'annex', releaseNumber: null },
      ] as PublishPreview['live'],
      actions: [action(), action({ targetId: 'annex', outputId: 'lox' })],
      powersAsked: [{ name: 'current-model', takenFrom: null, repositoryName: null, caveProtected: false }],
    });
    show();
    expect(screen.getByTestId('publish-actions-main')).toBeTruthy();
    expect(screen.getByTestId('publish-actions-annex')).toBeTruthy();
    tick('publish-power-current-model');
    expect(confirm().disabled).toBe(false);
    fireEvent.click(screen.getByTestId('publish-target-annex'));
    await waitFor(() => expect(previewAsked).toHaveBeenLastCalledWith('p1', 5, { targets: ['main'], rollback: false }));
    expect(confirm().disabled).toBe(true);
    fireEvent.click(screen.getByTestId('publish-target-main'));
    expect(await screen.findByText(i18n.t('pipelines.publish.nothingChosen'))).toBeTruthy();
  });

  it('publishes a release of sources alone, which has no target to choose', async () => {
    preview.data = answer({ live: [], actions: [], powersAsked: [] });
    show();
    expect(screen.queryByTestId('publish-targets')).toBeNull();
    expect(confirm()).not.toBeDisabled();
    fireEvent.click(confirm());
    await waitFor(() => expect(publish).toHaveBeenCalledWith(expect.objectContaining({ release: 5, targets: null })));
  });

  it('follows the publication from queued to what it did', async () => {
    const { rerender } = show();
    fireEvent.click(confirm());
    expect((await screen.findByTestId('publish-progress')).textContent).toContain('Release 5 is queued for publishing');
    publication = { number: 9, releaseNumber: 5, status: 'applying', queued: false, targets: ['main'], actions: [], caveRecord: [] } as unknown as PipelinePublication;
    rerender(
      <MemoryRouter>
        <App>
          <PublishDialog caveId="c1" project={project} release={5} onClose={vi.fn()} />
        </App>
      </MemoryRouter>,
    );
    expect(screen.getByTestId('publish-progress').textContent).toContain('Publishing release 5');
    publication = { ...publication, status: 'applied', actions: [action({ outcome: 'update' })] } as PipelinePublication;
    rerender(
      <MemoryRouter>
        <App>
          <PublishDialog caveId="c1" project={project} release={5} onClose={vi.fn()} />
        </App>
      </MemoryRouter>,
    );
    expect(screen.getByTestId('publish-result').textContent).toContain(i18n.t('pipelines.publish.done', { number: 5 }));
  });

  it('says why a publication failed', async () => {
    publication = { number: 9, releaseNumber: 5, status: 'failed', errorCode: 'pipeline_publish.file_store_full', queued: false, targets: ['main'] } as unknown as PipelinePublication;
    show();
    fireEvent.click(confirm());
    expect((await screen.findByTestId('publish-failed')).textContent).toContain(i18n.t('pipelines.publishCodes.pipeline_publish.file_store_full'));
  });

  it('says a refused publication\'s reason and stays open', async () => {
    publish.mockRejectedValue(new ApiError(409, 'pipeline_publish.changed_meanwhile'));
    show();
    fireEvent.click(confirm());
    expect(await screen.findByText(i18n.t('pipelines.publishCodes.pipeline_publish.changed_meanwhile'))).toBeTruthy();
    expect(screen.getByTestId('publish-confirm')).toBeTruthy();
  });

  it('marks a rollback as one, says it switches automatic publishing off, and sends it as one', async () => {
    show(true);
    expect(screen.getByTestId('publish-dialog-title').textContent).toBe('Roll back to release 5');
    expect(screen.getByTestId('publish-rollback-warning')).toBeTruthy();
    expect(previewAsked).toHaveBeenLastCalledWith('p1', 5, { targets: null, rollback: true });
    fireEvent.click(confirm());
    await waitFor(() => expect(publish.mock.lastCall![0]).toMatchObject({ rollback: true }));
  });

  it('says that what is published is public at once while live shares follow the files, and only then', () => {
    show(false, vi.fn(), { ...project, shares: { live: 2, waiting: 0 } } as unknown as PipelineProject);
    expect(screen.getByTestId('publish-shares-line').textContent).toContain(
      '2 public shares follow these files: what you publish is public at once.',
    );
    cleanup();
    show(false, vi.fn(), { ...project, shares: { live: 3, waiting: 0, fixed: 1 } } as unknown as PipelineProject);
    expect(screen.getByTestId('publish-shares-line').textContent, 'one of the three keeps its version').toContain('2 public shares');
    cleanup();
    show(false, vi.fn(), { ...project, shares: { live: 1, waiting: 0, fixed: 1 } } as unknown as PipelineProject);
    expect(screen.queryByTestId('publish-shares-line')).toBeNull();
    cleanup();
    show(false, vi.fn(), { ...project, shares: { live: 0, waiting: 1 } } as unknown as PipelineProject);
    expect(screen.queryByTestId('publish-shares-line')).toBeNull();
    cleanup();
    show();
    expect(screen.queryByTestId('publish-shares-line')).toBeNull();
  });
});
