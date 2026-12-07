// SPDX-License-Identifier: AGPL-3.0-or-later
import type { TabsProps } from 'antd';
import SurveyViewer, { type SurveyViewerProps } from './SurveyViewer.tsx';

/** The key of the model's own tab in the model's window. */
export const TAB_3D = '3d';

type TabItem = NonNullable<TabsProps['items']>[number];

/**
 * The model's own tab in the model's window, which the maps declared on the model join as tabs of
 * their own: the survey in whichever viewer the reader chose there.
 *
 * The tab stays mounted while a map's tab is shown, so coming back finds the viewer where it was,
 * holding its model and its drawing context — the round trip from pressing a station in the model
 * to placing its pin on a map is made without the model being read again.
 */
export function surveyModelTabItems({ label3d, viewer }: { label3d: string; viewer: SurveyViewerProps }): TabItem[] {
  return [{ key: TAB_3D, label: label3d, children: <SurveyViewer {...viewer} /> }];
}
