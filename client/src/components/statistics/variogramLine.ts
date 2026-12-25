// SPDX-License-Identifier: AGPL-3.0-or-later
import type { KarstVariogram } from '../../api/hooks.ts';

const STEPS = 60;

/** The curve through a variogram's points, from its start to its last point. */
export function variogramLine({ points, nugget, sill, rangeM }: KarstVariogram): [number, number][] {
  const end = Math.max(0, ...points.map((point) => point.x ?? 0));
  return Array.from({ length: STEPS + 1 }, (_, i) => {
    const x = (end * i) / STEPS;
    return [x, nugget + sill * (1 - Math.exp((-3 * x) / rangeM))];
  });
}
