// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import i18n from '../../i18n';
import { ApiError } from '../../api/client.ts';
import type {
  PipelineWorker,
  PipelineWorkerChange,
  PipelineWorkerIssue,
  PipelineWorkerToken,
} from '../../api/hooks/pipelineWorkers.ts';

// The build workers' page over an invented list: what each caller is offered, the token that is
// shown once, the questions asked before a machine is given more, and the offer of a new token after
// it was. The server decides what is allowed; its own tests hold that.

const ME = { id: 'u-me', displayName: 'Ana Inventata', userName: 'ana' };
const OTHER = { id: 'u-other', displayName: 'Ion A.' };
const TOKEN = 'sgw_ABCDEFGH-an-invented-token-for-the-test-only';

const state = {
  capabilities: { domains: { settings: 'read, write' }, isFullAdmin: true } as { domains: Record<string, string>; isFullAdmin: boolean },
  enabled: true,
  prefer: 'local' as 'local' | 'workers',
  workers: [] as PipelineWorker[],
  issued: [] as PipelineWorkerIssue[],
  changed: [] as { id: string; body: PipelineWorkerChange }[],
  renewed: [] as string[],
  withdrawn: [] as { id: string; stopReuse: boolean }[],
  forgotten: 0,
  refuse: null as unknown,
};

let redraw = () => {};

function worker(over: Partial<PipelineWorker> = {}): PipelineWorker {
  return {
    id: 'w1',
    name: 'invented-workstation',
    tokenPrefix: 'sgw_QWERTYUI',
    tokenSetBy: ME,
    tokenSetAt: '2026-12-20T10:00:00Z',
    capabilities: ['therion'],
    operator: ME,
    operatorActive: true,
    exactLocations: false,
    exactLocationsSetBy: null,
    exactLocationsSetAt: null,
    sandboxAttested: true,
    sandboxAttestedBy: OTHER,
    sandboxAttestedAt: '2026-12-20T11:00:00Z',
    sandboxNote: null,
    onDemand: false,
    maxConcurrent: 2,
    enabled: true,
    createdAt: '2026-12-20T10:00:00Z',
    revokedAt: null,
    reuseStoppedAt: null,
    lastSeenAt: '2026-12-25T09:59:00Z',
    online: true,
    software: 'silexgis 0.1',
    protocol: 1,
    reported: null,
    offers: [{ capability: 'therion', offered: true, reason: null }],
    notOffered: [],
    holding: 1,
    mayEdit: true,
    ...over,
  };
}

vi.mock('../../api/hooks.ts', async (original) => ({
  ...(await original<typeof import('../../api/hooks.ts')>()),
  useCapabilities: () => ({ data: state.capabilities }),
  useMe: () => ({ data: ME }),
}));

vi.mock('../../api/hooks/access.ts', async (original) => ({
  ...(await original<typeof import('../../api/hooks/access.ts')>()),
  useCapabilities: () => ({ data: state.capabilities }),
  useUserSearch: () => ({ data: [OTHER].map((user) => ({ id: user.id, label: user.displayName, email: null })) }),
}));

vi.mock('../../api/hooks/pipelineWorkers.ts', () => {
  const refuse = () => {
    if (state.refuse) throw state.refuse;
  };
  const put = (now: PipelineWorker) => {
    state.workers = state.workers.map((held) => (held.id === now.id ? now : held));
    redraw();
    return now;
  };
  return {
    usePipelineWorkers: () => ({
      isPending: false,
      isError: false,
      data: { enabled: state.enabled, prefer: state.prefer, capabilities: ['therion'], workers: state.workers },
    }),
    usePipelineWorkerActions: () => ({
      issue: {
        isPending: false,
        reset: () => void (state.forgotten += 1),
        mutateAsync: async (body: PipelineWorkerIssue): Promise<PipelineWorkerToken> => {
          refuse();
          state.issued.push(body);
          return { worker: worker({ id: 'w-new', name: body.name }), token: TOKEN };
        },
      },
      renew: {
        isPending: false,
        reset: () => void (state.forgotten += 1),
        mutateAsync: async (id: string): Promise<PipelineWorkerToken> => {
          refuse();
          state.renewed.push(id);
          const held = state.workers.find((one) => one.id === id)!;
          return { worker: put({ ...held, tokenSetAt: '2026-12-25T10:00:00Z' }), token: TOKEN };
        },
      },
      change: {
        isPending: false,
        mutateAsync: async ({ id, body }: { id: string; body: PipelineWorkerChange }) => {
          refuse();
          state.changed.push({ id, body });
          const held = state.workers.find((one) => one.id === id)!;
          const { operatorUserId, ...rest } = body;
          return put({
            ...held,
            ...(rest as Partial<PipelineWorker>),
            ...(operatorUserId && { operator: operatorUserId === ME.id ? ME : OTHER }),
          });
        },
      },
      withdraw: {
        isPending: false,
        mutateAsync: async (asked: { id: string; stopReuse: boolean }) => {
          refuse();
          state.withdrawn.push(asked);
        },
      },
    }),
  };
});

