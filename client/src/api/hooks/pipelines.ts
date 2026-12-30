// SPDX-License-Identifier: AGPL-3.0-or-later
import { useRef } from 'react';
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError, api } from '../client.ts';
import type { components } from '../schema';
import { queryKeys } from './queryKeys.ts';
import { refreshAfterWrite, retryUnlessRefused, unwrap, unwrapVoid, useCaveIsGoing } from './shared.ts';

export type PipelineStatus = components['schemas']['PipelineStatusDto'];
export type PipelineProject = components['schemas']['PipelineProjectDto'];
export type PipelineProjectRequest = components['schemas']['PipelineProjectRequest'];
export type PipelineRun = components['schemas']['PipelineRunDto'];
export type PipelineStep = components['schemas']['PipelineStepDto'];
export type PipelineRunStatus = components['schemas']['PipelineStatus'];
export type PipelineProblem = components['schemas']['PipelineProblemDto'];
export type PipelineStepLogPiece = components['schemas']['PipelineStepLogDto'];
export type PipelineProjectRights = components['schemas']['PipelineProjectRightsDto'];
export type PipelineLinkOptions = components['schemas']['PipelineLinkOptionsDto'];
export type PipelineArtefact = components['schemas']['PipelineArtefactDto'];
export type PipelineOutputDocument = components['schemas']['PipelineOutputDocumentOfferDto'];
export type PipelineOutputSaved = components['schemas']['PipelineOutputSavedDto'];
export type SavePipelineOutput = components['schemas']['SavePipelineOutputRequest'];
export type PipelineStepResources = components['schemas']['PipelineStepResourcesDto'];
export type PipelineQueue = components['schemas']['PipelineQueueDto'];
export type PipelineAdminBuilds = components['schemas']['PipelineAdminBuildsDto'];
export type PipelineAdminBuild = components['schemas']['PipelineAdminBuildDto'];
export type PipelineAdminProject = components['schemas']['PipelineAdminProjectDto'];
export type PipelineMapTooLarge = components['schemas']['PipelineMapTooLargeDto'];
export type PipelineScaleProposal = components['schemas']['PipelineScaleProposalDto'];
export type PipelineScaleChange = components['schemas']['PipelineScaleChangeDto'];

/** How often a repository's builds are asked about while one of them has not ended, in milliseconds. */
export const PIPELINE_RUN_POLL_MS = 3000;

/** How often a step's log is asked for more while the step has not ended, in milliseconds. */
export const PIPELINE_LOG_POLL_MS = 2000;

/** How often the administrators' page asks how the queue stands while it is open, in milliseconds. */
export const PIPELINE_QUEUE_POLL_MS = 5000;

/** At most how many pieces of a log one look asks for, one after another, before waiting for the next. */
const LOG_PIECES_PER_LOOK = 16;

const unfinished = (status: PipelineRunStatus) => status === 'queued' || status === 'running';

/**
 * Whether the last look was refused. The query library keeps asking on its interval after an
 * error, and its last good answer — a build not yet ended, a log not yet whole — would keep the
 * asking going for good: a build pruned, a repository unlinked or a right taken away answers the
 * same refusal every time.
 */
const refused = (query: { state: { status: string } }) => query.state.status === 'error';

/** Whether this installation builds surveys from git repositories. Asked once per page load. */
export function usePipelineStatus() {
  return useQuery({
    queryKey: queryKeys.pipelineStatus,
    queryFn: () => unwrap(api.GET('/api/v1/pipelines/status')),
    staleTime: Infinity,
  });
}

/** A JSON Schema the server publishes for a pipeline file or a template's document. Asked once per page load. */
export function usePipelineSchema(name: string | undefined) {
  return useQuery({
    queryKey: queryKeys.pipelineSchema(name ?? ''),
    // The contract gives a published schema no shape of its own.
    queryFn: async () => (await unwrap(api.GET('/api/v1/pipelines/schema/{name}', { params: { path: { name: name! } } }))) as unknown,
    enabled: name !== undefined,
    staleTime: Infinity,
  });
}

/**
 * The repositories linked to a cave; null where the caller may not see the cave's survey, which
 * the server answers as not-found, as it does for a cave that is not there. Asked only where the
 * installation offers repository builds.
 */
