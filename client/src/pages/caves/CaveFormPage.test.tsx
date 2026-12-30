// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { createMemoryRouter, RouterProvider } from 'react-router-dom';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import type { CaveWrite } from '../../api/hooks.ts';
import { ApiError } from '../../api/client.ts';
import { noteVersionOfReading } from '../../api/readingVersion.ts';
import { afterRejectionsAreReported } from '../../testEventLoop.ts';

const updateCave = vi.fn();
const createCave = vi.fn();

/** The cave as the page's read of it answers at this moment; reassigned to stand for a re-read. */
let caveOnScreen: Record<string, unknown> | undefined;
/** What the page's read of the cave failed with, when it failed. */
let caveReadError: unknown;
const refetchCave = vi.fn();

// The newest version the transport has filed for the cave at this moment. It can be ahead of the
// copy the page holds: a save files its own version before the page's re-read of the cave lands.
const versionOnFile = vi.fn<(path: string) => string | undefined>(() => undefined);

vi.mock('../../api/client.ts', async (original) => ({
  ...(await original<typeof import('../../api/client.ts')>()),
  lastReadETag: (path: string) => versionOnFile(path),
}));

// The page's read of the cave, re-delivered when a test stands for a fresh read: the router holds
// its route elements once, so re-rendering the tree from outside would not reach the page.
const readers = new Set<() => void>();
function rereadCave() {
  act(() => readers.forEach((notify) => notify()));
}

vi.mock('../../api/hooks.ts', async () => {
  const { useSyncExternalStore } = await import('react');
  const subscribe = (notify: () => void) => {
    readers.add(notify);
    return () => readers.delete(notify);
  };
  return {
    useCave: () => ({
      data: useSyncExternalStore(subscribe, () => caveOnScreen),
      isPending: caveOnScreen === undefined && caveReadError === undefined,
      isError: caveReadError !== undefined,
      error: caveReadError ?? null,
      refetch: refetchCave,
    }),
    useCaveTypes: () => ({ data: [{ id: 1, name: 'Cave' }] }),
    useRockTypes: () => ({ data: [] }),
    useFeatureTypes: () => ({ data: [] }),
    useCreateCave: () => ({ mutateAsync: createCave, isPending: false }),
    useUpdateCave: () => ({ mutateAsync: updateCave, isPending: false }),
    // The caving-group picker the access section shows once "Caving group" is chosen.
    useCavingGroups: () => ({ data: [{ id: 'group-1', name: 'Speo Club', slug: 'speo-club' }], isLoading: false }),
    useCreateCavingGroup: () => ({ mutateAsync: vi.fn(), isPending: false }),
    useCan: () => false,
  };
});

const { default: CaveFormPage } = await import('./CaveFormPage.tsx');

const path = '/api/v1/caves/cave-1';
const onFile = (version: string) =>
  versionOnFile.mockImplementation((asked) => (asked === path ? version : undefined));

function aCave(overrides: Record<string, unknown> = {}) {
  return {
    id: 'cave-1',
    name: 'Peștera de Test',
    caveTypeId: 1,
    description: null,
    properties: {},
    parents: [],
    cavingGroupId: null,
    visibility: 'public',
    locationProtected: false,
    isShowCave: false,
    explorationStatus: 'unknown',
    ...overrides,
  };
}

/** A cave as a read answered at `version` carried it. */
function aCaveAt(version: string, overrides: Record<string, unknown> = {}) {
  const cave = aCave(overrides);
  noteVersionOfReading(cave, new Response(null, { headers: { ETag: version } }));
  return cave;
}

/** The page under a data router, as in the application, so leaving it can be asked about. */
let router: ReturnType<typeof createMemoryRouter>;

function page(history: string[] = ['/caves/cave-1/edit']) {
  router = createMemoryRouter(
    [
      { path: '/caves/:id/edit', element: <CaveFormPage /> },
      { path: '/caves/:id', element: <div data-testid="cave-sheet" /> },
      { path: '/map', element: <div data-testid="map-page" /> },
    ],
    { initialEntries: history, initialIndex: history.length - 1 },
  );
  return (
    <App>
      <RouterProvider router={router} />
    </App>
  );
}

