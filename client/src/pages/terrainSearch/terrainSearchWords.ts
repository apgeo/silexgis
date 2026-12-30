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

/** Why a search was not taken: in the reader's language where the reason has words, else as the server says it. */
export function askRefusalText(t: TFunction, code: string | null | undefined, detail: string | null | undefined): string {
  const said = detail ? detail : t('terrainSearch.form.failed');
  return t(`terrainSearch.form.refusals.${bare(code ?? '')}`, { defaultValue: said });
}

/** The words for a decision that was refused; anything unforeseen is said plainly. */
export function decisionFailureText(t: TFunction, code: string | null | undefined): string {
  return t(`terrainSearch.refusals.${bare(code ?? '').replaceAll('.', '_')}`, {
    defaultValue: t('terrainSearch.refusals.other'),
  });
}
