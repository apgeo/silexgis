// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Alert, App, Flex, Modal, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { useHandOverPipelineProject, type PipelineProject } from '../../api/hooks.ts';
import SubjectPicker from '../../components/permissions/SubjectPicker.tsx';
import { pipelineRequestErrorText } from '../../components/pipelines/pipelineProblems.ts';

/**
 * Makes another account the owner of a linked repository. It takes effect at once and the new
 * owner is told. What owning means is said before the choice, and so is what happens to a token
 * the repository is read with: it stays in use, unreadable to the new owner, until somebody
 * replaces it. A refusal — the new owner could not build the repository, or the caller may not
 * give it — is said in words and leaves the dialog open.
 */
export default function HandOverDialog({
  caveId,
  project,
  onClose,
}: {
  caveId: string;
  project: PipelineProject;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const handOver = useHandOverPipelineProject(caveId);
  const [userId, setUserId] = useState<string | undefined>();
  const [refusal, setRefusal] = useState<string | null>(null);

  const submit = async () => {
    if (!userId) return;
    setRefusal(null);
    try {
      await handOver.mutateAsync({ id: project.id, userId });
      message.success(t('pipelines.rights.handedOver'));
      onClose();
    } catch (error) {
      setRefusal(pipelineRequestErrorText(error, t));
    }
  };

  return (
    <Modal
      open
      title={t('pipelines.rights.handOverTitle', { name: project.name })}
      okText={t('pipelines.rights.handOverConfirm')}
      okButtonProps={{ disabled: !userId }}
      confirmLoading={handOver.isPending}
      onOk={() => void submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      <Flex vertical gap={12} data-testid="pipeline-hand-over">
        <Typography.Text>{t('pipelines.rights.currentOwner', { name: project.owner.name })}</Typography.Text>
        <Flex gap={8}>
          <SubjectPicker
            kind="user"
            accountsOnly
            subjectId={userId}
            onKindChange={() => undefined}
            onSubjectChange={(id) => {
              setRefusal(null);
              setUserId(id);
            }}
          />
        </Flex>
        <Typography.Paragraph type="secondary" style={{ margin: 0 }}>
          {t('pipelines.rights.handOverMeaning')}
        </Typography.Paragraph>
        <Typography.Paragraph type="secondary" style={{ margin: 0 }}>
          {t('pipelines.rights.handOverToken')}
        </Typography.Paragraph>
        {refusal && <Alert type="error" showIcon title={refusal} data-testid="pipeline-hand-over-refusal" />}
      </Flex>
    </Modal>
  );
}
