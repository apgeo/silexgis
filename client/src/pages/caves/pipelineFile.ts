// SPDX-License-Identifier: AGPL-3.0-or-later
import type { PipelineRun } from '../../api/hooks.ts';

/** The name of the file in a repository's commit that describes its build. */
export const PIPELINE_FILE_NAME = 'silexgis.pipeline.yaml';

/** Whether the newest build that was planned at all was planned from the commit's pipeline file. */
export const latestFromFile = (runs: PipelineRun[] | undefined) =>
  runs?.find((run) => run.definitionSource !== null)?.definitionSource === 'repository';
