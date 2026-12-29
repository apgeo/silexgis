// SPDX-License-Identifier: AGPL-3.0-or-later
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../../i18n';
import type { JoinRequest, PipelineJoin } from '../../../api/hooks.ts';
import { legPart, stationPart } from '../../../caveview/modelParts.ts';
import type { SurveyViewerProps } from '../../caveview/SurveyViewer.tsx';
import { COMMIT, aJoin, checked, joinServer, relativeRequest, row, type JoinServer } from './joinTestServer.ts';
import { withSimpleTie } from './joinRequest.ts';

vi.mock('../../../auth/auth.tsx', async () => {
  const actual = await vi.importActual<typeof import('../../../auth/auth.tsx')>('../../../auth/auth.tsx');
  return { ...actual, userManager: { getUser: () => Promise.resolve(null) } };
});
vi.mock('../../../caveview/webglAvailable.ts', () => ({ webglAvailable: () => true }));

/** The viewer on screen, as the page drives it: only one is ever mounted. */
let viewer: SurveyViewerProps | null = null;
let mounted = 0;
vi.mock('../../caveview/SurveyViewer.tsx', async () => {
  const { useLayoutEffect } = await vi.importActual<typeof import('react')>('react');
  function Viewer(props: SurveyViewerProps) {
    // Both are noted when the viewer comes on screen, so that no look at them falls between the two.
    useLayoutEffect(() => {
      viewer = props;
    });
    useLayoutEffect(() => {
      mounted += 1;
      return () => {
        mounted -= 1;
      };
    }, []);
    return <div data-testid="viewer">{props.model.name}</div>;
  }
  return { default: Viewer };
});

let phone = false;
let finger = false;
vi.mock('../../../hooks/useIsMobile.ts', () => ({ useIsMobile: () => phone }));
vi.mock('../../../hooks/useCoarsePointer.ts', () => ({ useCoarsePointer: () => finger }));

vi.stubGlobal('Request', relativeRequest(globalThis.Request));
const { default: JoinModels } = await import('./JoinModels.tsx');
const { useJoinModels } = await import('./useJoinModels.ts');

const REQUEST = withSimpleTie(null, { new: '0@branch', project: '12@north.system' });
const BUILT = { runId: 'r-before', commit: COMMIT, sameCommit: true, modelArtefactId: 'a1', modelFileName: 'cave.lox' };
const NEW_PATHS = ['upload.branch.0', 'upload.branch.1', 'upload.branch.2', 'upload.branch.3', 'upload.branch.4'];
const PROJECT_PATHS = ['system.north.12', 'system.north.13', 'system.1'];

let server: JoinServer;
const onUse = vi.fn();
const onSearch = vi.fn();

function Harness({ join, request }: { join: PipelineJoin; request: JoinRequest | null }) {
  const view = useJoinModels();
  return (
    <>
      <JoinModels join={join} request={request} view={view} onUse={onUse} onSearch={onSearch} />
      <button type="button" onClick={() => view.show('project', '13@north.system')}>
        show 13
      </button>
    </>
  );
}

function show(join: PipelineJoin, request: JoinRequest | null = REQUEST) {
  server = joinServer(join);
  vi.stubGlobal('fetch', (input: Request) => server.fetch(input));
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <App>
        <Harness join={join} request={request} />
      </App>
    </QueryClientProvider>,
  );
}

const load = async (paths: string[]) => {
  await screen.findByTestId('viewer');
  act(() => viewer!.onStationsLoaded!(paths));
};
const turnTo = (name: string) => fireEvent.click(screen.getByText(name, { selector: '.ant-segmented-item-label' }));

beforeEach(async () => {
  await i18n.changeLanguage('en');
  viewer = null;
  mounted = 0;
  phone = false;
  finger = false;
  onUse.mockReset();
  onSearch.mockReset();
  URL.createObjectURL = vi.fn(() => 'blob:http://localhost/one');
  URL.revokeObjectURL = vi.fn();
});
afterEach(cleanup);

