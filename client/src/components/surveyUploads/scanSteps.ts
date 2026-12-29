// SPDX-License-Identifier: AGPL-3.0-or-later
import type { SurveyUploadStep } from '../../api/hooks.ts';
import { formatDuration } from '../duration.ts';

/** The words for each step of a scan's processing; a step this client does not know shows its id. */
export const SCAN_STEP_LABEL_KEYS: Record<string, string> = {
  'hdmapping.odometry': 'surveyUploads.steps.names.odometry',
  'hdmapping.export': 'surveyUploads.steps.names.export',
  'pointcloud.check': 'surveyUploads.steps.names.check',
  'scan.centreline': 'surveyUploads.steps.names.centreline',
  'pointcloud.raster': 'surveyUploads.steps.names.raster',
  'pointcloud.estimate': 'surveyUploads.steps.names.estimate',
  'pointcloud.downsample': 'surveyUploads.steps.names.downsample',
  'py3dtiles.tile': 'surveyUploads.steps.names.tile',
  'mesh.surface': 'surveyUploads.steps.names.surface',
  'pointcloud.outline': 'surveyUploads.steps.names.outline',
};

/** How a try at a step went, in words and in the colour of its tag. */
export const SCAN_STEP_STATUS: Record<SurveyUploadStep['status'], { labelKey: string; color?: string }> = {
  running: { labelKey: 'surveyUploads.steps.states.running', color: 'processing' },
  succeeded: { labelKey: 'surveyUploads.steps.states.succeeded', color: 'success' },
  kept: { labelKey: 'surveyUploads.steps.states.kept' },
  failed: { labelKey: 'surveyUploads.steps.states.failed', color: 'error' },
  stopped: { labelKey: 'surveyUploads.steps.states.stopped' },
  lost: { labelKey: 'surveyUploads.steps.states.lost' },
};

/**
 * How long a try took: what the worker measured, else the time between its two ends — which counts
 * the copying and storing around the work. Nothing for a step that was not done, or not yet.
 */
export function scanStepDuration(
  step: Pick<SurveyUploadStep, 'status' | 'seconds' | 'startedAt' | 'finishedAt'>,
): string | null {
  if (step.status === 'kept' || step.status === 'running') {
    return null;
  }
  if (step.seconds !== null) {
    return formatDuration(step.seconds);
  }
  return step.finishedAt === null
    ? null
    : formatDuration((Date.parse(step.finishedAt) - Date.parse(step.startedAt)) / 1000);
}

/**
 * The program a step ran, with its version. A version that ends in the commit it was built from
 * keeps the commit's first letters, enough to find it by; the whole of it would be most of the table.
 */
export function scanStepProgram(tool: string, version: string | null): string {
  return version ? `${tool} ${version.replace(/@([0-9a-f]{8})[0-9a-f]+$/, '@$1')}` : tool;
}
