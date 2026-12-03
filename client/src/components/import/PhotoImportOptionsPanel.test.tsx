// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import i18n from '../../i18n';
import type { PhotoImportOptions } from '../../api/hooks.ts';
import { expectEveryFieldNamed } from '../../testFieldNames.ts';

vi.mock('../../api/hooks.ts', () => ({
  useCavingGroups: () => ({ data: [{ id: 'g-1', name: 'Invented club' }], isLoading: false }),
  usePhotoImportTracks: () => ({ data: [], isLoading: false }),
}));

const { default: PhotoImportOptionsPanel } = await import('./PhotoImportOptionsPanel.tsx');

beforeAll(async () => {
  await i18n.changeLanguage('en');
});
afterEach(cleanup);

describe('the photo review options for a screen reader', () => {
  it('names every field and both distance sliders, in every section', () => {
    const { container } = render(
      <PhotoImportOptionsPanel options={{} as PhotoImportOptions} onChange={() => {}} />,
    );
    // Only the first section is open at the start; open the other two so their fields are drawn.
    fireEvent.click(screen.getByText('What gets created'));
    fireEvent.click(screen.getByText('Pictures with no position'));

    expectEveryFieldNamed(container);
    const sliders = screen.getAllByRole('slider');
    expect(sliders).toHaveLength(2);
    expect(sliders[0]).toHaveAccessibleName('How close two pictures must be to count as one place');
    expect(sliders[1]).toHaveAccessibleName('How far to look for something already there');
  });
});

describe('the photo review settings on a narrow screen and at a glance', () => {
  it('puts every label above its field, so the card fits a phone', () => {
    const { container } = render(<PhotoImportOptionsPanel options={{} as PhotoImportOptions} onChange={() => {}} />);
    const items = container.querySelectorAll('.ant-form-item');
    expect(items.length).toBeGreaterThan(0);
    for (const item of Array.from(items)) expect(item).toHaveClass('ant-form-item-vertical');
  });

  it('shows both distances with their unit, without hovering a handle', () => {
    render(
      <PhotoImportOptionsPanel
        options={{ clusterRadiusMeters: 30, proximityRadiusMeters: 120 } as PhotoImportOptions}
        onChange={() => {}}
      />,
    );
    expect(screen.getByTestId('photo-cluster-radius-value')).toHaveTextContent('30 m');
    expect(screen.getByTestId('photo-proximity-radius-value')).toHaveTextContent('120 m');
    const [cluster, proximity] = screen.getAllByRole('slider');
    expect(cluster).toHaveAttribute('aria-valuetext', '30 m');
    expect(proximity).toHaveAttribute('aria-valuetext', '120 m');
  });
});