export function usePipelineProjects(caveId: string, enabled: boolean) {
  const going = useCaveIsGoing(caveId);
  return useQuery({
    queryKey: queryKeys.pipelineProjects(caveId),
    queryFn: async () => {
      try {
        return await unwrap(api.GET('/api/v1/caves/{caveId}/pipeline-projects', { params: { path: { caveId } } }));
      } catch (error) {
        if (error instanceof ApiError && error.status === 404) {
          return null;
        }
        throw error;
      }
    },
    // Its asker waits for what the installation offers, whose answer may come after the cave was deleted.
    enabled: enabled && !going,
    // Asked again while a publication is queued or under way, so the card sees it end.
    refetchInterval: (query) => (query.state.data?.some((project) => project.applying != null) ? PIPELINE_PUBLICATION_POLL_MS : false),
  });
}

/**
 * A repository's builds, newest first, asked again while one of them has not ended. With
 * <code>kept</code>, only the builds kept by hand, however old: the newest ten would leave out a
 * build kept for years.
 */
export function usePipelineRuns(projectId: string, enabled = true, kept = false) {
  return useQuery({
    // The kept list sits under the builds' own key, so whatever asks the builds again asks it too.
    queryKey: kept ? queryKeys.pipelineKeptRuns(projectId) : queryKeys.pipelineRuns(projectId),
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/pipeline-projects/{id}/runs', {
          params: { path: { id: projectId }, query: kept ? { limit: 50, kept: true } : { limit: 10 } },
        }),
      ),
    refetchInterval: (query) =>
      !refused(query) && query.state.data?.some((run) => unfinished(run.status)) ? PIPELINE_RUN_POLL_MS : false,
    enabled,
  });
}

export function useSavePipelineProject(caveId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, body }: { id?: string; body: PipelineProjectRequest }) =>
      id
        ? unwrap(api.PUT('/api/v1/pipeline-projects/{id}', { params: { path: { id } }, body }))
        : unwrap(api.POST('/api/v1/caves/{caveId}/pipeline-projects', { params: { path: { caveId } }, body })),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) }),
  });
}

/**
 * Unlinks a repository. One with kept builds is refused unless <code>deleteKept</code> says the
 * person was told how many go with it.
 */
export function useDeletePipelineProject(caveId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, deleteKept = false }: { id: string; deleteKept?: boolean }) =>
      unwrapVoid(
        api.DELETE('/api/v1/pipeline-projects/{id}', {
          params: { path: { id }, query: deleteKept ? { deleteKept: true } : {} },
        }),
      ),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) }),
  });
}

/** Starts a build of the branch's head; the builds list is asked again so the queued one shows. */
export function useBuildPipelineProject(caveId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) =>
      unwrap(api.POST('/api/v1/pipeline-projects/{id}/builds', { params: { path: { id } } })),
    onSuccess: (_, id) => {
      // The list may be on its first read, opened right after the press: that one can miss the build.
      void refreshAfterWrite(queryClient, queryKeys.pipelineRuns(id));
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) });
      // A build becomes a version of the cave's survey; the surveys card lists it once it exists.
      void queryClient.invalidateQueries({ queryKey: queryKeys.caveSurveys(caveId) });
    },
  });
}

/** One build, with its steps, asked again while it has not ended. */
export function usePipelineRun(runId: string) {
  return useQuery({
    queryKey: queryKeys.pipelineRun(runId),
    queryFn: () => unwrap(api.GET('/api/v1/pipeline-runs/{runId}', { params: { path: { runId } } })),
    refetchInterval: (query) =>
      !refused(query) && query.state.data && unfinished(query.state.data.status) ? PIPELINE_RUN_POLL_MS : false,
  });
}

/** A step's log as read so far: its text from the start, and whether the step has ended and the log is whole. */
export interface PipelineStepLog {
  text: string;
  nextOffset: number;
  complete: boolean;
  truncated: boolean;
}

/**
 * A step's log, read piece by piece by byte offset: each look asks only for what comes after the
 * offset already read and appends it, so a long log is never read again from its start. Looked at
 * again every two seconds until the server says the step has ended and the log is whole.
 */