const nameInput = (container: HTMLElement) => container.querySelector('#name') as HTMLInputElement;

beforeEach(() => {
  updateCave.mockReset().mockResolvedValue({ id: 'cave-1' });
  createCave.mockReset();
  versionOnFile.mockReset().mockReturnValue(undefined);
  caveOnScreen = aCave();
  caveReadError = undefined;
  refetchCave.mockReset();
});
afterEach(cleanup);

describe('editing a cave that has not been read', () => {
  it('shows no form, and so offers no save, while the cave is still being read', async () => {
    caveOnScreen = undefined;
    render(page());

    await afterRejectionsAreReported();
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
    expect(updateCave).not.toHaveBeenCalled();
  });

  it('says the read failed and offers it again rather than a blank form that saves', async () => {
    caveOnScreen = undefined;
    caveReadError = new ApiError(503, undefined);
    render(page());

    fireEvent.click(await screen.findByTestId('read-failed-retry'));
    expect(refetchCave).toHaveBeenCalledTimes(1);
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
    expect(updateCave).not.toHaveBeenCalled();
  });
});

/**
 * The page reads the cave again under the form — on a return to the browser tab, after an entrance
 * is edited elsewhere — and each read is a new object with a newer version filed beside it.
 */
describe('editing a cave the page reads again meanwhile', () => {
  it('keeps what somebody typed when the cave is read again with a change in it', async () => {
    onFile('"1"');
    const view = render(page());
    await waitFor(() => expect(nameInput(view.container)).toHaveValue('Peștera de Test'));

    fireEvent.change(screen.getByLabelText('Description'), {
      target: { value: 'A long description somebody is part way through' },
    });

    onFile('"2"');
    caveOnScreen = aCave({ name: 'Renamed by somebody else' });
    rereadCave();

    expect(screen.getByLabelText('Description')).toHaveValue(
      'A long description somebody is part way through',
    );
    expect(nameInput(view.container)).toHaveValue('Peștera de Test');
  });

  it('saves against the version the form was filled from, so a change made meanwhile is refused', async () => {
    onFile('"1"');
    caveOnScreen = aCaveAt('"1"');
    const view = render(page());
    await waitFor(() => expect(nameInput(view.container)).toHaveValue('Peștera de Test'));

    onFile('"2"');
    caveOnScreen = aCaveAt('"2"', { name: 'Renamed by somebody else' });
    rereadCave();

    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updateCave).toHaveBeenCalledTimes(1));
    const sent = updateCave.mock.calls[0][0] as { body: CaveWrite; ifMatch?: string };
    expect(sent.ifMatch).toBe('"1"');
    expect(sent.body.name).toBe('Peștera de Test');
  });

  // A save files the version it produced as soon as it answers, while the page still holds the cave
  // from before it until its re-read lands. A form opened in that gap is filled from the older copy;
  // saved under the newer version, its older values would be taken over the save that came first.
  it('saves under the version of the copy it was filled from, though a newer one is on file', async () => {
    caveOnScreen = aCaveAt('"1"');
    onFile('"2"');
    const view = render(page());
    await waitFor(() => expect(nameInput(view.container)).toHaveValue('Peștera de Test'));

    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updateCave).toHaveBeenCalledTimes(1));
    const sent = updateCave.mock.calls[0][0] as { body: CaveWrite; ifMatch?: string };
    expect(sent.ifMatch).toBe('"1"');
  });

  it('leaves a stale-version refusal to the one conflict warning and stays on the form', async () => {
    updateCave.mockRejectedValue(new ApiError(412, 'concurrency.version_mismatch'));
    const view = render(page());
    await waitFor(() => expect(nameInput(view.container)).toHaveValue('Peștera de Test'));

    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updateCave).toHaveBeenCalledTimes(1));

    // A second press refused for another reason draws its own sentence. Messages are drawn in the
    // order they were asked for, so once that one is on screen anything the stale refusal had
    // asked for would be too — no wait on the clock is needed to see that it asked for nothing.
    updateCave.mockRejectedValue(new ApiError(403, 'forbidden'));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(FORBIDDEN)).toBeInTheDocument();
    expect(screen.queryByText(SAVE_FAILED)).toBeNull();
    expect(screen.queryByText(CONFLICT)).toBeNull();
    expect(screen.queryByTestId('cave-sheet')).toBeNull();
  });
});

