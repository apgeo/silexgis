// SPDX-License-Identifier: AGPL-3.0-or-later
import type { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client.ts';
import i18n from '../../i18n';

type Translate = ReturnType<typeof useTranslation>['t'];

/** The code of a refusal about a repository's survey data, or of how its reading failed: `pipeline_data.…`. */
export const PIPELINE_DATA_AREA = 'pipeline_data.';

/**
 * A code about a repository's survey data in the reader's words: a refused request — allowing the
 * reading, reading again, binding a name, a session or a station — or why the last reading of the
 * export failed. The server's own sentence, or the code, for a code this client has no words for.
 */
export function pipelineDataCodeText(code: string, message: string | null | undefined, t: Translate): string {
  const key = code.startsWith(PIPELINE_DATA_AREA) ? `pipelineData.codes.${code.slice(PIPELINE_DATA_AREA.length)}` : null;
  return key !== null && i18n.exists(key) ? t(key) : (message ?? code);
}

/** The sentence for a refused request about a repository's survey data; the general one for anything else. */
export function pipelineDataRequestErrorText(error: unknown, t: Translate): string {
  const code = error instanceof ApiError ? error.code : undefined;
  return code?.startsWith(PIPELINE_DATA_AREA) ? pipelineDataCodeText(code, null, t) : t('common.saveFailed');
}
