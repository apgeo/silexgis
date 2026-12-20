// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import i18n from '../../i18n';
import WrittenByRepository from './WrittenByRepository.tsx';

afterEach(cleanup);
beforeEach(async () => {
  await i18n.changeLanguage('en');
});

describe('the line naming the repository that writes a thing', () => {
  it('renders nothing when no repository writes it, or when the caller may not be told which', () => {
    const { container } = render(<WrittenByRepository slot={null} />);
    expect(container.innerHTML).toBe('');
  });

  it('renders nothing while the answer is on its way', () => {
    const { container } = render(<WrittenByRepository slot={undefined} />);
    expect(container.innerHTML).toBe('');
  });

  it("names the repository and the release it was last written by", () => {
    render(<WrittenByRepository slot={{ projectName: 'Invented survey', lastRelease: 12 }} />);
    expect(screen.getByTestId('written-by-repository').textContent).toContain(
      'Written by the repository Invented survey · release 12',
    );
  });

  it('says the same in Romanian', async () => {
    await i18n.changeLanguage('ro');
    render(<WrittenByRepository slot={{ projectName: 'Invented survey', lastRelease: 3 }} />);
    expect(screen.getByTestId('written-by-repository').textContent).toContain('Invented survey');
    expect(screen.getByTestId('written-by-repository').textContent).not.toContain('Written by');
  });

  it('names the repository alone while nothing it wrote is in a published release', () => {
    render(<WrittenByRepository slot={{ projectName: 'Invented survey', lastRelease: null }} />);
    const line = screen.getByTestId('written-by-repository').textContent ?? '';
    expect(line).toContain('Written by the repository Invented survey');
    expect(line).not.toContain('release');
  });
});
