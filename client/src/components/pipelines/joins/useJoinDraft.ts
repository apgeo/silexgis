// SPDX-License-Identifier: AGPL-3.0-or-later
import { useCallback, useEffect, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../../api/client.ts';
import { queryKeys, useChangePipelineJoin, type JoinRequest, type PipelineJoin } from '../../../api/hooks.ts';
import { sameRequest, withoutPositions } from './joinRequest.ts';

/** How long the typing of a text rests before it is sent, in milliseconds. */
export const TYPING_REST_MS = 600;

export interface JoinDraft {
  /** What the forms show: the change made here that the server has not taken yet, else what the server holds. */
  request: JoinRequest | null;
  /** Replaces the whole request; <code>typing</code> waits for the typing to rest before it is sent. */
  edit: (next: JoinRequest, typing?: boolean) => void;
  /** A change made here is not at the server yet: what the last check found is not about it. */
  unsent: boolean;
  saving: boolean;
  /** Why the server did not take the last change; it is not sent again until something is changed. */
  error: unknown;
  /** The join was changed in another window, and what is shown was read from the server after that. */
  changedElsewhere: boolean;
}

/**
 * What a join asks for, edited here and kept at the server on every change, so that a reload, or
 * another device, goes on from the same place.
 *
 * One save is under way at a time and each names the revision the last answer gave; a change made
 * meanwhile is sent after it. When the server says that revision is not the last one, somebody
 * else's window was quicker: the join is read again, the change made here is dropped and the page
 * says so — two windows never overwrite each other unseen.
 *
 * A change the server would refuse for its form (<code>sendable</code> says no: one station of a tie
 * is not chosen yet) stays here until it is whole. It is kept in the tab's own storage meanwhile,
 * without the coordinates typed into it, so that a reload in between loses only those.
 */
export function useJoinDraft(join: PipelineJoin, sendable: (request: JoinRequest) => boolean): JoinDraft {
  const queryClient = useQueryClient();
  const { mutate, isPending: saving } = useChangePipelineJoin(join.id);
  const [draft, setDraft] = useState<{ request: JoinRequest; restMs: number } | null>(() => {
    const kept = readKept(join);
    return kept === null ? null : { request: kept, restMs: 0 };
  });
  const [lastRefused, setRefused] = useState<{ request: JoinRequest; error: unknown; read: string } | null>(null);
  // Once the project is read again the refusal is about something that is gone, and the change is sent anew.
  const refused = lastRefused?.read === join.refreshAfter ? lastRefused : null;
  const [changedElsewhere, setChangedElsewhere] = useState(false);

  const send = useCallback(
    (request: JoinRequest, revision: number) =>
      mutate(
        { revision, request },
        {
          onSuccess: () => setDraft((now) => (now?.request === request ? null : now)),
          onError: (error) => {
            if (error instanceof ApiError && error.code === 'pipeline_join.out_of_date') {
              setDraft(null);
              setChangedElsewhere(true);
              void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineJoin(join.id), exact: true });
              return;
            }
            setRefused({ request, error, read: join.refreshAfter });
          },
        },
      ),
    [mutate, queryClient, join.id, join.refreshAfter],
  );

  const waiting = draft !== null && refused?.request !== draft.request && join.state !== 'preparing' && sendable(draft.request);
  useEffect(() => {
    if (!waiting || saving) {
      return;
    }
    const timer = window.setTimeout(() => send(draft!.request, join.revision), draft!.restMs);
    return () => window.clearTimeout(timer);
  }, [waiting, saving, draft, join.revision, send]);

  // Leaving the page while the typing still rests sends what was typed.
  const leaving = useRef<(() => void) | null>(null);
  leaving.current = waiting && !saving ? () => mutate({ revision: join.revision, request: draft!.request }) : null;
  useEffect(() => () => leaving.current?.(), []);

  useEffect(() => keep(join, draft?.request ?? null), [join, draft]);

  const edit = useCallback((next: JoinRequest, typing = false) => {
    setChangedElsewhere(false);
    setRefused(null);
    setDraft({ request: next, restMs: typing ? TYPING_REST_MS : 0 });
  }, []);

  const request = draft?.request ?? join.request;
  return {
    request,
    edit,
    unsent: draft !== null && !sameRequest(draft.request, join.request),
    saving,
    error: refused !== null && refused.request === draft?.request ? refused.error : null,
    changedElsewhere,
  };
}

const keptKey = (join: PipelineJoin) => `silexgis.pipelineJoin.${join.id}`;

/** A change kept from before a reload, when the join is still at the revision it was made on. */
function readKept(join: PipelineJoin): JoinRequest | null {
  try {
    const kept = JSON.parse(sessionStorage.getItem(keptKey(join)) ?? 'null') as { revision: number; request: JoinRequest } | null;
    return kept !== null && kept.revision === join.revision ? kept.request : null;
  } catch {
    // Storage refused, or not what was written: the server's request is shown.
    return null;
  }
}

function keep(join: PipelineJoin, request: JoinRequest | null): void {
  try {
    if (request === null) {
      sessionStorage.removeItem(keptKey(join));
    } else {
      sessionStorage.setItem(keptKey(join), JSON.stringify({ revision: join.revision, request: withoutPositions(request) }));
    }
  } catch {
    // Without storage a half-chosen tie is chosen again after a reload.
  }
}
