// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../client.ts';
import type { components } from '../schema';
import { unwrap } from './shared.ts';

export type LinkWebhooks = components['schemas']['LinkWebhooksDto'];
export type NamedEndpoint = components['schemas']['NamedEndpointDto'];
export type AvailableEndpoint = components['schemas']['AvailableEndpointDto'];

/** The answer for one repository: which outside addresses admit it, and what its definition names. */
export const pipelineWebhooksKey = (projectId: string) => ['pipelines', 'webhooks', projectId] as const;

/** Every cave's list of repositories, whose cards count the addresses a repository names. */
const EVERY_CAVE_LIST = ['pipelines', 'cave'] as const;

/**
 * The outside addresses that admit a repository and the state of each one its definition names.
 * Asked only of somebody who may change the repository: the server refuses everybody else.
 */
export function usePipelineWebhooks(projectId: string | undefined, enabled = true) {
  return useQuery({
    queryKey: pipelineWebhooksKey(projectId ?? ''),
    queryFn: () =>
      unwrap(api.GET('/api/v1/pipeline-projects/{id}/webhooks', { params: { path: { id: projectId! } } })),
    enabled: enabled && !!projectId,
  });
}

/**
 * Allows a repository to send to an outside address its file asks for, or takes that back. The
 * answer is the repository's addresses as they stand afterwards.
 */
export function useAllowPipelineWebhook() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ projectId, key, allow }: { projectId: string; key: string; allow: boolean }) => {
      const params = { params: { path: { id: projectId, key } } };
      return unwrap(
        allow
          ? api.POST('/api/v1/pipeline-projects/{id}/webhooks/{key}/allow', params)
          : api.DELETE('/api/v1/pipeline-projects/{id}/webhooks/{key}/allow', params),
      );
    },
    onSuccess: (answer, { projectId }) => {
      queryClient.setQueryData(pipelineWebhooksKey(projectId), answer);
      void queryClient.invalidateQueries({ queryKey: EVERY_CAVE_LIST });
    },
  });
}
