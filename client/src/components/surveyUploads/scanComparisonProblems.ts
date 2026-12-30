// SPDX-License-Identifier: AGPL-3.0-or-later
import type { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client.ts';
import { SURVEY_UPLOAD_REQUEST_ERROR_KEYS, surveyUploadRequestErrorText } from './surveyUploadProblems.ts';

type Translate = ReturnType<typeof useTranslation>['t'];

/**
 * Why a scan and a survey were not compared, whether the asking was refused or the comparison ended
 * with it. Exported so the wording can be checked against both locales and against the server's codes.
 */
export const SCAN_COMPARISON_PROBLEM_KEYS: Record<string, string> = {
  'scan_comparison.not_placed': 'scene3d.pointCloud.comparison.problem.notPlaced',
  'scan_comparison.not_tiled': 'scene3d.pointCloud.comparison.problem.notTiled',
  'scan_comparison.no_survey': 'scene3d.pointCloud.comparison.problem.noSurvey',
  'scan_comparison.heights_relative': 'scene3d.pointCloud.survey.heightsRelative',
  'scan_comparison.far_apart': 'scene3d.pointCloud.comparison.problem.farApart',
  'scan_comparison.heights_apart': 'scene3d.pointCloud.comparison.problem.heightsApart',
  'scan_comparison.outline_missing': 'scene3d.pointCloud.comparison.problem.outlineMissing',
  'scan_comparison.outline_invalid': 'scene3d.pointCloud.comparison.problem.outlineInvalid',
  'scan_comparison.too_large': 'scene3d.pointCloud.comparison.problem.tooLarge',
  'scan_comparison.worker_unavailable': 'scene3d.pointCloud.comparison.problem.workerUnavailable',
  'scan_comparison.awaiting_external': 'scene3d.pointCloud.comparison.problem.awaitingExternal',
  'scan_comparison.survey_not_placed': 'scene3d.pointCloud.comparison.problem.surveyNotPlaced',
  'scan_comparison.survey_unreadable': 'scene3d.pointCloud.comparison.problem.surveyUnreadable',
  'scan_comparison.survey_gone': 'scene3d.pointCloud.comparison.problem.surveyGone',
  'scan_comparison.not_found': 'scene3d.pointCloud.comparison.problem.failed',
  'scan_comparison.failed': 'scene3d.pointCloud.comparison.problem.failed',
};

/** The sentence for a comparison that ended without figures. */
export function scanComparisonProblemText(code: string | null, t: Translate): string {
  return t(
    (code !== null && SCAN_COMPARISON_PROBLEM_KEYS[code]) || 'scene3d.pointCloud.comparison.problem.failed',
  );
}

/** The sentence for a request that was refused: a code of its own, else one the scan's processing answers with. */
export function scanComparisonRequestErrorText(error: unknown, t: Translate): string {
  const code = error instanceof ApiError ? (error.code ?? null) : null;
  return code !== null && code in SURVEY_UPLOAD_REQUEST_ERROR_KEYS
    ? surveyUploadRequestErrorText(error, t)
    : scanComparisonProblemText(code, t);
}