export function usePipelineStepLog(runId: string, stepId: string, { enabled }: { enabled: boolean }) {
  // What has been read lives beside the query rather than in it: a look starts where the last one
  // ended, which a query function asked again from scratch would not know.
  const read = useRef<{ key: string; log: PipelineStepLog } | null>(null);
  const key = `${runId}/${stepId}`;
  return useQuery({
    queryKey: queryKeys.pipelineStepLog(runId, stepId),
    queryFn: async () => {
      let log = read.current?.key === key ? read.current.log : { text: '', nextOffset: 0, complete: false, truncated: false };
      for (let look = 0; look < LOG_PIECES_PER_LOOK && !log.complete; look++) {
        const piece = await unwrap(
          api.GET('/api/v1/pipeline-runs/{runId}/steps/{stepId}/log', {
            params: { path: { runId, stepId }, query: { offset: log.nextOffset } },
          }),
        );
        const grew = piece.nextOffset > log.nextOffset;
        log = {
          text: grew ? log.text + piece.text : log.text,
          nextOffset: Math.max(piece.nextOffset, log.nextOffset),
          complete: piece.complete,
          truncated: piece.truncated,
        };
        read.current = { key, log };
        if (!grew) break;
      }
      return log;
    },
    enabled,
    gcTime: 0,
    refetchInterval: (query) => (refused(query) || query.state.data?.complete ? false : PIPELINE_LOG_POLL_MS),
  });
}

/** Asks a build to stop; its project's builds and the build itself are asked again. */
export function useCancelPipelineRun(projectId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (runId: string) =>
      unwrap(api.POST('/api/v1/pipeline-runs/{runId}/cancel', { params: { path: { runId } } })),
    onSuccess: (run) => {
      queryClient.setQueryData(queryKeys.pipelineRun(run.id), run);
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineRuns(projectId) });
    },
  });
}

/**
 * Runs an ended build again as a new build: from the named step, or with none from the step that
 * failed or was stopped. The project's builds are asked again so the new one shows.
 */
export function useRetryPipelineRun(projectId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ runId, fromStep }: { runId: string; fromStep?: string | null }) =>
      unwrap(
        api.POST('/api/v1/pipeline-runs/{runId}/retry', {
          params: { path: { runId } },
          body: { fromStep: fromStep ?? null },
        }),
      ),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineRuns(projectId) }),
  });
}

/**
 * Whether the caller may link a repository to a cave — they may change the cave — and the caving
 * groups they may bind one to; null where the caller may not see the cave's survey. Asked only
 * where the installation offers repository builds. Kept under the cave's repositories, so whatever
 * asks those again asks this too.
 *
 * Given the name a new link is being given, the installation's git server also proposes a
 * repository name from it — the server's rule, so the dialog never proposes a name it would refuse.
 */
export function usePipelineLinkOptions(caveId: string, enabled: boolean, linkName?: string) {
  const going = useCaveIsGoing(caveId);
  return useQuery({
    // A name asked about is one more member under the same key, so whatever asks the options again
    // asks the proposals too.
    queryKey: linkName === undefined ? queryKeys.pipelineLinkOptions(caveId) : [...queryKeys.pipelineLinkOptions(caveId), linkName],
    queryFn: async () => {
      try {
        return await unwrap(
          api.GET('/api/v1/caves/{caveId}/pipeline-projects/link-options', {
            params: { path: { caveId }, ...(linkName === undefined ? {} : { query: { name: linkName } }) },
          }),
        );
      } catch (error) {
        if (error instanceof ApiError && error.status === 404) {
          return null;
        }
        throw error;
      }
    },
    // Its asker waits for the cave's repositories, whose answer may come after the cave was deleted.
    enabled: enabled && !going,
    // While the name is typed, the answer for the name before stays until the new one comes.
    placeholderData: linkName === undefined ? undefined : keepPreviousData,
  });
}

export type PipelineTemplateSummary = components['schemas']['PipelineTemplateSummaryDto'];
export type PipelineTemplate = components['schemas']['PipelineTemplateDto'];
export type PipelineTemplateState = components['schemas']['PipelineTemplateState'];
export type UpdatePipelineTemplateRequest = components['schemas']['UpdatePipelineTemplateRequest'];
export type ValidatePipelineResult = components['schemas']['ValidatePipelineResultDto'];
export type ValidatedProblem = components['schemas']['ValidatedProblemDto'];
export type PipelineVisibility = components['schemas']['Visibility'];

/** A template's reference — `namespace/name@version` — taken apart into the route's three parts. */
export function templateRouteParts(reference: string): { ns: string; name: string; v: number } {
  const at = reference.lastIndexOf('@');
  const slash = reference.indexOf('/');
  return { ns: reference.slice(0, slash), name: reference.slice(slash + 1, at), v: Number(reference.slice(at + 1)) };
}

