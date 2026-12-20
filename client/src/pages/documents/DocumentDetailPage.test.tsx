// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import { ApiError } from '../../api/client.ts';

const documentTypes = [
  { id: 1, code: 'survey_report', name: 'Survey report', description: null, sortOrder: 10,
    metadataSchemaVersion: 1, metadataSchema: null },
];

const cabinets = [
  { id: 'cab-1', parentId: null, name: 'Club archive', description: null,
    ancestorIds: ['cab-1'], documentCount: 2 },
  { id: 'cab-2', parentId: 'cab-1', name: '1987', description: null,
    ancestorIds: ['cab-1', 'cab-2'], documentCount: 1 },
  { id: 'cab-3', parentId: null, name: 'Peștera X', description: null,
    ancestorIds: ['cab-3'], documentCount: 0 },
];

let doc = {
  id: 'doc-1',
  title: 'Ridicare topografică',
  documentTypeId: 1 as number | null,
  documentTypeCode: 'survey_report',
  metadata: null,
  metadataSchemaVersion: 1,
  visibility: 'private',
  cavingGroupId: null,
  cabinetIds: ['cab-2'],
  currentFileId: 'file-1',
  currentVersionNumber: 2,
  mimeType: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
  sizeBytes: 3 * 1024 * 1024,
  kind: 'document',
  pageCount: 42,
  textExtraction: 'extracted',
  language: 'ro' as string | null,
  author: 'A. Speolog',
  producer: null,
  contentCreatedAt: null,
  contentModifiedAt: null,
  durationSeconds: null,
  codec: null,
  createdAt: '2026-01-02T10:00:00Z',
  updatedAt: '2026-02-03T11:00:00Z',
};

let fileInfo = {
  id: 'file-1',
  documentId: 'doc-1',
  originalName: 'ridicare.docx',
  mimeType: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
  sizeBytes: 3 * 1024 * 1024,
  sha256: 'abc',
  kind: 'document',
  versionNumber: 2,
  documentDate: null,
  createdAt: '2026-01-02T10:00:00Z',
  contentUrl: '/api/v1/files/file-1/content?token=full',
  thumbnailUrl: null as string | null,
  mayDownloadOriginal: true,
  // The server names the file whose pages are drawn and how many there are. An office
  // document has no pages of its own, so this is the portable copy something made of it —
  // which is why the strip below is what draws it.
  pagesUrl: '/api/v1/files/file-2/content?token=full' as string | null,
  pageCount: 42 as number | null,
  conversion: 'converted',
};

// Tests reassign the fixtures above to describe their case; each starts again from these.
const firstDoc = doc;
const firstFileInfo = fileInfo;

let rights = 'read, write';
let documentFailed = false;
let retentionDays: number | null | undefined = 30;
const deleteSpy = vi.fn();

// One link naming this document and a cave, so the page's own links section has something
// to render. The section itself is exercised by its own tests; here it only has to prove
// that this page carries it.
const links = [
  {
    id: 'l1',
    shortCode: 'Ab3xY9Zq',
    relationType: {
      id: 1, code: 'documents', name: 'Documents', description: null, sortOrder: 40,
      directed: true, inverseName: 'Documented by', seeded: true,
    },
    description: null,
    createdBy: 'someone-else',
    createdAt: '2026-02-03T11:00:00Z',
    updatedAt: '2026-02-03T11:00:00Z',
    members: [
      { id: 'm1', targetType: 'document', targetId: 'doc-1', isMain: true, sortOrder: 0,
        note: null, anchorKind: 'whole', anchor: null, anchorFileId: null, anchorState: 'exact',
        display: { title: 'Ridicare topografică', subtitle: null, route: null, thumbnailUrl: null } },
      { id: 'm2', targetType: 'feature', targetId: 'f1', isMain: false, sortOrder: 1,
        note: null, anchorKind: 'whole', anchor: null, anchorFileId: null, anchorState: 'exact',
        display: { title: 'Peștera Demo Mare', subtitle: null, route: '/caves/f1', thumbnailUrl: null } },
    ],
  },
];

