// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { App, Flex, Popconfirm, Tag, Typography } from 'antd';
import { WarningOutlined } from '@ant-design/icons';
import { useTranslation } from 'react-i18next';
import type { PipelineProject } from '../../api/hooks/pipelines.ts';
import { useUnbindPipelineTarget, type PipelineTarget } from '../../api/hooks/pipelineTargets.ts';
import Button from '../Button.tsx';
import TargetCaveDialog from './TargetCaveDialog.tsx';
import { autoPublishText, targetRefusalText } from './targetBinding.ts';

/**
 * The cave one target of a repository publishes to, with binding it to another cave and unbinding
 * it back — the latter two offered to whoever may change the repository's source; the server asks
 * the rest (Write on both caves, the cave bound to placed exactly) and its refusal is shown.
 *
 * A target bound to a cave that is in the bin, or gone for good, says so and publishes nowhere; a
 * binding kept for a target the definition no longer names feeds nothing, and says that.
 */
export function TargetCaveCell({ project, target }: { project: PipelineProject; target: PipelineTarget }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const unbind = useUnbindPipelineTarget();
  const [binding, setBinding] = useState(false);
  const mayChange = project.can.editSource && target.inDefinition;

  const doUnbind = () =>
    unbind.mutate(
      { projectId: project.id, targetId: target.targetId },
      {
        onSuccess: (answer) => {
          const said = autoPublishText(t, answer);
          if (said) {
            void message.warning(said);
          }
        },
        onError: (error) => void message.error(targetRefusalText(t, error)),
      },
    );

  let where;
  if (target.boundCaveGone) {
    where = (
      <Typography.Text type="warning" data-testid="target-cave-gone">
        <WarningOutlined aria-hidden /> {t('pipelines.targets.caveGone')}
      </Typography.Text>
    );
  } else if (target.bound && !target.caveId) {
    where = (
      <Typography.Text type="secondary" data-testid="target-cave-dormant">
        {t('pipelines.targets.notInDefinition')}
      </Typography.Text>
    );
  } else {
    where = <Typography.Text data-testid="target-cave-name">{target.caveName}</Typography.Text>;
  }

  return (
    <Flex gap={8} wrap align="center" data-testid={`target-cave-${target.targetId}`}>
      {where}
      {target.bound && target.caveId && <Tag data-testid="target-cave-bound">{t('pipelines.targets.bound')}</Tag>}
      {mayChange && (
        <Button size="small" type="link" onClick={() => setBinding(true)} data-testid="target-cave-bind-open">
          {t('pipelines.targets.bind')}
        </Button>
      )}
      {project.can.editSource && target.bound && (
        <Popconfirm
          title={t('pipelines.targets.unbindTitle', { target: target.targetId })}
          description={t('pipelines.targets.unbindWarning')}
          okText={t('pipelines.targets.unbind')}
          onConfirm={doUnbind}
        >
          <Button size="small" type="link" danger loading={unbind.isPending} data-testid="target-cave-unbind">
            {t('pipelines.targets.unbind')}
          </Button>
        </Popconfirm>
      )}
      {binding && (
        <TargetCaveDialog
          projectId={project.id}
          targetId={target.targetId}
          exclude={[project.caveId, ...(target.caveId ? [target.caveId] : [])]}
          onClose={() => setBinding(false)}
        />
      )}
    </Flex>
  );
}

/**
 * "Linked on *Cave*": on the page of a cave one of a repository's targets is bound to, which cave
 * the repository hangs from — its page is where it is edited. Nothing on the repository's own cave.
 */
export function PipelineLinkedOn({ project, pageCaveId }: { project: PipelineProject; pageCaveId: string }) {
  const { t } = useTranslation();
  if (project.caveId === pageCaveId || !project.caveName) {
    return null;
  }
  return (
    <Typography.Text type="secondary" data-testid="pipeline-linked-on">
      {t('pipelines.targets.linkedOn', { cave: project.caveName })}
    </Typography.Text>
  );
}
