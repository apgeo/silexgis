// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { NodeIndexOutlined } from '@ant-design/icons';
import { Alert, App, Empty, Flex, Modal, Radio, Skeleton, Tag, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router-dom';
import {
  useCreatePipelineJoin,
  useJoinTargets,
  useJoinUploads,
  type PipelineJoinTarget,
  type PipelineJoinUpload,
  type PipelineProject,
} from '../../../api/hooks.ts';
import Button from '../../Button.tsx';
import { joinPath } from './joinPath.ts';
import { joinRequestErrorText } from './joinTexts.ts';

/** Begins a join of these two, or goes on with the one already open, and opens its page. */
function useBeginJoin() {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const navigate = useNavigate();
  const create = useCreatePipelineJoin();
  const begin = async (uploadId: string, projectId: string) => {
    try {
      const join = await create.mutateAsync({ uploadId, projectId, targetId: null });
      void navigate(joinPath(join.id));
    } catch (error) {
      message.error(joinRequestErrorText(error, t));
    }
  };
  return { begin, beginning: create.isPending };
}

/**
 * The way in from an upload's page. Drawn only when the server names a project this survey may be
 * joined to, so nobody is shown a button that could only be refused; with one project it goes
 * straight there, with several it asks.
 */
export function JoinUploadButton({ uploadId, enabled }: { uploadId: string; enabled: boolean }) {
  const { t } = useTranslation();
  const { data: targets } = useJoinTargets(uploadId, enabled);
  const { begin, beginning } = useBeginJoin();
  const [asking, setAsking] = useState(false);
  if (!enabled || targets === undefined || targets.length === 0) {
    return null;
  }
  const only = targets.length === 1 ? targets[0]! : null;
  return (
    <>
      <Button
        icon={<NodeIndexOutlined />}
        loading={beginning && !asking}
        onClick={() => (only ? void begin(uploadId, only.projectId) : setAsking(true))}
        data-testid="survey-upload-join"
      >
        {t(only?.joinId ? 'pipelineJoin.continue' : 'pipelineJoin.action')}
      </Button>
      <ChooseOne<PipelineJoinTarget>
        open={asking}
        onClose={() => setAsking(false)}
        title={t('pipelineJoin.chooseProjectTitle')}
        rows={targets}
        empty={t('pipelineJoin.noProjects')}
        idOf={(target) => target.projectId}
        begun={(target) => target.joinId !== null}
        label={(target) => target.projectName}
        detail={(target) => target.branch}
        onChoose={(target) => void begin(uploadId, target.projectId)}
        beginning={beginning}
      />
    </>
  );
}

/** The way in from a repository's card: which of its caves' surveys goes into the project. */
export function JoinSurveyDialog({ project, onClose }: { project: Pick<PipelineProject, 'id' | 'name'>; onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const uploads = useJoinUploads(project.id, true);
  const { begin, beginning } = useBeginJoin();
  return (
    <ChooseOne<PipelineJoinUpload>
      open
      onClose={onClose}
      title={t('pipelineJoin.chooseSurveyTitle')}
      hint={t('pipelineJoin.chooseSurveyHint')}
      rows={uploads.data}
      failed={uploads.isError}
      empty={t('pipelineJoin.noSurveys')}
      idOf={(upload) => upload.uploadId}
      begun={(upload) => upload.joinId !== null}
      label={(upload) => upload.title}
      detail={(upload) => [upload.caveName, new Date(upload.versionAt).toLocaleString(i18n.language)].filter(Boolean).join(' · ')}
      onChoose={(upload) => void begin(upload.uploadId, project.id)}
      beginning={beginning}
    />
  );
}

/** One of a few, by a click or by the arrows. */
function ChooseOne<T>({
  open,
  onClose,
  title,
  hint,
  rows,
  failed = false,
  empty,
  idOf,
  begun,
  label,
  detail,
  onChoose,
  beginning,
}: {
  open: boolean;
  onClose: () => void;
  title: string;
  hint?: string;
  rows: T[] | undefined;
  failed?: boolean;
  empty: string;
  idOf: (row: T) => string;
  begun: (row: T) => boolean;
  label: (row: T) => string;
  detail: (row: T) => string;
  onChoose: (row: T) => void;
  beginning: boolean;
}) {
  const { t } = useTranslation();
  const [chosen, setChosen] = useState<string | null>(null);
  const row = rows?.find((one) => idOf(one) === chosen);
  return (
    <Modal
      open={open}
      onCancel={onClose}
      title={title}
      okText={t(row !== undefined && begun(row) ? 'pipelineJoin.continue' : 'pipelineJoin.start')}
      cancelText={t('common.cancel')}
      okButtonProps={{ disabled: row === undefined }}
      confirmLoading={beginning}
      onOk={() => row !== undefined && onChoose(row)}
      destroyOnHidden
      data-testid="join-choose"
    >
      <Flex vertical gap={12}>
        {hint && <Typography.Text type="secondary">{hint}</Typography.Text>}
        {failed ? (
          <Alert type="error" showIcon title={t('pipelineJoin.listFailed')} />
        ) : rows === undefined ? (
          <Skeleton active paragraph={{ rows: 3 }} title={false} />
        ) : rows.length === 0 ? (
          <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={empty} />
        ) : (
          <Radio.Group value={chosen} onChange={(event) => setChosen(event.target.value as string)} style={{ maxHeight: 360, overflow: 'auto' }}>
            <Flex vertical gap={8}>
              {rows.map((one) => (
                <Radio key={idOf(one)} value={idOf(one)} data-testid={`join-choose-${idOf(one)}`}>
                  <Flex vertical>
                    <span>
                      {label(one)} {begun(one) && <Tag color="blue">{t('pipelineJoin.openAlready')}</Tag>}
                    </span>
                    <Typography.Text type="secondary">{detail(one)}</Typography.Text>
                  </Flex>
                </Radio>
              ))}
            </Flex>
          </Radio.Group>
        )}
      </Flex>
    </Modal>
  );
}
