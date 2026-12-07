// SPDX-License-Identifier: AGPL-3.0-or-later
import { Flex } from 'antd';
import type { ViewerModel } from '../../api/hooks.ts';
import { useSurveyViewerChoice } from '../../caveview/useSurveyViewerChoice.ts';
import SurveyViewer from './SurveyViewer.tsx';
import SurveyViewerSwitch from './SurveyViewerSwitch.tsx';

/**
 * A survey's model as a block of a page that only shows it — the page of an upload's results —
 * with the switch between the two viewers above it.
 *
 * The page is read signed in and by a public link alike. Read without an account, the second
 * viewer shows no card for a clicked station: the card carries the file's own coordinates, which a
 * page for visitors leaves out; the station's name is said under the model instead.
 */
export default function SurveyModelBlock({
  model,
  height,
  publicPage,
}: {
  model: ViewerModel;
  height: string;
  /** Read by a public link, without an account. */
  publicPage: boolean;
}) {
  const choice = useSurveyViewerChoice('uploadResult');
  return (
    <Flex vertical gap={8} data-testid="survey-model-block">
      <SurveyViewerSwitch choice={choice} labelled />
      <SurveyViewer
        choice={choice}
        place="uploadResult"
        model={model}
        height={height}
        toolbar
        stationCard={!publicPage}
        reportStation
      />
    </Flex>
  );
}
