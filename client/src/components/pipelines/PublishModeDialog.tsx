// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Alert, App, Checkbox, Flex, Modal, Radio, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { useSetPipelinePublishMode, type PipelineProject, type PipelinePublishMode } from '../../api/hooks.ts';
import { pipelineRequestErrorText } from './pipelineProblems.ts';
import { PUBLISH_POWERS } from './publishing.ts';

interface PublishModeDialogProps {
  caveId: string;
  project: PipelineProject;
  /** Whether this server offers publishing every successful build — off unless its operator switched it on. */
  everyBuildOffered: boolean;
  onClose: () => void;
}

/**
 * How a repository's releases reach its caves: by hand, after an approved change, or — only where
 * the server's operator offers it — after every successful build.
 *
 * Either automatic choice runs in the name of whoever saves it, with the powers ticked here, and a
 * standing agreement covers less than a person does: after its first publication it creates nothing
 * and takes nothing somebody else set. Every build is the dangerous one, and its warning must be
 * ticked before it can be saved.
 */
export default function PublishModeDialog({ caveId, project, everyBuildOffered, onClose }: PublishModeDialogProps) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const save = useSetPipelinePublishMode(caveId, project.id);
  const [mode, setMode] = useState<PipelinePublishMode>(project.publishing.mode);
  const [powers, setPowers] = useState<string[]>(project.publishing.powers);
  const [understood, setUnderstood] = useState(false);
  const automatic = mode !== 'manual';
  const ready = !save.isPending && (mode !== 'everyBuild' || understood);

  const submit = async () => {
    try {
      await save.mutateAsync({ mode, acknowledge: automatic ? powers : [] });
      message.success(t('pipelines.mode.saved'));
      onClose();
    } catch (error) {
      message.error(pipelineRequestErrorText(error, t));
    }
  };

  return (
    <Modal
      open
      title={t('pipelines.mode.title')}
      okText={t('pipelines.mode.save')}
      okButtonProps={{ disabled: !ready, 'data-testid': 'publish-mode-save' } as never}
      confirmLoading={save.isPending}
      onOk={() => void submit()}
      onCancel={onClose}
      destroyOnHidden
      data-testid="publish-mode-dialog"
    >
      <Flex vertical gap={12}>
        <Radio.Group value={mode} onChange={(event) => setMode(event.target.value as PipelinePublishMode)}>
          <Flex vertical gap={8}>
            <Radio value="manual" data-testid="publish-mode-manual">
              <Flex vertical gap={0}>
                {t('pipelines.mode.manual')}
                <Typography.Text type="secondary">{t('pipelines.mode.manualHint')}</Typography.Text>
              </Flex>
            </Radio>
            <Radio value="afterApproval" data-testid="publish-mode-afterApproval">
              <Flex vertical gap={0}>
                {t('pipelines.mode.afterApproval')}
                <Typography.Text type="secondary">{t('pipelines.mode.afterApprovalNote')}</Typography.Text>
              </Flex>
            </Radio>
            {everyBuildOffered && (
              <Radio value="everyBuild" data-testid="publish-mode-everyBuild">
                {t('pipelines.mode.everyBuild')}
              </Radio>
            )}
          </Flex>
        </Radio.Group>
        {mode === 'everyBuild' && (
          <Alert
            type="error"
            showIcon
            data-testid="publish-mode-every-build-warning"
            title={t('pipelines.mode.everyBuildWarning')}
            description={
              <Checkbox checked={understood} onChange={(event) => setUnderstood(event.target.checked)} data-testid="publish-mode-understood">
                {t('pipelines.mode.everyBuildAgree')}
              </Checkbox>
            }
          />
        )}
        {mode === 'everyBuild' && (project.shares?.live ?? 0) > 0 && (
          <Alert
            type="warning"
            showIcon
            title={t('pipelines.share.modeLine', { count: project.shares!.live })}
            data-testid="publish-mode-shares-line"
          />
        )}
        {automatic && (
          <Flex vertical gap={4} data-testid="publish-mode-powers">
            <Typography.Text strong>{t('pipelines.mode.powersTitle')}</Typography.Text>
            <Checkbox.Group
              value={powers}
              onChange={(next) => setPowers(next as string[])}
              options={PUBLISH_POWERS.map((power) => ({
                value: power,
                label: <span data-testid={`publish-mode-power-${power}`}>{t(`pipelines.powers.${power}`)}</span>,
              }))}
            />
            {powers.includes('new-map-sheet') && (
              <Typography.Text type="secondary" data-testid="publish-mode-sheet-note">
                {t('pipelines.mode.sheetOfProtectedCave')}
              </Typography.Text>
            )}
            {powers.includes('new-vector-layer') && (
              <Typography.Text type="secondary" data-testid="publish-mode-layer-note">
                {t('pipelines.mode.layerOfProtectedCave')}
              </Typography.Text>
            )}
            <Typography.Text type="secondary">{t('pipelines.mode.standingLimits')}</Typography.Text>
          </Flex>
        )}
      </Flex>
    </Modal>
  );
}
