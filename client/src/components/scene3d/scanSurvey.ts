// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import {
  useCaveSummary,
  useSurveyModels,
  useSurveyModelSurveyLine,
  type SurveyModelInfo,
  type SurveyModelSurveyLine,
} from '../../api/hooks.ts';
import { ApiError } from '../../api/client.ts';
import type { Scene3DScanSurvey } from '../../scene3d/scene3dEngine.ts';

/** Why a cave's survey is not drawn in the scan that is open, where there is a reason to give. */
export type ScanSurveyObstacle = 'noLinePlot' | 'notPlaced' | 'heightsRelative';

/** What can be said about the survey of the cave a scan is of, before any station is asked for. */
export interface ScanSurveyChoice {
  /** The scan as the cave's list of models has it. */
  scan: SurveyModelInfo;
  /** The cave's line plots that have been read, the current one first. */
  lines: SurveyModelInfo[];
  /** The one to draw: the one chosen, else the first. */
  line: SurveyModelInfo | undefined;
  obstacle: ScanSurveyObstacle | undefined;
}

/**
 * What can be drawn in a scan, worked out from the cave's list of models: the server refuses a
 * survey it cannot set down in the scan, and most of what it would say is on the list already, so
 * nothing is asked for that is known to be refused.
 *
 * Undefined while the list is not here, and when the scan is not on it. The list is empty for
 * somebody without the cave's exact location, and they are told nothing about a survey: that there
 * is one, or that the scan is not placed, are both about where the cave is.
 */
export function scanSurveyChoice(
  models: readonly SurveyModelInfo[] | undefined,
  scanId: string,
  chosen: string | undefined,
): ScanSurveyChoice | undefined {
  const scan = models?.find((model) => model.id === scanId);
  if (!models || !scan) {
    return undefined;
  }
  const lines = models
    .filter((model) => model.status === 'ready' && (model.format === 'lox' || model.format === 'survex3d'))
    .sort((a, b) => Number(b.isCurrent) - Number(a.isCurrent));
  const line = lines.find((model) => model.id === chosen) ?? lines[0];
  const placedOn = scan.placementControlPoints;
  const obstacle =
    line === undefined
      ? 'noLinePlot'
      : scan.anchorLongitude === null || scan.anchorLatitude === null
        ? 'notPlaced'
        : // A scan placed on stations of a survey counts its heights from the same zero as that survey,
          // so it has a height for this one alone when that zero is the survey's own.
          (line.altitudesRelative || placedOn?.linePlotHeightsRelative === true) && placedOn?.linePlotId !== line.id
          ? 'heightsRelative'
          : undefined;
  return { scan, lines, line, obstacle };
}

/** The survey as the scene takes it, each leg in the colour `colorOf` gives it by its ends, if any. */
export function sceneSurvey(
  line: SurveyModelSurveyLine,
  colorOf?: (from: string, to: string) => string | undefined,
): Scene3DScanSurvey {
  const { stations } = line;
  return {
    stations: stations.map(({ name, x, y, z }) => ({ name, x, y, z })),
    legs: line.legs.map(({ from, to, surface }) => ({
      from,
      to,
      surface,
      // Only what lies underground was compared with the scan.
      ...(colorOf && !surface ? { color: colorOf(stations[from].name, stations[to].name) } : {}),
    })),
  };
}

/** The survey of a scan's cave, for the viewer that shows the scan: what to draw, and what was chosen. */
export function useScanSurvey(caveId: string | undefined, scanId: string) {
  const { data: models } = useSurveyModels(caveId);
  const { data: summary } = useCaveSummary(caveId);
  const [chosen, setChosen] = useState<string | undefined>(undefined);
  const [shown, setShown] = useState(true);
  const [picked, setPicked] = useState<string | undefined>(undefined);
  const [goTo, setGoTo] = useState<{ station: string } | undefined>(undefined);
  const listed = scanSurveyChoice(models, scanId, chosen);
  const { scan, line } = listed ?? {};
  const read = useSurveyModelSurveyLine(scan, line, listed?.obstacle === undefined);
  // Whether the survey a scan was placed on is still as it was then is not on the list: the server says it.
  const heightsUnknown = read.error instanceof ApiError && read.error.code === 'survey_model.line_heights_relative';
  const choice: ScanSurveyChoice | undefined =
    listed && listed.obstacle === undefined && heightsUnknown ? { ...listed, obstacle: 'heightsRelative' } : listed;
  return {
    choice,
    read,
    shown,
    setShown,
    picked,
    pick: setPicked,
    goTo,
    /** Takes the camera to a station and names it; the survey is shown for that when it is hidden. */
    visit: (station: string) => {
      setShown(true);
      setPicked(station);
      setGoTo({ station });
    },
    /** Another line plot: a station of the one before is not a station of this one. */
    choose: (id: string) => {
      setChosen(id);
      setPicked(undefined);
      setGoTo(undefined);
    },
    canPlace: summary?.permissions.canWrite === true && summary.permissions.canViewExactLocation,
  };
}

export type ScanSurvey = ReturnType<typeof useScanSurvey>;