// Which repository writes the document, as the slot question answers it.
let slotByEntity: { projectName: string; lastRelease: number | null } | null = null;

vi.mock('../../api/hooks.ts', () => ({
  usePipelineSlotByEntity: () => ({ data: slotByEntity }),
  useDocument: () =>
    documentFailed
      ? { data: undefined, isPending: false, isError: true }
      : { data: doc, isPending: false, isError: false },
  useDocumentConfig: () =>
    retentionDays === undefined
      ? { data: undefined, isLoading: true }
      : { data: { deletedRetentionDays: retentionDays }, isLoading: false },
  useDeleteDocument: () => ({ mutateAsync: deleteSpy, isPending: false }),
  useFile: () => ({ data: fileInfo }),
  // Refetching the file once its text has been read is the query cache's business, and it has
  // its own test; here the page only has to survive calling it.
  useRefreshFileWhenTextRead: () => undefined,
  useDocumentTypes: () => ({ data: documentTypes }),
  useCabinets: () => ({ data: cabinets }),
  useCan: (_domain: string, action: string) =>
    rights.split(',').map((a) => a.trim()).includes(action),
  useResLinksForTarget: () => ({ data: { items: links, page: 1, pageSize: 200, totalItems: 1 } }),
  useDeleteResLink: () => ({ mutateAsync: vi.fn(), isPending: false }),
  useMe: () => ({ data: { id: 'me' } }),
  useMyPermissionGroups: () => ({ data: [] }),
}));

// The properties panel and the version chain are exercised by their own tests; here they
// only need to say whether the page offered them.
vi.mock('../../components/attachments/DocumentMetadata.tsx', () => ({
  default: ({ labelled }: { labelled?: boolean }) => (
    <>
      <div>document-properties</div>
      {labelled && <div>properties-labelled</div>}
    </>
  ),
}));
// The discussion has its own tests; here it is only expected to be on the page.
vi.mock('../../components/documents/DocumentComments.tsx', () => ({
  default: () => <div>document-comments</div>,
}));
vi.mock('../../components/attachments/FileVersions.tsx', () => ({
  default: ({ canEdit, labelled }: { canEdit: boolean; labelled?: boolean }) => (
    <>
      <div>{canEdit ? 'versions-editable' : 'versions-readonly'}</div>
      {labelled && <div>versions-labelled</div>}
    </>
  ),
}));

let mobile = false;
vi.mock('../../hooks/useIsMobile.ts', () => ({ useIsMobile: () => mobile }));

const { default: DocumentDetailPage } = await import('./DocumentDetailPage.tsx');

afterEach(cleanup);

function CabinetsStandIn() {
  return <div data-testid="cabinets-page">{useLocation().search}</div>;
}

function renderPage() {
  return render(
    <MemoryRouter initialEntries={['/documents/doc-1']}>
      <App>
        <Routes>
          <Route path="/documents/:id" element={<DocumentDetailPage />} />
          <Route path="/cabinets" element={<CabinetsStandIn />} />
          <Route path="/documents/deleted" element={<div data-testid="deleted-page" />} />
        </Routes>
      </App>
    </MemoryRouter>,
  );
}

/** Every sentence the page can say about the reading — one of them, and only one, per state. */
const textSentences = [
  'This document has no text layer: it is pictures of pages, so there are no words in it to read.',
  'Reading the text…',
  'Searchable text extracted.',
  'The text could not be read.',
  "Nothing here can read this format's text yet.",
  'This kind of file holds no text to read.',
];