const SAVE_FAILED = 'The operation failed. Please try again.';
const FORBIDDEN = 'You are not allowed to make that change.';
const CONFLICT = 'Someone else changed this since you loaded it. Reload and reapply your changes.';

describe('what a cave save sends', () => {
  it('sends the form with the cave’s own fields, parent and group carried over unchanged', async () => {
    caveOnScreen = aCave({
      properties: { clubCode: 'K-12', notOnThisForm: { kept: true } },
      parents: [
        { id: 'karst-area', isPrimary: false },
        { id: 'massif', isPrimary: true },
      ],
      cavingGroupId: 'group-1',
      visibility: 'internal',
      locationProtected: true,
    });
    const view = render(page());
    await waitFor(() => expect(nameInput(view.container)).toHaveValue('Peștera de Test'));
    fireEvent.change(nameInput(view.container), { target: { value: 'Peștera Nouă' } });

    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updateCave).toHaveBeenCalledTimes(1));
    const { body } = updateCave.mock.calls[0][0] as { body: CaveWrite };
    expect(body).toMatchObject({
      name: 'Peștera Nouă',
      caveTypeId: 1,
      visibility: 'internal',
      locationProtected: true,
      isShowCave: false,
      explorationStatus: 'unknown',
      cavingGroupId: 'group-1',
      parentId: 'massif',
      properties: { clubCode: 'K-12', notOnThisForm: { kept: true } },
    });
    expect(await screen.findByTestId('cave-sheet')).toBeInTheDocument();
  });

  it('sends back what is stored in the sections nobody opened', async () => {
    const stored = {
      rockAge: 'Jurassic',
      depth: 42,
      isShowCave: true,
      showCaveLength: 120,
      discoverer: 'An invented caver',
      allEntrancesRecorded: false,
    };
    caveOnScreen = aCave(stored);
    const view = render(page());
    await waitFor(() => expect(nameInput(view.container)).toHaveValue('Peștera de Test'));

    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updateCave).toHaveBeenCalledTimes(1));
    const { body } = updateCave.mock.calls[0][0] as { body: CaveWrite };
    expect(body).toMatchObject(stored);
  });

  it.each([
    ['nobody has said', null, 'Yes', true],
    ['it was yes', true, 'Not stated', null],
    ['it was not', false, 'No', false],
  ] as const)('keeps three answers about the recorded entrances, starting where %s', async (_label, stored, press, sent) => {
    caveOnScreen = aCave({ allEntrancesRecorded: stored });
    const view = render(page());
    await waitFor(() => expect(nameInput(view.container)).toHaveValue('Peștera de Test'));
    fireEvent.click(screen.getByRole('button', { name: /Discovery/ }));
    const answers = within(screen.getByTestId('cave-all-entrances'));
    const shown = { null: 'Not stated', true: 'Yes', false: 'No' }[String(stored) as 'null' | 'true' | 'false'];
    expect(answers.getByRole('radio', { name: shown })).toBeChecked();

    fireEvent.click(answers.getByRole('radio', { name: press }));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updateCave).toHaveBeenCalledTimes(1));
    const { body } = updateCave.mock.calls[0][0] as { body: CaveWrite };
    expect(body.allEntrancesRecorded).toBe(sent);
  });

  it.each([
    ['refused for want of the right', new ApiError(403, 'forbidden'), FORBIDDEN],
    ['cut off by a lost connection', new TypeError('Failed to fetch'), SAVE_FAILED],
  ])('names a save %s and stays on the form with what was typed', async (_label, failure, words) => {
    updateCave.mockRejectedValue(failure);
    const view = render(page());
    await waitFor(() => expect(nameInput(view.container)).toHaveValue('Peștera de Test'));
    fireEvent.change(nameInput(view.container), { target: { value: 'Peștera Nouă' } });

    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText(words)).toBeInTheDocument();
    expect(screen.queryByTestId('cave-sheet')).toBeNull();
    expect(nameInput(view.container)).toHaveValue('Peștera Nouă');
  });
});

