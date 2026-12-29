// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { PipelineTemplate, PipelineTemplateSummary } from '../../api/hooks.ts';

/**
 * The templates page: shown to everybody signed in wherever repositories are built, with its
 * writing acts offered by the caller's rights; a list whose acts follow each version's state, a copy named before it is made, and a draft's editor — the line saying
 * everybody reads a template, the form its inputs give, problems where they are, and **Try it**,
 * which resolves against the draft and stores nothing. Every template below is invented.
 */

let shown = true;
let rights = { create: true, write: true, delete: true };
const listAsked = vi.fn();
const create = vi.fn();
const update = vi.fn();
const publish = vi.fn();
const retire = vi.fn();
const remove = vi.fn();
const newVersion = vi.fn();
const validate = vi.fn();

const summary = (over: Partial<PipelineTemplateSummary>): PipelineTemplateSummary => ({
  reference: 'local/invented@1',
  name: 'local/invented',
  version: 1,
  kind: 'therion-project',
  title: 'Invented',
  description: null,
  state: 'published',
  builtIn: false,
  copiedFrom: null,
  usedByLinks: 2,
  usedByOthers: false,
  ...over,
});

const rows: PipelineTemplateSummary[] = [
  summary({ reference: 'silexgis/default@1', name: 'silexgis/default', title: 'Shipped one', builtIn: true, usedByLinks: 5 }),
  summary({ reference: 'local/invented@1', state: 'retired', title: 'Invented old' }),
  summary({ reference: 'local/invented@2', version: 2, state: 'published', title: 'Invented current', usedByOthers: true }),
  summary({ reference: 'local/sketch@1', name: 'local/sketch', state: 'draft', title: 'Sketch', usedByLinks: 0, copiedFrom: 'silexgis/default@1' }),
];

const draft: PipelineTemplate = {
  reference: 'local/sketch@1',
  name: 'local/sketch',
  version: 1,
  kind: 'therion-project',
  title: 'Sketch',
  description: 'An invented draft.',
  inputs: { type: 'object', required: ['thconfig'], properties: { thconfig: { type: 'string', title: 'Configuration' } } } as never,
  body: { targets: [{ id: 'main', thconfig: { $input: 'thconfig' } }] } as never,
  example: { thconfig: 'cave/example.th' } as never,
  state: 'draft',
  builtIn: false,
  copiedFrom: 'silexgis/default@1',
  usedByLinks: 0,
  usedByOthers: false,
  publishedAt: null,
  retiredAt: null,
};

vi.mock('./pipelineTemplatesAccess.ts', () => ({ usePipelineTemplatesShown: () => shown }));

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  const mutation = (fn: (...args: unknown[]) => unknown) => ({ mutateAsync: fn, isPending: false });
  return {
    ...actual,
    useCan: (_domain: string, action: 'read' | 'create' | 'write' | 'delete') => (action === 'read' ? true : rights[action]) ?? false,
    usePipelineTemplates: (enabled: boolean) => {
      listAsked(enabled);
      return { data: enabled ? rows : undefined, isPending: !enabled, isError: false, refetch: vi.fn() };
    },
    usePipelineTemplate: (reference: string | null) => ({ data: reference === draft.reference ? draft : undefined }),
    useCreatePipelineTemplate: () => mutation(create),
    useUpdatePipelineTemplate: () => mutation(update),
    usePublishPipelineTemplate: () => mutation(publish),
    useRetirePipelineTemplate: () => mutation(retire),
    useDeletePipelineTemplate: () => mutation(remove),
    useNewPipelineTemplateVersion: () => mutation(newVersion),
    useValidatePipeline: () => mutation(validate),
  };
});

const { default: PipelineTemplatesPage } = await import('./PipelineTemplatesPage.tsx');

function show() {
  return render(
    <QueryClientProvider client={new QueryClient()}>
      <App>
        <PipelineTemplatesPage />
      </App>
    </QueryClientProvider>,
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  // The box a reader without the code editor has; the editor has its own tests.
  window.localStorage.setItem('silexgis.plain-text-code', '1');
  shown = true;
  rights = { create: true, write: true, delete: true };
  for (const fn of [listAsked, create, update, publish, retire, remove, newVersion, validate]) fn.mockReset();
  create.mockResolvedValue({ reference: 'local/sketch@1' });
  update.mockResolvedValue(draft);
  publish.mockResolvedValue(draft);
  retire.mockResolvedValue(draft);
});

afterEach(cleanup);

const row = (reference: string) => screen.getByTestId(`pipeline-template-state-${reference}`).closest('tr')!;

