// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../client.ts';
import type { components } from '../schema';
import { queryKeys } from './queryKeys.ts';
import { unwrap, unwrapVoid } from './shared.ts';

export type CaveWatch = components['schemas']['CaveWatchDto'];

/** Whether the caller watches the cave. Nothing else is answered: no count, no other watcher. */
export function useCaveWatch(caveId: string | undefined) {
  return useQuery({
    queryKey: queryKeys.caveWatch(caveId ?? ''),
    queryFn: () =>
      unwrap(api.GET('/api/v1/caves/{caveId}/watch', { params: { path: { caveId: caveId! } } })),
    enabled: Boolean(caveId),
  });
}

/**
 * Starts or stops watching. The switch moves when it is pressed and goes back if the server
 * refuses, then the answer is read again either way, so two quick presses end where the last one
 * meant to.
 */
export function useSetCaveWatch(caveId: string) {
  const queryClient = useQueryClient();
  const key = queryKeys.caveWatch(caveId);
  return useMutation({
    mutationFn: (watching: boolean) => {
      const params = { params: { path: { caveId } } };
      return watching
        ? unwrapVoid(api.PUT('/api/v1/caves/{caveId}/watch', params))
        : unwrapVoid(api.DELETE('/api/v1/caves/{caveId}/watch', params));
    },
    onMutate: async (watching) => {
      await queryClient.cancelQueries({ queryKey: key });
      const previous = queryClient.getQueryData<CaveWatch>(key);
      queryClient.setQueryData<CaveWatch>(key, { watching });
      return { previous };
    },
    onError: (_error, _watching, context) => {
      queryClient.setQueryData<CaveWatch | undefined>(key, context?.previous);
    },
    onSettled: () => queryClient.invalidateQueries({ queryKey: key }),
  });
}
