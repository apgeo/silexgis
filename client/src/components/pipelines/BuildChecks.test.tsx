// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import i18n from '../../i18n';
import type { PipelineCheckResult } from '../../api/hooks.ts';
import BuildChecks, { checkNotes } from './BuildChecks.tsx';
import PublishNotes from './PublishNotes.tsx';
import { CHECK_KINDS, CHECK_NAMES, CHECK_OUTCOMES, CHECK_REASONS, checkFindingText, checksSummary } from './checkWords.ts';

/** What a build's checks said, in words somebody who surveys caves reads. */

const result = (over: Partial<PipelineCheckResult> = {}): PipelineCheckResult => ({
  check: 'quality.therion-log',
  targetId: 'main',
  outcome: 'passed',
  findings: [],
  reason: null,
  holdsBack: false,
  ...over,
});

const failed = result({
  outcome: 'failed',
  holdsBack: true,
  findings: [
    { kind: 'errors', level: 'fail', found: 2, limit: 0 },
    { kind: 'loop-closure', level: 'warn', found: 3.456, limit: 2.5 },
  ],
});

beforeEach(() => i18n.changeLanguage('en'));
afterEach(cleanup);

describe('the checks of a build', () => {
  it('names each check and what was over its limit', () => {
    render(<BuildChecks checks={[failed, result({ check: 'quality.survey-model', outcome: 'not-made', reason: 'unreadable' })]} several={false} />);

    expect(screen.getByTestId('build-check-failed').textContent).toBe(
      "FailedCompiler's logErrors: 2 (at most 0 allowed)Worst loop closed with an error of 3.46 % (at most 2.5 % allowed)",
    );
    expect(screen.getByTestId('build-check-not-made').textContent).toContain('could not be read');
    expect(screen.queryByText(/main/)).toBeNull();
  });

  it('names the target when there are several', () => {
    render(<BuildChecks checks={[result({ targetId: 'upper' })]} several />);
    expect(screen.getByTestId('build-check-passed').textContent).toContain('upper');
  });

  it('shows nothing for a build that asked for none', () => {
    const { container } = render(<BuildChecks checks={[]} several={false} />);
    expect(container.textContent).toBe('');
  });

  it('shows a check, a kind and a reason it has no words for as they are named', () => {
    render(
      <BuildChecks
        checks={[result({ check: 'quality.later', outcome: 'odd', reason: 'constructor', findings: [{ kind: 'toString', level: 'fail', found: 1, limit: 0 }] })]}
        several={false}
      />,
    );
    expect(screen.getByTestId('build-checks').textContent).toBe('Checksoddquality.laterconstructortoString: 1 > 0');
  });
});

describe('the notes on a release about to be published', () => {
  const notesOf = (checks: PipelineCheckResult[]) => checkNotes(checks, false, i18n.t);

  it('say that a held build can still be published, and what failed', () => {
    render(<PublishNotes notes={notesOf([failed])} />);
    const notice = screen.getByTestId('publish-note-checks').textContent;
    expect(notice).toContain('You can still publish it');
    expect(notice).toContain('Errors: 2');
  });

  it('say in one line that all checks passed, and nothing where none was asked for', () => {
    expect(notesOf([result()])).toEqual([{ key: 'checks', level: 'success', title: 'Every check of this build passed.' }]);
    expect(notesOf([])).toEqual([]);
    const { container } = render(<PublishNotes notes={[]} />);
    expect(container.textContent).toBe('');
  });

  it('come from as many sources as there are, in their order', () => {
    render(<PublishNotes notes={[...notesOf([failed]), { key: 'other-1', level: 'info', title: 'First' }, { key: 'other-2', level: 'warning', title: 'Second' }]} />);
    const shown = Array.from(screen.getByTestId('publish-notes').children).map((note) => note.getAttribute('data-testid'));
    expect(shown).toEqual(['publish-note-checks', 'publish-note-other-1', 'publish-note-other-2']);
  });

  it('sums the checks up by the worst of them', () => {
    expect(checksSummary([])).toBe('none');
    expect(checksSummary([result()])).toBe('passed');
    expect(checksSummary([result(), result({ outcome: 'warned' })])).toBe('warned');
    expect(checksSummary([result({ outcome: 'not-made' })])).toBe('warned');
    expect(checksSummary([result({ outcome: 'warned' }), failed])).toBe('held');
  });
});

describe.each(['en', 'ro'])('the words for checks in %s', (language) => {
  it('exist for every check, outcome, reason and kind', async () => {
    await i18n.changeLanguage(language);
    for (const name of CHECK_NAMES) expect(i18n.exists(`pipelines.checks.name.${name}`)).toBe(true);
    for (const outcome of CHECK_OUTCOMES) expect(i18n.exists(`pipelines.checks.outcome.${outcome}`)).toBe(true);
    for (const reason of CHECK_REASONS) expect(i18n.exists(`pipelines.checks.reason.${reason}`)).toBe(true);
    for (const kind of CHECK_KINDS) {
      const text = checkFindingText({ kind, level: 'fail', found: 7, limit: 3 }, i18n.t, language);
      expect(text).toMatch(/7.*3/);
      expect(text).not.toContain('>');
    }
  });
});
