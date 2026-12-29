// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Alert, App, Checkbox, Flex, Modal, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { useSetPipelineCommands, type PipelineProject } from '../../api/hooks.ts';
import { pipelineRequestErrorText } from './pipelineProblems.ts';

/**
 * Whether the commands in a repository's pipeline file may run on this server. A full
 * administrator's choice alone, and one the warning has to be ticked for: from then on, whoever can
 * change the repository's files decides what runs in the sandbox.
 */
export default function CommandsDialog({
  caveId,
  project,
  images,
  onClose,
}: {
  caveId: string;
  project: PipelineProject;
  /** The names of the images this server offers, which a pipeline file gives. */
  images: readonly string[];
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const save = useSetPipelineCommands(caveId, project.id);
  const [understood, setUnderstood] = useState(false);
  const allowed = project.commands?.allowed === true;

  const submit = async () => {
    try {
      await save.mutateAsync(!allowed);
      message.success(t(allowed ? 'pipelines.commands.stopped' : 'pipelines.commands.allowedNow'));
      onClose();
    } catch (error) {
      message.error(pipelineRequestErrorText(error, t));
    }
  };

  return (
    <Modal
      open
      title={t('pipelines.commands.title', { name: project.name })}
      okText={t(allowed ? 'pipelines.commands.stop' : 'pipelines.commands.allow')}
      okButtonProps={{ danger: !allowed, disabled: save.isPending || (!allowed && !understood), 'data-testid': 'commands-save' } as never}
      confirmLoading={save.isPending}
      onOk={() => void submit()}
      onCancel={onClose}
      destroyOnHidden
      data-testid="commands-dialog"
    >
      <Flex vertical gap={12}>
        {allowed ? (
          <Typography.Text>
            {t('pipelines.commands.isAllowed', { name: project.commands?.by?.name || t('pipelines.commands.somebody') })}
          </Typography.Text>
        ) : (
          <>
            <Alert type="warning" showIcon title={t('pipelines.commands.warning')} />
            <Typography.Text>{t('pipelines.commands.starter')}</Typography.Text>
            <Typography.Text type="secondary">{t('pipelines.commands.images', { names: images.join(', ') })}</Typography.Text>
            <Checkbox checked={understood} onChange={(event) => setUnderstood(event.target.checked)} data-testid="commands-understood">
              {t('pipelines.commands.understood')}
            </Checkbox>
          </>
        )}
      </Flex>
    </Modal>
  );
}
