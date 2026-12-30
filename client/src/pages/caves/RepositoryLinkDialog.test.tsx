// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type { PipelineProject, PipelineRun, PipelineTemplate, PipelineTemplateSummary } from '../../api/hooks.ts';

/**
 * The repository dialog: which level of the settings it opens on, that it sends the settings as a
 * document and never as the old pair of a configuration and a scale, where the server's problems
 * land, what the audience choices send, and which fields only a person who may change the cave
 * may change. Every name, address and path below is invented.
 */

let runs: PipelineRun[] = [];
const save = vi.fn();
const validate = vi.fn();
const setTags = vi.fn();

const defaultTemplate: PipelineTemplate = {
  reference: 'silexgis/default@1',
  name: 'silexgis/default',
  version: 1,
  kind: 'therion-project',
  title: 'Build one Therion configuration',
  description: null,
  inputs: {
    type: 'object',
    required: ['thconfig'],
    additionalProperties: false,
    properties: {
      thconfig: { type: 'string', title: 'Therion configuration file' },
      scale: { type: 'integer', minimum: 50, maximum: 100000, title: 'Map scale' },
      outputs: { type: 'array', items: { enum: ['lox', '3d', 'plan-pdf'] }, title: 'Outputs' },
      everyCommit: { type: 'boolean', title: 'Compile every commit' },
    },
  } as never,
  body: {} as never,
  example: null,
  state: 'published',
  builtIn: true,
  copiedFrom: null,
  usedByLinks: null, usedByOthers: null,
  publishedAt: null,
  retiredAt: null,
};

const summaries: PipelineTemplateSummary[] = [
  { reference: 'silexgis/default@1', name: 'silexgis/default', version: 1, kind: 'therion-project', title: 'Build one Therion configuration', description: null, state: 'published', builtIn: true, copiedFrom: null, usedByLinks: null, usedByOthers: null },
  { reference: 'local/invented@1', name: 'local/invented', version: 1, kind: 'therion-project', title: 'Invented retired', description: null, state: 'retired', builtIn: false, copiedFrom: null, usedByLinks: null, usedByOthers: null },
  { reference: 'local/invented@2', name: 'local/invented', version: 2, kind: 'therion-project', title: 'Invented draft', description: null, state: 'draft', builtIn: false, copiedFrom: null, usedByLinks: null, usedByOthers: null },
];

// What the server says a new link may be made with; with a git server of its own, its options.
const plainOptions = { canLink: true, cavingGroups: [{ id: 'g1', name: 'Invented Club' }] };
let linkOptions: Record<string, unknown> = plainOptions;
// What the server proposes as a repository name for each link name asked about, standing in for
// its rule; every name the dialog asked about, in order.
let proposals: Record<string, string | null> = {};
const askedNames: string[] = [];

// The account signed in: automatic publishing is said to run as somebody else unless it is this one.
let signedIn = 'u-me';
vi.mock('../../auth/auth.tsx', async () => {
  const actual = await vi.importActual<typeof import('../../auth/auth.tsx')>('../../auth/auth.tsx');
  return { ...actual, useAuth: () => ({ user: { profile: { sub: signedIn } }, loading: false }) };
});

vi.mock('../../api/hooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts');
  return {
    ...actual,
    useCave: () => ({ data: { visibility: 'cavingGroup', cavingGroupId: 'g-cave' } }),
    usePipelineLinkOptions: (_caveId: string, enabled: boolean, name?: string) => {
      if (name === undefined) return { data: linkOptions, isPlaceholderData: false };
      if (enabled) askedNames.push(name);
      const gitServer = linkOptions.gitServer as Record<string, unknown> | undefined;
      return {
        data: gitServer ? { ...linkOptions, gitServer: { ...gitServer, proposedName: proposals[name] ?? null } } : linkOptions,
        isPlaceholderData: false,
      };
    },
    usePipelineRuns: () => ({ data: runs }),
    usePipelineStatus: () => ({ data: undefined }),
    usePipelineSchema: () => ({ data: undefined }),
    usePipelineTemplates: () => ({ data: summaries }),
    usePipelineTemplate: (reference: string | null) => ({ data: reference === 'silexgis/default@1' ? defaultTemplate : undefined }),
    useSavePipelineProject: () => ({ mutateAsync: save, isPending: false }),
    useSetPipelineTagPublications: () => ({ mutateAsync: setTags, isPending: false }),
    useValidatePipeline: () => ({ mutateAsync: validate, isPending: false }),
  };
});

