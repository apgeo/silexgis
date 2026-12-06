// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ComponentProps } from 'react';
import type { TabsProps } from 'antd';
import type { ViewerModel } from '../../api/hooks.ts';
import { viewerFileName } from '../../caveview/viewerFileName.ts';
import CaveViewPanel from './CaveViewPanel.tsx';
import DankezCaveViewPane from './DankezCaveViewPane.tsx';
import DankezCaveViewPanel from './DankezCaveViewPanel.tsx';

/** The key of the embedded viewer's tab. */
export const TAB_3D = '3d';
/** The key of the tab trying the same file in dankez-caveview (LochViewer), a second viewer on trial. */
export const TAB_DANKEZ = 'dankez-caveview';

/**
 * How the second viewer is shown: as a library mounted in the page, or as its own application in a
 * frame. The places move to the library one by one; until a place has, it keeps the frame.
 */
export type DankezViewerForm = 'library' | 'frame';

/** What a mount may say to the embedded viewer beyond the file itself. */
export type SurveyViewerPanelProps = Omit<ComponentProps<typeof CaveViewPanel>, 'fileUrl' | 'fileName' | 'height'>;

type TabItem = NonNullable<TabsProps['items']>[number];

/**
 * The two viewer tabs one survey is shown in: the embedded viewer, and the same file in
 * dankez-caveview.
 *
 * One home for both mounts — the model's own window and the page of an upload's results — because
 * what it carries is two rules that have to agree wherever a survey is viewed: the file name the
 * parser is chosen by, and that the second viewer is mounted only while its tab is shown, since it
 * holds a drawing context of its own, out of the same small budget the embedded viewer and any map
 * on the page draw from. The embedded viewer stays mounted while another tab is shown, so coming
 * back finds it where it was.
 */
export function surveyModelTabItems({
  model,
  activeTab,
  height,
  panel,
  label3d,
  labelDankez,
  dankez = 'frame',
}: {
  model: ViewerModel;
  activeTab: string;
  height: string;
  panel?: SurveyViewerPanelProps;
  label3d: string;
  labelDankez: string;
  dankez?: DankezViewerForm;
}): TabItem[] {
  return [
    {
      key: TAB_3D,
      label: label3d,
      children: (
        <CaveViewPanel fileUrl={model.modelUrl} fileName={viewerFileName(model)} height={height} {...panel} />
      ),
    },
    {
      key: TAB_DANKEZ,
      label: labelDankez,
      children:
        activeTab !== TAB_DANKEZ ? null : dankez === 'library' ? (
          <DankezCaveViewPanel model={model} height={height} />
        ) : (
          <DankezCaveViewPane model={model} height={height} />
        ),
    },
  ];
}
