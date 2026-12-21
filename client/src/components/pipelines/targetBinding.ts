// SPDX-License-Identifier: AGPL-3.0-or-later
import type { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client.ts';
import type { PipelineTargetsAnswer } from '../../api/hooks/pipelineTargets.ts';

type Translate = ReturnType<typeof useTranslation>['t'];

/** What binding or unbinding a target is refused with, in the words of somebody who has to act on it. */
export function targetRefusalText(t: Translate, error: unknown): string {
  const code = error instanceof ApiError ? error.code : undefined;
  switch (code) {
    case 'cave.not_found':
      return t('pipelines.targets.refusals.caveNotFound');
    case 'pipeline_project.cave_write_required':
      return t('pipelines.targets.refusals.caveWriteRequired');
    case 'pipeline_target.not_found':
      return t('pipelines.targets.refusals.targetNotFound');
    case 'pipeline_publish.in_progress':
      return t('pipelines.targets.refusals.inProgress');
    case 'pipeline_target.owner_would_lose_link':
    case 'pipeline_target.auto_publisher_would_lose_link':
      return t(`pipelines.publishCodes.${code}`);
    default:
      return t('pipelines.targets.refusals.failed');
  }
}

/** What a binding did to the repository's automatic publishing, when it did anything. */
export function autoPublishText(t: Translate, answer: PipelineTargetsAnswer): string | null {
  switch (answer.autoPublish) {
    case 'switchedOff':
      return t('pipelines.targets.autoPublish.switchedOff');
    case 'takenOver':
      return t('pipelines.targets.autoPublish.takenOver');
    case 'powersCleared':
      return t('pipelines.targets.autoPublish.powersCleared');
    default:
      return null;
  }
}