// The addresses that admit the link: none unless a test offers some.
let webhooks: { available: unknown[]; named: unknown[]; fromRepository: boolean } = { available: [], named: [], fromRepository: false };
vi.mock('../../api/hooks/pipelineWebhooks.ts', async () => {
  const actual = await vi.importActual<typeof import('../../api/hooks/pipelineWebhooks.ts')>('../../api/hooks/pipelineWebhooks.ts');
  return {
    ...actual,
    usePipelineWebhooks: () => ({ data: webhooks }),
    useAllowPipelineWebhook: () => ({ mutate: vi.fn(), isPending: false }),
  };
});

const { default: RepositoryLinkDialog } = await import('./RepositoryLinkDialog.tsx');

const rights = (editSource: boolean): PipelineProject['can'] => ({
  edit: true,
  editSource,
  operate: true,
  build: true,
  logs: true,
  manage: true,
  handOver: true,
  unlink: true,
  publish: true,
  setAutoPublish: true,
});

const simpleDefinition = {
  version: 1,
  kind: 'therion-project',
  extends: 'silexgis/default@1',
  inputs: { thconfig: 'cave/main.th', scale: 500, outputs: ['lox', 'plan-pdf'] },
};

function project(over: Partial<PipelineProject> = {}): PipelineProject {
  return {
    id: 'p1',
    caveId: 'c1',
    caveSurveyId: null,
    name: 'Invented repository',
    repositoryUrl: 'https://git.example.invalid/club/cave.git',
    branch: 'main',
    username: 'reader',
    hasToken: true,
    watching: true,
    lastSeenCommit: null,
    lastPolledAt: null,
    pollErrorCode: null,
    createdAt: '2026-12-01T10:00:00Z',
    owner: { id: 'u1', name: 'Invented Owner' },
    visibility: 'cavingGroup',
    cavingGroupId: 'g1',
    audienceWiderThanCave: false,
    watchPausedCode: null,
    watchPausedSince: null,
    can: rights(true),
    definition: structuredClone(simpleDefinition) as never,
    template: 'silexgis/default@1',
    templateState: 'current',
    everyCommit: false,
    storeBytes: 0,
    keptRuns: 0,
    storeMaxBytes: null,
    storeLimitBytes: null,
    canSetStoreLimit: false,
    maxKeptRuns: 10,
    publishing: { mode: 'manual', by: null, since: null, powers: [], pausedCode: null, pausedSince: null },
    commands: { allowed: false, by: null, at: null, canSet: false },
    ...over,
  };
}

function open(linked: PipelineProject | null = project(), compilerAvailable = true) {
  return render(
    <QueryClientProvider client={new QueryClient()}>
      <App>
        <RepositoryLinkDialog
          caveId="c1"
          project={linked}
          localRepositories={false}
          compilerAvailable={compilerAvailable}
          onClose={() => undefined}
        />
      </App>
    </QueryClientProvider>,
  );
}

async function saveAndRead() {
  fireEvent.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => expect(save).toHaveBeenCalled());
  return save.mock.calls.at(-1)![0] as { id?: string; body: Record<string, unknown> };
}

const level = () => screen.getByTestId('pipeline-definition-level').querySelector('.ant-segmented-item-selected')?.textContent;

beforeEach(async () => {
  await i18n.changeLanguage('en');
  // The box a reader without the code editor has; the editor has its own tests.
  window.localStorage.setItem('silexgis.plain-text-code', '1');
  runs = [];
  webhooks = { available: [], named: [], fromRepository: false };
  linkOptions = plainOptions;
  proposals = {};
  askedNames.length = 0;
  save.mockReset().mockResolvedValue({});
  validate.mockReset();
});

afterEach(cleanup);