/**
 * The component library complains, once per distinct complaint and only outside production,
 * when a page asks it for something it cannot draw as written. Those complaints are the only
 * warning that a layout is not the one in the source, and they are silent in the browser
 * unless somebody has the console open — so every test here watches for them.
 *
 * It is written across the whole file rather than as one case because the library says each
 * thing once per process: a complaint raised by the first render is gone by the time a later
 * case could look for it, so the case that would look for it would pass on a broken page.
 *
 * What it caught: the block of facts at the top asks for three columns and gives the two long
 * entries at the bottom the width of all three. How many short facts precede them varies — the
 * author line is only drawn when the file names one — so those long entries can begin partway
 * along a row, and are then silently squeezed into what is left of it instead of taking a line.
 *
 * The watch calls through to the console rather than replacing it: a watch that swallowed every
 * other line would also hide React's warnings and the page's own logged failures from the setup
 * file's console-error record, so this file would read as clean whatever it provoked.
 */
let antdComplaints: string[] = [];

beforeEach(() => {
  antdComplaints = [];
  documentFailed = false;
  retentionDays = 30;
  deleteSpy.mockReset().mockResolvedValue(undefined);
  doc = firstDoc;
  fileInfo = firstFileInfo;
  rights = 'read, write';
  mobile = false;
  vi.spyOn(console, 'error');
});

afterEach(() => {
  for (const args of vi.mocked(console.error).mock.calls) {
    const first = String(args[0] ?? '');
    if (first.includes('[antd:')) {
      antdComplaints.push(first);
    }
  }
  const complaints = antdComplaints;
  vi.mocked(console.error).mockRestore();
  expect(complaints).toEqual([]);
});