/**
 * The templates a link's settings can extend: the shipped ones first, then the installation's own,
 * every version that is not a draft — and drafts too, for somebody who may write templates.
 */
export function usePipelineTemplates(enabled = true) {
  return useQuery({
    queryKey: queryKeys.pipelineTemplates,
    queryFn: () => unwrap(api.GET('/api/v1/pipelines/templates', { params: { query: { kind: 'therion-project' } } })),
    enabled,
  });
}

/** One version of a template, whole: its inputs' schema, its body and its example. */
export function usePipelineTemplate(reference: string | null | undefined) {
  return useQuery({
    queryKey: queryKeys.pipelineTemplate(reference ?? ''),
    queryFn: () =>
      unwrap(api.GET('/api/v1/pipelines/templates/{ns}/{name}/versions/{v}', { params: { path: templateRouteParts(reference!) } })),
    enabled: !!reference,
    retry: retryUnlessRefused,
  });
}

/** Every change to a template moves the list and the version itself; both are asked again. */
function useTemplateWrite<TArgs, TResult>(write: (args: TArgs) => Promise<TResult>) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: write,
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.pipelineTemplates }),
  });
}

/** Makes an installation's template, version 1 as a draft: a copy of a version, or from a document. */
export function useCreatePipelineTemplate() {
  return useTemplateWrite(({ name, copyFrom, document }: { name: string; copyFrom?: string | null; document?: unknown }) =>
    unwrap(api.POST('/api/v1/pipelines/templates', { body: { name, copyFrom: copyFrom ?? null, document: (document ?? null) as never } })),
  );
}

/** Makes the next version of a template as a draft, a copy of its newest. */
export function useNewPipelineTemplateVersion() {
  return useTemplateWrite((name: string) => {
    const { ns, name: own } = templateRouteParts(`${name}@1`);
    return unwrap(api.POST('/api/v1/pipelines/templates/{ns}/{name}/versions', { params: { path: { ns, name: own } } }));
  });
}

/** Rewrites a draft. */
export function useUpdatePipelineTemplate() {
  return useTemplateWrite(({ reference, body }: { reference: string; body: UpdatePipelineTemplateRequest }) =>
    unwrap(api.PUT('/api/v1/pipelines/templates/{ns}/{name}/versions/{v}', { params: { path: templateRouteParts(reference) }, body })),
  );
}

/** Publishes a draft; from then on it never changes. */
export function usePublishPipelineTemplate() {
  return useTemplateWrite((reference: string) =>
    unwrap(api.POST('/api/v1/pipelines/templates/{ns}/{name}/versions/{v}/publish', { params: { path: templateRouteParts(reference) } })),
  );
}

/** Retires a published version, or brings it back. */
export function useRetirePipelineTemplate() {
  return useTemplateWrite(({ reference, retired }: { reference: string; retired: boolean }) =>
    unwrap(
      api.PUT('/api/v1/pipelines/templates/{ns}/{name}/versions/{v}/retired', {
        params: { path: templateRouteParts(reference) },
        body: { retired },
      }),
    ),
  );
}

/** Deletes a draft. */
export function useDeletePipelineTemplate() {
  return useTemplateWrite((reference: string) =>
    unwrapVoid(api.DELETE('/api/v1/pipelines/templates/{ns}/{name}/versions/{v}', { params: { path: templateRouteParts(reference) } })),
  );
}

/**
 * Checks a pipeline definition — a document or the text of a file — without building or storing
 * anything; with `draft`, a template's author resolves it against that draft.
 */
export function useValidatePipeline() {
  return useMutation({
    mutationFn: ({ text, document, draft }: { text?: string | null; document?: unknown; draft?: string | null }) =>
      unwrap(
        api.POST('/api/v1/pipelines/validate', {
          body: { text: text ?? null, document: (document ?? null) as never, draft: draft ?? null },
        }),
      ),
  });
}

/** Makes another account the owner of a linked repository, at once. */
export function useHandOverPipelineProject(caveId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, userId }: { id: string; userId: string }) =>
      unwrap(api.PUT('/api/v1/pipeline-projects/{id}/owner', { params: { path: { id } }, body: { userId } })),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) }),
  });
}

