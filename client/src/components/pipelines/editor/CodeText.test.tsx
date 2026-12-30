// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { useState } from 'react';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import i18n from '../../../i18n';
import CodeText from './CodeText.tsx';
import { PLAIN_TEXT_KEY } from './plainText.ts';

/** The code editor and the plain text box hold one text, whichever is shown. */
function Held({ initial }: { initial: string }) {
  const [text, setText] = useState(initial);
  return (
    <>
      <CodeText label="File" value={text} onChange={setText} marks={[]} />
      <output data-testid="held">{text}</output>
      <button type="button" onClick={() => setText('kind: changed\n')}>
        outside
      </button>
    </>
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  localStorage.removeItem(PLAIN_TEXT_KEY);
});
afterEach(cleanup);

describe('CodeText', () => {
  it('shows a text box at once and the editor when it is there, named for a screen reader', async () => {
    render(<Held initial={'version: 1\n'} />);
    expect((screen.getByRole('textbox', { name: 'File' }) as HTMLTextAreaElement).value).toBe('version: 1\n');
    await screen.findByTestId('code-editor', undefined, { timeout: 20_000 });
    // The editor's place is there a moment before the editor has drawn its text field.
    const editor = await screen.findByRole('textbox', { name: 'File' });
    expect(editor.getAttribute('contenteditable')).toBe('true');
    expect(editor.textContent).toContain('version: 1');
  });

  it('takes a change made outside it', async () => {
    render(<Held initial={'version: 1\n'} />);
    await screen.findByTestId('code-editor', undefined, { timeout: 20_000 });
    fireEvent.click(screen.getByText('outside'));
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'File' }).textContent).toContain('kind: changed'));
  });

  it('marks a mistake whenever the answer about it comes, and takes the mark away with it', async () => {
    const text = 'version: 1\nstagess: []\n';
    const { container, rerender } = render(<CodeText label="File" value={text} onChange={() => {}} marks={[]} />);
    await screen.findByTestId('code-editor', undefined, { timeout: 20_000 });
    // Longer than an editor waits before it looks for mistakes by itself.
    await new Promise((resolve) => setTimeout(resolve, 1500));
    rerender(<CodeText label="File" value={text} onChange={() => {}} marks={[{ line: 2, column: 1, message: 'Not a name' }]} />);
    await waitFor(() => expect(container.querySelector('.cm-lintRange-error')?.textContent).toBe('stagess'));
    rerender(<CodeText label="File" value={text} onChange={() => {}} marks={[]} />);
    await waitFor(() => expect(container.querySelector('.cm-lintRange-error')).toBeNull());
  });

  it('gives a plain text box to whoever asks, with the same text, and remembers it', async () => {
    const { unmount } = render(<Held initial={'version: 1\n'} />);
    fireEvent.click(screen.getByText(i18n.t('pipelines.editor.plain')));
    const box = screen.getByRole('textbox', { name: 'File' }) as HTMLTextAreaElement;
    expect(box.tagName).toBe('TEXTAREA');
    fireEvent.change(box, { target: { value: 'version: 2\n' } });
    expect(screen.getByTestId('held').textContent).toBe('version: 2\n');
    unmount();
    render(<Held initial={'version: 1\n'} />);
    expect(screen.getByRole('textbox', { name: 'File' }).tagName).toBe('TEXTAREA');
    expect(screen.queryByTestId('code-editor')).toBeNull();
  });
});
