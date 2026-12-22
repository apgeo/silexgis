// SPDX-License-Identifier: AGPL-3.0-or-later
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import SettingsLayout from './SettingsLayout.tsx';

let mobile = false;
let buildsRepositories = false;
let gitServer = false;

vi.mock('../../hooks/useIsMobile.ts', () => ({ useIsMobile: () => mobile }));
vi.mock('./pipelineTemplatesAccess.ts', () => ({ usePipelineTemplatesShown: () => buildsRepositories }));
vi.mock('../../api/hooks/gitAccess.ts', () => ({ useGitServerShown: () => gitServer }));

function LocationProbe() {
  return <div data-testid="location">{useLocation().pathname}</div>;
}

function renderShell(at = '/settings/emails') {
  return render(
    <MemoryRouter initialEntries={[at]}>
      <Routes>
        <Route path="/settings" element={<SettingsLayout />}>
          <Route path="profile" element={<div>profile section</div>} />
          <Route path="emails" element={<div>emails section</div>} />
          <Route path="advanced" element={<div>advanced section</div>} />
        </Route>
      </Routes>
      <LocationProbe />
    </MemoryRouter>,
  );
}

beforeEach(() => {
  mobile = false;
  buildsRepositories = false;
  gitServer = false;
});

afterEach(cleanup);

describe('SettingsLayout', () => {
  it('heads every section the same way: one second-level heading naming it, under the page’s one first-level heading', () => {
    // Each section page used to choose its own opening — a heading with an icon on one, a grey
    // hint line on another, a card title on a third — so no two read alike.
    for (const [path, name] of [
      ['/settings/emails', 'Emails'],
      ['/settings/profile', 'Profile'],
      ['/settings/advanced', 'Advanced'],
    ] as const) {
      for (const phone of [false, true]) {
        mobile = phone;
        renderShell(path);
        expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1);
        expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Settings');
        const heading = screen.getByRole('heading', { level: 2 });
        expect(heading).toHaveTextContent(name);
        expect(heading.compareDocumentPosition(screen.getByText(/section$/))).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
        cleanup();
      }
    }
  });

  it('marks the section the URL is showing', () => {
    renderShell();

    expect(document.querySelector('.ant-menu-item-selected')).toHaveTextContent('Emails');
    expect(screen.getByText('emails section')).toBeInTheDocument();
  });

  it('navigates to the section that was clicked', () => {
    renderShell();

    fireEvent.click(screen.getByText('Profile'));

    // Each section is its own route, which is what makes a section linkable — and what lets
    // the address-confirmation link land straight on the emails section.
    expect(screen.getByTestId('location')).toHaveTextContent('/settings/profile');
  });

  it('lists the sections in their order, with the advanced one last and reachable', () => {
    renderShell();

    // Last on purpose: it holds numbers most people never need, behind everything they do.
    expect(Array.from(document.querySelectorAll('.ant-menu-item'), (item) => item.textContent)).toEqual([
      'Profile',
      'Account',
      'Emails',
      'Notifications',
      'Security',
      'Accessibility',
      'Saved filters',
      'Coordinates',
      'Sync',
      'Access keys',
      'Survey uploads',
      'Scans · Processing profiles',
      'Activity',
      'Advanced',
    ]);

    fireEvent.click(screen.getByText('Advanced'));

    expect(screen.getByTestId('location')).toHaveTextContent('/settings/advanced');
    expect(screen.getByText('advanced section')).toBeInTheDocument();
    expect(document.querySelector('.ant-menu-item-selected')).toHaveTextContent('Advanced');
  });

  it('swaps the vertical nav for a picker on a phone', () => {
    mobile = true;
    renderShell();

    // A second off-canvas drawer would sit on the same screen edge as the shell's own.
    expect(document.querySelector('.ant-menu')).toBeNull();
    expect(document.querySelector('.ant-select')).not.toBeNull();
    expect(screen.getByText('emails section')).toBeInTheDocument();
  });

  // "Scans · Processing profiles" and its Romanian were cut off with an ellipsis in the side nav.
  it('lets a long section name wrap in the side nav rather than be cut short', () => {
    renderShell();
    expect(screen.getByRole('menu')).toHaveClass('settings-nav');
  });

  it('lists the pipeline templates section only where repositories are built, after the scan profiles', () => {
    renderShell();
    expect(screen.queryByText('Pipeline templates')).toBeNull();
    cleanup();

    buildsRepositories = true;
    renderShell();
    const names = Array.from(document.querySelectorAll('.ant-menu-item'), (item) => item.textContent);
    expect(names.indexOf('Pipeline templates')).toBe(names.indexOf('Scans · Processing profiles') + 1);
    cleanup();

    mobile = true;
    buildsRepositories = false;
    renderShell();
    fireEvent.mouseDown(screen.getByRole('combobox'));
    expect(screen.queryByText('Pipeline templates')).toBeNull();
  });

  it('lists git access only where the installation runs a git server, after the access keys', () => {
    renderShell();
    expect(screen.queryByText('Git access')).toBeNull();
    cleanup();

    gitServer = true;
    renderShell();
    const names = Array.from(document.querySelectorAll('.ant-menu-item'), (item) => item.textContent);
    expect(names.indexOf('Git access')).toBe(names.indexOf('Access keys') + 1);
  });
});