describe('the repository dialog', () => {
  it("edits the outside addresses a link tells beside its settings, and writes them back into the settings' document", async () => {
    webhooks = {
      available: [{ key: 'club-site', name: 'Invented club site', events: ['release.published'] }],
      named: [{ kind: 'publish', key: 'old-relay', state: 'unavailable' }],
      fromRepository: false,
    };
    const told = {
      ...simpleDefinition,
      'after-publish': [
        { uses: 'webhook', with: { endpoint: 'club-site' } },
        { uses: 'webhook', with: { endpoint: 'old-relay' } },
      ],
    };
    open(project({ definition: structuredClone(told) as never }));
    expect(screen.getByTestId('pipeline-webhooks-field').textContent).toContain('After every publication, tell');

    fireEvent.click(screen.getByTestId('pipeline-webhook-tag-old-relay').querySelector('.ant-tag-close-icon')!);
    const { body } = await saveAndRead();
    expect(body.definition).toEqual({ ...simpleDefinition, 'after-publish': [{ uses: 'webhook', with: { endpoint: 'club-site' } }] });
  });

  it('offers no outside addresses for a link not yet saved', () => {
    webhooks = { available: [{ key: 'club-site', name: 'Invented club site', events: ['release.published'] }], named: [], fromRepository: false };
    open(null);
    expect(screen.queryByTestId('pipeline-webhooks-field')).toBeNull();
  });

  it('opens on the template form for settings that take their sections from a template', () => {
    open();
    expect(level()).toBe('Simple');
    expect((screen.getByLabelText('Therion configuration file') as HTMLInputElement).value).toBe('cave/main.th');
  });

  it('opens on all settings for settings with targets of their own, whether or not they name a template', () => {
    for (const definition of [
      { version: 1, kind: 'therion-project', targets: [{ id: 'main', thconfig: 'a.th' }] },
      { version: 1, kind: 'therion-project', extends: 'silexgis/default@1', targets: [{ id: 'main', thconfig: 'a.th' }] },
    ]) {
      open(project({ definition: definition as never, template: null, templateState: null }));
      expect(level()).toBe('All settings');
      expect((screen.getByLabelText('Therion configuration') as HTMLInputElement).value).toBe('a.th');
      cleanup();
    }
  });

  it('keeps every setting it did not show: an unchanged save sends the stored settings back whole', async () => {
    open();
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Renamed' } });
    const { id, body } = await saveAndRead();
    expect(id).toBe('p1');
    expect(body.definition).toEqual(simpleDefinition);
    expect(body).not.toHaveProperty('thconfig');
    expect(body).not.toHaveProperty('scale');
    expect(body).not.toHaveProperty('definitionText');
    expect(body.name).toBe('Renamed');
  });

  it('keeps a document with targets of its own and the template it names, untouched, on an unchanged save', async () => {
    const definition = {
      version: 1,
      kind: 'therion-project',
      extends: 'silexgis/default@1',
      targets: [{ id: 'main', thconfig: 'a.th', scale: 250, outputs: ['lox', { id: 'plan', export: { type: 'map', format: 'pdf', projection: 'plan' } }] }],
    };
    open(project({ definition: structuredClone(definition) as never, template: null, templateState: null }));
    const { body } = await saveAndRead();
    expect(body.definition).toEqual(definition);
    expect(body).not.toHaveProperty('thconfig');
  });

  it('sends what was changed in the template form, and leaves an emptied input out', async () => {
    open();
    fireEvent.change(screen.getByLabelText('Therion configuration file'), { target: { value: 'other.th' } });
    fireEvent.change(screen.getByLabelText('Map scale'), { target: { value: '' } });
    const { body } = await saveAndRead();
    expect(body.definition).toEqual({
      version: 1,
      kind: 'therion-project',
      extends: 'silexgis/default@1',
      inputs: { thconfig: 'other.th', outputs: ['lox', 'plan-pdf'] },
    });
  });

  it('shows whether the settings compile every commit and sends the switch in the document as it is left', async () => {
    open(project({ everyCommit: true, definition: { ...structuredClone(simpleDefinition), inputs: { ...simpleDefinition.inputs, everyCommit: true } } as never }));
    const every = screen.getByLabelText('Compile every commit');
    expect(every.getAttribute('aria-checked')).toBe('true');

    fireEvent.click(every);
    const { body } = await saveAndRead();
    expect((body.definition as { inputs: Record<string, unknown> }).inputs.everyCommit).toBe(false);
    expect(body).not.toHaveProperty('everyCommit');
  });

  it('puts each problem the server found at the field its pointer names, and the rest above the buttons', async () => {
    save.mockRejectedValue(
      new ApiError(422, 'pipeline.definition_invalid', 'x', {
        code: 'pipeline.definition_invalid',
        problems: [
          { code: 'pipeline.file_value_invalid', message: 'The scale is out of range.', line: null, column: null, pointer: '/inputs/scale' },
          { code: 'pipeline.something_unplaced', message: 'Something about the whole.', line: null, column: null, pointer: null },
        ],
      }),
    );
    open();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const scale = (await screen.findAllByTestId('template-input')).find((row) => row.getAttribute('data-key') === 'scale')!;
    await waitFor(() => expect(within(scale).getByText('The scale is out of range.')).toBeTruthy());
    expect(within(screen.getByTestId('pipeline-definition-problems')).getByText('Something about the whole.')).toBeTruthy();
  });

  it('marks the settings as unused while the repository file decides what is built', () => {
    runs = [{ id: 'r1', status: 'succeeded', definitionSource: 'repository' } as PipelineRun];
    open();
    expect(screen.getByTestId('pipeline-definition-unused').textContent).toContain('silexgis.pipeline.yaml');
  });

  it('makes where it is fetched from read-only without the right to change the source', () => {
    open(project({ can: rights(false) }));
    expect(screen.getByTestId('pipeline-source-locked')).toBeTruthy();
    for (const label of ['Repository address', 'Branch', 'User name', 'Access token']) {
      expect((screen.getByLabelText(label) as HTMLInputElement).disabled).toBe(true);
    }
    expect((screen.getByLabelText('Name') as HTMLInputElement).disabled).toBe(false);
    cleanup();
    open(project({ can: rights(true) }));
    expect(screen.queryByTestId('pipeline-source-locked')).toBeNull();
    expect((screen.getByLabelText('Repository address') as HTMLInputElement).disabled).toBe(false);
    expect(screen.getByText(/Changing the address needs the token typed again/)).toBeTruthy();
  });

  it('makes the audience read-only without the right to manage the link', () => {
    open(project({ can: { ...rights(true), manage: false } }));
    expect(screen.getByTestId('pipeline-audience-locked')).toBeTruthy();
    for (const choice of ['pipeline-audience-private', 'pipeline-audience-club', 'pipeline-audience-everyone']) {
      expect((screen.getByTestId(choice) as HTMLInputElement).disabled).toBe(true);
    }
    cleanup();
    open(project({ can: rights(true) }));
    expect(screen.queryByTestId('pipeline-audience-locked')).toBeNull();
    expect((screen.getByTestId('pipeline-audience-private') as HTMLInputElement).disabled).toBe(false);
  });

  it('sends no audience when none was chosen, so a link keeps the club it is bound to', async () => {
    open();
    const { body } = await saveAndRead();
    expect(body).not.toHaveProperty('visibility');
    expect(body).not.toHaveProperty('cavingGroupId');
  });

  it('offers three audiences and sends what each one means', async () => {
    const cases: [string, Record<string, unknown>][] = [
      ['pipeline-audience-private', { visibility: 'private', cavingGroupId: null }],
      ['pipeline-audience-everyone', { visibility: 'authenticated', cavingGroupId: 'g1' }],
      ['pipeline-audience-club', { visibility: 'cavingGroup', cavingGroupId: 'g1' }],
    ];
    for (const [choice, sent] of cases) {
      // Start from the other end, so choosing is a change.
      open(project({ visibility: choice === 'pipeline-audience-private' ? 'authenticated' : 'private', cavingGroupId: 'g1' }));
      expect(screen.getByText('Editors and administrators still reach it, and so do the members of a club whose rights cover it.')).toBeTruthy();
      fireEvent.click(screen.getByTestId(choice));
      const { body } = await saveAndRead();
      expect({ visibility: body.visibility, cavingGroupId: body.cavingGroupId }).toEqual(sent);
      cleanup();
    }
  });

  it('starts a new link on the cave audience and the shipped template, and sends a document', async () => {
    open(null);
    expect((screen.getByTestId('pipeline-audience-club') as HTMLInputElement).checked).toBe(true);
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'New one' } });
    fireEvent.change(screen.getByLabelText('Repository address'), { target: { value: 'https://git.example.invalid/x.git' } });
    const { id, body } = await saveAndRead();
    expect(id).toBeUndefined();
    // The configuration a repository is most often built from is filled in, as it always was.
    expect(body.definition).toEqual({ version: 1, kind: 'therion-project', extends: 'silexgis/default@1', inputs: { thconfig: 'thconfig' } });
    expect(body).not.toHaveProperty('thconfig');
  });

  it('offers a new link the template that keeps the project\'s own exports first, and leaves a link on the template it names', async () => {
    summaries.push({ reference: 'silexgis/default@2', name: 'silexgis/default', version: 2, kind: 'therion-project', title: 'Keep its own exports', description: null, state: 'published', builtIn: true, copiedFrom: null, usedByLinks: null, usedByOthers: null });
    try {
      open(null);
      fireEvent.mouseDown(screen.getByRole('combobox', { name: 'Template' }));
      const listed = Array.from(document.querySelectorAll('.ant-select-item-option'), (option) => option.getAttribute('title'));
      expect(listed[0]).toBe('Keep its own exports');
      fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'New one' } });
      fireEvent.change(screen.getByLabelText('Repository address'), { target: { value: 'https://git.example.invalid/x.git' } });
      const { body } = await saveAndRead();
      expect(body.definition).toMatchObject({ extends: 'silexgis/default@2' });
      cleanup();
      save.mockClear();
      open();
      const sent = await saveAndRead();
      expect(sent.body.definition).toMatchObject({ extends: 'silexgis/default@1' });
    } finally {
      summaries.pop();
    }
  });

  it('offers a new link the first template first where the server cannot compile, since nothing is exported there', async () => {
    summaries.push({ reference: 'silexgis/default@2', name: 'silexgis/default', version: 2, kind: 'therion-project', title: 'Keep its own exports', description: null, state: 'published', builtIn: true, copiedFrom: null, usedByLinks: null, usedByOthers: null });
    try {
      open(null, false);
      fireEvent.mouseDown(screen.getByRole('combobox', { name: 'Template' }));
      const listed = Array.from(document.querySelectorAll('.ant-select-item-option'), (option) => option.getAttribute('title'));
      expect(listed[0]).toBe('Build one Therion configuration');
      expect(listed).toContain('Keep its own exports');
      fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'New one' } });
      fireEvent.change(screen.getByLabelText('Repository address'), { target: { value: 'https://git.example.invalid/x.git' } });
      const { body } = await saveAndRead();
      expect(body.definition).toMatchObject({ extends: 'silexgis/default@1' });
    } finally {
      summaries.pop();
    }
  });

  it('lists published templates and the link own retired one, marked, never a draft', () => {
    open(project({ template: 'local/invented@1', definition: { version: 1, kind: 'therion-project', extends: 'local/invented@1' } as never }));
    fireEvent.mouseDown(screen.getByRole('combobox', { name: 'Template' }));
    const listbox = document.querySelectorAll('.ant-select-item-option');
    expect(Array.from(listbox, (option) => option.getAttribute('title'))).toEqual(['Build one Therion configuration', 'Invented retired']);
    expect(screen.getAllByText('Retired').length).toBeGreaterThan(0);
  });

  it('writes the settings out as a pipeline file on the text level, and sends that text', async () => {
    open();
    fireEvent.click(screen.getByText('Text'));
    const text = (await screen.findByLabelText('Pipeline file')) as HTMLTextAreaElement;
    expect(text.value).toContain('extends: "silexgis/default@1"');
    expect(text.value).toContain('  thconfig: "cave/main.th"');
    fireEvent.change(text, { target: { value: `${text.value}# a comment\n` } });
    const { body } = await saveAndRead();
    expect(body.definitionText).toContain('# a comment');
    expect(body).not.toHaveProperty('definition');
    expect(body).not.toHaveProperty('thconfig');
  });

  it('checks the text without saving it and lists its problems by line and column', async () => {
    validate.mockResolvedValue({
      valid: false,
      problems: [{ code: 'pipeline.file_syntax', message: 'x', line: 3, column: 5, pointer: null }],
      template: null,
      templateState: null,
      targets: [],
      warnings: [],
    });
    open();
    fireEvent.click(screen.getByText('Text'));
    fireEvent.click(await screen.findByTestId('definition-check'));
    const problems = await screen.findByTestId('definition-text-problems');
    expect(problems.textContent).toContain('3:5');
    expect(problems.textContent).toContain('not valid YAML');
    expect(validate).toHaveBeenCalledWith({ text: expect.stringContaining('version: 1') });
    expect(save).not.toHaveBeenCalled();
  });

  it('moves to all settings from what the template resolves to, after saying the template no longer applies', async () => {
    validate.mockResolvedValue({
      valid: true,
      problems: [],
      template: 'silexgis/default@1',
      templateState: 'current',
      targets: [{ id: 'main', thconfig: 'cave/main.th', scale: 500, outputs: [{ id: 'lox', export: 'lox' }] }],
      warnings: [],
    });
    open();
    fireEvent.click(screen.getByText('All settings'));
    fireEvent.click(await screen.findByRole('button', { name: 'OK' }));
    await waitFor(() => expect(level()).toBe('All settings'));
    const { body } = await saveAndRead();
    expect(body.definition).toEqual({
      version: 1,
      kind: 'therion-project',
      targets: [{ id: 'main', thconfig: 'cave/main.th', scale: 500, outputs: ['lox'] }],
    });
  });
});