describe('DocumentDetailPage', () => {
  it('says which repository writes the document, and nothing where none does', async () => {
    slotByEntity = { projectName: 'Survey repository', lastRelease: null };
    try {
      renderPage();
      expect((await screen.findByTestId('written-by-repository')).textContent).toContain('Written by the repository Survey repository');
      expect(screen.getByTestId('written-by-repository').textContent).not.toContain('release');
    } finally {
      slotByEntity = null;
    }
    cleanup();
    renderPage();
    await screen.findByRole('navigation');
    expect(screen.queryByTestId('written-by-repository')).toBeNull();
  });

  it('leads back through the cabinet it is filed in, not only to the top of the tree', async () => {
    renderPage();
    const crumbs = (await screen.findByRole('navigation')).closest('.ant-breadcrumb') as HTMLElement;
    expect(crumbs).toHaveTextContent(/Cabinets.*Club archive.*1987.*Ridicare topografică/);
    fireEvent.click(within(crumbs).getByText('1987'));
    expect(await screen.findByTestId('cabinets-page')).toHaveTextContent('?cabinet=cab-2');
  });

  it('offers a delete to a writer, says what it does, and leaves for the cabinets once it is done', async () => {
    rights = 'read, write';
    renderPage();

    fireEvent.click(screen.getByTestId('document-delete'));
    expect(deleteSpy).not.toHaveBeenCalled();

    const dialog = await screen.findByRole('tooltip');
    expect(within(dialog).getByText('Delete this document?')).toBeInTheDocument();
    expect(within(dialog).getByText(/can be restored from Deleted documents for 30 days/)).toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole('button', { name: 'OK' }));

    await waitFor(() => expect(deleteSpy).toHaveBeenCalledWith('doc-1'));
    expect(await screen.findByTestId('cabinets-page')).toBeInTheDocument();
  });

  it.each([
    ['a reader who may not delete it', new ApiError(403, undefined), 'You may not delete that document.'],
    ['a document something is built on', new ApiError(409, 'document.in_use'), /is built on this document\. Remove that first\./],
    ['a failed server', new ApiError(500, undefined), 'The operation failed. Please try again.'],
    ['no answer at all', new TypeError('Failed to fetch'), 'The operation failed. Please try again.'],
  ])('says why a delete was refused for %s, and stays on the document', async (_, error, sentence) => {
    deleteSpy.mockReset().mockRejectedValue(error);
    renderPage();

    fireEvent.click(screen.getByTestId('document-delete'));
    const dialog = await screen.findByRole('tooltip');
    fireEvent.click(within(dialog).getByRole('button', { name: 'OK' }));

    expect(await screen.findByText(sentence)).toBeInTheDocument();
    expect(deleteSpy).toHaveBeenCalledWith('doc-1');
    // The router commits a move as a transition, on the scheduler's next task rather than with
    // the render that drew the message; let that task run before saying no move happened.
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 0));
    });
    expect(screen.queryByTestId('cabinets-page')).toBeNull();
    expect(screen.getByTestId('document-delete')).toBeInTheDocument();
  });

  it('says a deleted document is kept where the installation sets no window', async () => {
    rights = 'read, write';
    retentionDays = null;
    renderPage();

    fireEvent.click(screen.getByTestId('document-delete'));
    const dialog = await screen.findByRole('tooltip');
    expect(within(dialog).getByText(/can be restored from Deleted documents\./)).toBeInTheDocument();
  });

  it('does not offer a delete before the installation has said what it does, or to a reader', () => {
    rights = 'read, write';
    retentionDays = undefined;
    renderPage();
    expect(screen.getByTestId('document-delete')).toBeDisabled();
    cleanup();

    retentionDays = 30;
    rights = 'read';
    renderPage();
    expect(screen.queryByTestId('document-delete')).not.toBeInTheDocument();
  });

  it('points somebody who may edit from a document that is not there to the deleted ones', () => {
    documentFailed = true;
    rights = 'read, write';
    renderPage();
    fireEvent.click(screen.getByTestId('document-not-found-deleted'));
    expect(screen.getByTestId('deleted-page')).toBeInTheDocument();
    cleanup();

    rights = 'read';
    renderPage();
    expect(screen.queryByTestId('document-not-found-deleted')).not.toBeInTheDocument();
  });

  it('names the properties and versions buttons on a wide screen, and keeps them as icons on a phone', async () => {
    rights = 'read, write';
    mobile = false;
    renderPage();
    expect(await screen.findByText('properties-labelled')).toBeInTheDocument();
    expect(screen.getByText('versions-labelled')).toBeInTheDocument();
    cleanup();

    mobile = true;
    renderPage();
    expect(await screen.findByText('document-properties')).toBeInTheDocument();
    expect(screen.queryByText('properties-labelled')).toBeNull();
    expect(screen.queryByText('versions-labelled')).toBeNull();
    mobile = false;
  });

  it('keeps the way back to the cabinets on the page of a document that is not there', () => {
    documentFailed = true;
    rights = 'read';
    renderPage();
    const crumbs = screen.getByRole('navigation').closest('.ant-breadcrumb') as HTMLElement;
    fireEvent.click(within(crumbs).getByText('Cabinets'));
    expect(screen.getByTestId('cabinets-page')).toBeInTheDocument();
  });

  it('lays the block of facts out in whole rows, whether or not the file names an author', () => {
    rights = 'read';
    // Both counts of short facts, because the row the long entries start on depends on it and
    // only one of the two would have shown the squeeze.
    for (const author of ['A. Speolog', null]) {
      doc = { ...doc, author: author as string };
      renderPage();
      expect(screen.getByText('Last changed')).toBeInTheDocument();
      cleanup();
    }
    doc = { ...doc, author: 'A. Speolog' };
  });

  it('gives a document its own page: what it is, where it is filed, and what came of reading it', () => {
    rights = 'read, write';
    renderPage();

    expect(screen.getByRole('heading', { name: 'Ridicare topografică' })).toBeInTheDocument();
    expect(screen.getByText('Survey report')).toBeInTheDocument();
    expect(
      screen.getByText('application/vnd.openxmlformats-officedocument.wordprocessingml.document'),
    ).toBeInTheDocument();
    expect(screen.getByText('3 MB')).toBeInTheDocument();

    // The whole path, because a shelf named "1987" sits under many archives.
    expect(screen.getByText('Club archive / 1987')).toBeInTheDocument();

    // Exactly one of the six sentences, and it is the true one.
    expect(screen.getByText('Searchable text extracted.')).toBeInTheDocument();
    for (const sentence of textSentences.filter((s) => s !== 'Searchable text extracted.')) {
      expect(screen.queryByText(sentence)).not.toBeInTheDocument();
    }

    // The document itself is on the page, drawn a page at a time from pictures the server
    // makes — not the stored file, which is a separate question with a separate answer.
    const drawn = screen.getAllByRole('img').map((image) => image.getAttribute('src') ?? '');
    expect(drawn.some((src) => src.includes('/pages/1/render'))).toBe(true);
    expect(drawn.some((src) => src.includes('/content'))).toBe(false);

    // Downloading is still on offer — it has stopped being the only thing on offer.
    for (const download of screen.getAllByRole('link', { name: /Download/ })) {
      expect(download).toHaveAttribute('href', '/api/v1/files/file-1/content?token=full');
    }
  });

  it('offers the properties panel to a writer and withholds it from a reader who cannot write', () => {
    rights = 'read, write';
    renderPage();
    expect(screen.getByText('document-properties')).toBeInTheDocument();
    expect(screen.getByText('versions-editable')).toBeInTheDocument();
    cleanup();

    // The same page, same document, one right fewer: the control the previous assertion
    // used is gone rather than present-and-refused.
    rights = 'read';
    renderPage();
    expect(screen.queryByText('document-properties')).not.toBeInTheDocument();
    expect(screen.getByText('versions-readonly')).toBeInTheDocument();
    // Reading is untouched by not being able to write.
    expect(screen.getByRole('heading', { name: 'Ridicare topografică' })).toBeInTheDocument();
  });

  it('carries the document\'s links as a section of its own, for a reader who cannot write', () => {
    // The properties panel is write-gated and is the other place these links appear; with
    // that right withheld, the section on the page is the only one left — which is exactly
    // the reader this assertion is about.
    rights = 'read';
    renderPage();

    expect(screen.queryByText('document-properties')).not.toBeInTheDocument();
    expect(screen.getByText('Linked items (1)')).toBeInTheDocument();
    // The other end is named and reachable; the document itself is not repeated as a chip
    // on its own page.
    expect(screen.getByRole('link', { name: /Peștera Demo Mare/ })).toHaveAttribute(
      'href',
      '/caves/f1',
    );
    expect(screen.getByText('Documented by')).toBeInTheDocument();
  });

  it('shows a photo from a rendering, and never the original, when the caller may not place it', () => {
    rights = 'read';
    const photo = { ...doc, mimeType: 'image/jpeg', kind: 'image', textExtraction: 'notApplicable' };
    const entitled = {
      ...fileInfo,
      originalName: 'intrare.jpg',
      mimeType: 'image/jpeg',
      kind: 'image',
      thumbnailUrl: '/api/v1/files/file-1/thumbnail?size=480&token=full',
      mayDownloadOriginal: true,
      // A picture is not paged, whatever else it is.
      pagesUrl: null,
      pageCount: 1,
    };

    doc = photo;
    fileInfo = entitled;
    renderPage();
    // Someone who may place what the photo shows sees the stored bytes and may take them.
    expect(screen.getByRole('img', { name: 'intrare.jpg' })).toHaveAttribute(
      'src',
      '/api/v1/files/file-1/content?token=full',
    );
    expect(screen.getByRole('link', { name: /Download/ })).toBeInTheDocument();
    cleanup();

    // The same photo of the same protected cave, to someone holding no right to place it:
    // the token it is given reaches renderings only, so the original is not fetched to
    // display it either, and the control that would fetch it is gone rather than broken.
    fileInfo = {
      ...entitled,
      contentUrl: '/api/v1/files/file-1/content?token=derivatives',
      thumbnailUrl: '/api/v1/files/file-1/thumbnail?size=480&token=derivatives',
      mayDownloadOriginal: false,
    };
    renderPage();
    const shown = screen.getByRole('img', { name: 'intrare.jpg' });
    expect(shown.getAttribute('src')).toContain('size=1200');
    expect(shown.getAttribute('src')).not.toContain('/content');
    expect(screen.queryByRole('link', { name: /Download/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Download/ })).toBeDisabled();
    expect(
      screen.getByText(
        'You may not download the original of this photo: it records where it was taken,'
          + ' and you do not have the right to place what it shows.',
      ),
    ).toBeInTheDocument();
  });

  /**
   * A portable document the caller may have the bytes of is laid out in the browser instead of
   * being shown as pictures of its pages, so its words are text: selectable, copyable, findable
   * with the browser's own search and reachable by a screen reader.
   *
   * What is asserted here is the choice, not the rendering — laying a PDF out needs a canvas
   * and a worker, neither of which exists under this test's DOM. The rendering itself is driven
   * in a real browser by the end-to-end suite, which is the only place it can be.
   */
  it('reads a portable document in the browser rather than as pictures of its pages', () => {
    rights = 'read';
    doc = { ...doc, mimeType: 'application/pdf', kind: 'document', textExtraction: 'extracted' };
    fileInfo = {
      ...fileInfo,
      originalName: 'ridicare.pdf',
      mimeType: 'application/pdf',
      kind: 'document',
      mayDownloadOriginal: true,
      pagesUrl: '/api/v1/files/file-1/content?token=full',
      conversion: 'notApplicable',
    };
    renderPage();

    expect(
      screen.getByText('Select text on the page to copy it, or to point a link at the passage.'),
    ).toBeInTheDocument();
    // And nothing asked the server to draw the page, which is the half that would otherwise
    // pass unnoticed: both viewers show a page, only one of them shows words.
    const drawn = screen.getAllByRole('img').map((image) => image.getAttribute('src') ?? '');
    expect(drawn.some((src) => src.includes('/pages/1/render'))).toBe(false);
  });

  it('reads on a phone: the same controls, named rather than revealed, and nothing that needs a hover', () => {
    rights = 'read';
    // Spelled out rather than inherited: these fixtures are module-level and every test before
    // this one may have moved them, and which viewer is chosen is decided from exactly these
    // fields — the strip is what this test is about.
    const office = 'application/vnd.openxmlformats-officedocument.wordprocessingml.document';
    doc = { ...doc, mimeType: office, kind: 'document', textExtraction: 'extracted' };
    fileInfo = {
      ...fileInfo,
      originalName: 'ridicare.docx',
      mimeType: office,
      kind: 'document',
      contentUrl: '/api/v1/files/file-1/content?token=full',
      thumbnailUrl: null,
      mayDownloadOriginal: true,
      pagesUrl: '/api/v1/files/file-2/content?token=full',
      pageCount: 42,
      conversion: 'converted',
    };

    for (const narrow of [false, true]) {
      mobile = narrow;
      renderPage();

      // Turning pages is a pair of ordinary buttons with names of their own. Nothing has to
      // be hovered to find them, which is the whole point: on a phone there is no hover, so a
      // control that only appears under a pointer is a control that page has lost.
      expect(screen.getByRole('button', { name: 'Next page' })).toBeEnabled();
      expect(screen.getByRole('button', { name: 'Previous page' })).toBeDisabled();
      expect(screen.getByText('Page 1 of 42')).toBeInTheDocument();
      // The page picture shrinks to whatever room there is rather than pushing the document
      // sideways under a thumb.
      expect(screen.getByRole('img', { name: 'Page 1' })).toHaveStyle({ maxWidth: '100%' });
      cleanup();
    }
    mobile = false;
  });
});