/** The address of a link's settings written out as a pipeline file, for an authenticated download. */
export const pipelineDefinitionFileUrl = (projectId: string) => `/api/v1/pipeline-projects/${projectId}/definition/file`;

/**
 * Keeps an ended build with a note, or replaces the note of one kept already; or, with
 * <code>keep</code> false, stops keeping it. The repository's builds and its link — which counts
 * its kept builds — are asked again.
 */
export function useKeepPipelineRun(caveId: string, projectId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ runId, keep, note }: { runId: string; keep: boolean; note?: string | null }) =>
      keep
        ? unwrap(
            api.PUT('/api/v1/pipeline-runs/{runId}/kept', { params: { path: { runId } }, body: { note: note ?? null } }),
          )
        : unwrap(api.DELETE('/api/v1/pipeline-runs/{runId}/kept', { params: { path: { runId } } })),
    onSuccess: (run) => {
      queryClient.setQueryData(queryKeys.pipelineRun(run.id), run);
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineRuns(projectId) });
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) });
    },
  });
}

/**
 * Gives one repository a space limit of its own, or with null the installation's again; for a
 * full administrator. The repository's link and the administrators' builds page are asked again.
 */
export function useSetPipelineProjectStoreLimit(caveId?: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, storeMaxBytes }: { id: string; storeMaxBytes: number | null }) =>
      unwrapVoid(
        api.PUT('/api/v1/admin/pipelines/projects/{id}/store-limit', { params: { path: { id } }, body: { storeMaxBytes } }),
      ),
    onSuccess: () => {
      if (caveId) {
        void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) });
      }
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineAdminBuilds });
    },
  });
}

/**
 * The files a build's steps made, asked for only when the build is opened and not asked again on a
 * timer: a build's files do not change once it has ended, and the list is shown only for an ended
 * build. The server gives a reader of the cave the compiled outputs alone.
 */
export function usePipelineArtefacts(runId: string, enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.pipelineArtefacts(runId),
    queryFn: () =>
      unwrap(api.GET('/api/v1/pipeline-runs/{runId}/artefacts', { params: { path: { runId } } })),
    enabled,
  });
}

/**
 * What saving a build's compiled file as a document of its cave would make, and the document the
 * same output was saved to before. Read afresh each time the dialog opens: a cave protected since,
 * or another saving, changes the answer.
 */
export function usePipelineOutputDocument(runId: string, artefactId: string) {
  return useQuery({
    queryKey: queryKeys.pipelineOutputDocument(runId, artefactId),
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/pipeline-runs/{runId}/artefacts/{artefactId}/document', { params: { path: { runId, artefactId } } }),
      ),
    staleTime: 0,
    gcTime: 0,
    retry: retryUnlessRefused,
  });
}

/** Saves a build's compiled file as a document of its cave, or as a revision of the one it was saved to before. */
export function useSavePipelineOutput(runId: string, artefactId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: SavePipelineOutput) =>
      unwrap(
        api.POST('/api/v1/pipeline-runs/{runId}/artefacts/{artefactId}/document', {
          params: { path: { runId, artefactId } },
          body,
        }),
      ),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['documents'] });
      void queryClient.invalidateQueries({ queryKey: ['attachments'] });
    },
    // Refused because the document it was saved to is gone or the caller's right is: the offer is asked again.
    onError: () => void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineOutputDocument(runId, artefactId) }),
  });
}

/** Whether a hosted repository's publications leave a tag on their commit; its branch rule is not sent, so it stays. */
export function useSetPipelineTagPublications(caveId: string, project: PipelineProject | null) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (tagPublications: boolean) =>
      unwrapVoid(
        api.PUT('/api/v1/pipeline-projects/{id}/draft-settings', {
          params: { path: { id: project?.id ?? '' } },
          body: { tagPublications },
        }),
      ),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) }),
  });
}

/**
 * How the queue, the build steps, the compiler and the build store stand, asked again every five
 * seconds while the administrators' page is open and the browser shows it, and not after a refusal.
 */
export function usePipelineQueue() {
  return useQuery({
    queryKey: queryKeys.pipelineQueue,
    queryFn: () => unwrap(api.GET('/api/v1/admin/pipelines/queue')),
    refetchInterval: (query) => (refused(query) ? false : PIPELINE_QUEUE_POLL_MS),
    refetchIntervalInBackground: false,
  });
}

