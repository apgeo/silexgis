// SPDX-License-Identifier: AGPL-3.0-or-later
import type { TFunction } from 'i18next';
import type { TerrainFlowResultInfo } from '../../api/hooks/terrainFlow.ts';
import { formatSignificant } from '../../i18n/numberFormat.ts';

/** Why a run failed, always in the reader's language and never the server's English. */
export function terrainFlowFailureText(t: TFunction, errorCode: string | null | undefined): string {
  const key = (errorCode ?? 'failed').replace(/^terrain_flow\./, '');
  return t(`terrainFlow.failures.${key}`, { defaultValue: t('terrainFlow.failures.failed') });
}

/** Why a run was not taken: in the reader's language where the reason has words, else as the server says it. */
export function terrainFlowRefusalText(t: TFunction, code: string | null | undefined, detail: string | null | undefined): string {
  const said = detail ? detail : t('terrainFlow.run.failed');
  return t(`terrainFlow.run.refusals.${(code ?? '').replace(/^terrain_flow\./, '')}`, { defaultValue: said });
}

/** What a run did with the closed hollows, in a few words. */
export function hollowsText(
  t: TFunction,
  language: string,
  result: Pick<TerrainFlowResultInfo, 'depressions' | 'shallowMeters'>,
): string {
  if (result.depressions === 'fill') {
    return t('terrainFlow.hollows.filled');
  }
  return result.shallowMeters > 0
    ? t('terrainFlow.hollows.shallowFilled', { depth: formatSignificant(result.shallowMeters, language, 3) })
    : t('terrainFlow.hollows.kept');
}

/** An area in the unit its size is read in: square metres, hectares or square kilometres. */
export function groundText(t: TFunction, language: string, squareMetres: number): string {
  if (squareMetres < 10_000) {
    return t('terrainFlow.ground.m2', { value: formatSignificant(squareMetres, language, 3) });
  }
  return squareMetres < 1_000_000
    ? t('terrainFlow.ground.ha', { value: formatSignificant(squareMetres / 10_000, language, 3) })
    : t('terrainFlow.ground.km2', { value: formatSignificant(squareMetres / 1_000_000, language, 3) });
}