describe('the repository dialog, where the installation runs a git server of its own', () => {
  const withGitServer = (attachable: { name: string }[] = []) => {
    linkOptions = {
      ...plainOptions,
      gitServer: {
        available: true,
        publicUrl: 'https://git.example.invalid',
        cloneUrlPrefix: 'https://git.example.invalid/invented-org/',
        proposedName: null,
        attachable,
      },
    };
    proposals = { 'Invented link': 'invented-link', 'Peștera Invented 2': 'pestera-invented-2', 'Something else': 'something-else' };
  };
  const hostedNameValue = () => (screen.getByTestId('pipeline-hosted-name') as HTMLInputElement).value;
  const radio = (name: string) => screen.getByRole('radio', { name });

  it('offers no choice of where the repository is when there is no git server, and sends the address as before', async () => {
    open(null);
    expect(screen.queryByTestId('pipeline-source')).toBeNull();
    expect(screen.queryByTestId('pipeline-hosted-name')).toBeNull();
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Invented link' } });
    fireEvent.change(screen.getByLabelText('Repository address'), { target: { value: 'https://git.example.invalid/x.git' } });
    const { body } = await saveAndRead();
    expect(body.repositoryUrl).toBe('https://git.example.invalid/x.git');
    expect(body).not.toHaveProperty('hosted');
  });

  it('starts on a new repository on this server, with the proposed name and who will see it, and no address, user name or token', async () => {
    withGitServer();
    open(null);
    expect((radio('A new repository on this server') as HTMLInputElement).checked).toBe(true);
    // Attaching is offered only where there is something to attach.
    expect(screen.queryByRole('radio', { name: 'An existing repository on this server' })).toBeNull();
    // No name typed yet: nothing proposed, and no address to show.
    expect(hostedNameValue()).toBe('');
    expect(screen.queryByTestId('pipeline-hosted-clone-address')).toBeNull();
    expect(screen.getByText("People who can read the repository, and this installation's administrators, will see this name.")).toBeInTheDocument();
    expect(screen.queryByLabelText('Repository address')).toBeNull();
    expect(screen.queryByLabelText('User name')).toBeNull();
    expect(screen.queryByLabelText('Access token')).toBeNull();

    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Invented link' } });
    await waitFor(() => expect(hostedNameValue()).toBe('invented-link'));
    // The exact address it will be cloned from, as the server builds it: its prefix, the name, .git.
    expect(screen.getByTestId('pipeline-hosted-clone-address')).toHaveTextContent(
      'Its clone address will be https://git.example.invalid/invented-org/invented-link.git',
    );
    const { id, body } = await saveAndRead();
    expect(id).toBeUndefined();
    expect(body.hosted).toEqual({ name: 'invented-link', existing: false });
    expect(body.repositoryUrl).toBe('');
    expect(body.username).toBeNull();
    expect(body.token).toBeNull();
  });

  it("takes the server's proposal for the link name as typed, until a name of its own is typed", async () => {
    withGitServer();
    open(null);
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Peștera Invented 2' } });
    await waitFor(() => expect(hostedNameValue()).toBe('pestera-invented-2'));
    expect(askedNames).toContain('Peștera Invented 2');
    fireEvent.change(screen.getByTestId('pipeline-hosted-name'), { target: { value: 'my-own' } });
    await waitFor(() =>
      expect(screen.getByTestId('pipeline-hosted-clone-address')).toHaveTextContent('https://git.example.invalid/invented-org/my-own.git'),
    );
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Something else' } });
    // Typed by the person: no longer asked about, and never overwritten.
    await new Promise((resolve) => setTimeout(resolve, 400));
    expect(askedNames).not.toContain('Something else');
    expect(hostedNameValue()).toBe('my-own');
  });

  it('asks the server for no proposal where there is no git server', async () => {
    open(null);
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Invented link' } });
    await new Promise((resolve) => setTimeout(resolve, 400));
    expect(askedNames).toEqual([]);
  });

  it('leaves the field empty when nothing of the link name makes a name the server takes', async () => {
    withGitServer();
    open(null);
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: '***' } });
    await waitFor(() => expect(askedNames).toContain('***'));
    expect(hostedNameValue()).toBe('');
  });

  it('attaches a repository another link builds by its name', async () => {
    withGitServer([{ name: 'shared-repo' }, { name: 'other-repo' }]);
    open(null);
    fireEvent.click(radio('An existing repository on this server'));
    expect(screen.queryByTestId('pipeline-hosted-name')).toBeNull();
    expect(await screen.findByTestId('pipeline-hosted-clone-address')).toHaveTextContent('https://git.example.invalid/invented-org/shared-repo.git');
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Second link' } });
    const { body } = await saveAndRead();
    expect(body.hosted).toEqual({ name: 'shared-repo', existing: true });
    expect(body.repositoryUrl).toBe('');
  });

  it('still takes an address elsewhere, with its user name and token, and names no hosted repository', async () => {
    withGitServer([{ name: 'shared-repo' }]);
    open(null);
    fireEvent.click(radio('A repository elsewhere (address)'));
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Elsewhere' } });
    fireEvent.change(screen.getByLabelText('Repository address'), { target: { value: 'https://git.example.invalid/club/x.git' } });
    fireEvent.change(screen.getByLabelText('User name'), { target: { value: 'reader' } });
    const { body } = await saveAndRead();
    expect(body.repositoryUrl).toBe('https://git.example.invalid/club/x.git');
    expect(body.username).toBe('reader');
    expect(body).not.toHaveProperty('hosted');
  });

  it('says a refused repository name beside the name, not as a general failure', async () => {
    withGitServer();
    save.mockRejectedValue(new ApiError(409, 'pipeline_project.repository_name_unavailable', 'x'));
    open(null);
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Invented link' } });
    await waitFor(() => expect(hostedNameValue()).toBe('invented-link'));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('That repository name cannot be used. Choose another.')).toBeInTheDocument();
  });

  it('keeps a hosted link on its repository: no address, user name or token to change, and its own repository named again', async () => {
    open(
      project({
        repositoryUrl: 'https://git.example.invalid/silexgis/invented-cave.git',
        username: null,
        hasToken: false,
        hosted: { name: 'invented-cave', cloneUrl: 'https://git.example.invalid/silexgis/invented-cave.git', protectBranch: false, pushers: 2, tagPublications: true },
      }),
    );
    expect(screen.queryByTestId('pipeline-source')).toBeNull();
    expect(screen.queryByLabelText('Repository address')).toBeNull();
    expect(screen.queryByLabelText('Access token')).toBeNull();
    expect(screen.getByTestId('pipeline-hosted-source')).toHaveTextContent('invented-cave');

    const { body } = await saveAndRead();
    expect(body.hosted).toEqual({ name: 'invented-cave', existing: true });
    expect(body.repositoryUrl).toBe('');
    expect(body.token).toBeNull();
    expect(body.clearToken).toBe(false);
  });

  it('shows who may push the branch as a switch that cannot be used yet, and says when it will be', () => {
    open(
      project({
        hosted: { name: 'invented-cave', cloneUrl: 'https://git.example.invalid/silexgis/invented-cave.git', protectBranch: false, pushers: 2, tagPublications: true },
      }),
    );
    const row = screen.getByTestId('pipeline-protect-branch');
    expect(row).toHaveTextContent('Only SilexGIS changes the branch');
    expect(row).toHaveTextContent('Available once changes can be approved here.');
    expect(within(row).getByRole('switch')).toBeDisabled();
  });

  it('turns the tag of each publication off and on at once, and leaves the switch as it was when refused', async () => {
    setTags.mockReset().mockResolvedValue(undefined);
    open(
      project({
        hosted: { name: 'invented-cave', cloneUrl: 'https://git.example.invalid/silexgis/invented-cave.git', protectBranch: false, pushers: 2, tagPublications: true },
      }),
    );
    const tags = within(screen.getByTestId('pipeline-tag-publications')).getByRole('switch');
    expect(tags).toBeChecked();
    fireEvent.click(tags);
    await waitFor(() => expect(setTags).toHaveBeenLastCalledWith(false));
    await waitFor(() => expect(tags).not.toBeChecked());

    setTags.mockRejectedValue(new ApiError(403, 'acl.forbidden'));
    fireEvent.click(tags);
    await waitFor(() => expect(setTags).toHaveBeenLastCalledWith(true));
    expect(await screen.findByText(i18n.t('pipelines.refusals.forbidden'))).toBeInTheDocument();
    expect(tags).not.toBeChecked();
  });

  it('shows no such switch to somebody who may not change where the link fetches from, nor on a link to an address', () => {
    open(
      project({
        can: rights(false),
        hosted: { name: 'invented-cave', cloneUrl: 'https://git.example.invalid/silexgis/invented-cave.git', protectBranch: false, pushers: 0, tagPublications: true },
      }),
    );
    expect(screen.queryByTestId('pipeline-protect-branch')).toBeNull();
    expect(screen.queryByTestId('pipeline-tag-publications')).toBeNull();
    cleanup();
    open(project());
    expect(screen.queryByTestId('pipeline-protect-branch')).toBeNull();
    expect(screen.queryByTestId('pipeline-tag-publications')).toBeNull();
  });
});

