// SPDX-License-Identifier: AGPL-3.0-or-later
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';
import i18n from '../../i18n';
import en from '../../i18n/locales/en.json';
import ro from '../../i18n/locales/ro.json';
import { ApiError } from '../../api/client.ts';
import { PIPELINE_REQUEST_ERROR_KEYS } from '../pipelines/pipelineProblems.ts';
import { GIT_ACCESS_PROBLEM_KEYS, GIT_SYNC_ERROR_KEYS, gitAccessProblemMessage, gitSyncErrorText } from './gitAccessProblems.ts';

/**
 * Every code the git server's routes and the link's hosted half can answer is declared once, on the
 * server. A code added there and worded nowhere here reaches the page as a request that failed for
 * no stated reason.
 */
const declared = readFileSync(path.resolve(process.cwd(), '../server/src/SilexGis.Domain/GitAccess/GitAccessCodes.cs'), 'utf8');
const codes = [...declared.matchAll(/const string \w+ = "([a-z_]+\.[a-z_]+)"/g)].map((match) => match[1]!);

// A warning carried in the administrators' answer, never a refusal of a request.
const NOT_A_REFUSAL = ['git_server.version_untested'];

const lookup = (tree: unknown, key: string) =>
  key.split('.').reduce<unknown>((node, part) => (node as Record<string, unknown> | undefined)?.[part], tree);

describe('the wording for the git server’s refusals', () => {
  it('words every code the server declares, in one of the two catalogues', () => {
    expect(codes.length).toBeGreaterThan(20);
    const worded = codes.filter((code) => !NOT_A_REFUSAL.includes(code) && !(code in GIT_ACCESS_PROBLEM_KEYS) && !(code in PIPELINE_REQUEST_ERROR_KEYS));
    expect(worded).toEqual([]);
  });

  it('has a non-empty English and Romanian sentence for every key it names', () => {
    const keys = [
      ...Object.values(GIT_ACCESS_PROBLEM_KEYS),
      ...Object.values(GIT_SYNC_ERROR_KEYS),
      ...codes.filter((code) => code in PIPELINE_REQUEST_ERROR_KEYS).map((code) => PIPELINE_REQUEST_ERROR_KEYS[code]!),
    ];
    for (const key of keys) {
      for (const [language, document] of [['en', en], ['ro', ro]] as const) {
        const words = lookup(document, key);
        expect(typeof words, `${language} ${key}`).toBe('string');
        expect((words as string).trim(), `${language} ${key}`).not.toBe('');
      }
    }
  });

  it('says a refusal in words, and the fallback for anything else', () => {
    const t = i18n.getFixedT('en');
    expect(gitAccessProblemMessage(new ApiError(409, 'git_token.limit', 'x'), t)).toBe('You have as many tokens as you may. Revoke one first.');
    expect(gitAccessProblemMessage(new ApiError(500, 'something.else', 'x'), t)).toBe(t('common.saveFailed'));
    expect(gitAccessProblemMessage(new Error('x'), t, 'gitAccess.loadFailed')).toBe(t('gitAccess.loadFailed'));
  });

  it('says a recorded run error in words where it has them, and as its code otherwise', () => {
    const t = i18n.getFixedT('en');
    expect(gitSyncErrorText('git_server.sync_incomplete', t)).toContain('The next check tries again.');
    expect(gitSyncErrorText('git_server.something_new', t)).toBe('git_server.something_new');
  });
});
