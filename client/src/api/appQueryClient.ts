// SPDX-License-Identifier: AGPL-3.0-or-later
import {
  QueryClient,
  type InvalidateOptions,
  type InvalidateQueryFilters,
  type QueryKey,
} from '@tanstack/react-query';

/**
 * The query client every screen shares, on which marking something stale always ends in a read made
 * afterwards.
 *
 * The library's own does not promise that. A query that has no answer yet keeps the request already
 * running instead of starting another, and once that request is answered the query counts as fresh —
 * though the server may have answered it before the write that marked it stale. So a file dropped
 * while its list was still loading never appeared in it, a build started while the builds were
 * loading ran without showing, and a row deleted while a narrowed list was loading stayed.
 *
 * Such a query is read once more when its first answer has come. The running request is left alone
 * rather than called off: whatever else waits for it still gets its answer, and a list that is
 * marked stale over and over is still shown after its first read.
 */
export class AppQueryClient extends QueryClient {
  override async invalidateQueries<TTaggedQueryKey extends QueryKey = QueryKey>(
    filters?: InvalidateQueryFilters<TTaggedQueryKey>,
    options: InvalidateOptions = {},
  ): Promise<void> {
    const reads = filters?.refetchType ?? filters?.type ?? 'active';
    if (reads === 'none') {
      return super.invalidateQueries(filters, options);
    }

    const unanswered = this.getQueryCache()
      .findAll({ ...filters, type: reads })
      .filter((query) => query.state.data === undefined && query.state.fetchStatus === 'fetching');
    const running = unanswered.map((query) => query.promise);
    const marked = super.invalidateQueries(filters, options);
    if (unanswered.length === 0) {
      return marked;
    }

    await Promise.allSettled(running);
    // One whose first read failed shows nothing that could be out of date.
    const answered = new Set(unanswered.filter((query) => query.state.data !== undefined));
    await this.refetchQueries({ type: reads, predicate: (query) => answered.has(query) }, options);
    await marked;
  }
}
