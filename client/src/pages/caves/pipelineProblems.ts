// SPDX-License-Identifier: AGPL-3.0-or-later
import type { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client.ts';
import i18n from '../../i18n';

type Translate = ReturnType<typeof useTranslation>['t'];

/**
 * What a request about a build — stopping it, running it again — can be refused with, in the words
 * of somebody who has to act on it. Anything not listed falls back to a general sentence.
 *
 * Exported so the wording can be checked against both locales: the keys are looked up through a
 * variable, which hides every one of them from the scan that catches a key nobody translated.
 */
export const PIPELINE_REQUEST_ERROR_KEYS: Record<string, string> = {
  'pipeline_run.not_found': 'pipelines.refusals.runNotFound',
  'pipeline_step.not_found': 'pipelines.refusals.stepNotFound',
  'pipeline_run.not_active': 'pipelines.refusals.notActive',
  'pipeline_run.not_finished': 'pipelines.refusals.notFinished',
  'pipeline_run.nothing_to_retry': 'pipelines.refusals.nothingToRetry',
  'pipeline_run.step_unknown': 'pipelines.refusals.stepUnknown',
  'pipeline_run.not_retryable': 'pipelines.refusals.notRetryable',
  'pipeline_run.superseded': 'pipelines.refusals.superseded',
  'pipeline_project.busy': 'pipelines.busy',
  'pipeline_project.not_found': 'pipelines.refusals.projectNotFound',
  'pipeline.disabled': 'pipelines.refusals.disabled',
  'acl.forbidden': 'pipelines.refusals.forbidden',
};

/** The sentence for a refused request about a build. */
export function pipelineRequestErrorText(error: unknown, t: Translate): string {
  const key = error instanceof ApiError && error.code ? PIPELINE_REQUEST_ERROR_KEYS[error.code] : undefined;
  return key ? t(key) : t('common.saveFailed');
}

/** The part of a code after its area, which names its sentence: `pipeline.git_auth` → `git_auth`. */
export const codeTail = (code: string) => code.slice(code.indexOf('.') + 1);

/**
 * Why a build or a step failed, or what is wrong in a pipeline file, translated by its code; the
 * server's own sentence (always SilexGIS's words, in English) where this client has none.
 *
 * The server's sentence is shown as it is, never handed to the translator as a default: that would
 * read `{{…}}` and `$t(…)` in it as placeholders and nested keys, and a problem's sentence can
 * quote a key name taken from the repository's pipeline file.
 */
export function pipelineErrorText(code: string, message: string | null | undefined, t: Translate): string {
  return byCode(`pipelines.errors.${codeTail(code)}`, message ?? code, t);
}

/** What a build's plan says the reader should know, translated by its code; the server's sentence as it is otherwise. */
export function pipelineWarningText(code: string, message: string, t: Translate): string {
  return byCode(`pipelines.warnings.${codeTail(code)}`, message, t);
}

const byCode = (key: string, fallback: string, t: Translate): string => (i18n.exists(key) ? t(key) : fallback);

/**
 * The translation key of a step's name: a step made for one of a pipeline file's targets carries
 * the target after a dot (`compile.main`), and is named as the kind of step it is.
 */
export const stepNameKey = (stepId: string) => {
  const dot = stepId.indexOf('.');
  return dot < 0 ? stepId : stepId.slice(0, dot);
};
