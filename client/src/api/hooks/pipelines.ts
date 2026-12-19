// SPDX-License-Identifier: AGPL-3.0-or-later
import { useRef } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError, api } from '../client.ts';
import type { components } from '../schema';
import { queryKeys } from './queryKeys.ts';
import { retryUnlessRefused, unwrap, unwrapVoid } from './shared.ts';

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
export type PipelineStepResources = components['schemas']['PipelineStepResourcesDto'];
export type PipelineQueue = components['schemas']['PipelineQueueDto'];
export type PipelineAdminBuilds = components['schemas']['PipelineAdminBuildsDto'];
export type PipelineAdminBuild = components['schemas']['PipelineAdminBuildDto'];
export type PipelineAdminProject = components['schemas']['PipelineAdminProjectDto'];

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

/**
 * The repositories linked to a cave; null where the caller may not see the cave's survey, which
 * the server answers as not-found, as it does for a cave that is not there. Asked only where the
 * installation offers repository builds.
 */
export function usePipelineProjects(caveId: string, enabled: boolean) {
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
    enabled,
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
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineRuns(id) });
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
 */
export function usePipelineLinkOptions(caveId: string, enabled: boolean) {
  return useQuery({
    queryKey: queryKeys.pipelineLinkOptions(caveId),
    queryFn: async () => {
      try {
        return await unwrap(
          api.GET('/api/v1/caves/{caveId}/pipeline-projects/link-options', { params: { path: { caveId } } }),
        );
      } catch (error) {
        if (error instanceof ApiError && error.status === 404) {
          return null;
        }
        throw error;
      }
    },
    enabled,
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
