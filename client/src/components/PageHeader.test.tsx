// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import Button from './Button.tsx';
import PageHeader from './PageHeader.tsx';

const desktopWidth = window.innerWidth;
afterEach(() => {
  cleanup();
  window.innerWidth = desktopWidth;
});

function header() {
  render(
    <PageHeader
      title="Peștera cu un nume inventat foarte lung"
      titleTestId="the-title"
      actions={
        <>
          <Button>One</Button>
          <Button>Two</Button>
        </>
      }
    />,
  );
}

describe('PageHeader', () => {
  it('gives the title a line of its own and puts the actions under it on a phone', () => {
    window.innerWidth = 390;
    header();
    expect(screen.getByTestId('page-header-title-line').style.flex).toBe('1 1 100%');
    expect(screen.getByTestId('page-header-actions').style.flex).toBe('1 1 100%');
  });

  it('keeps title and actions on one row on a wider screen', () => {
    window.innerWidth = 1440;
    header();
    expect(screen.getByTestId('page-header-title-line').style.flex).toBe('1 1 auto');
    expect(screen.getByTestId('page-header-actions').style.flex).toBe('0 1 auto');
  });

  it('wraps a long title rather than cutting it short', () => {
    window.innerWidth = 390;
    header();
    const title = screen.getByTestId('the-title');
    expect(title).not.toHaveClass('ant-typography-ellipsis');
    expect(title.style.overflowWrap).toBe('break-word');
  });

  it('keeps a destructive action at the far end, out of the wrapping buttons, on every width', () => {
    for (const width of [390, 1440]) {
      window.innerWidth = width;
      render(
        <PageHeader
          title="Raft"
          actions={
            <>
              <Button>One</Button>
              <Button>Two</Button>
            </>
          }
          destructive={<Button danger>Delete</Button>}
        />,
      );
      const actions = screen.getByTestId('page-header-actions');
      const destructive = screen.getByTestId('page-header-destructive');
      // Last in the bar and a sibling of the wrapping group, not one of the wrapped buttons, so
      // the other buttons wrapping onto more lines never carries it to a line of its own.
      expect(actions.lastElementChild).toBe(destructive);
      expect(screen.getByRole('button', { name: 'One' }).closest('[data-testid="page-header-destructive"]')).toBeNull();
      expect(destructive.style.flex).toBe('0 0 auto');
      // Set apart from the button before it by a rule and a wider gap than the buttons keep
      // between themselves, so Delete is never one mis-tap from Edit.
      expect(destructive.style.borderInlineStartWidth || destructive.style.borderInlineStart).toBeTruthy();
      expect(parseInt(destructive.style.paddingInlineStart, 10)).toBeGreaterThanOrEqual(12);
      cleanup();
    }
  });

  it("makes the title the page's one top-level heading, drawn at the size of the third level", () => {
    header();
    const title = screen.getByTestId('the-title');
    // A screen reader jumps to a page by its first-level heading; the look stays the one the
    // pages always had, so nothing moves on screen.
    expect(title.tagName).toBe('H1');
    expect(title).toHaveClass('page-title-3');
    expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1);
  });

  it('keeps the level of a heading that heads a pane rather than the page', () => {
    render(<PageHeader title="Raft" titleTestId="pane-title" level={4} />);
    expect(screen.getByTestId('pane-title').tagName).toBe('H4');
    expect(screen.getByTestId('pane-title')).not.toHaveClass('page-title-3');
  });
});
