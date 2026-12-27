// SPDX-License-Identifier: AGPL-3.0-or-later
import { createElement, useState, type ReactNode } from 'react';
import { act } from '@testing-library/react';
import { createPath, Router, type Navigator, type To } from 'react-router-dom';

/**
 * A router that takes an address up only when told to, as a busy browser does: the address bar has
 * changed and the page is not drawn from it yet.
 *
 * `written` is every address the page has asked for, in order; `arrive` hands one to the page, the
 * last of them unless another is named.
 */
export function lateRouter(start: string) {
  const written: string[] = [];
  let take = (_: string) => {};
  const href = (to: To) => (typeof to === 'string' ? to : createPath(to));
  const go = (to: To) => void written.push(href(to));
  const navigator: Navigator = { createHref: href, go: () => {}, push: go, replace: go };

  function LateRouter({ children }: { children?: ReactNode }) {
    const [location, setLocation] = useState(start);
    take = setLocation;
    return createElement(Router, { location, navigator }, children);
  }

  return { LateRouter, written, arrive: (address = written.at(-1)!) => act(() => take(address)) };
}
