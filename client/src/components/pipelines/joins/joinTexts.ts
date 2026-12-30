// SPDX-License-Identifier: AGPL-3.0-or-later
import type { useTranslation } from 'react-i18next';
import { ApiError } from '../../../api/client.ts';
import { DownloadError } from '../../../api/download.ts';
import type { JoinFinding, JoinRemark } from '../../../api/hooks.ts';
import i18n from '../../../i18n';
import { formatFigure } from '../../../i18n/numberFormat.ts';
import { codeTail, pipelineRequestErrorText } from '../pipelineProblems.ts';

type Translate = ReturnType<typeof useTranslation>['t'];

/**
 * The sentences of a join: what a check found, why a reading failed, what the figures say, and why
 * a request was refused. The server answers codes only. A code this client was not built with gets
 * a general sentence that shows the code, so nothing found is ever passed over in silence.
 */

/** What a check found, in the reader's words, with the file and the name it is about. */
export function findingText(finding: Pick<JoinFinding, 'code' | 'file' | 'name'>, t: Translate): string {
  const values = {
    code: finding.code,
    file: finding.file || t('pipelineJoin.aFile'),
    name: finding.name || t('pipelineJoin.aName'),
  };
  // Without a letter to name, the file's own letters are what its encoding does not hold.
  const tail = finding.code === 'join.encoding' && !finding.name ? 'encoding_unread' : codeTail(finding.code);
  return said(`pipelineJoin.findings.${tail}`) ? t(`pipelineJoin.findings.${tail}`, values) : t('pipelineJoin.findings.unknown', values);
}

/** Why the two surveys could not be read, or their check not be made. */
export function joinFailureText(code: string, t: Translate): string {
  const key = `pipelineJoin.failures.${codeTail(code)}`;
  return said(key) ? t(key) : t('pipelineJoin.failures.unknown', { code });
}

/** What the figures of a trial say, with its numbers as the reader's language writes them. */
export function remarkText(remark: JoinRemark, t: Translate, language: string): string {
  const key = `pipelineJoin.remarks.${codeTail(remark.code)}`;
  const values = { code: remark.code, value: formatFigure(remark.value, language), other: formatFigure(remark.other, language) };
  return said(key) ? t(key, values) : t('pipelineJoin.remarks.unknown', values);
}

/** Why something cannot be done with a join now, by the code the server withholds or refuses it with. */
export function joinRefusalText(code: string, t: Translate): string {
  const key = `pipelineJoin.refusals.${codeTail(code)}`;
  return code.startsWith('pipeline_join.') && said(key) ? t(key) : pipelineRequestErrorText(new ApiError(409, code), t);
}

/** The sentence for a refused request about a join. */
export function joinRequestErrorText(error: unknown, t: Translate): string {
  const refused = error instanceof ApiError || error instanceof DownloadError ? error : undefined;
  if (refused?.code === 'pipeline_join.too_many_open' && refused.problem?.['scope'] === 'project') {
    return t('pipelineJoin.refusals.too_many_open_project');
  }
  return refused?.code ? joinRefusalText(refused.code, t) : pipelineRequestErrorText(error, t);
}

/**
 * Whether a request was refused because the repository's address or branch is another one than the
 * join was read from. Any request about the join may be, and only reading it again helps.
 */
export const isRepositoryChanged = (error: unknown): boolean =>
  (error instanceof ApiError || error instanceof DownloadError) && error.code === REPOSITORY_CHANGED_CODE;

export const REPOSITORY_CHANGED_CODE = 'pipeline_join.repository_changed';

/** The reading ended with the application twice in a row: the server does not read this join again as it is. */
export const GIVEN_UP_CODE = 'join.interrupted_twice';

/**
 * Whether a request was refused because what is asked for is not checked. On a join that was shown
 * as checked, that says it is another one by now, and it has to be looked at again.
 */
export const isNotChecked = (error: unknown): boolean =>
  (error instanceof ApiError || error instanceof DownloadError) && error.code === 'pipeline_join.not_checked';

const said = (key: string) => i18n.exists(key);