describe('hostedCloneAddress', () => {
  it("is the server's prefix, the name and .git, and nothing before a name is typed", async () => {
    const { hostedCloneAddress } = await import('./hostedLink.ts');
    expect(hostedCloneAddress('https://git.example.invalid/invented-org/', ' cave-a ')).toBe('https://git.example.invalid/invented-org/cave-a.git');
    expect(hostedCloneAddress('https://git.example.invalid/invented-org/', '  ')).toBeNull();
    expect(hostedCloneAddress('https://git.example.invalid/invented-org/', undefined)).toBeNull();
  });
});

describe('sourceRequest', () => {
  const typed = { hostedName: ' typed-name ', hostedExisting: 'shared-repo', repositoryUrl: ' https://git.example.invalid/x.git ', username: 'reader', token: 'invented-token', clearToken: true };

  it('never sends an address, a user name or a token beside a hosted repository, whatever the form still holds', async () => {
    const { sourceRequest } = await import('./hostedLink.ts');
    const none = { repositoryUrl: '', username: null, token: null, clearToken: false };
    expect(sourceRequest('hostedNew', typed, null)).toEqual({ ...none, hosted: { name: 'typed-name', existing: false } });
    expect(sourceRequest('hostedExisting', typed, null)).toEqual({ ...none, hosted: { name: 'shared-repo', existing: true } });
    // A hosted link keeps its own repository, whichever choice the form was left on.
    expect(sourceRequest('external', typed, 'its-own')).toEqual({ ...none, hosted: { name: 'its-own', existing: true } });
  });

  it('sends an address elsewhere as typed, and no hosted repository', async () => {
    const { sourceRequest } = await import('./hostedLink.ts');
    expect(sourceRequest('external', typed, null)).toEqual({
      repositoryUrl: 'https://git.example.invalid/x.git',
      username: 'reader',
      token: 'invented-token',
      clearToken: true,
    });
  });
});
