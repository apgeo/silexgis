// SPDX-License-Identifier: AGPL-3.0-or-later
import { DeleteOutlined, PlusOutlined } from '@ant-design/icons';
import { Flex, Form, Input, InputNumber, Select, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import Button from '../Button.tsx';
import { EXPORT_NAMES, type OutputRow, type TargetFields } from './pipelineDefinition.ts';

export type TargetDraft = TargetFields;

export type TargetField = 'id' | 'thconfig' | 'scale' | 'outputs';

interface TargetsFormProps {
  target: TargetDraft;
  onChange: (target: TargetDraft) => void;
  readOnly?: boolean;
  /** What the server said is wrong, by the member of the target it named. */
  errors?: Partial<Record<TargetField, string>>;
}

/**
 * All of a link's settings with no template: the one target this version builds — its name, the
 * Therion configuration, the scale — and what Therion is asked to export, one row per output. No
 * row at all builds the installation's default outputs.
 */
export default function TargetsForm({ target, onChange, readOnly = false, errors }: TargetsFormProps) {
  const { t } = useTranslation();
  const set = (patch: Partial<TargetDraft>) => onChange({ ...target, ...patch });
  const setRow = (index: number, patch: Partial<OutputRow>) =>
    set({ outputs: target.outputs.map((row, i) => (i === index ? { ...row, ...patch } : row)) });
  const status = (field: TargetField) => (errors?.[field] ? 'error' : undefined);

  return (
    <Form layout="vertical" component={false}>
      <Flex vertical data-testid="targets-form">
        <Flex gap={12} wrap>
          <Form.Item
            label={t('pipelines.definition.targetId')}
            htmlFor="target-id"
            required
            validateStatus={status('id')}
            help={errors?.id}
            style={{ flex: 1, minWidth: 140 }}
          >
            <Input id="target-id" value={target.id} disabled={readOnly} onChange={(e) => set({ id: e.target.value })} />
          </Form.Item>
          <Form.Item
            label={t('pipelines.thconfig')}
            htmlFor="target-thconfig"
            required
            extra={t('pipelines.thconfigHint')}
            validateStatus={status('thconfig')}
            help={errors?.thconfig}
            style={{ flex: 2, minWidth: 220 }}
          >
            <Input id="target-thconfig" value={target.thconfig} disabled={readOnly} onChange={(e) => set({ thconfig: e.target.value })} />
          </Form.Item>
        </Flex>
        <Form.Item
          label={t('pipelines.scale')}
          htmlFor="target-scale"
          extra={t('pipelines.scaleHint')}
          validateStatus={status('scale')}
          help={errors?.scale}
        >
          <InputNumber
            id="target-scale"
            min={50}
            max={100000}
            prefix="1 :"
            style={{ width: 200 }}
            value={target.scale}
            disabled={readOnly}
            onChange={(next) => set({ scale: typeof next === 'number' ? next : null })}
          />
        </Form.Item>
        <Form.Item
          label={t('pipelines.definition.outputs')}
          extra={target.outputs.length === 0 ? t('pipelines.definition.outputsDefault') : undefined}
          validateStatus={status('outputs')}
          help={errors?.outputs}
        >
          <Flex vertical gap={6} data-testid="target-outputs">
            {target.outputs.map((row, index) => (
              <Flex key={index} gap={8} align="center" wrap>
                <Select
                  aria-label={t('pipelines.definition.outputExport')}
                  value={row.export || undefined}
                  options={EXPORT_NAMES.map((name) => ({ value: name, label: name }))}
                  disabled={readOnly}
                  style={{ width: 220 }}
                  onChange={(name: string) => setRow(index, { export: name, id: row.id === row.export || row.id === '' ? name : row.id })}
                />
                <Input
                  aria-label={t('pipelines.definition.outputId')}
                  value={row.id}
                  disabled={readOnly}
                  style={{ width: 180 }}
                  onChange={(e) => setRow(index, { id: e.target.value })}
                />
                {!readOnly && (
                  <Button
                    size="small"
                    type="text"
                    icon={<DeleteOutlined />}
                    aria-label={t('pipelines.definition.removeOutput')}
                    onClick={() => set({ outputs: target.outputs.filter((_, i) => i !== index) })}
                  />
                )}
              </Flex>
            ))}
            {!readOnly && (
              <Button
                size="small"
                icon={<PlusOutlined />}
                style={{ alignSelf: 'flex-start' }}
                onClick={() => set({ outputs: [...target.outputs, { id: '', export: '' }] })}
                data-testid="target-output-add"
              >
                {t('pipelines.definition.addOutput')}
              </Button>
            )}
            {target.outputs.length > 0 && (
              <Typography.Text type="secondary">{t('pipelines.definition.outputIdHint')}</Typography.Text>
            )}
          </Flex>
        </Form.Item>
      </Flex>
    </Form>
  );
}
