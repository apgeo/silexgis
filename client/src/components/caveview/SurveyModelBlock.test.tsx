// SPDX-License-Identifier: AGPL-3.0-or-later
import { cleanup, render } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ViewerModel } from '../../api/hooks.ts';
import type { SurveyViewerProps } from './SurveyViewer.tsx';

// What the block hands the viewer is what is tested; the viewer itself has tests of its own.
const handed = vi.hoisted(() => ({ props: null as SurveyViewerProps | null }));
vi.mock('./SurveyViewer.tsx', () => ({
  default: (props: SurveyViewerProps) => {
    handed.props = props;
    return null;
  },
}));

import SurveyModelBlock from './SurveyModelBlock.tsx';

const MODEL: ViewerModel = { name: 'P8_Master', format: 'survex3d', modelUrl: 'http://files.local/m' };

afterEach(() => {
  cleanup();
  handed.props = null;
});

describe('SurveyModelBlock', () => {
  it('offers the second viewer\'s whole interface in a window to a signed-in reader of an upload\'s results', () => {
    render(
      <App>
        <SurveyModelBlock model={MODEL} height="400px" publicPage={false} uploadId="u-1" />
      </App>,
    );
    expect(handed.props?.fullView).toEqual({ source: { kind: 'upload', id: 'u-1' } });
    expect(handed.props?.stationCard).toBe(true);
  });

  it('offers it on no public link\'s page', () => {
    render(
      <App>
        <SurveyModelBlock model={MODEL} height="400px" publicPage uploadId="u-1" />
      </App>,
    );
    expect(handed.props?.fullView).toBeUndefined();
    expect(handed.props?.stationCard).toBe(false);
  });
});
