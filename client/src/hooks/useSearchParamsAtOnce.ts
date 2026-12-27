// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { useSearchParams, type NavigateOptions } from 'react-router-dom';

/**
 * The address's search parameters, with what this page wrote last in force from the moment it was
 * written.
 *
 * The address bar changes at once, but the router tells the page of it in a redraw it is free to
 * defer, a second or so on a busy machine. A page that reads only what the router told it is in
 * between still on the question before: an editor opened then is seeded with the old question, and
 * a second control turned then starts from an address without the first. Here the page's own write
 * stands until the router says anything else - the write itself arriving, or going back.
 */
export function useSearchParamsAtOnce(): [URLSearchParams, (next: URLSearchParams, options?: NavigateOptions) => void] {
  const [arrived, setSearchParams] = useSearchParams();
  // The write is held with the address it was made over: that one gone, it has been overtaken.
  const [written, setWritten] = useState<{ over: URLSearchParams; next: URLSearchParams } | null>(null);

  const write = (next: URLSearchParams, options?: NavigateOptions) => {
    setWritten({ over: arrived, next });
    setSearchParams(next, options);
  };

  return [written?.over === arrived ? written.next : arrived, write];
}
