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
 * The page is read signed in and by a public link alike, and offers the same on both: the second
 * viewer's card for a clicked station, with the file's own coordinates, and its whole interface in
 * place or in a window. A public link hands out the upload's files already, so its page shows what
 * the file holds as a signed-in page does; the window it opens is a page of the link, read by its
 * token.
 */
export default function SurveyModelBlock({
  model,
  height,
  publicPage,
  uploadId,
  publicToken,
}: {
  model: ViewerModel;
  height: string;
  /** Read by a public link, without an account. */
  publicPage: boolean;
  /** The upload whose model this is, where the reader is signed in: the window opens on it. */
  uploadId?: string;
  /** The public link's token, on its page: the window opens on the link. */
  publicToken?: string;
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
        stationCard
        reportStation
        fullView={fullViewSource(publicPage, uploadId, publicToken)}
      />
    </Flex>
  );
}

function fullViewSource(publicPage: boolean, uploadId: string | undefined, publicToken: string | undefined) {
  if (publicPage) {
    return publicToken !== undefined ? { source: { kind: 'publicUpload' as const, id: publicToken } } : undefined;
  }
  return uploadId !== undefined ? { source: { kind: 'upload' as const, id: uploadId } } : undefined;
}
