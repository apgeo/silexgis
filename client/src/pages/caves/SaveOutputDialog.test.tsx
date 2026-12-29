// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { App } from 'antd';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { PipelineArtefact, PipelineOutputDocument } from '../../api/hooks.ts';

/**
 * Saving a build's file as a document: what is said before it is made, a second saving offered as a
 * revision of the first, and each refusal in words of its own. Every name here is invented.
 */

const save = vi.fn();
let offer: { data?: PipelineOutputDocument; isError: boolean; error?: unknown };

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return {
    ...actual,
    usePipelineOutputDocument: () => offer,
    useSavePipelineOutput: () => ({ mutateAsync: save, isPending: false }),
  };
});

const { default: SaveOutputDialog } = await import('./SaveOutputDialog.tsx');

const file = { id: 'a1', fileName: 'plan.pdf' } as unknown as PipelineArtefact;

const fresh: PipelineOutputDocument = { caveId: 'c1', caveName: 'Invented Cave', title: 'Invented repository · plan-pdf', private: false, existing: null };

const before = (sameFile: boolean): PipelineOutputDocument => ({
  ...fresh,
  existing: { documentId: 'd1', title: 'Invented plan', sameFile, savedAt: '2026-05-04T10:00:00Z' },
});

const show = () =>
  render(
    <MemoryRouter>
      <App>
        <SaveOutputDialog runId="r1" file={file} onClose={vi.fn()} />
      </App>
    </MemoryRouter>,
  );

const confirm = () => screen.getByTestId('save-output-confirm') as HTMLButtonElement;

beforeEach(async () => {
  await i18n.changeLanguage('en');
  save.mockReset();
  offer = { data: fresh, isError: false };
});
afterEach(cleanup);

describe('SaveOutputDialog', () => {
  it('names the cave, takes a title and links to the document made', async () => {
    save.mockResolvedValue({ outcome: 'created', documentId: 'd9', fileId: 'f9' });
    show();
    expect(screen.getByTestId('save-output-dialog').textContent).toContain('It becomes a document of the cave Invented Cave.');
    expect(screen.queryByTestId('save-output-private')).toBeNull();
    const title = screen.getByTestId('save-output-title') as HTMLInputElement;
    expect(title.value).toBe('Invented repository · plan-pdf');
    fireEvent.change(title, { target: { value: '   ' } });
    expect(confirm().disabled).toBe(true);
    fireEvent.change(title, { target: { value: ' Plan of 2026 ' } });
    fireEvent.click(confirm());
    await waitFor(() => expect(save).toHaveBeenCalledWith({ title: 'Plan of 2026', revisionOf: null }));
    expect((await screen.findByTestId('save-output-done')).textContent).toContain('Saved as a new document.');
    expect(screen.getByRole('link', { name: 'Open the document' }).getAttribute('href')).toBe('/documents/d9');
  });

  it('offers a revision of the document it was saved to first, and another document as a choice', async () => {
    offer = { data: before(false), isError: false };
    save.mockResolvedValue({ outcome: 'revised', documentId: 'd1', fileId: 'f2' });
    show();
    expect(screen.queryByTestId('save-output-title')).toBeNull();
    fireEvent.click(screen.getByTestId('save-output-new'));
    expect(screen.getByTestId('save-output-title')).toBeTruthy();
    fireEvent.click(screen.getByTestId('save-output-revision'));
    fireEvent.click(confirm());
    await waitFor(() => expect(save).toHaveBeenCalledWith({ revisionOf: 'd1', title: null }));
    expect((await screen.findByTestId('save-output-done')).textContent).toContain('Saved as a new revision of the document.');
  });

  it('adds no revision of the very same file', () => {
    offer = { data: before(true), isError: false };
    show();
    expect(screen.getByTestId('save-output-same').textContent).toContain('That document already holds this very file.');
    expect(confirm().disabled).toBe(true);
  });

  it('says beforehand that a document of a protected cave stays private', () => {
    offer = { data: { ...fresh, private: true }, isError: false };
    show();
    expect(screen.getByTestId('save-output-private').textContent).toContain('private to its owner');
  });

  it.each([
    ['pipeline_artefact.document_not_found', 404, 'The document this file was saved to is gone'],
    ['file.quota_exceeded', 409, ''],
    ['pipeline_release.files_gone', 409, "This release's files were removed with its build."],
  ])('words the refusal %s', async (code, status, said) => {
    save.mockRejectedValue(new ApiError(status, code));
    show();
    fireEvent.click(confirm());
    const failure = await screen.findByTestId('save-output-failure');
    expect(failure.textContent).toContain(said || i18n.t('uploads.reason.quotaExceeded'));
    expect(failure.textContent).not.toContain(i18n.t('common.saveFailed'));
  });

  it('offers nothing to press when the file cannot be saved at all', () => {
    offer = { isError: true, error: new ApiError(403, 'pipeline_project.cave_write_required') };
    show();
    expect(screen.queryByTestId('save-output-confirm')).toBeNull();
    expect(screen.getByRole('alert')).toBeTruthy();
  });
});
