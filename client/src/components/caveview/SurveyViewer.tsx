// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import type { ViewerModel } from '../../api/hooks.ts';
import type { CaveViewStationMediaSource } from '../../caveview/loadCaveView.ts';
import type { PickedModelPart } from '../../caveview/modelParts.ts';
import type { SurveyCompareOffer } from '../../caveview/surveyCompare.ts';
import { FEATURES_NEEDING_NAMES, type SurveyViewerFeature } from '../../caveview/surveyViewerHost.ts';
import type { SurveyViewerPlace } from '../../caveview/surveyViewerPlaces.ts';
import type { SurveyViewerChoice } from '../../caveview/useSurveyViewerChoice.ts';
import { viewerFileName } from '../../caveview/viewerFileName.ts';
import CaveViewPanel, { type CaveViewFocusRequest, type CaveViewStationMark } from './CaveViewPanel.tsx';
import SecondViewerPanel, { type FullViewPlace } from './SecondViewerPanel.tsx';

export type { FullViewOffer, FullViewPlace } from './SecondViewerPanel.tsx';

export interface SurveyViewerProps {
  /** Which viewer this place shows, from `useSurveyViewerChoice` for the same place. */
  choice: SurveyViewerChoice;
  place: SurveyViewerPlace;
  model: ViewerModel;
  /** A CSS height; `100%` fills a parent that has one. */
  height: string | number;
  /** Which survey model this is, where the place knows: only then are links to its parts answered. */
  surveyModelId?: string;
  onPartPick?: (part: PickedModelPart) => void;
  onStationsLoaded?: (stations: readonly string[]) => void;
  onEntrancePick?: (label: string) => void;
  /** The viewer's own controls over the model. */
  toolbar?: boolean;
  focusRequest?: CaveViewFocusRequest;
  /**
   * Stations marked over the model, each with its label: drawn by the embedded viewer only. The
   * second viewer marks the one station it was last flown to.
   */
  stationMarks?: readonly CaveViewStationMark[];
  /**
   * Whether a click on a station shows the viewer's own card for it, which carries the file's
   * coordinates. The embedded viewer always shows its card; the second viewer only when asked.
   */
  stationCard?: boolean;
  /** Whether the station last clicked is named under the model, for a place that does nothing else with a click. */
  reportStation?: boolean;
  /** The pictures linked to stations: drawn by the embedded viewer only, in this version. */
  stationMedia?: CaveViewStationMediaSource;
  /** The cave's other surveys to look at with this one: offered by the embedded viewer only, in this version. */
  compare?: SurveyCompareOffer;
  /**
   * Where the viewer's whole interface may be opened in a window of its own, for a reader signed in;
   * left out, it is never offered. Only a viewer with that feature offers it: the embedded viewer
   * has no other interface to open.
   */
  fullView?: FullViewPlace;
}

/** Whether a source of station pictures has any to show. */
function hasPictures(source: CaveViewStationMediaSource | undefined): boolean {
  return typeof source === 'function' || (source !== undefined && source.size > 0);
}

/**
 * One survey, in whichever of the two viewers this place shows — exactly one of them mounted,
 * because each holds a drawing context.
 *
 * Under the second viewer, one line says what this place does without there that it would have
 * under the embedded one, where it really has something to miss: pictures linked to its stations,
 * another survey of the cave to compare it with, or — for a file whose station names the two
 * viewers have not been shown to agree on — picking, the station list and links. Each of those is
 * a control absent rather than a control that does nothing, and the line is what says why.
 */
export default function SurveyViewer({
  choice,
  place,
  model,
  height,
  surveyModelId,
  onPartPick,
  onStationsLoaded,
  onEntrancePick,
  toolbar = false,
  focusRequest,
  stationMarks,
  stationCard = true,
  reportStation = false,
  stationMedia,
  compare,
  fullView,
}: SurveyViewerProps) {
  const { t } = useTranslation();
  const [lost, setLost] = useState<readonly SurveyViewerFeature[]>([]);
  /** Set when the second viewer turned out unable to serve here, until the reader chooses again. */
  const [fellBack, setFellBack] = useState(false);
  const second = choice.viewer === 'lochviewer';
  // Cleared when the reader turns to the second viewer again, which is a choice made after the
  // fall-back; a mount that falls back at once must not clear it on its way.
  const [shownSecond, setShownSecond] = useState(second);
  if (shownSecond !== second) {
    setShownSecond(second);
    if (second) {
      setFellBack(false);
    }
  }

  const without = second
    ? [
        lost.some((feature) => FEATURES_NEEDING_NAMES.includes(feature)) && t('caveview.viewer.viewingOnly'),
        hasPictures(stationMedia) && t('caveview.viewer.without.stationMedia'),
        compare !== undefined && compare.others.length > 0 && t('caveview.viewer.without.compare'),
      ].filter((line): line is string => typeof line === 'string')
    : [];
  const fills = height === '100%';

  return (
    <div
      className="survey-viewer"
      style={fills ? { display: 'flex', flexDirection: 'column', height: '100%', gap: 4 } : undefined}
    >
      {without.length > 0 && (
        <Typography.Text type="secondary" data-testid="survey-viewer-without">
          {without.join(' ')}
        </Typography.Text>
      )}
      {!second && fellBack && (
        <Typography.Text type="secondary" data-testid="survey-viewer-fell-back">
          {t('caveview.viewer.fellBack')}
        </Typography.Text>
      )}
      <div style={fills ? { flex: 1, minHeight: 0 } : undefined}>
        {second ? (
          <SecondViewerPanel
            model={model}
            height={height}
            place={place}
            surveyModelId={surveyModelId}
            onPartPick={onPartPick}
            onStationsLoaded={onStationsLoaded}
            onEntrancePick={onEntrancePick}
            toolbar={toolbar}
            focusRequest={focusRequest}
            stationCard={stationCard}
            reportStation={reportStation}
            fullView={fullView}
            onLostChange={setLost}
            onUnusable={() => {
              setFellBack(true);
              choice.fallBack();
            }}
          />
        ) : (
          <CaveViewPanel
            fileUrl={model.modelUrl}
            fileName={viewerFileName(model)}
            height={height}
            surveyModelId={surveyModelId}
            onPartPick={onPartPick}
            onStationsLoaded={onStationsLoaded}
            onEntrancePick={onEntrancePick}
            toolbar={toolbar}
            focusRequest={focusRequest}
            stationMarks={stationMarks}
            stationMedia={stationMedia}
            compare={compare}
          />
        )}
      </div>
    </div>
  );
}