describe('CaveFormPage left with typed work', () => {
  /** Opened from the cave's sheet, so Cancel has somewhere to go back to. */
  function fromSheet() {
    return page(['/caves/cave-1', '/caves/cave-1/edit']);
  }

  const cancel = () => fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));

  it('goes back at once when nothing was typed', async () => {
    const view = render(fromSheet());
    await waitFor(() => expect(nameInput(view.container)).toHaveValue('Peștera de Test'));
    cancel();
    expect(await screen.findByTestId('cave-sheet')).toBeInTheDocument();
  });

  it('asks before Cancel throws typing away, and stays on the form until told', async () => {
    const view = render(fromSheet());
    await waitFor(() => expect(nameInput(view.container)).toHaveValue('Peștera de Test'));
    fireEvent.change(screen.getByLabelText('Description'), { target: { value: 'Half a description' } });
    cancel();
    expect((await screen.findAllByText('Discard your changes?')).length).toBeGreaterThan(0);
    expect(screen.queryByTestId('cave-sheet')).toBeNull();
    expect(screen.getByLabelText('Description')).toHaveValue('Half a description');
    fireEvent.click(screen.getByTestId('discard-confirm'));
    expect(await screen.findByTestId('cave-sheet')).toBeInTheDocument();
    // The one question was the whole of it: the move back was not asked about a second time.
    expect(screen.getAllByTestId('discard-confirm')).toHaveLength(1);
  });

  it('asks before a move to another page throws typing away, and stays until told', async () => {
    const view = render(fromSheet());
    await waitFor(() => expect(nameInput(view.container)).toHaveValue('Peștera de Test'));
    fireEvent.change(screen.getByLabelText('Description'), { target: { value: 'Half a description' } });

    await act(async () => {
      void router.navigate('/map');
    });
    expect((await screen.findAllByText('Discard your changes?')).length).toBeGreaterThan(0);
    fireEvent.click(screen.getByRole('button', { name: 'Keep editing' }));
    expect(screen.queryByTestId('map-page')).toBeNull();
    expect(screen.getByLabelText('Description')).toHaveValue('Half a description');

    await act(async () => {
      void router.navigate(-1);
    });
    await waitFor(() => expect(screen.getAllByTestId('discard-confirm')).toHaveLength(2));
    fireEvent.click(screen.getAllByTestId('discard-confirm')[1]);
    expect(await screen.findByTestId('cave-sheet')).toBeInTheDocument();
  });

  it('lets a move away through unasked when nothing was typed', async () => {
    const view = render(fromSheet());
    await waitFor(() => expect(nameInput(view.container)).toHaveValue('Peștera de Test'));
    await act(async () => {
      void router.navigate('/map');
    });
    expect(await screen.findByTestId('map-page')).toBeInTheDocument();
  });

  it('opens the saved cave without asking, the typing being saved', async () => {
    const view = render(fromSheet());
    await waitFor(() => expect(nameInput(view.container)).toHaveValue('Peștera de Test'));
    fireEvent.change(screen.getByLabelText('Description'), { target: { value: 'A finished description' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByTestId('cave-sheet')).toBeInTheDocument();
    expect(screen.queryAllByTestId('discard-confirm')).toHaveLength(0);
  });

  it('opens the saved cave at its top, not where the form was scrolled to', async () => {
    // The application scrolls one element, the main content area, and it outlives the move from
    // the form to the cave: left alone, the cave opens as far down as the form was read.
    const main = document.createElement('div');
    main.id = 'main-content';
    document.body.appendChild(main);
    try {
      const view = render(fromSheet(), { container: main });
      await waitFor(() => expect(nameInput(view.container)).toHaveValue('Peștera de Test'));
      main.scrollTop = 900;
      fireEvent.click(screen.getByRole('button', { name: 'Save' }));
      expect(await screen.findByTestId('cave-sheet')).toBeInTheDocument();
      expect(main.scrollTop).toBe(0);
    } finally {
      main.remove();
    }
  });

  it('has the browser ask before a reload or a closed tab only while something is typed', async () => {
    const unloadAsks = () => {
      const event = new Event('beforeunload', { cancelable: true });
      window.dispatchEvent(event);
      return event.defaultPrevented;
    };
    const view = render(fromSheet());
    await waitFor(() => expect(nameInput(view.container)).toHaveValue('Peștera de Test'));
    expect(unloadAsks()).toBe(false);
    fireEvent.change(screen.getByLabelText('Description'), { target: { value: 'Half a description' } });
    expect(unloadAsks()).toBe(true);
  });
});

