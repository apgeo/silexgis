// SPDX-License-Identifier: AGPL-3.0-or-later
//
// A join and its two surveys, invented, behind the routes the page asks, for unit tests: the real
// hooks run against it, so what is tested is what is sent and what is made of the answers.
import type { JoinCheck, JoinFinding, JoinReading, JoinRequest, PipelineJoin, PipelineJoinStation } from '../../../api/hooks.ts';

export const JOIN_ID = '00000000-0000-0000-0000-00000000a001';
export const COMMIT = 'abcdef0123456789abcdef0123456789abcdef01';

export function aReading(over: Partial<JoinReading> = {}): JoinReading {
  return {
    newStations: 60,
    projectStations: 3,
    targets: [{ id: 'main', thconfig: 'thconfig' }],
    target: 'main',
    roots: ['system'],
    rootCount: 1,
    newFile: 'branch.th',
    newSurvey: 'branch',
    newMaps: [],
    projectMaps: [],
    newFixes: 0,
    newSystems: [],
    projectSystems: [],
    caveProtected: false,
    uploadDeclination: null,
    sketches: 0,
    ...over,
  };
}

export function aCheck(over: Partial<JoinCheck> = {}): JoinCheck {
  return {
    revision: 1,
    findings: [],
    choices: { place: { file: 'caves/north.th', survey: 'north.system' }, folder: 'surveys', ownFixes: 'comment', tiePlaces: [] },
    files: [
      { path: 'caves/north.th', new: false, sizeBytes: 900, addedLines: 2, removedLines: 0 },
      { path: 'surveys/branch.th', new: true, sizeBytes: 400, addedLines: 20, removedLines: 0 },
    ],
    positionInFiles: false,
    ...over,
  };
}

export function aJoin(over: Partial<PipelineJoin> = {}): PipelineJoin {
  return {
    id: JOIN_ID,
    projectId: 'p1',
    projectName: 'Invented system',
    branch: 'main',
    uploadId: 'u1',
    uploadTitle: 'Invented branch',
    caveId: 'c1',
    state: 'ready',
    errorCode: null,
    commit: COMMIT,
    moved: false,
    revision: 0,
    request: null,
    reading: aReading(),
    check: null,
    checkCurrent: false,
    before: { runId: 'r-before', commit: COMMIT, sameCommit: true, modelArtefactId: null, modelFileName: null },
    trial: null,
    canTry: false,
    cannotTryCode: 'pipeline_join.not_checked',
    canDownload: false,
    refreshAfter: '2026-01-01T00:00:00Z',
    createdAt: '2026-01-01T00:00:00Z',
    expiresAt: '2036-01-01T00:00:00Z',
    ...over,
  };
}

/** The same join once its request was checked: tried and downloaded unless something stops it. */
export function checked(request: JoinRequest, over: Partial<PipelineJoin> = {}, findings: JoinFinding[] = []): PipelineJoin {
  const stopped = findings.some((finding) => finding.level === 'stops');
  return aJoin({
    state: 'checked',
    revision: 1,
    request,
    check: aCheck({ findings, files: stopped ? [] : aCheck().files }),
    checkCurrent: true,
    canTry: !stopped,
    cannotTryCode: stopped ? 'pipeline_join.stopped' : null,
    canDownload: !stopped,
    ...over,
  });
}

export const row = (name: string, over: Partial<PipelineJoinStation> = {}): PipelineJoinStation => {
  const [station, survey = ''] = name.split('@');
  return { name, station: station!, survey, path: [...survey.split('.').reverse(), station].filter(Boolean).join('.'), file: 'a.th', hint: null, ...over };
};

export interface JoinServer {
  join: PipelineJoin;
  stations: Record<'new' | 'project', PipelineJoinStation[]>;
  /** Every request as "METHOD path?query", in the order it came. */
  asked: string[];
  /** The bodies of the requests that changed something. */
  sent: unknown[];
  /** Answers a route in place of the ordinary answer; undefined goes on to that. */
  answer: (method: string, path: string, body: unknown) => Response | undefined;
  fetch: (input: Request) => Promise<Response>;
}