export type PipelineCharts = components['schemas']['PipelineChartsDto'];

/** The installation's builds over a period, or the steps one of its machines ran. */
export function usePipelineAdminCharts(days: 7 | 30 | 90 | 364, machine: string | null) {
  return useQuery({
    queryKey: queryKeys.pipelineAdminCharts(days, machine),
    queryFn: () =>
      unwrap(api.GET('/api/v1/admin/pipelines/charts', { params: { query: { Days: days, Machine: machine ?? undefined } } })),
    // The period or the machine changes under the reader's eyes; the old figures stay until the new ones come.
    placeholderData: keepPreviousData,
    retry: retryUnlessRefused,
  });
}

/** One repository's builds over a period, as many as the reader may see. */
export function usePipelineProjectCharts(projectId: string, days: 7 | 30 | 90 | 364) {
  return useQuery({
    queryKey: queryKeys.pipelineProjectCharts(projectId, days),
    queryFn: () => unwrap(api.GET('/api/v1/pipelines/{id}/charts', { params: { path: { id: projectId }, query: { Days: days } } })),
    placeholderData: keepPreviousData,
    retry: retryUnlessRefused,
  });
}

/** Repository builds across every cave, for a full administrator; asked only where the page may show them. */
export function usePipelineAdminBuilds(enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.pipelineAdminBuilds,
    queryFn: () => unwrap(api.GET('/api/v1/admin/pipelines/builds')),
    refetchInterval: (query) => (refused(query) ? false : PIPELINE_QUEUE_POLL_MS),
    refetchIntervalInBackground: false,
    enabled,
  });
}

/** Queues a clean-up of the builds now; the queue is asked again so its last clean-up shows. */
export function useRunPipelineRetention() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => unwrap(api.POST('/api/v1/admin/pipelines/retention')),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineQueue }),
  });
}

/**
 * Tries an ended build whose map was too large again at a smaller scale: a trial build of the same
 * commit, listed with the repository's builds, that makes no version of the survey.
 */
export function useTryPipelineScale(projectId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ runId, scale }: { runId: string; scale: number }) =>
      unwrap(api.POST('/api/v1/pipeline-runs/{runId}/trial', { params: { path: { runId } }, body: { scale } })),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineRuns(projectId) }),
  });
}

/** What taking a trial build's scale for good would change: the link's settings, or a line of the repository. */
export function usePipelineScaleChange(runId: string, enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.pipelineScaleChange(runId),
    queryFn: () => unwrap(api.GET('/api/v1/pipeline-runs/{runId}/scale-change', { params: { path: { runId } } })),
    enabled,
    retry: retryUnlessRefused,
  });
}

/** Takes a trial build's scale into the link's settings; the repository's row is answered as it now stands. */
export function useUsePipelineScale(caveId: string, projectId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (runId: string) =>
      unwrap(api.POST('/api/v1/pipeline-runs/{runId}/scale-change', { params: { path: { runId } } })),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) });
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineRuns(projectId) });
    },
  });
}

export type PipelineRelease = components['schemas']['PipelineReleaseSummaryDto'];
export type PipelineReleaseDetail = components['schemas']['PipelineReleaseDto'];
export type PipelineReleaseOutput = components['schemas']['ReleaseOutputDto'];
export type PipelineReleaseComparison = components['schemas']['PipelineReleaseComparisonDto'];
export type PipelineSlot = components['schemas']['PipelineSlotDto'];
export type PipelineSlotProvenance = components['schemas']['PipelineSlotProvenanceSlotDto'];
export type PipelineTarget = components['schemas']['PipelineTargetDto'];
export type PipelinePublication = components['schemas']['PipelinePublicationDto'];
export type PublishPreview = components['schemas']['PublishPreviewDto'];

/** One of a repository's named stages, and the release on it. */
export type PipelineStageState = components['schemas']['PipelineStageDto'];
/** One stage of a release's own pipeline file, and whether the release is or could be on it. */
export type ReleaseStage = components['schemas']['ReleaseStageDto'];
/** What one check of a repository's definition said of one target of a build. */
export type PipelineCheckResult = components['schemas']['PipelineCheckResultDto'];
export type PipelineCheckFinding = components['schemas']['PipelineCheckFindingDto'];
export type PublishAction = components['schemas']['PublishActionDto'];
export type PublishPowerAsked = components['schemas']['PowerAskedDto'];
export type CaveRecordChange = components['schemas']['CaveRecordChangeDto'];
export type PipelinePublishMode = components['schemas']['PipelinePublishMode'];