const { default: PipelineWorkersPage } = await import('./PipelineWorkersPage.tsx');

function show() {
  const page = (
    <App>
      <PipelineWorkersPage />
    </App>
  );
  const view = render(page);
  redraw = () => view.rerender(
    <App>
      <PipelineWorkersPage />
    </App>,
  );
}

const press = (testId: string) => fireEvent.click(screen.getByTestId(testId));
const save = () => press('pipeline-worker-form-save');

/** The question a switch or a new token asks: the last one opened, which has to be the one of that title. */
async function question(title: string): Promise<HTMLElement> {
  return await waitFor(() => {
    const asked = Array.from(document.querySelectorAll<HTMLElement>('.ant-modal-confirm')).at(-1);
    expect(asked?.querySelector('.ant-modal-confirm-title')).toHaveTextContent(title);
    return asked!;
  });
}

async function answer(title: string, button: string) {
  fireEvent.click(within(await question(title)).getByRole('button', { name: button }));
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  Object.assign(state, {
    capabilities: { domains: { settings: 'read, write' }, isFullAdmin: true },
    enabled: true,
    prefer: 'local',
    workers: [worker()],
    issued: [],
    changed: [],
    renewed: [],
    withdrawn: [],
    forgotten: 0,
    refuse: null,
  });
});

afterEach(cleanup);

