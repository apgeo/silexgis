// SPDX-License-Identifier: AGPL-3.0-or-later
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';
import { ApiError } from '../../../api/client.ts';
import i18n from '../../../i18n';
import en from '../../../i18n/locales/en.json';
import ro from '../../../i18n/locales/ro.json';
import { codeTail } from '../pipelineProblems.ts';
import { findingText, joinFailureText, joinRefusalText, joinRequestErrorText, remarkText } from './joinTexts.ts';

/**
 * Everything a join can be refused, fail, find or remark is declared on the server as a code. A code
 * added there without words here would reach the person as "something this page has no words for".
 */
const server = (relative: string) => readFileSync(path.resolve(process.cwd(), '../server/src', relative), 'utf8');

const constantsOf = (source: string, area: string) =>
  new Map([...source.matchAll(new RegExp(`const string (\\w+) = "(${area}\\.[a-z_]+)"`, 'g'))].map((match) => [match[1]!, match[2]!]));

const codes = server('SilexGis.Domain/Pipelines/Joins/JoinCodes.cs');
const constants = constantsOf(codes, 'join');
const listed = (text: string) => [...text.matchAll(/\b([A-Z]\w+)\b/g)].flatMap((match) => constants.get(match[1]!) ?? []);
const failures = listed(codes.slice(codes.indexOf('Failures { get; }'), codes.indexOf('Findings { get; }')));
const findings = [...codes.matchAll(/\[(\w+)\] = JoinFindingLevel/g)].map((match) => constants.get(match[1]!)!);
const remarks = [...constantsOf(server('SilexGis.Domain/Pipelines/Joins/JoinComparison.cs'), 'join').values()];
const refusals = [
  ...constantsOf(server('SilexGis.Api/Features/PipelineJoins/PipelineJoinEndpoints.cs'), 'pipeline_join').values(),
];

const tails = (list: string[]) => [...new Set(list.map(codeTail))].sort();

/** The keys of one group, without the ones that stand for no code of their own. */
const worded = (locale: typeof en, group: 'failures' | 'findings' | 'remarks' | 'refusals', besides: string[]) =>
  Object.keys(locale.pipelineJoin[group])
    .filter((key) => !besides.includes(key))
    .sort();

describe('the sentences of a join', () => {
  it('reads the lists of codes from the server', () => {
    expect(constants.size).toBeGreaterThan(35);
    expect(failures.length).toBeGreaterThan(12);
    expect(findings.length).toBeGreaterThan(25);
    expect(remarks.length).toBeGreaterThan(5);
    expect(refusals.length).toBeGreaterThan(8);
    // No constant is in neither list, so none can be sent that is not looked for here.
    expect(tails([...failures, ...findings])).toEqual(tails([...constants.values()]));
  });

  it.each([
    ['en', en],
    ['ro', ro as unknown as typeof en],
  ])('has a sentence for every code in %s, and none for a code that is gone', (_, locale) => {
    expect(worded(locale, 'failures', ['unknown'])).toEqual(tails(failures));
    expect(worded(locale, 'findings', ['unknown', 'encoding_unread'])).toEqual(tails(findings));
    expect(worded(locale, 'remarks', ['unknown'])).toEqual(tails(remarks));
    expect(worded(locale, 'refusals', ['too_many_open_project'])).toEqual(tails(refusals));
  });

  it('shows the code of something it has no words for, and never passes it over', () => {
    expect(findingText({ code: 'join.of_tomorrow' }, i18n.t)).toContain('join.of_tomorrow');
    expect(joinFailureText('join.of_tomorrow', i18n.t)).toContain('join.of_tomorrow');
    expect(remarkText({ code: 'join.of_tomorrow' }, i18n.t, 'en')).toContain('join.of_tomorrow');
    expect(joinRefusalText('pipeline_join.of_tomorrow', i18n.t)).toBe(i18n.t('common.saveFailed'));
  });

  it('names the file and the thing a finding is about, and says something readable without them', () => {
    const named = findingText({ code: 'join.place_gone', file: 'caves/a.th', name: 'a.b' }, i18n.t);
    expect(named).toContain('caves/a.th');
    expect(named).toContain('a.b');
    for (const code of findings) {
      expect(findingText({ code, file: null, name: null }, i18n.t), code).not.toMatch(/\{\{|undefined|null/);
    }
  });

  it('says of an encoding which letter is missing, or that the file does not fit its own', () => {
    expect(findingText({ code: 'join.encoding', file: 'a.th', name: 'ș' }, i18n.t)).toContain('ș');
    expect(findingText({ code: 'join.encoding', file: 'a.th', name: null }, i18n.t)).toBe(
      i18n.t('pipelineJoin.findings.encoding_unread', { file: 'a.th' }),
    );
  });

  it("writes a remark's numbers in the reader's language", () => {
    expect(remarkText({ code: 'join.loop_error_high', value: 7.5 }, i18n.t, 'ro')).toContain('7,5');
    expect(remarkText({ code: 'join.more_pieces', value: 3, other: 1 }, i18n.t, 'en')).toMatch(/3.*1/);
  });

  it('words a refusal of a join, whose limit was reached, and one that another part of the builds makes', () => {
    expect(joinRequestErrorText(new ApiError(409, 'pipeline_join.too_many_open', undefined, { scope: 'person' }), i18n.t)).toBe(
      i18n.t('pipelineJoin.refusals.too_many_open'),
    );
    expect(joinRequestErrorText(new ApiError(409, 'pipeline_join.too_many_open', undefined, { scope: 'project' }), i18n.t)).toBe(
      i18n.t('pipelineJoin.refusals.too_many_open_project'),
    );
    expect(joinRequestErrorText(new ApiError(409, 'pipeline_project.busy'), i18n.t)).toBe(i18n.t('pipelines.busy'));
    expect(joinRequestErrorText(new Error('offline'), i18n.t)).toBe(i18n.t('common.saveFailed'));
  });
});
