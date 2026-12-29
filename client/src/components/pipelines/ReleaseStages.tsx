// SPDX-License-Identifier: AGPL-3.0-or-later
import { App, Flex, Popover, Tag, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import {
  useMovePipelineRelease,
  usePipelineStages,
  type PipelineRelease,
  type PipelineStageState,
  type ReleaseStage,
} from '../../api/hooks.ts';
import Button from '../Button.tsx';
import { pipelineRequestErrorText, publishCodeText } from './pipelineProblems.ts';

/** What people call a stage: the title its pipeline file gives it, else its name there. */
export const stageLabel = (stage: { id: string; title?: string | null }) => stage.title ?? stage.id;

/** Above a repository's releases: its named stages and which release is on each. Nothing when it has none. */
export function StageLines({ projectId, enabled }: { projectId: string; enabled: boolean }) {
  const { t, i18n } = useTranslation();
  const { data: stages = [] } = usePipelineStages(projectId, enabled);
  if (!enabled || stages.length === 0) {
    return null;
  }
  const line = (stage: PipelineStageState) => {
    const label = stageLabel(stage);
    if (stage.releaseNumber == null) {
      return t('pipelines.stages.empty', { stage: label });
    }
    return stage.movedBy?.name && stage.movedAt
      ? t('pipelines.stages.holdsBy', {
          stage: label,
          number: stage.releaseNumber,
          name: stage.movedBy.name,
          date: new Date(stage.movedAt).toLocaleString(i18n.language),
        })
      : t('pipelines.stages.holds', { stage: label, number: stage.releaseNumber });
  };
  return (
    <Flex vertical gap={0} style={{ marginBottom: 12 }} data-testid="pipeline-stages">
      <Typography.Text strong>{t('pipelines.stages.title')}</Typography.Text>
      {stages.map((stage) => (
        <Typography.Text key={stage.id} data-testid={`pipeline-stage-${stage.id}`}>
          {line(stage)}
          {!stage.inDefinition && <Typography.Text type="secondary"> ({t('pipelines.stages.gone')})</Typography.Text>}
        </Typography.Text>
      ))}
      <Typography.Text type="secondary">{t('pipelines.stages.explain')}</Typography.Text>
    </Flex>
  );
}

/** The stages a release is on now, as marks beside its number. */
export function StageTags({ release }: { release: PipelineRelease }) {
  const { t } = useTranslation();
  return (release.stages ?? [])
    .filter((stage) => stage.here)
    .map((stage) => (
      <Tag key={stage.id} color="purple" data-testid={`release-stage-${release.number}-${stage.id}`}>
        {t('pipelines.stages.here', { stage: stageLabel(stage) })}
      </Tag>
    ));
}

/** Opens a release's stages: where it is, what keeps it from the others, and moving it to one. */
export function StagesButton({ projectId, release }: { projectId: string; release: PipelineRelease }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const move = useMovePipelineRelease(projectId);
  const stages = release.stages ?? [];
  if (stages.length === 0) {
    return null;
  }

  const submit = async (stage: ReleaseStage) => {
    try {
      await move.mutateAsync({ stage: stage.id, release: release.number });
      message.success(t('pipelines.stages.moved', { number: release.number, stage: stageLabel(stage) }));
    } catch (error) {
      message.error(pipelineRequestErrorText(error, t));
    }
  };

  const labelOf = (id: string) => stageLabel(stages.find((stage) => stage.id === id) ?? { id });
  const state = (stage: ReleaseStage) => {
    if (stage.here) {
      return t('pipelines.stages.isHere');
    }
    if (stage.missing.length > 0) {
      return t('pipelines.stages.needs', { stages: stage.missing.map(labelOf).join(', ') });
    }
    return stage.refusal ? publishCodeText(stage.refusal, t) : t(stage.been ? 'pipelines.stages.been' : 'pipelines.stages.never');
  };

  return (
    <Popover
      trigger="click"
      title={t('pipelines.stages.title')}
      content={
        <Flex vertical gap={8} style={{ maxWidth: 360 }} data-testid={`release-stages-list-${release.number}`}>
          {stages.map((stage) => (
            <Flex key={stage.id} gap={8} align="center" justify="space-between">
              <Flex vertical gap={0}>
                <Typography.Text>{stageLabel(stage)}</Typography.Text>
                <Typography.Text type="secondary">{state(stage)}</Typography.Text>
              </Flex>
              {stage.mayMove && (
                <Button
                  size="small"
                  loading={move.isPending}
                  onClick={() => void submit(stage)}
                  aria-label={`${t('pipelines.stages.move')}: ${stageLabel(stage)}`}
                  data-testid={`release-move-${release.number}-${stage.id}`}
                >
                  {t('pipelines.stages.move')}
                </Button>
              )}
            </Flex>
          ))}
        </Flex>
      }
    >
      <Button size="small" data-testid={`release-stages-${release.number}`}>
        {t('pipelines.stages.title')}
      </Button>
    </Popover>
  );
}
