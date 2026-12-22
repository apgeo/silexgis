// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../client.ts';
import type { components } from '../schema';
import { unwrap, unwrapVoid } from './shared.ts';

export type WebhookEndpoint = components['schemas']['WebhookEndpointDto'];
export type WebhookEndpointRequest = components['schemas']['WebhookEndpointRequest'];
export type WebhookDelivery = components['schemas']['WebhookDeliveryDto'];

const ENDPOINTS = ['admin', 'pipelines', 'webhooks'] as const;
const deliveriesKey = (id: string, page: number) => [...ENDPOINTS, id, 'deliveries', page] as const;

/** The outside addresses, with their health; the whole address only for somebody who may change them. */
export function useWebhookEndpoints(enabled = true) {
  return useQuery({
    queryKey: ENDPOINTS,
    queryFn: () => unwrap(api.GET('/api/v1/admin/pipelines/webhooks')),
    enabled,
  });
}

/** A page of what was sent to one address, newest first. */
export function useWebhookDeliveries(id: string | undefined, page: number) {
  return useQuery({
    queryKey: deliveriesKey(id ?? '', page),
    queryFn: () =>
      unwrap(
        api.GET('/api/v1/admin/pipelines/webhooks/{id}/deliveries', {
          params: { path: { id: id! }, query: { page, pageSize: 20 } },
        }),
      ),
    enabled: !!id,
  });
}

/**
 * The acts on an address. Each answer that carries a secret is handed to the caller and never put in
 * the query cache — the list is asked again instead, and its answer has no secret member at all —
 * and its mutation is forgotten as soon as the dialog that made it closes.
 */
export function useWebhookEndpointActions() {
  const queryClient = useQueryClient();
  const refresh = () => void queryClient.invalidateQueries({ queryKey: ENDPOINTS });
  const create = useMutation({
    mutationFn: (body: WebhookEndpointRequest) => unwrap(api.POST('/api/v1/admin/pipelines/webhooks', { body })),
    onSuccess: refresh,
    gcTime: 0,
  });
  const update = useMutation({
    mutationFn: ({ id, body }: { id: string; body: WebhookEndpointRequest }) =>
      unwrap(api.PUT('/api/v1/admin/pipelines/webhooks/{id}', { params: { path: { id } }, body })),
    onSuccess: refresh,
    gcTime: 0,
  });
  const renew = useMutation({
    mutationFn: ({ id, immediately }: { id: string; immediately: boolean }) =>
      unwrap(api.POST('/api/v1/admin/pipelines/webhooks/{id}/secret', { params: { path: { id }, query: { immediately } } })),
    onSuccess: refresh,
    gcTime: 0,
  });
  const test = useMutation({
    mutationFn: (id: string) => unwrap(api.POST('/api/v1/admin/pipelines/webhooks/{id}/test', { params: { path: { id } } })),
    onSuccess: refresh,
  });
  const resume = useMutation({
    mutationFn: (id: string) => unwrap(api.POST('/api/v1/admin/pipelines/webhooks/{id}/resume', { params: { path: { id } } })),
    onSuccess: refresh,
  });
  const remove = useMutation({
    mutationFn: (id: string) => unwrapVoid(api.DELETE('/api/v1/admin/pipelines/webhooks/{id}', { params: { path: { id } } })),
    onSuccess: refresh,
  });
  return { create, update, renew, test, resume, remove };
}
