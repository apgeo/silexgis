// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import ActivityNoticeLine from './ActivityNoticeLine.tsx';

afterEach(cleanup);

describe('ActivityNoticeLine', () => {
  it('names what is kept beyond the basic profile and for how long, and drops a name it does not know', () => {
    render(<ActivityNoticeLine notice={{ kept: ['pagesOpened', 'networkAddress', 'somethingNew'], keepDays: 400 }} />);

    const line = screen.getByTestId('activity-notice').textContent ?? '';
    expect(line).toContain('the pages you open and the network address you connect from');
    expect(line).toContain('400 days');
    expect(line).not.toContain('somethingNew');
  });
});