/** The kinds of thing a repository's publications write, as "which link writes this?" names them. */
export type PipelineSlotEntityKind = 'survey-model' | 'document' | 'map-sheet' | 'vector-layer';

/** How often a publication under way is asked about, in milliseconds. */
export const PIPELINE_PUBLICATION_POLL_MS = 2000;

/** At most how many releases the drawer lists, newest first. */
export const RELEASES_LISTED = 50;

/** A link's releases, newest first: the drawer's list. */
export function usePipelineReleases(projectId: string, enabled = true) {
  return useQuery({
    queryKey: queryKeys.pipelineReleases(projectId),
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/pipeline-projects/{projectId}/releases', {
          params: { path: { projectId }, query: { page: 1, pageSize: RELEASES_LISTED } },
        }),
      ),
    enabled,
  });
}

/** One release, with its manifest: what the drawer offers to download. */
export function usePipelineRelease(projectId: string, number: number | null) {
  return useQuery({
    queryKey: queryKeys.pipelineRelease(projectId, number ?? 0),
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/pipeline-projects/{projectId}/releases/{number}', {
          params: { path: { projectId, number: number! } },
        }),
      ),
    enabled: number != null,
    retry: retryUnlessRefused,
  });
}

/** A repository's named stages and the release on each; asked only once a release has any. */
export function usePipelineStages(projectId: string, enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.pipelineStages(projectId),
    queryFn: () => unwrap(api.GET('/api/v1/pipeline-projects/{projectId}/stages', { params: { path: { projectId } } })),
    enabled,
  });
}

/**
 * Puts a release on a stage. A release that waited there for automatic publishing is tried again by
 * the server, so the repository's own lines are read again too.
 */
export function useMovePipelineRelease(projectId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ stage, release }: { stage: string; release: number }) =>
      unwrap(
        api.POST('/api/v1/pipeline-projects/{projectId}/stages/{stage}/moves', {
          params: { path: { projectId, stage } },
          body: { release },
        }),
      ),
    onSuccess: (stages) => queryClient.setQueryData(queryKeys.pipelineStages(projectId), stages),
    // Refused or done, what the list says of each release's stages may have changed.
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineReleases(projectId) });
      void queryClient.invalidateQueries({ queryKey: queryKeys.allPipelineProjects() });
    },
  });
}

/** Two releases side by side, output by output and target by target. */
export function usePipelineReleaseComparison(projectId: string, number: number, other: number | null) {
  return useQuery({
    queryKey: queryKeys.pipelineReleaseCompare(projectId, number, other ?? 0),
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/pipeline-projects/{projectId}/releases/{number}/compare', {
          params: { path: { projectId, number }, query: { with: other! } },
        }),
      ),
    enabled: other != null,
    retry: retryUnlessRefused,
  });
}

/** What a link's publications write into its caves: the card's rows. */
export function usePipelineSlots(projectId: string, enabled = true) {
  return useQuery({
    queryKey: queryKeys.pipelineSlots(projectId),
    queryFn: () => unwrap(api.GET('/api/v1/pipeline-projects/{projectId}/slots', { params: { path: { projectId } } })),
    enabled,
  });
}

/** A link's publications, newest first, without what each did. */
export function usePipelinePublications(projectId: string, enabled = true) {
  return useQuery({
    queryKey: queryKeys.pipelinePublications(projectId),
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/pipeline-projects/{id}/publications', {
          params: { path: { id: projectId }, query: { page: 1, pageSize: RELEASES_LISTED } },
        }),
      ),
    enabled,
  });
}

/**
 * One publication with what it did, asked again while it applies — as a running build is — and
 * not after a refusal.
 */
export function usePipelinePublication(projectId: string, number: number | null | undefined) {
  return useQuery({
    queryKey: queryKeys.pipelinePublication(projectId, number ?? 0),
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/pipeline-projects/{id}/publications/{number}', {
          params: { path: { id: projectId, number: number! } },
        }),
      ),
    enabled: number != null,
    retry: retryUnlessRefused,
    refetchInterval: (query) =>
      !refused(query) && query.state.data?.status === 'applying' ? PIPELINE_PUBLICATION_POLL_MS : false,
  });
}

