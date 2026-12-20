// SPDX-License-Identifier: AGPL-3.0-or-later

/** The largest scale number a build draws at, as the server holds it. */
export const MAX_TRIAL_SCALE = 100_000;

/** A scale as maps write it, in every language: "1:2000", the number not grouped. */
export const scaleText = (scale: number) => `1:${scale}`;
