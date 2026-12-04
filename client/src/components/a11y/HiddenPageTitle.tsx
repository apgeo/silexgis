// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';

/**
 * The first-level heading of a page that draws no visible title: the map, the 3D view. A screen
 * reader user moves between pages by that heading and a browser outline starts from it; showing it
 * would cost a strip of the map, so it is kept in the accessibility tree and out of the layout.
 */
export default function HiddenPageTitle({ children }: { children: ReactNode }) {
  return <h1 className="visually-hidden">{children}</h1>;
}
