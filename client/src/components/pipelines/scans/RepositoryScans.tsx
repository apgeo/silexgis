// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { App, Flex, Form, Input, InputNumber, Modal, Popconfirm, Select, Tag, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { useChangePipelineScans, usePipelineScans, type PipelineScans } from '../../../api/hooks/pipelineScans.ts';
import { formatFigure } from '../../../i18n/numberFormat.ts';
import Button from '../../Button.tsx';
import { pipelineRequestErrorText } from '../pipelineProblems.ts';

/** The names a pipeline file gives its parts, and so those a scan is given here. */
const NAME = /^[a-z][a-z0-9]*(-[a-z0-9]+)*$/;

/**
 * The laser scans a repository's surveys are measured against: those its pipeline file names and
 * those people added here, and adding one for who may change its settings. Nothing at all while none
 * is named and none could be.
 */
export default function RepositoryScans({ projectId }: { projectId: string }) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const { data } = usePipelineScans(projectId);
  const { remove } = useChangePipelineScans(projectId);
  const [adding, setAdding] = useState(false);
  if (!data || (data.named.length === 0 && data.available.length === 0)) {
    return null;
  }
  const several = new Set(data.named.map((scan) => scan.targetId)).size > 1 || data.targets.length > 1;
  return (
    <Flex vertical gap={4} data-testid={`pipeline-scans-${projectId}`}>
      <Typography.Text strong>{t('pipelines.scans.title')}</Typography.Text>
      <Typography.Text type="secondary">{t('pipelines.scans.intro')}</Typography.Text>
      {data.named.map((scan) => (
        <Flex key={scan.id} gap={8} align="center" wrap data-testid={`pipeline-scan-${scan.name ?? scan.id}`}>
          {scan.name == null ? (
            <Typography.Text type="secondary">{t('pipelines.scans.unnamed')}</Typography.Text>
          ) : (
            <Typography.Text code>{scan.name}</Typography.Text>
          )}
          {several && <Tag>{scan.targetId}</Tag>}
          <Typography.Text type={scan.scan ? undefined : 'secondary'}>
            {scan.scan
              ? t('pipelines.scans.source', {
                  title: scan.scan.title,
                  cave: scan.scan.caveName,
                  date: new Date(scan.scan.scannedAt ?? scan.scan.addedAt).toLocaleDateString(i18n.language),
                })
              : t('pipelines.scans.notFound')}
          </Typography.Text>
          {scan.warnOver != null && (
            <Typography.Text type="secondary">
              {t('pipelines.scans.warnsOver', { limit: formatFigure(scan.warnOver, i18n.language, 2) })}
            </Typography.Text>
          )}
          {scan.fromFile && <Tag>{t('pipelines.scans.fromFile')}</Tag>}
          {data.mayEdit && !scan.fromFile && (
            <Popconfirm
              title={t('pipelines.scans.removeConfirm')}
              onConfirm={() =>
                remove.mutateAsync(scan.id).then(
                  () => undefined,
                  (error: unknown) => void message.error(pipelineRequestErrorText(error, t)),
                )
              }
            >
              <Button size="small" type="text" danger data-testid={`pipeline-scan-remove-${scan.name}`}>
                {t('pipelines.scans.remove')}
              </Button>
            </Popconfirm>
          )}
        </Flex>
      ))}
      {data.mayEdit && data.available.length > 0 && (
        <Button size="small" style={{ alignSelf: 'flex-start' }} onClick={() => setAdding(true)} data-testid={`pipeline-scan-add-${projectId}`}>
          {t('pipelines.scans.add')}
        </Button>
      )}
      {adding && <AddScanModal projectId={projectId} scans={data} onClose={() => setAdding(false)} />}
    </Flex>
  );
}

interface AddScan {
  caveSurveyId: string;
  name: string;
  targetId: string;
  warnOver?: number | null;
}

function AddScanModal({ projectId, scans, onClose }: { projectId: string; scans: PipelineScans; onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const { add } = useChangePipelineScans(projectId);
  const [form] = Form.useForm<AddScan>();
  const submit = async ({ warnOver, ...scan }: AddScan) => {
    try {
      await add.mutateAsync({ ...scan, warnOver: warnOver ?? null });
      message.success(t('pipelines.scans.added'));
      onClose();
    } catch (error) {
      message.error(pipelineRequestErrorText(error, t));
    }
  };
  // Before the first build nobody knows what the repository's surveys are called.
  const unbuilt = scans.targets.length === 0;
  return (
    <Modal
      open
      title={t('pipelines.scans.add')}
      okText={t('pipelines.scans.addAction')}
      okButtonProps={{ disabled: unbuilt, 'data-testid': 'pipeline-scan-save' } as never}
      confirmLoading={add.isPending}
      onOk={() => form.submit()}
      onCancel={onClose}
      destroyOnHidden
      data-testid="pipeline-scan-dialog"
    >
      {unbuilt ? (
        <Typography.Text>{t('pipelines.scans.noTargets')}</Typography.Text>
      ) : (
        <Form<AddScan>
          form={form}
          layout="vertical"
          onFinish={(values) => void submit(values)}
          initialValues={{ targetId: scans.targets.length === 1 ? scans.targets[0] : undefined }}
        >
          <Form.Item name="caveSurveyId" label={t('pipelines.scans.scan')} rules={[{ required: true, message: t('pipelines.scans.choose') }]}>
            <Select
              placeholder={t('pipelines.scans.choose')}
              data-testid="pipeline-scan-choice"
              options={scans.available.map((scan) => ({
                value: scan.caveSurveyId,
                label: t('pipelines.scans.source', {
                  title: scan.title,
                  cave: scan.caveName,
                  date: new Date(scan.scannedAt ?? scan.addedAt).toLocaleDateString(i18n.language),
                }),
              }))}
            />
          </Form.Item>
          <Form.Item
            name="name"
            label={t('pipelines.scans.name')}
            extra={t('pipelines.scans.nameHint')}
            rules={[{ required: true, pattern: NAME, max: 40, message: t('pipelines.scans.nameHint') }]}
          >
            <Input data-testid="pipeline-scan-name" />
          </Form.Item>
          {scans.targets.length > 1 && (
            <Form.Item name="targetId" label={t('pipelines.scans.target')} rules={[{ required: true, message: t('pipelines.scans.chooseTarget') }]}>
              <Select data-testid="pipeline-scan-target" options={scans.targets.map((target) => ({ value: target, label: target }))} />
            </Form.Item>
          )}
          {scans.targets.length === 1 && (
            <Form.Item name="targetId" hidden>
              <Input />
            </Form.Item>
          )}
          <Form.Item name="warnOver" label={t('pipelines.scans.warnOver')} extra={t('pipelines.scans.warnOverHint', { most: formatFigure(scans.mostWarnOver, i18n.language, 2) })}>
            <InputNumber min={0.05} max={scans.mostWarnOver} step={0.05} style={{ width: '100%' }} data-testid="pipeline-scan-warn-over" />
          </Form.Item>
        </Form>
      )}
    </Modal>
  );
}
