// SPDX-License-Identifier: AGPL-3.0-or-later

// An analysis of a cave's passage network, drawn on the map leg by leg.
//
// It is asked for on the cave's page, which has no map, and drawn by whichever map is opened next:
// what is to be drawn is kept here in between. One at a time, and the last one asked for wins, because
// two analyses of one cave would lie exactly over each other.

/** The analyses that have a figure for each leg. */
export type KarstDrawingKind = 'flow' | 'sectors' | 'passage-size' | 'passage-size-estimate';

/** Which of an estimate's three figures is drawn: itself, or an end of the range it may lie in. */
export type KarstDrawingFigure = 'value' | 'low' | 'high';

export interface KarstDrawnLeg {
  line: readonly (readonly number[])[];
  /** The stations at its two ends, as the 3D viewer spells them. */
  from?: string;
  to?: string;
  /** Null where the leg has none. */
  value: number | null;
  /** Only an estimate has these two. */
  low?: number | null;
  high?: number | null;
}

export interface KarstDrawing {
  analysisId: string;
  caveId: string;
  caveName: string;
  kind: KarstDrawingKind;
  /** Each leg's two ends in longitude and latitude, and its figure. */
  legs: readonly KarstDrawnLeg[];
  /** The figure drawn; an estimate starts with itself. */
  figure?: KarstDrawingFigure;
  /** The figure that gets the far end of the colours; everything above it is drawn like it. */
  top: number;
}

let current: KarstDrawing | null = null;
const listeners = new Set<() => void>();

export function getKarstDrawing(): KarstDrawing | null {
  return current;
}

export function onKarstDrawingChanged(listener: () => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

export function setKarstDrawing(drawing: KarstDrawing | null): void {
  current = drawing;
  for (const listener of [...listeners]) listener();
}

/**
 * Where the colours end. A flow runs to all of it. Passage sizes run to the one that nineteen legs in
 * twenty stay under, so that one great hall does not leave every other passage the same colour.
 */
export function karstDrawingTop(kind: KarstDrawingKind, values: readonly (number | null)[]): number {
  if (kind === 'flow') return 1;
  const known = values.filter((value) => value !== null).sort((a, b) => a - b);
  if (known.length === 0) return 1;
  if (kind === 'sectors') return known.at(-1)!;
  return known[Math.floor((known.length - 1) * 0.95)]! || 1;
}

/** The west, south, east and north ends of what is drawn; null when nothing is. */
export function karstDrawingBounds(drawing: Pick<KarstDrawing, 'legs'>): [number, number, number, number] | null {
  let bounds: [number, number, number, number] | null = null;
  for (const { line } of drawing.legs) {
    for (const [lon, lat] of line) {
      if (lon === undefined || lat === undefined) continue;
      bounds = bounds
        ? [Math.min(bounds[0], lon), Math.min(bounds[1], lat), Math.max(bounds[2], lon), Math.max(bounds[3], lat)]
        : [lon, lat, lon, lat];
    }
  }
  return bounds;
}