describe('a refused save on the long cave form', () => {
  it('says beside Save how many fields need attention, and stops saying it once they are fixed', async () => {
    const { container } = render(page());
    await vi.waitFor(() => expect(nameInput(container)).toHaveValue(caveOnScreen!.name as string));

    fireEvent.change(nameInput(container), { target: { value: '' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    // The failed field sits sections above the button; this line is what the reader sees.
    expect(await screen.findByTestId('form-attention')).toHaveTextContent('1 field needs attention');
    expect(updateCave).not.toHaveBeenCalled();

    fireEvent.change(nameInput(container), { target: { value: 'Peștera Nouă' } });
    await vi.waitFor(() => expect(screen.queryByTestId('form-attention')).toBeNull());
  });

  it('opens a folded section to show the field that refused the save, and puts the cursor in it', async () => {
    const { container } = render(page());
    await vi.waitFor(() => expect(nameInput(container)).toHaveValue(caveOnScreen!.name as string));

    fireEvent.change(nameInput(container), { target: { value: '' } });
    const identification = screen.getByRole('button', { name: /Identification/ });
    fireEvent.click(identification);
    await vi.waitFor(() => expect(identification).toHaveAttribute('aria-expanded', 'false'));

    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    await vi.waitFor(() => expect(identification).toHaveAttribute('aria-expanded', 'true'));
    await vi.waitFor(() => expect(document.activeElement).toBe(nameInput(container)));
    expect(updateCave).not.toHaveBeenCalled();
  });
});

describe('a cave marked for a caving group', () => {
  async function accessSection() {
    const view = render(page());
    await waitFor(() => expect(nameInput(view.container)).toHaveValue('Peștera de Test'));
    if (!screen.queryByTestId('cave-form-caving-group')) {
      fireEvent.click(screen.getByText('Access'));
    }
    await screen.findByTestId('cave-form-caving-group');
    return view;
  }

  it('warns that only its editors can see it while no group is named, and saves it as it is', async () => {
    caveOnScreen = aCave({ visibility: 'cavingGroup', cavingGroupId: null });
    await accessSection();
    expect(screen.getByTestId('cave-form-unnamed-group-warning')).toHaveTextContent(/No caving group is named/);

    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updateCave).toHaveBeenCalledTimes(1));
    const { body } = updateCave.mock.calls[0][0] as { body: CaveWrite };
    expect(body).toMatchObject({ visibility: 'cavingGroup', cavingGroupId: null });
  });

  it('sends no group once the editor clears the picker, rather than keeping the stored one', async () => {
    caveOnScreen = aCave({ visibility: 'cavingGroup', cavingGroupId: 'group-1' });
    const view = await accessSection();
    const picker = screen.getByTestId('cave-form-caving-group');
    const clear = picker.querySelector('.ant-select-clear') ?? view.container.querySelector('.ant-select-clear');
    expect(clear).not.toBeNull();
    fireEvent.mouseDown(clear!);
    fireEvent.click(clear!);
    await screen.findByTestId('cave-form-unnamed-group-warning');

    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updateCave).toHaveBeenCalledTimes(1));
    const { body } = updateCave.mock.calls[0][0] as { body: CaveWrite };
    expect(body).toMatchObject({ visibility: 'cavingGroup', cavingGroupId: null });
  });

  it('says nothing once the cave names its group, and sends that group', async () => {
    caveOnScreen = aCave({ visibility: 'cavingGroup', cavingGroupId: 'group-1' });
    await accessSection();
    expect(screen.queryByTestId('cave-form-unnamed-group-warning')).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updateCave).toHaveBeenCalledTimes(1));
    const { body } = updateCave.mock.calls[0][0] as { body: CaveWrite };
    expect(body).toMatchObject({ visibility: 'cavingGroup', cavingGroupId: 'group-1' });
  });
});