describe('the build workers page', () => {
  it('lists each worker with its state, who answers for it, what it may be sent and why it is offered nothing', () => {
    state.workers = [
      worker(),
      worker({
        id: 'w2',
        name: 'invented-laptop',
        online: false,
        operator: null,
        operatorActive: false,
        exactLocations: true,
        exactLocationsSetBy: OTHER,
        exactLocationsSetAt: '2026-12-21T10:00:00Z',
        offers: [{ capability: 'therion', offered: false, reason: 'operator_missing' }],
        // Put right since its last request, so it is said no more; the other still holds of builds.
        notOffered: [{ reason: 'sandbox_not_attested', count: 4 }, { reason: 'limits_too_small', count: 2 }],
      }),
      worker({ id: 'w3', name: 'invented-ci', online: false, onDemand: true }),
      worker({ id: 'w4', name: 'invented-old', enabled: false, offers: [{ capability: 'therion', offered: false, reason: 'disabled' }] }),
      worker({
        id: 'w5',
        name: 'invented-gone',
        revokedAt: '2026-12-22T10:00:00Z',
        mayEdit: false,
        exactLocations: true,
        exactLocationsSetBy: OTHER,
        exactLocationsSetAt: '2026-12-21T10:00:00Z',
        sandboxNote: 'an invented note',
      }),
    ];
    show();
    const row = (name: string) => within(screen.getByTestId('pipeline-workers-table')).getByText(name).closest('tr')!;
    expect(row('invented-workstation')).toHaveTextContent('Calling in');
    expect(row('invented-workstation')).toHaveTextContent('Builds it holds: 1 of at most 2');
    expect(row('invented-workstation')).toHaveTextContent('sgw_QWERTYUI…');
    expect(screen.getByTestId('pipeline-worker-trust-invented-workstation')).toHaveTextContent(/Set-up vouched for.*Ion A\..*No protected caves/);
    expect(row('invented-laptop')).toHaveTextContent('Not calling');
    expect(screen.getByTestId('pipeline-worker-operator-invented-laptop')).toHaveTextContent('Nobody');
    expect(screen.getByTestId('pipeline-worker-trust-invented-laptop')).toHaveTextContent(/Protected caves too.*Ion A\./);
    const why = screen.getByTestId('pipeline-worker-not-offered-invented-laptop');
    expect(why).toHaveTextContent('Nobody who can sign in answers for it.');
    expect(why).toHaveTextContent('SILEXGIS__SurveyCompiler__TimeoutSeconds');
    expect(why).toHaveTextContent('Builds left at its last request: 2.');
    expect(why).not.toHaveTextContent('shipped with SilexGIS');
    expect(row('invented-ci')).toHaveTextContent('Started on demand');
    expect(row('invented-old')).toHaveTextContent('Switched off');
    expect(row('invented-gone')).toHaveTextContent('Withdrawn');
    // Nothing it was trusted with reads as if it still were.
    expect(screen.getByTestId('pipeline-worker-trust-invented-gone').textContent).toBe('Nothing: it was withdrawn.');
    // Nothing is left to do with it but what was not chosen when it was withdrawn.
    expect(within(row('invented-gone')).getAllByRole('button').map((b) => b.textContent)).toEqual(['Stop reusing its results…']);
  });

  it('says that workers are switched off and names the setting, and still works', () => {
    show();
    expect(screen.queryByTestId('pipeline-workers-off')).toBeNull();
    cleanup();
    state.enabled = false;
    show();
    expect(screen.getByTestId('pipeline-workers-off')).toHaveTextContent('SILEXGIS__Pipeline__Workers__Enabled=true');
    expect(screen.getByTestId('pipeline-worker-issue')).toBeEnabled();
  });

  it('issues a worker, and shows its token once with the commands for the machine', async () => {
    show();
    press('pipeline-worker-issue');
    fireEvent.change(screen.getByTestId('pipeline-worker-form-name'), { target: { value: '  invented-new ' } });
    save();
    await waitFor(() => expect(screen.getByTestId('pipeline-worker-token')).toHaveTextContent(TOKEN));
    expect(state.issued).toEqual([
      {
        name: 'invented-new',
        capabilities: ['therion'],
        operatorUserId: ME.id,
        onDemand: false,
        maxConcurrent: 1,
        sandboxAttested: false,
        sandboxNote: null,
        exactLocations: false,
      },
    ]);
    // The commands of the installation guide, as they stand there but for this server's address.
    expect(screen.getByTestId('pipeline-worker-command-token').textContent).toBe(
      "sudo sh -c 'umask 077 && cat > deploy/worker-token && chown 1654:1654 deploy/worker-token'",
    );
    expect(screen.getByTestId('pipeline-worker-command-settings').textContent).toBe(
      [
        'cat > deploy/.env.worker <<END',
        `SILEXGIS__Worker__Server=${window.location.origin}`,
        'SILEXGIS__SurveyCompiler__Mode=service',
        'SILEXGIS__SurveyCompiler__ServiceSecret=$(openssl rand -hex 32)',
        'END',
      ].join('\n'),
    );
    expect(screen.getByTestId('pipeline-worker-command-start').textContent).toBe(
      'docker compose -f deploy/docker-compose.worker.yml --env-file deploy/.env.worker up -d --build',
    );
    // No command holds the token: it would stay in the shell's history.
    expect(screen.getAllByTestId(/^pipeline-worker-command-/).map((c) => c.textContent).join()).not.toContain(TOKEN);

    press('pipeline-worker-token-close');
    await waitFor(() => expect(screen.queryByTestId('pipeline-worker-token')).toBeNull());
    expect(document.body.textContent).not.toContain(TOKEN);
    expect(state.forgotten).toBeGreaterThan(0);
  });

  it('never shows a token again after its dialog was closed', async () => {
    show();
    press('pipeline-worker-issue');
    fireEvent.change(screen.getByTestId('pipeline-worker-form-name'), { target: { value: 'invented-new' } });
    save();
    await screen.findByTestId('pipeline-worker-token');
    press('pipeline-worker-token-close');
    await waitFor(() => expect(screen.queryByTestId('pipeline-worker-token')).toBeNull());

    // Every door of the page opened again: a new worker's form, the record's, the withdrawal's.
    for (const door of ['pipeline-worker-issue', 'pipeline-worker-edit-invented-workstation', 'pipeline-worker-withdraw-invented-workstation']) {
      press(door);
      expect(screen.queryByTestId('pipeline-worker-token')).toBeNull();
      expect(document.body.textContent).not.toContain(TOKEN);
    }

    // And the page itself, left and come back to.
    cleanup();
    show();
    expect(screen.getByTestId('pipeline-workers-page')).toBeVisible();
    expect(screen.queryByTestId('pipeline-worker-token')).toBeNull();
    expect(document.body.textContent).not.toContain(TOKEN);
  });

  it('asks before the set-up is vouched for and before protected caves are switched on, and says what each means', async () => {
    state.workers = [worker({ sandboxAttested: false })];
    show();
    press('pipeline-worker-edit-invented-workstation');
    const sandbox = screen.getByTestId('pipeline-worker-form-sandbox');
    fireEvent.click(sandbox);
    expect(await question('State that this machine runs the shipped set-up?')).toHaveTextContent('The server cannot check this.');
    await answer('State that this machine runs the shipped set-up?', 'Cancel');
    expect(sandbox).not.toBeChecked();

    // The question answered before may still be closing; the next one is the second.
    fireEvent.click(sandbox);
    await waitFor(() => expect(document.querySelectorAll('.ant-modal-confirm')).toHaveLength(2));
    await answer('State that this machine runs the shipped set-up?', 'I state it');
    await waitFor(() => expect(sandbox).toBeChecked());

    const caves = screen.getByTestId('pipeline-worker-form-protected');
    fireEvent.click(caves);
    expect(caves).not.toBeChecked();
    await answer('Let this machine have protected caves?', 'Let it have them');
    await waitFor(() => expect(caves).toBeChecked());

    // Switched off again without a question; what is saved is what was changed, and no more.
    fireEvent.click(caves);
    expect(caves).not.toBeChecked();
    save();
    await waitFor(() => expect(state.changed).toEqual([{ id: 'w1', body: { sandboxAttested: true } }]));
  });

  it('asks before a new token, and shows it with what a machine already set up needs', async () => {
    show();
    press('pipeline-worker-renew-invented-workstation');
    expect(await question('A new token for “invented-workstation”?')).toHaveTextContent(
      'The machine stops working until the new token is put on it. Builds it is running now are tried again.',
    );
    expect(state.renewed).toEqual([]);
    await answer('A new token for “invented-workstation”?', 'Make a new token');
    await waitFor(() => expect(screen.getByTestId('pipeline-worker-token')).toHaveTextContent(TOKEN));
    expect(state.renewed).toEqual(['w1']);
    expect(screen.getByTestId('pipeline-worker-command-restart')).toHaveTextContent('restart worker');
    expect(screen.queryByTestId('pipeline-worker-command-settings')).toBeNull();
  });

  it('withdraws after asking, and stops reusing what the machine built only when that is ticked', async () => {
    show();
    press('pipeline-worker-withdraw-invented-workstation');
    expect(screen.getByTestId('pipeline-worker-withdraw-stop-reuse')).not.toBeChecked();
    press('pipeline-worker-withdraw-confirm');
    await waitFor(() => expect(state.withdrawn).toEqual([{ id: 'w1', stopReuse: false }]));
    await waitFor(() => expect(screen.queryByTestId('pipeline-worker-withdraw-confirm')).toBeNull());

    press('pipeline-worker-withdraw-invented-workstation');
    fireEvent.click(screen.getByTestId('pipeline-worker-withdraw-stop-reuse'));
    press('pipeline-worker-withdraw-confirm');
    await waitFor(() => expect(state.withdrawn.at(-1)).toEqual({ id: 'w1', stopReuse: true }));
  });

  it('keeps "stop reusing its results" within reach on a withdrawn worker until it was done', async () => {
    const gone = worker({ revokedAt: '2026-12-22T10:00:00Z', mayEdit: false });
    state.workers = [gone, worker({ id: 'w2', name: 'invented-done', revokedAt: '2026-12-22T10:00:00Z', reuseStoppedAt: '2026-12-22T10:00:00Z' })];
    show();
    expect(screen.queryByTestId('pipeline-worker-withdraw-invented-workstation')).toBeNull();
    expect(screen.queryByTestId('pipeline-worker-stop-reuse-invented-done')).toBeNull();
    press('pipeline-worker-stop-reuse-invented-workstation');
    fireEvent.click(await screen.findByTestId('pipeline-worker-stop-reuse-confirm'));
    await waitFor(() => expect(state.withdrawn).toEqual([{ id: 'w1', stopReuse: true }]));
  });

  it('keeps the protected-caves switch and the person from an administrator who is not a full one, and says why', () => {
    state.capabilities = { domains: { settings: 'read, write' }, isFullAdmin: false };
    show();
    for (const door of ['pipeline-worker-issue', 'pipeline-worker-edit-invented-workstation']) {
      press(door);
      expect(screen.getByTestId('pipeline-worker-form-protected')).toBeDisabled();
      expect(screen.getByTestId('pipeline-worker-form-sandbox')).toBeEnabled();
      expect(within(screen.getByTestId('pipeline-worker-form-operator')).getByRole('combobox')).toBeDisabled();
      expect(screen.getAllByText(/Only a full administrator can change this\./)).toHaveLength(2);
      cleanup();
      show();
    }
  });

  it('leaves only "switch off" and "withdraw" on a worker the caller may not change, with the reason', async () => {
    state.capabilities = { domains: { settings: 'read, write' }, isFullAdmin: false };
    state.workers = [
      worker({ operator: OTHER, mayEdit: false }),
      worker({ id: 'w2', name: 'invented-trusted', exactLocations: true, mayEdit: false }),
      worker({ id: 'w3', name: 'invented-off', operator: OTHER, enabled: false, mayEdit: false }),
    ];
    show();
    expect(screen.getByTestId('pipeline-worker-edit-invented-workstation')).toBeDisabled();
    expect(screen.getByTestId('pipeline-worker-renew-invented-workstation')).toBeDisabled();
    expect(screen.getByTestId('pipeline-worker-off-invented-workstation')).toBeEnabled();
    expect(screen.getByTestId('pipeline-worker-withdraw-invented-workstation')).toBeEnabled();
    expect(screen.getByTestId('pipeline-worker-why-not-invented-workstation')).toHaveTextContent('Somebody else answers for this machine');
    expect(screen.getByTestId('pipeline-worker-why-not-invented-trusted')).toHaveTextContent('may have protected caves');
    expect(screen.getByTestId('pipeline-worker-on-invented-off')).toBeDisabled();

    // Switching off is sent by itself: with anything beside it the server would refuse it here.
    press('pipeline-worker-off-invented-workstation');
    expect(await screen.findByText('You cannot switch it on again: only a full administrator can.')).toBeInTheDocument();
    press('pipeline-worker-off-confirm');
    await waitFor(() => expect(state.changed).toEqual([{ id: 'w1', body: { enabled: false } }]));
  });

  it('shows the list and no act to somebody who may only read the settings, and nothing to anybody else', () => {
    state.capabilities = { domains: { settings: 'read' }, isFullAdmin: false };
    show();
    expect(screen.getByText('invented-workstation')).toBeInTheDocument();
    expect(screen.queryAllByRole('button')).toHaveLength(0);
    expect(screen.queryAllByRole('switch')).toHaveLength(0);
    cleanup();
    state.capabilities = { domains: { settings: 'none' }, isFullAdmin: false };
    show();
    expect(screen.queryByTestId('pipeline-workers-page')).toBeNull();
  });

  it('words what the server refuses', async () => {
    state.refuse = new ApiError(409, 'pipeline_worker.name_taken');
    show();
    press('pipeline-worker-issue');
    fireEvent.change(screen.getByTestId('pipeline-worker-form-name'), { target: { value: 'invented-workstation' } });
    save();
    expect(await screen.findByText('A build worker of that name is already issued.')).toBeInTheDocument();
    expect(screen.queryByTestId('pipeline-worker-token')).toBeNull();
    // What was typed is still there to be changed.
    expect(screen.getByTestId('pipeline-worker-form-name')).toHaveValue('invented-workstation');
  });
});