export const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json' } });

const PAGE = 50;

export function joinServer(join: PipelineJoin = aJoin()): JoinServer {
  const server: JoinServer = {
    join,
    stations: {
      new: [row('0@branch', { hint: 'endOfPassage' }), ...Array.from({ length: 59 }, (_, index) => row(`${index + 1}@branch`))],
      project: [row('12@north.system'), row('13@north.system'), row('1@system')],
    },
    asked: [],
    sent: [],
    answer: () => undefined,
    fetch: async (input) => {
      const url = new URL(input.url);
      const text = input.method === 'GET' ? '' : await input.clone().text();
      const body: unknown = text === '' ? undefined : JSON.parse(text);
      server.asked.push(`${input.method} ${url.pathname}${url.search}`);
      if (body !== undefined) {
        server.sent.push(body);
      }
      return server.answer(input.method, url.pathname, body) ?? ordinary(input.method, url, body);
    },
  };

  function ordinary(method: string, url: URL, body: unknown): Response {
    const root = `/api/v1/pipeline-joins/${server.join.id}`;
    if (url.pathname === '/api/v1/pipelines/status') {
      return json({ enabled: true, compilerAvailable: true, pollMinutes: 5 });
    }
    if (url.pathname.endsWith('/summary')) {
      return json({ name: 'Invented Cave', permissions: { canWrite: true } });
    }
    if (url.pathname === `/api/v1/survey-uploads/${server.join.uploadId}`) {
      return json({
        id: server.join.uploadId,
        status: 'succeeded',
        files: [],
        artefacts: [{ kind: 'lox', name: 'branch.lox', sizeBytes: 950, contentUrl: '/api/v1/files/f1/content?token=t' }],
      });
    }
    if (url.pathname.startsWith('/api/v1/pipeline-runs/')) {
      return new Response('invented model');
    }
    if (method === 'GET' && url.pathname === root) {
      return json(server.join);
    }
    if (url.pathname === `${root}/stations`) {
      const q = (url.searchParams.get('q') ?? '').toLowerCase();
      const after = Number(url.searchParams.get('after') ?? '0');
      const rows = server.stations[url.searchParams.get('side') as 'new' | 'project'].filter(
        (station) => station.name.toLowerCase().includes(q) || station.path.toLowerCase().includes(q),
      );
      const next = after + PAGE;
      return json({ items: rows.slice(after, next), next: next < rows.length ? next : null, total: rows.length });
    }
    if (url.pathname === `${root}/places`) {
      return json([
        { file: 'caves/north.th', survey: 'north.system', reason: 'survey-itself', chosen: true },
        { file: 'system.th', survey: 'system', reason: 'above', chosen: false },
      ]);
    }
    if (method === 'PUT' && url.pathname === `${root}/request`) {
      const change = body as { revision: number; request: JoinRequest };
      if (change.revision !== server.join.revision) {
        return json({ code: 'pipeline_join.out_of_date' }, 409);
      }
      server.join = checked(change.request, {
        revision: change.revision + 1,
        check: aCheck({ revision: change.revision + 1 }),
      });
      return json(server.join);
    }
    if (url.pathname === `${root}/diff`) {
      return json({ text: '--- caves/north.th\n+++ caves/north.th\n@@ -1 +1,2 @@\n survey north\n+input ../surveys/branch\n', truncated: false });
    }
    if (method === 'POST' && url.pathname === `${root}/refresh`) {
      server.join = { ...server.join, state: 'preparing', moved: false };
      return json(server.join);
    }
    if (method === 'DELETE') {
      return new Response(null, { status: 204 });
    }
    return json({ code: 'not_found' }, 404);
  }

  return server;
}

/** A request made of a relative address, as the browser allows and the test's own runtime does not. */
export const relativeRequest = (Original: typeof Request) =>
  class extends Original {
    constructor(input: RequestInfo | URL, init?: RequestInit) {
      super(typeof input === 'string' ? new URL(input, 'http://localhost') : input, init);
    }
  };