/**
 * What publishing a release would do for the caller: per target and output, the cave record's
 * changes and the powers to agree to. Changes nothing; asked afresh each time the dialog opens.
 */
export function usePublishPreview(
  projectId: string,
  release: number,
  { targets, rollback }: { targets: readonly string[] | null; rollback: boolean },
) {
  return useQuery({
    queryKey: queryKeys.pipelinePublishPreview(projectId, release, targets, rollback),
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/pipeline-projects/{id}/releases/{number}/publish-preview', {
          params: {
            path: { id: projectId, number: release },
            query: { ...(targets ? { targets: [...targets] } : {}), ...(rollback ? { rollback: true } : {}) },
          },
        }),
      ),
    gcTime: 0,
    retry: retryUnlessRefused,
  });
}

/**
 * Publishes a release. The powers agreed to are sent once each, whatever the preview listed: it
 * names a power once per output that asks it, and the server refuses more agreements than powers.
 */
export function usePublishPipelineRelease(caveId: string, projectId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({
      release,
      targets,
      rollback,
      acknowledge,
    }: {
      release: number;
      targets: readonly string[] | null;
      rollback: boolean;
      acknowledge: readonly string[];
    }) =>
      unwrap(
        api.POST('/api/v1/pipeline-projects/{id}/publications', {
          params: { path: { id: projectId } },
          body: {
            release,
            ...(targets ? { targets: [...targets] } : {}),
            rollback,
            acknowledge: [...new Set(acknowledge)],
          },
        }),
      ),
    onSuccess: (publication) => {
      queryClient.setQueryData(queryKeys.pipelinePublication(projectId, publication.number), publication);
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) });
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelinePublications(projectId) });
    },
  });
}

/**
 * Sets how a link's releases reach its caves: by hand, or automatically with the powers agreed
 * to. The link's answer, which says the mode, is asked again.
 */
export function useSetPipelinePublishMode(caveId: string, projectId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ mode, acknowledge }: { mode: PipelinePublishMode; acknowledge: readonly string[] }) =>
      unwrap(
        api.PUT('/api/v1/pipeline-projects/{id}/publish-mode', {
          params: { path: { id: projectId } },
          body: { mode, acknowledge: [...new Set(acknowledge)] },
        }),
      ),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) }),
  });
}

/** Allows the commands in a repository's pipeline file to run, or stops allowing them: full administrators only. */
export function useSetPipelineCommands(caveId: string, projectId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    // The dialog that asks has had its warning ticked, which is the confirmation the server wants.
    mutationFn: (allowed: boolean) =>
      unwrap(
        api.PUT('/api/v1/pipeline-projects/{id}/commands', {
          params: { path: { id: projectId } },
          body: { allowed, confirmed: allowed },
        }),
      ),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) }),
  });
}

/**
 * Which repository's publications write a thing the caller already reads; null when none does —
 * which is also the answer for a repository the caller may not know of. Asked only where the
 * installation offers repository builds, which this looks up itself: it is asked from pages that
 * have nothing else to do with repositories, and with builds off the server has no such route.
 */
export function usePipelineSlotByEntity(kind: PipelineSlotEntityKind, id: string | null | undefined) {
  const { data: status } = usePipelineStatus();
  return useQuery({
    queryKey: queryKeys.pipelineSlotByEntity(kind, id ?? ''),
    queryFn: async () =>
      (await unwrap(api.GET('/api/v1/pipeline-slots/by-entity', { params: { query: { kind, id: id! } } }))).slot,
    enabled: Boolean(id) && status?.enabled === true,
    retry: retryUnlessRefused,
    staleTime: 60_000,
  });
}

/** The address of one output of a release, for an authenticated download. */
export const pipelineReleaseOutputUrl = (projectId: string, number: number, outputId: string, targetId: string) =>
  `/api/v1/pipeline-projects/${encodeURIComponent(projectId)}/releases/${number}/outputs/${encodeURIComponent(outputId)}?target=${encodeURIComponent(targetId)}`;

/** The address of what is published of one output of one target, for an authenticated download. */
export const pipelineLatestUrl = (projectId: string, outputId: string, targetId: string) =>
  `/api/v1/pipeline-projects/${encodeURIComponent(projectId)}/latest/${encodeURIComponent(outputId)}?target=${encodeURIComponent(targetId)}`;
