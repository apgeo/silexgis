// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Alert, App, Flex, Modal, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { useBindPipelineTarget } from '../../api/hooks/pipelineTargets.ts';
import type { SelectorScope } from '../../filters/selection.ts';
import ObjectSelector from '../selector/ObjectSelector.tsx';
import { autoPublishText, targetRefusalText } from './targetBinding.ts';

const CAVE_SCOPES: readonly SelectorScope[] = [
  { id: 'caves', labelKey: 'filters.scopes.caves', world: 'feature', where: { field: 'kind', value: 'cave' } },
];

export interface TargetCaveDialogProps {
  projectId: string;
  targetId: string;
  /** The caves not offered: the repository's own, and the one the target feeds now. */
  exclude: readonly string[];
  onClose: () => void;
}

/**
 * "Bind to another cave…": one target of a repository made to publish into a cave other than the
 * repository's own.
 *
 * The cave search offers every cave the caller can find; whether they may change it, and see its
 * exact position, is the server's to decide, and its refusal is shown here in place. The warning
 * says what binding does to who sees the repository before anything is sent.
 */
export default function TargetCaveDialog({ projectId, targetId, exclude, onClose }: TargetCaveDialogProps) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const bind = useBindPipelineTarget();
  const [cave, setCave] = useState<{ id: string; name: string } | null>(null);

  const submit = () => {
    if (!cave) {
      return;
    }
    bind.mutate(
      { projectId, targetId, caveId: cave.id },
      {
        onSuccess: (answer) => {
          const said = autoPublishText(t, answer);
          if (said) {
            void message.warning(said);
          }
          onClose();
        },
      },
    );
  };

  return (
    <Modal
      open
      title={t('pipelines.targets.bindTitle', { target: targetId })}
      okText={t('pipelines.targets.bindConfirm')}
      onOk={submit}
      onCancel={onClose}
      okButtonProps={{ disabled: !cave, loading: bind.isPending }}
      destroyOnHidden
      data-testid="target-cave-dialog"
    >
      <Flex vertical gap={12}>
        <Alert type="warning" showIcon title={t('pipelines.targets.bindWarning')} data-testid="target-cave-warning" />
        <ObjectSelector
          scopes={CAVE_SCOPES}
          presentation="dropdown"
          allowClear
          sorts={[]}
          exclude={exclude}
          value={cave?.id ?? null}
          onPick={(hit) => {
            bind.reset();
            setCave(hit ? { id: hit.id, name: hit.title } : null);
          }}
          placeholder={t('pipelines.targets.cavePlaceholder')}
          aria-label={t('pipelines.targets.caveColumn')}
          data-testid="target-cave-select"
        />
        {cave && (
          <Typography.Text type="secondary" data-testid="target-cave-picked">
            {cave.name}
          </Typography.Text>
        )}
        {bind.isError && <Alert type="error" showIcon title={targetRefusalText(t, bind.error)} data-testid="target-cave-refusal" />}
      </Flex>
    </Modal>
  );
}
