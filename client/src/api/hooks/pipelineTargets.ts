// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { api } from '../client.ts';
import type { components } from '../schema';
import { unwrap } from './shared.ts';

export type PipelineTarget = components['schemas']['PipelineTargetDto'];
export type PipelineTargetsAnswer = components['schemas']['PipelineTargetsAnswerDto'];

/**
 * Every cave's list of repositories: a binding moves a repository onto the page of the cave bound
 * to, or off the page of the cave left, and its targets change on its own cave's page.
 */
const EVERY_CAVE_LIST = ['pipelines', 'cave'] as const;

/** Binds one target of a repository to another cave. */
export function useBindPipelineTarget() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ projectId, targetId, caveId }: { projectId: string; targetId: string; caveId: string }) =>
      unwrap(
        api.PUT('/api/v1/pipeline-projects/{id}/targets/{targetId}/cave', {
          params: { path: { id: projectId, targetId } },
          body: { caveId },
        }),
      ),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: EVERY_CAVE_LIST }),
  });
}

/** Unbinds one target, back to the repository's own cave. */
export function useUnbindPipelineTarget() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ projectId, targetId }: { projectId: string; targetId: string }) =>
      unwrap(api.DELETE('/api/v1/pipeline-projects/{id}/targets/{targetId}/cave', { params: { path: { id: projectId, targetId } } })),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: EVERY_CAVE_LIST }),
  });
}
