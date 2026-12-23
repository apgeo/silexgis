// SPDX-License-Identifier: AGPL-3.0-or-later
import type { GitServerRepository } from '../../api/hooks.ts';

/** How long ago something happened, in the largest unit that reads naturally, in the reader's language. */
export function ageText(seconds: number, language: string): string {
  const [amount, unit] =
    seconds < 120
      ? [Math.max(0, Math.round(seconds)), 'second']
      : seconds < 7200
        ? [Math.round(seconds / 60), 'minute']
        : seconds < 172_800
          ? [Math.round(seconds / 3600), 'hour']
          : [Math.round(seconds / 86_400), 'day'];
  return new Intl.NumberFormat(language, { style: 'unit', unit, unitDisplay: 'long' }).format(amount);
}

/**
 * Whether a repository may be deleted from here: archived, or gone from the git server, and no link
 * uses it — none shown, none hidden.
 */
export function repositoryDeletable(repository: GitServerRepository): boolean {
  return repository.state !== 'active' && repository.links.length === 0 && repository.hiddenLinks === 0;
}
