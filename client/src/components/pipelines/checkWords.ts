// SPDX-License-Identifier: AGPL-3.0-or-later
import type { useTranslation } from 'react-i18next';
import type { PipelineCheckFinding, PipelineCheckResult } from '../../api/hooks.ts';

type Translate = ReturnType<typeof useTranslation>['t'];

/** The checks this client has words for, by their names in a pipeline file. */
export const CHECK_NAMES = ['quality.therion-log', 'quality.survey-model'] as const;

/** What each check can count; each has a sentence that gives the count and its limit. */
export const CHECK_KINDS = [
  'errors',
  'warnings',
  'loop-closure',
  'separate-parts',
  'zero-length',
  'longest-leg',
  'no-dimensions',
] as const;

export const CHECK_OUTCOMES = ['passed', 'warned', 'failed', 'not-made'] as const;

export const CHECK_REASONS = ['not-compiled', 'unreadable', 'too-large'] as const;

/** What was over its limit, as a sentence: "2 errors; at most 0 are allowed". */
export function checkFindingText(finding: PipelineCheckFinding, t: Translate, language: string): string {
  const number = (value: number) => value.toLocaleString(language, { maximumFractionDigits: 2 });
  return t(`pipelines.checks.finding.${finding.kind}`, {
    found: number(finding.found),
    limit: number(finding.limit),
    defaultValue: `${finding.kind}: ${number(finding.found)} > ${number(finding.limit)}`,
  });
}

/** Why a check could not be made. */
export const checkNotMadeText = (reason: string, t: Translate): string =>
  t(`pipelines.checks.reason.${reason}`, { defaultValue: reason });

/**
 * A build's checks in one word: `held` when one keeps it from being published by itself, `warned`
 * when one found something or could not be made, `passed`, or `none` where none was asked for.
 */
export function checksSummary(checks: readonly PipelineCheckResult[]): 'none' | 'passed' | 'warned' | 'held' {
  if (checks.length === 0) return 'none';
  if (checks.some((check) => check.holdsBack)) return 'held';
  return checks.every((check) => check.outcome === 'passed') ? 'passed' : 'warned';
}