describe('the offer of a new token after a change that opened more to a machine', () => {
  async function switchProtectedOn() {
    press('pipeline-worker-edit-invented-workstation');
    fireEvent.click(screen.getByTestId('pipeline-worker-form-protected'));
    await answer('Let this machine have protected caves?', 'Let it have them');
    await waitFor(() => expect(screen.getByTestId('pipeline-worker-form-protected')).toBeChecked());
    save();
  }

  it('is made once protected caves are switched on, replaces nothing by itself, and ends with the new token', async () => {
    const broughtIntoView = vi.fn();
    Element.prototype.scrollIntoView = broughtIntoView;
    show();
    await switchProtectedOn();
    const offer = await screen.findByTestId('pipeline-worker-opened-invented-workstation');
    // It stands above a list that may be scrolled past it.
    expect(broughtIntoView.mock.contexts.some((element) => (element as Element).contains(offer))).toBe(true);
    expect(offer).toHaveTextContent('The token handed out for “invented-workstation” now opens more');
    expect(offer).toHaveTextContent('The survey files of protected caves.');
    expect(state.renewed).toEqual([]);

    press('pipeline-worker-opened-renew-invented-workstation');
    // The usual question is asked here too.
    expect(state.renewed).toEqual([]);
    await answer('A new token for “invented-workstation”?', 'Make a new token');
    await waitFor(() => expect(state.renewed).toEqual(['w1']));
    await waitFor(() => expect(screen.queryByTestId('pipeline-worker-opened-invented-workstation')).toBeNull());
    expect(screen.getByTestId('pipeline-worker-token')).toHaveTextContent(TOKEN);
  });

  it('can be declined, and goes when the permission is taken back', async () => {
    show();
    await switchProtectedOn();
    await screen.findByTestId('pipeline-worker-opened-invented-workstation');
    press('pipeline-worker-opened-keep-invented-workstation');
    expect(screen.queryByTestId('pipeline-worker-opened-invented-workstation')).toBeNull();
    expect(state.renewed).toEqual([]);
    cleanup();

    state.workers = [worker()];
    show();
    await switchProtectedOn();
    await screen.findByTestId('pipeline-worker-opened-invented-workstation');
    press('pipeline-worker-edit-invented-workstation');
    fireEvent.click(screen.getByTestId('pipeline-worker-form-protected'));
    save();
    await waitFor(() => expect(screen.queryByTestId('pipeline-worker-opened-invented-workstation')).toBeNull());
  });

  it('is made when somebody else is named, or another kind of work is allowed', async () => {
    state.workers = [worker(), worker({ id: 'w2', name: 'invented-idle', capabilities: [] })];
    show();
    press('pipeline-worker-edit-invented-workstation');
    fireEvent.mouseDown(within(screen.getByTestId('pipeline-worker-form-operator')).getByRole('combobox'));
    fireEvent.click(await screen.findByText('Ion A.', { selector: '.ant-select-item-option-content' }));
    save();
    expect(await screen.findByTestId('pipeline-worker-opened-invented-workstation')).toHaveTextContent(
      'What the person who answers for it now may open.',
    );
    expect(state.changed).toEqual([{ id: 'w1', body: { operatorUserId: OTHER.id } }]);

    press('pipeline-worker-edit-invented-idle');
    fireEvent.click(screen.getByRole('checkbox', { name: 'Compiling with Therion' }));
    save();
    expect(await screen.findByTestId('pipeline-worker-opened-invented-idle')).toHaveTextContent('Another kind of work.');
  });

  it('is not made for a change that opens nothing', async () => {
    state.workers = [worker({ exactLocations: true, sandboxAttested: false })];
    show();
    press('pipeline-worker-edit-invented-workstation');
    fireEvent.click(screen.getByTestId('pipeline-worker-form-protected'));
    fireEvent.click(screen.getByTestId('pipeline-worker-form-on-demand'));
    fireEvent.click(screen.getByTestId('pipeline-worker-form-sandbox'));
    await answer('State that this machine runs the shipped set-up?', 'I state it');
    await waitFor(() => expect(screen.getByTestId('pipeline-worker-form-sandbox')).toBeChecked());
    save();
    await waitFor(() => expect(state.changed).toHaveLength(1));
    expect(await screen.findByText('The build worker was changed.')).toBeInTheDocument();
    expect(screen.queryByTestId('pipeline-worker-opened-invented-workstation')).toBeNull();
  });
});
