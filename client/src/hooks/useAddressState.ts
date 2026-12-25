// SPDX-License-Identifier: AGPL-3.0-or-later
import { useCallback, useEffect, useMemo, useRef } from 'react';
import { useSearchParams } from 'react-router-dom';

/**
 * What a change is made of: the parts that differ, or a function of what is chosen now for a
 * change that depends on it.
 */
export type AddressChange<T> = Partial<T> | ((current: T) => Partial<T>);

/**
 * A page's state kept in the address bar, and the one way to change it.
 *
 * The address is the state and not a copy of it, so reloading, sharing and going back all show the
 * same thing. What this adds to reading and writing it is that **changes build on one another**.
 * The router is free to defer the redraw that follows a navigation, and on a busy machine a reader
 * turns a second control before the first has come back. A change worked out from what the page last
 * drew would then be worked out from before the first one and would quietly undo it — so each change
 * is made to the one before it, and the router's own answer is taken up again whenever it arrives.
 *
 * `change` is one function for the life of the page, so it can be handed to a list that redraws
 * every row when it is handed a different one. `read` and `write` must be stable functions.
 *
 * @param read The state an address describes.
 * @param write The address a state describes.
 */
export function useAddressState<T extends object>(
  read: (params: URLSearchParams) => T,
  write: (state: T) => URLSearchParams,
): [T, (change: AddressChange<T>, replace?: boolean) => void] {
  const [searchParams, setSearchParams] = useSearchParams();
  const state = useMemo(() => read(searchParams), [read, searchParams]);

  // The state as last drawn, or as last changed if that is newer.
  const latest = useRef(state);
  useEffect(() => {
    latest.current = state;
  }, [state]);
  // The router's way of writing the address, as last handed over. Reached through here so that
  // the function below can stay the same function for as long as the page is mounted.
  const navigate = useRef(setSearchParams);
  useEffect(() => {
    navigate.current = setSearchParams;
  }, [setSearchParams]);

  const change = useCallback(
    (next: AddressChange<T>, replace = false) => {
      const current = latest.current;
      latest.current = { ...current, ...(typeof next === 'function' ? next(current) : next) };
      navigate.current(write(latest.current), { replace });
    },
    [write],
  );

  return [state, change];
}
