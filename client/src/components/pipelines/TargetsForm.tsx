// SPDX-License-Identifier: AGPL-3.0-or-later
import { DeleteOutlined, PlusOutlined } from '@ant-design/icons';
import { Card, Checkbox, Flex, Form, Input, InputNumber, Radio, Select, Switch, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import Button from '../Button.tsx';
import {
  EXPORT_NAMES,
  isPlanPdf,
  isTakenRow,
  newTarget,
  publishChoicesFor,
  type OutputRow,
  type PublishTo,
  type RecordChoice,
  type TargetFields,
  type TargetMember,
} from './pipelineDefinition.ts';

export type TargetDraft = TargetFields;

export type TargetField = TargetMember;

/** What the server said is wrong, by the target's place in the list and the member of it it named. */
export type TargetErrors = Readonly<Record<number, Partial<Record<TargetField, string>>>>;

interface TargetsFormProps {
  targets: readonly TargetDraft[];
  onChange: (targets: TargetDraft[]) => void;
  readOnly?: boolean;
  errors?: TargetErrors;
  /** The most targets the server builds from one repository; the add button stops there. */
  maxTargets?: number;
}

/**
 * All of a link's settings with no template: the targets this version builds — each a name, a
 * Therion configuration and a scale, whether the configuration's own exports are kept, whether
 * publishing writes the survey's length and depth into the cave's record — and what each is asked
 * to export, one row per output with where it is published. No output row at all builds the
 * installation's default outputs.
 */
export default function TargetsForm({ targets, onChange, readOnly = false, errors, maxTargets = 16 }: TargetsFormProps) {
  const { t } = useTranslation();
  const setTarget = (index: number, next: TargetDraft) => onChange(targets.map((target, i) => (i === index ? next : target)));
  return (
    <Flex vertical gap={12} data-testid="targets-form">
      {targets.map((target, index) => (
        <TargetCard
          key={index}
          index={index}
          target={target}
          several={targets.length > 1}
          readOnly={readOnly}
          errors={errors?.[index]}
          onChange={(next) => setTarget(index, next)}
          onRemove={() => onChange(targets.filter((_, i) => i !== index))}
        />
      ))}
      {!readOnly && (
        <Button
          size="small"
          icon={<PlusOutlined />}
          style={{ alignSelf: 'flex-start' }}
          disabled={targets.length >= maxTargets}
          onClick={() => onChange([...targets, newTarget(targets)])}
          data-testid="target-add"
        >
          {t('pipelines.definition.addTarget')}
        </Button>
      )}
    </Flex>
  );
}

function TargetCard({
  index,
  target,
  several,
  readOnly,
  errors,
  onChange,
  onRemove,
}: {
  index: number;
  target: TargetDraft;
  several: boolean;
  readOnly: boolean;
  errors: Partial<Record<TargetField, string>> | undefined;
  onChange: (target: TargetDraft) => void;
  onRemove: () => void;
}) {
  const { t } = useTranslation();
  const set = (patch: Partial<TargetDraft>) => onChange({ ...target, ...patch });
  const setRow = (row: number, patch: Partial<OutputRow>) =>
    set({ outputs: target.outputs.map((existing, i) => (i === row ? { ...existing, ...patch } : existing)) });
  const status = (field: TargetField) => (errors?.[field] ? 'error' : undefined);
  const id = (member: string) => `target-${index}-${member}`;
  const setRecord = (member: 'length' | 'depth', value: RecordChoice) => set({ caveRecord: { ...target.caveRecord, [member]: value } });
  const taken = target.outputs.some(isTakenRow);

  return (
    <Card
      size="small"
      title={several ? t('pipelines.definition.targetTitle', { id: target.id || index + 1 }) : undefined}
      extra={
        several &&
        !readOnly && (
          <Button size="small" type="text" danger icon={<DeleteOutlined />} onClick={onRemove} data-testid={id('remove')}>
            {t('pipelines.definition.removeTarget')}
          </Button>
        )
      }
      data-testid={`target-${index}`}
    >
      <Form layout="vertical" component={false}>
        <Flex gap={12} wrap>
          <Form.Item
            label={t('pipelines.definition.targetId')}
            htmlFor={id('id')}
            required
            validateStatus={status('id')}
            help={errors?.id}
            style={{ flex: 1, minWidth: 140 }}
          >
            <Input id={id('id')} value={target.id} disabled={readOnly} onChange={(e) => set({ id: e.target.value })} />
          </Form.Item>
          <Form.Item
            label={t('pipelines.thconfig')}
            htmlFor={id('thconfig')}
            required
            extra={t('pipelines.thconfigHint')}
            validateStatus={status('thconfig')}
            help={errors?.thconfig}
            style={{ flex: 2, minWidth: 220 }}
          >
            <Input id={id('thconfig')} value={target.thconfig} disabled={readOnly} onChange={(e) => set({ thconfig: e.target.value })} />
          </Form.Item>
        </Flex>
        <Form.Item
          label={t('pipelines.scale')}
          htmlFor={id('scale')}
          extra={t('pipelines.scaleHint')}
          validateStatus={status('scale')}
          help={errors?.scale}
        >
          <InputNumber
            id={id('scale')}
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
          label={t('pipelines.definition.ownExports')}
          htmlFor={id('ownExports')}
          extra={taken && !target.ownExports ? t('pipelines.definition.ownExportsNeeded') : t('pipelines.definition.ownExportsHint')}
          validateStatus={status('ownExports') ?? (taken && !target.ownExports ? 'warning' : undefined)}
          help={errors?.ownExports}
        >
          <Switch id={id('ownExports')} checked={target.ownExports} disabled={readOnly} onChange={(checked) => set({ ownExports: checked })} />
        </Form.Item>
        <Form.Item
          label={t('pipelines.definition.caveRecord')}
          extra={t('pipelines.definition.caveRecordHint')}
          validateStatus={status('caveRecord')}
          help={errors?.caveRecord}
        >
          <Flex vertical gap={4} data-testid={id('cave-record')}>
            {(['length', 'depth'] as const).map((member) => (
              <Flex key={member} gap={8} align="center" wrap>
                <Typography.Text style={{ minWidth: 120 }}>{t(`pipelines.definition.caveRecordFigure.${member}`)}</Typography.Text>
                <Radio.Group
                  value={target.caveRecord[member]}
                  disabled={readOnly}
                  aria-label={t(`pipelines.definition.caveRecordFigure.${member}`)}
                  onChange={(e) => setRecord(member, e.target.value as RecordChoice)}
                  options={[
                    { value: 'keep', label: t('pipelines.definition.caveRecordKeep') },
                    { value: 'update', label: t('pipelines.definition.caveRecordUpdate') },
                  ]}
                  data-testid={id(`record-${member}`)}
                />
              </Flex>
            ))}
          </Flex>
        </Form.Item>
        <Form.Item
          label={t('pipelines.definition.outputs')}
          extra={target.outputs.length === 0 ? t('pipelines.definition.outputsDefault') : undefined}
          validateStatus={status('outputs')}
          help={errors?.outputs}
        >
          <Flex vertical gap={6} data-testid={id('outputs')}>
            {target.outputs.map((row, rowIndex) => (
              <OutputRowControls
                key={rowIndex}
                row={row}
                readOnly={readOnly}
                testId={`${id('output')}-${rowIndex}`}
                onChange={(patch) => setRow(rowIndex, patch)}
                onRemove={() => set({ outputs: target.outputs.filter((_, i) => i !== rowIndex) })}
              />
            ))}
            {!readOnly && (
              <Flex gap={6} wrap>
                <Button
                  size="small"
                  icon={<PlusOutlined />}
                  onClick={() => set({ outputs: [...target.outputs, { id: '', export: '' }] })}
                  data-testid={id('output-add')}
                >
                  {t('pipelines.definition.addOutput')}
                </Button>
                <Button
                  size="small"
                  icon={<PlusOutlined />}
                  // A file of the project's own is written only by its own exports, so taking one keeps them.
                  onClick={() => set({ outputs: [...target.outputs, { id: '', export: '', fromThconfig: '' }], ownExports: true })}
                  data-testid={id('output-take')}
                >
                  {t('pipelines.definition.addTaken')}
                </Button>
              </Flex>
            )}
            {target.outputs.length > 0 && <Typography.Text type="secondary">{t('pipelines.definition.outputIdHint')}</Typography.Text>}
          </Flex>
        </Form.Item>
      </Form>
    </Card>
  );
}

function OutputRowControls({
  row,
  readOnly,
  testId,
  onChange,
  onRemove,
}: {
  row: OutputRow;
  readOnly: boolean;
  testId: string;
  onChange: (patch: Partial<OutputRow>) => void;
  onRemove: () => void;
}) {
  const { t } = useTranslation();
  const choices = publishChoicesFor(row);
  return (
    <Flex gap={8} align="center" wrap data-testid={testId}>
      {isTakenRow(row) ? (
        <Input
          aria-label={t('pipelines.definition.takenPath')}
          placeholder={t('pipelines.definition.takenPath')}
          value={row.fromThconfig}
          disabled={readOnly}
          style={{ width: 220 }}
          onChange={(e) => onChange({ fromThconfig: e.target.value })}
        />
      ) : (
        <Select
          aria-label={t('pipelines.definition.outputExport')}
          value={row.export || undefined}
          options={EXPORT_NAMES.map((name) => ({ value: name, label: name }))}
          disabled={readOnly}
          style={{ width: 220 }}
          onChange={(name: string) =>
            onChange({
              export: name,
              id: row.id === row.export || row.id === '' ? name : row.id,
              // A choice the new export cannot take goes back to the export's default.
              ...(row.publishTo && !publishChoicesFor({ ...row, export: name }).includes(row.publishTo) ? { publishTo: '' as const } : {}),
            })
          }
        />
      )}
      <Input
        aria-label={t('pipelines.definition.outputId')}
        placeholder={t('pipelines.definition.outputId')}
        value={row.id}
        disabled={readOnly}
        style={{ width: 160 }}
        onChange={(e) => onChange({ id: e.target.value })}
      />
      <Select<PublishTo | ''>
        aria-label={t('pipelines.definition.outputPublish')}
        value={row.publishTo ?? ''}
        disabled={readOnly}
        style={{ width: 200 }}
        options={[
          { value: '', label: t('pipelines.definition.publishTo.default') },
          ...choices.map((to) => ({ value: to, label: t(`pipelines.definition.publishTo.${to}`) })),
        ]}
        onChange={(to) => onChange({ publishTo: to, ...(to !== 'document' ? { mapSheet: false } : {}) })}
        data-testid={`${testId}-publish`}
      />
      {isPlanPdf(row) && row.publishTo === 'document' && (
        <Checkbox
          checked={row.mapSheet === true}
          disabled={readOnly}
          onChange={(e) => onChange({ mapSheet: e.target.checked })}
          data-testid={`${testId}-map-sheet`}
        >
          {t('pipelines.definition.alsoMapSheet')}
        </Checkbox>
      )}
      {!readOnly && (
        <Button size="small" type="text" icon={<DeleteOutlined />} aria-label={t('pipelines.definition.removeOutput')} onClick={onRemove} />
      )}
    </Flex>
  );
}
