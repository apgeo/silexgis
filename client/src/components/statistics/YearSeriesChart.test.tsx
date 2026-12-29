// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, render, screen, waitFor } from '@testing-library/react';
import { App, ConfigProvider } from 'antd';
import { afterEach, describe, expect, it } from 'vitest';
import '../../i18n';

import { DEFAULT_APPEARANCE } from '../../stores/uiPrefsStore.ts';
import { buildThemeConfig } from '../../theme.ts';
import type { YearPoint } from './registryTimeline.ts';
import { YearSeriesChart } from './YearSeriesChart.tsx';

afterEach(cleanup);

const points: YearPoint[] = [
  { label: '1952', value: 3, soFar: 3, joined: false },
  { label: '1953–1960', value: 4, soFar: 7, joined: true },
  { label: '1961', value: null, soFar: 7, joined: false },
];

function draw(drawn: readonly YearPoint[], dark = false) {
  render(
    <ConfigProvider theme={buildThemeConfig({ ...DEFAULT_APPEARANCE, theme: dark ? 'dark' : 'light' })}>
      <App>
        <YearSeriesChart points={drawn} valueLabel="Found" soFarLabel="So far" testId="chart" />
      </App>
    </ConfigProvider>,
  );
  return screen.getByTestId('chart');
}

describe('a series over the years', () => {
  it.each([false, true])('names both quantities and every period (dark: %s)', async (dark) => {
    const frame = draw(points, dark);
    await waitFor(() => expect(frame.querySelector('svg')).not.toBeNull());
    for (const written of ['Found', 'So far', '1952', '1953–1960', '1961']) {
      expect(frame.textContent).toContain(written);
    }
  });

  it('draws no axes when there are no years', () => {
    expect(draw([]).querySelectorAll('text').length).toBe(0);
  });
});
