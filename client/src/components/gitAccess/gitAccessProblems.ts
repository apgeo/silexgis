// SPDX-License-Identifier: AGPL-3.0-or-later
import type { TFunction } from 'i18next';
import { ApiError } from '../../api/client.ts';

/**
 * What a request about the git server — an account, a token, the administrators' page — can be
 * refused with, in the words of the person who has to act on it. Anything not listed falls back to
 * the sentence the caller passes.
 *
 * Exported so the wording can be checked against both locales: the keys are looked up through a
 * variable, which hides them from the scan that catches a key nobody translated.
 */
export const GIT_ACCESS_PROBLEM_KEYS: Record<string, string> = {
  'git_server.not_enabled': 'gitAccess.problems.serverNotEnabled',
  'git_server.unreachable': 'gitAccess.problems.unreachable',
  'git_server.in_use': 'gitAccess.problems.inUse',
  'git_server.sign_in_refused': 'gitAccess.problems.signInRefused',
  'git_server.repository_in_use': 'gitAccess.problems.repositoryInUse',
  'git_server.cave_still_linked': 'gitAccess.problems.caveStillLinked',
  'git_server.confirmation_mismatch': 'gitAccess.problems.confirmationMismatch',
  'git_server.repository_not_held': 'gitAccess.problems.repositoryNotHeld',
  'git_account.exists': 'gitAccess.problems.accountExists',
  'git_account.not_found': 'gitAccess.problems.accountNotFound',
  'git_account.name_taken': 'gitAccess.problems.nameTaken',
  'git_account.name_invalid': 'gitAccess.problems.nameInvalid',
  'git_token.limit': 'gitAccess.problems.tokenLimit',
  'git_token.name_taken': 'gitAccess.problems.tokenNameTaken',
  'git_token.not_found': 'gitAccess.problems.tokenNotFound',
  'git_token.lifetime_invalid': 'gitAccess.problems.tokenLifetimeInvalid',
};

/**
 * What the last reconciliation recorded as its error, in words. These are state values the
 * administrators' page shows, never answers to a request; the code itself is shown where this
 * client has no sentence for it, because an unexplained code is still more use to an operator than
 * nothing.
 */
export const GIT_SYNC_ERROR_KEYS: Record<string, string> = {
  'git_server.sync_incomplete': 'gitAccess.problems.syncIncomplete',
  'git_server.unreachable': 'gitAccess.problems.unreachable',
  'git_server.in_use': 'gitAccess.problems.inUse',
  'git_server.sign_in_refused': 'gitAccess.problems.signInRefusedAdmin',
};

/** The sentence for a refused request about the git server: the refusal's own words, or `fallback`. */
export function gitAccessProblemMessage(error: unknown, t: TFunction, fallback = 'common.saveFailed'): string {
  const key = error instanceof ApiError && error.code ? GIT_ACCESS_PROBLEM_KEYS[error.code] : undefined;
  return t(key ?? fallback);
}

/** The last reconciliation's error in words, or the code as it was recorded. */
export function gitSyncErrorText(code: string, t: TFunction): string {
  const key = GIT_SYNC_ERROR_KEYS[code];
  return key ? t(key) : code;
}
