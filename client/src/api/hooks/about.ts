// SPDX-License-Identifier: AGPL-3.0-or-later
import { useQuery } from '@tanstack/react-query';
import { api } from '../client.ts';
import type { components } from '../schema';
import { queryKeys } from './queryKeys.ts';
import { unwrap } from './shared.ts';

export type About = components['schemas']['AboutDto'];

/**
 * The application's name and version and what this installation calls itself. Answered without
 * an account, and changed only by a restart of the server, so it is read once per visit.
 */
export function useAbout() {
  return useQuery({
    queryKey: queryKeys.about,
    queryFn: () => unwrap(api.GET('/api/v1/about')),
    staleTime: Infinity,
    retry: false,
  });
}