describe('the templates page', () => {
  it('shows nothing of the templates where the installation builds no repositories, and does not ask for them', () => {
    shown = false;
    show();
    expect(screen.getByTestId('pipeline-templates-not-enabled')).toBeTruthy();
    expect(screen.queryByTestId('pipeline-templates')).toBeNull();
    expect(listAsked).not.toHaveBeenCalledWith(true);
  });

  it('lets a reader read every template and open one, and offers no act that writes', async () => {
    rights = { create: false, write: false, delete: false };
    show();
    expect(listAsked).toHaveBeenCalledWith(true);
    expect(screen.getByTestId('pipeline-templates')).toBeTruthy();
    for (const reference of ['silexgis/default@1', 'local/invented@1', 'local/invented@2', 'local/sketch@1']) {
      expect(screen.getByTestId(`pipeline-template-open-${reference}`)).toBeTruthy();
      for (const act of ['edit', 'publish', 'copy', 'new-version', 'retire', 'delete']) {
        expect(screen.queryByTestId(`pipeline-template-${act}-${reference}`)).toBeNull();
      }
    }
    expect(screen.queryByText('Used by')).toBeNull();

    // Opening a version is reading it: its form and its body, with nothing to edit or try.
    fireEvent.click(screen.getByTestId('pipeline-template-open-local/sketch@1'));
    const viewer = await screen.findByTestId('pipeline-template-viewer');
    expect(within(viewer).getByTestId('pipeline-template-download')).toBeTruthy();
    expect(screen.queryByTestId('pipeline-template-editor')).toBeNull();
    expect(screen.queryByTestId('pipeline-template-try')).toBeNull();
    expect(screen.queryByTestId('pipeline-template-save')).toBeNull();
  });

  it('lists every version with its state, and offers each act only where its state allows it', () => {
    show();
    expect(within(row('silexgis/default@1')).getByText('Shipped')).toBeTruthy();
    expect(within(row('silexgis/default@1')).getByText('5')).toBeTruthy();
    // Links out of the writer's sight are said to exist, never counted.
    expect(within(row('local/invented@2')).getByText('2 and others')).toBeTruthy();
    expect(within(row('local/invented@1')).queryByText(/and others/)).toBeNull();
    // A shipped template is copied, never edited, published or retired.
    expect(screen.getByTestId('pipeline-template-copy-silexgis/default@1')).toBeTruthy();
    expect(screen.queryByTestId('pipeline-template-edit-silexgis/default@1')).toBeNull();
    expect(screen.queryByTestId('pipeline-template-retire-silexgis/default@1')).toBeNull();
    expect(screen.queryByTestId('pipeline-template-new-version-silexgis/default@1')).toBeNull();
    // A draft is edited, published and deleted; it is not copied.
    expect(screen.getByTestId('pipeline-template-edit-local/sketch@1')).toBeTruthy();
    expect(screen.getByTestId('pipeline-template-publish-local/sketch@1')).toBeTruthy();
    expect(screen.getByTestId('pipeline-template-delete-local/sketch@1')).toBeTruthy();
    expect(screen.queryByTestId('pipeline-template-copy-local/sketch@1')).toBeNull();
    // Published and retired versions are retired and brought back; only the newest gets a new version.
    expect(screen.getByTestId('pipeline-template-retire-local/invented@2').textContent).toBe('Retire');
    expect(screen.getByTestId('pipeline-template-retire-local/invented@1').textContent).toBe('Bring back');
    expect(screen.getByTestId('pipeline-template-new-version-local/invented@2')).toBeTruthy();
    expect(screen.queryByTestId('pipeline-template-new-version-local/invented@1')).toBeNull();
    expect(screen.queryByTestId('pipeline-template-edit-local/invented@2')).toBeNull();
  });

  it('offers no writing act to somebody who may only make templates, and no delete without that right', () => {
    rights = { create: true, write: false, delete: false };
    show();
    expect(screen.getByTestId('pipeline-template-copy-silexgis/default@1')).toBeTruthy();
    expect(screen.queryByTestId('pipeline-template-edit-local/sketch@1')).toBeNull();
    expect(screen.queryByTestId('pipeline-template-publish-local/sketch@1')).toBeNull();
    expect(screen.queryByTestId('pipeline-template-delete-local/sketch@1')).toBeNull();
    expect(screen.queryByText('Used by')).toBeNull();
  });

  it('publishes a draft only after asking', async () => {
    show();
    fireEvent.click(screen.getByTestId('pipeline-template-publish-local/sketch@1'));
    expect(publish).not.toHaveBeenCalled();
    fireEvent.click(await screen.findByRole('button', { name: 'OK' }));
    await waitFor(() => expect(publish).toHaveBeenCalledWith('local/sketch@1'));
  });

  it('retires a published version and brings a retired one back', async () => {
    show();
    fireEvent.click(screen.getByTestId('pipeline-template-retire-local/invented@2'));
    fireEvent.click(await screen.findByRole('button', { name: 'OK' }));
    await waitFor(() => expect(retire).toHaveBeenCalledWith({ reference: 'local/invented@2', retired: true }));
  });

  it('names a copy before making it, as the installation own draft, and opens it', async () => {
    show();
    fireEvent.click(screen.getByTestId('pipeline-template-copy-silexgis/default@1'));
    const name = await screen.findByLabelText('Name of the copy');
    fireEvent.change(name, { target: { value: 'Not Valid' } });
    const dialog = screen.getByRole('dialog');
    expect((within(dialog).getByRole('button', { name: 'Copy' }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(name, { target: { value: 'sketch' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Copy' }));
    await waitFor(() => expect(create).toHaveBeenCalledWith({ name: 'local/sketch', copyFrom: 'silexgis/default@1' }));
    expect(await screen.findByTestId('pipeline-template-editor')).toBeTruthy();
  });

  it('edits a draft as JSON, with the line that everybody reads it and the form its inputs give', async () => {
    show();
    fireEvent.click(screen.getByTestId('pipeline-template-edit-local/sketch@1'));
    const editor = await screen.findByTestId('pipeline-template-editor');
    expect(within(editor).getByTestId('pipeline-template-everybody-reads').textContent).toMatch(/Everybody signed in can read a template/);
    expect(within(editor).getByLabelText('Configuration').getAttribute('placeholder')).toBe('cave/example.th');

    // A new input appears in the form as it is typed.
    const inputs = within(editor).getByLabelText('Inputs (JSON Schema)');
    const schema = JSON.parse((inputs as HTMLTextAreaElement).value) as { properties: Record<string, unknown> };
    schema.properties.target = { type: 'string', title: 'Target name' };
    fireEvent.change(inputs, { target: { value: JSON.stringify(schema) } });
    expect(within(editor).getByLabelText('Target name')).toBeTruthy();

    fireEvent.click(within(editor).getByTestId('pipeline-template-save'));
    await waitFor(() => expect(update).toHaveBeenCalled());
    const sent = update.mock.calls[0][0] as { reference: string; body: { inputs: { properties: Record<string, unknown> } } };
    expect(sent.reference).toBe('local/sketch@1');
    expect(Object.keys(sent.body.inputs.properties)).toEqual(['thconfig', 'target']);
  });

  it('does not save text that is not JSON', async () => {
    show();
    fireEvent.click(screen.getByTestId('pipeline-template-edit-local/sketch@1'));
    const editor = await screen.findByTestId('pipeline-template-editor');
    fireEvent.change(within(editor).getByLabelText('Settings (JSON)'), { target: { value: '{ not json' } });
    expect(within(editor).getByText('This is not valid JSON.')).toBeTruthy();
    expect((within(editor).getByTestId('pipeline-template-save') as HTMLButtonElement).disabled).toBe(true);
  });

  it("shows the server's problems under the box they are in", async () => {
    update.mockRejectedValue(
      new ApiError(422, 'pipeline_template.invalid', 'x', {
        problems: [
          { code: 'pipeline_template.example_invalid', message: 'server words', pointer: '/example/thconfig' },
          { code: 'pipeline_template.document', message: 'about the whole', pointer: null },
        ],
      }),
    );
    show();
    fireEvent.click(screen.getByTestId('pipeline-template-edit-local/sketch@1'));
    const editor = await screen.findByTestId('pipeline-template-editor');
    fireEvent.click(within(editor).getByTestId('pipeline-template-save'));
    expect((await within(editor).findByTestId('pipeline-template-problems-example')).textContent).toMatch(/The example does not fit the inputs/);
    expect(within(editor).getByTestId('pipeline-template-problems').textContent).toMatch(/a member a template may not have/);
  });

  it('tries the draft with the inputs typed, through the check that stores nothing, and shows the targets it gives', async () => {
    validate.mockResolvedValue({
      valid: true,
      problems: [],
      template: 'local/sketch@1',
      templateState: 'draft',
      targets: [{ id: 'main', thconfig: 'mine.th', scale: null, outputs: null }],
      warnings: [],
    });
    show();
    fireEvent.click(screen.getByTestId('pipeline-template-edit-local/sketch@1'));
    const editor = await screen.findByTestId('pipeline-template-editor');
    fireEvent.change(within(editor).getByLabelText('Configuration'), { target: { value: 'mine.th' } });
    fireEvent.click(within(editor).getByTestId('pipeline-template-try'));
    await waitFor(() =>
      expect(validate).toHaveBeenCalledWith({
        document: { version: 1, kind: 'therion-project', extends: 'local/sketch@1', inputs: { thconfig: 'mine.th' } },
        draft: 'local/sketch@1',
      }),
    );
    expect((await within(editor).findByTestId('pipeline-template-tried-target')).textContent).toMatch(/Target main: mine.th/);
    expect(update).not.toHaveBeenCalled();
  });
});