describe('pointing at a station of a join', () => {
  it('names the station pressed by its row and changes nothing until it is used', async () => {
    show(aJoin({ before: BUILT }), null);
    await load(NEW_PATHS);
    expect(viewer!.stationCard).toBe(false);
    act(() => viewer!.onPartPick!(stationPart('upload.branch.3')));
    expect(await screen.findByTestId('join-picked')).toHaveTextContent('3@branch');
    expect(onUse).not.toHaveBeenCalled();
    fireEvent.click(screen.getByTestId('join-use'));
    expect(onUse).toHaveBeenCalledWith('new', '3@branch');
  });

  it('asks which end of a leg is meant', async () => {
    show(aJoin(), null);
    await load(NEW_PATHS);
    act(() => viewer!.onPartPick!(legPart('upload.branch.3', 'upload.branch.4')!));
    fireEvent.click(await screen.findByRole('button', { name: '4' }));
    expect(await screen.findByTestId('join-picked')).toHaveTextContent('4@branch');
  });

  it('does not guess between stations of one path, and hands the last part of the name to the list', async () => {
    show(aJoin(), null);
    server.stations.new.push(row('3@branch', { file: 'another.th' }));
    await load(NEW_PATHS);
    act(() => viewer!.onPartPick!(stationPart('upload.branch.3')));
    expect(await screen.findByTestId('join-pick-unclear')).toHaveTextContent('cannot be told apart');
    expect(screen.queryByTestId('join-use')).toBeNull();
    fireEvent.click(screen.getByTestId('join-pick-search'));
    expect(onSearch).toHaveBeenCalledWith('new', '3');
  });

  it("reads the project's model as the account, mounts one viewer at a time and gives the address up", async () => {
    show(aJoin({ before: BUILT }));
    await load(NEW_PATHS);
    turnTo('Project');
    await waitFor(() => expect(viewer!.model).toEqual({ modelUrl: 'blob:http://localhost/one', name: 'cave', format: 'lox' }));
    expect(server.asked).toContain('GET /api/v1/pipeline-runs/r-before/artefacts/a1');
    expect(mounted).toBe(1);
    turnTo('New survey');
    await waitFor(() => expect(URL.revokeObjectURL).toHaveBeenCalledWith('blob:http://localhost/one'));
  });

  it('flies to the tied station and marks every one, then to the one asked for', async () => {
    const two = { ...REQUEST, ties: [...REQUEST.ties!, ...withSimpleTie(null, { new: '1@branch', project: '1@system' }).ties!] };
    show(aJoin({ before: BUILT }), two);
    await load(NEW_PATHS);
    expect(viewer!.focusRequest).toMatchObject({ kind: 'station', ref: 'upload.branch.0' });
    turnTo('Project');
    await waitFor(() => expect(viewer!.model.name).toBe('cave'));
    await load(PROJECT_PATHS);
    expect(viewer!.focusRequest?.ref).toBe('system.north.12');
    expect(viewer!.stationMarks?.map((mark) => mark.station)).toEqual(['system.north.12', 'system.1']);
    fireEvent.click(screen.getByText('show 13'));
    expect(viewer!.focusRequest?.ref).toBe('system.north.13');
  });

  it('says that the model is of an older commit, and that a station only in it cannot be used', async () => {
    show(aJoin({ before: { ...BUILT, sameCommit: false, commit: 'f'.repeat(40) } }));
    turnTo('Project');
    await load(['system.north.99']);
    expect(screen.getByTestId('join-older-model')).toBeInTheDocument();
    act(() => viewer!.onPartPick!(stationPart('system.north.99')));
    expect(await screen.findByTestId('join-pick-unclear')).toHaveTextContent('not in the commit');
  });

  it('offers to build the project when it has no model', async () => {
    show(aJoin({ before: null }));
    turnTo('Project');
    expect(await screen.findByTestId('join-no-model')).toHaveTextContent('no model yet');
    expect(screen.getByTestId('join-build-first-model')).toBeInTheDocument();
  });

  it('shows the joined survey once a trial ended well, to look at and not to pick from', async () => {
    const trial = { runId: 'r-trial', status: 'succeeded' as const, errorCode: null, current: true, createdAt: '', finishedAt: '', modelArtefactId: 'a2', modelFileName: 'joined.3d' };
    show(checked(REQUEST, { trial }));
    turnTo('Joined');
    await waitFor(() => expect(viewer!.model).toMatchObject({ name: 'joined', format: 'survex3d' }));
    expect(viewer!.onPartPick).toBeUndefined();
    expect(screen.queryByTestId('join-pick-bar')).toBeNull();
  });

  it('reads no model on a phone before it is opened, and offers the neighbours of what a finger hit', async () => {
    phone = true;
    finger = true;
    show(aJoin(), null);
    const open = await screen.findByRole('button', { name: /Open the model \(/ });
    expect(viewer).toBeNull();
    fireEvent.click(open);
    await load(NEW_PATHS);
    act(() => viewer!.onPartPick!(stationPart('upload.branch.1')));
    const nearby = await screen.findByTestId('join-nearby');
    expect(nearby).toHaveTextContent('Nearby stations');
    fireEvent.click(screen.getByRole('button', { name: '2' }));
    await waitFor(() => expect(screen.getByTestId('join-picked')).toHaveTextContent('2@branch'));
    expect(screen.getByTestId('join-use')).toHaveStyle({ minHeight: '44px' });
  });
});
