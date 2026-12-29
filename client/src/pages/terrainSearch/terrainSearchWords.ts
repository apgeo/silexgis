// SPDX-License-Identifier: AGPL-3.0-or-later
import type { TFunction } from 'i18next';

/** A code without the family it belongs to, which is how its wording is looked up. */
function bare(code: string): string {
  return code.replace(/^terrain_search\./, '');
}

/** The words for a search that failed, from the translation files and never the server's English. */
export function searchFailureText(t: TFunction, errorCode: string | null | undefined): string {
  return t(`terrainSearch.failures.${bare(errorCode ?? 'failed')}`, { defaultValue: t('terrainSearch.failures.failed') });
}

/** The words for a decision that was refused; anything unforeseen is said plainly. */
export function decisionFailureText(t: TFunction, code: string | null | undefined): string {
  return t(`terrainSearch.refusals.${bare(code ?? '').replaceAll('.', '_')}`, {
    defaultValue: t('terrainSearch.refusals.other'),
  });
}
