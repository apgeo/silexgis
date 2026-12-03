// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import './CoordinateText.css';

/**
 * A written position, held so it breaks only where a space is — between latitude and longitude, or
 * between the parts of a grid reference — and never inside a half. The cells it is usually put in
 * (a descriptions list, a narrow side panel) let long words break anywhere, which in a narrow
 * panel left a hemisphere letter alone on its own line.
 */
export function CoordinateText({ children }: { children: ReactNode }) {
  return <span className="coordinate-text">{children}</span>;
}

/** A position with whatever follows it ("Other formats") stacked underneath, never squeezed beside it. */
export function CoordinateStack({ children }: { children: ReactNode }) {
  return <div className="coordinate-stack">{children}</div>;
}
