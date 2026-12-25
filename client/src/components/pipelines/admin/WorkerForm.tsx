// SPDX-License-Identifier: AGPL-3.0-or-later
import { App, Checkbox, Drawer, Flex, Form, Input, InputNumber, Modal, Select, Switch, type ButtonProps, type FormInstance } from 'antd';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useUserSearch } from '../../../api/hooks/access.ts';
import type { PipelineWorker, PipelineWorkerChange, PipelineWorkerIssue } from '../../../api/hooks/pipelineWorkers.ts';
import { useDebouncedValue } from '../../../hooks/useDebouncedValue.ts';
import Button from '../../Button.tsx';
import { capabilityText } from './pipelineWorkerWords.ts';

const NAME_MAX_LENGTH = 100;
const NOTE_MAX_LENGTH = 500;
const MAX_CONCURRENT = 8;

interface Values {
  name: string;
  capabilities: string[];
  operatorUserId?: string;
  onDemand: boolean;
  maxConcurrent: number;
  sandboxAttested: boolean;
  sandboxNote: string;
  exactLocations: boolean;
}

interface Person {
  id: string;
  label: string;
}

/** A switch that asks before it is switched on, and not before it is switched off. */
function AskingSwitch({
  checked,
  onChange,
  question,
  explanation,
  okText,
  ...rest
}: {
  checked?: boolean;
  onChange?: (checked: boolean) => void;
  question: string;
  explanation: string;
  okText: string;
  id?: string;
  disabled?: boolean;
  'data-testid': string;
}) {
  const { t } = useTranslation();
  const { modal } = App.useApp();
  const ask = async () => {
    if (await modal.confirm({ title: question, content: explanation, okText, cancelText: t('common.cancel') })) {
      onChange?.(true);
    }
  };
  return <Switch {...rest} checked={checked} onChange={(next) => (next ? void ask() : onChange?.(false))} />;
}

/** The account that answers for a worker, found by its name; only a full administrator chooses one. */
function OperatorSelect({
  value,
  onChange,
  present,
  ...rest
}: {
  value?: string;
  onChange?: (value: string) => void;
  /** Who answers for it now, offered whatever is being searched for. */
  present: Person | null;
  id?: string;
  disabled?: boolean;
}) {
  const { t } = useTranslation();
  const [query, setQuery] = useState('');
  const { data: found } = useUserSearch(useDebouncedValue(query));
  // The person chosen stays named after the search that found them is cleared.
  const [chosen, setChosen] = useState<Person | null>(null);
  const people = [
    ...(present ? [present] : []),
    ...(chosen && chosen.id !== present?.id ? [chosen] : []),
    ...(found ?? []).filter((user) => user.id !== present?.id && user.id !== chosen?.id),
  ];
  return (
    <Select
      {...rest}
      value={value}
      showSearch
      filterOption={false}
      onSearch={setQuery}
      onChange={(id: string) => {
        setChosen(people.find((person) => person.id === id) ?? null);
        onChange?.(id);
      }}
      options={people.map((person) => ({ value: person.id, label: person.label }))}
      placeholder={t('permissions.pickUser')}
      notFoundContent={null}
      data-testid="pipeline-worker-form-operator"
    />
  );
}

/** What a worker's record holds, as fields: the same for issuing one and for changing it. */
function WorkerFields({
  form,
  initial,
  known,
  operator,
  isFullAdmin,
  onFinish,
}: {
  form: FormInstance<Values>;
  initial: Values;
  /** What a worker can be let do. */
  known: readonly string[];
  operator: Person | null;
  isFullAdmin: boolean;
  onFinish: (values: Values) => void;
}) {
  const { t } = useTranslation();
  const onlyFullAdmins = isFullAdmin ? '' : ` ${t('pipelineWorkers.form.onlyFullAdmins')}`;
  return (
    <Form<Values> form={form} layout="vertical" initialValues={initial} onFinish={onFinish} preserve={false}>
      <Form.Item
        name="name"
        label={t('pipelineWorkers.form.name')}
        extra={t('pipelineWorkers.form.nameHelp')}
        rules={[{ required: true, whitespace: true, message: t('pipelineWorkers.form.nameRequired') }]}
      >
        <Input
          maxLength={NAME_MAX_LENGTH}
          placeholder={t('pipelineWorkers.form.namePlaceholder')}
          autoComplete="off"
          data-testid="pipeline-worker-form-name"
        />
      </Form.Item>
      <Form.Item
        name="capabilities"
        label={t('pipelineWorkers.form.capabilities')}
        rules={[{ required: true, message: t('pipelineWorkers.form.capabilitiesRequired') }]}
      >
        <Checkbox.Group options={known.map((capability) => ({ value: capability, label: capabilityText(capability, t) }))} />
      </Form.Item>
      <Form.Item
        name="operatorUserId"
        label={t('pipelineWorkers.form.operator')}
        extra={t('pipelineWorkers.form.operatorHelp') + onlyFullAdmins}
      >
        <OperatorSelect present={operator} disabled={!isFullAdmin} />
      </Form.Item>
      <Form.Item
        name="sandboxAttested"
        valuePropName="checked"
        label={t('pipelineWorkers.form.sandbox')}
        extra={t('pipelineWorkers.form.sandboxHelp')}
      >
        <AskingSwitch
          question={t('pipelineWorkers.form.sandboxConfirm')}
          explanation={t('pipelineWorkers.form.sandboxHelp')}
          okText={t('pipelineWorkers.form.sandboxOk')}
          data-testid="pipeline-worker-form-sandbox"
        />
      </Form.Item>
      <Form.Item name="sandboxNote" label={t('pipelineWorkers.form.sandboxNote')} extra={t('pipelineWorkers.form.sandboxNoteHelp')}>
        <Input.TextArea maxLength={NOTE_MAX_LENGTH} autoSize={{ minRows: 1, maxRows: 4 }} data-testid="pipeline-worker-form-note" />
      </Form.Item>
      <Form.Item
        name="exactLocations"
        valuePropName="checked"
        label={t('pipelineWorkers.form.protected')}
        extra={t('pipelineWorkers.form.protectedHelp') + onlyFullAdmins}
      >
        <AskingSwitch
          question={t('pipelineWorkers.form.protectedConfirm')}
          explanation={t('pipelineWorkers.form.protectedHelp')}
          okText={t('pipelineWorkers.form.protectedOk')}
          disabled={!isFullAdmin}
          data-testid="pipeline-worker-form-protected"
        />
      </Form.Item>
      <Form.Item
        name="onDemand"
        valuePropName="checked"
        label={t('pipelineWorkers.form.onDemand')}
        extra={t('pipelineWorkers.form.onDemandHelp')}
      >
        <Switch data-testid="pipeline-worker-form-on-demand" />
      </Form.Item>
      <Form.Item
        name="maxConcurrent"
        label={t('pipelineWorkers.form.maxConcurrent')}
        rules={[{ required: true, message: t('pipelineWorkers.form.maxConcurrentRequired') }]}
      >
        <InputNumber min={1} max={MAX_CONCURRENT} precision={0} data-testid="pipeline-worker-form-max" />
      </Form.Item>
    </Form>
  );
}

/** Issues a build worker. The caller answers for it unless a full administrator names somebody else. */
export function IssueWorkerDialog({
  known,
  me,
  isFullAdmin,
  saving,
  onIssue,
  onClose,
}: {
  known: readonly string[];
  me: Person;
  isFullAdmin: boolean;
  saving: boolean;
  onIssue: (body: PipelineWorkerIssue) => void;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const [form] = Form.useForm<Values>();
  return (
    <Modal
      open
      title={t('pipelineWorkers.issueTitle')}
      mask={{ closable: false }}
      onCancel={onClose}
      onOk={() => form.submit()}
      okText={t('pipelineWorkers.issue')}
      okButtonProps={{ 'data-testid': 'pipeline-worker-form-save' } as ButtonProps}
      cancelText={t('common.cancel')}
      confirmLoading={saving}
    >
      <WorkerFields
        form={form}
        known={known}
        operator={me}
        isFullAdmin={isFullAdmin}
        initial={{
          name: '',
          capabilities: [...known],
          operatorUserId: me.id,
          onDemand: false,
          maxConcurrent: 1,
          sandboxAttested: false,
          sandboxNote: '',
          exactLocations: false,
        }}
        onFinish={(values) =>
          onIssue({ ...values, name: values.name.trim(), sandboxNote: values.sandboxNote.trim() || null })
        }
      />
    </Modal>
  );
}

const sameSet = (a: readonly string[], b: readonly string[]) => a.length === b.length && a.every((value) => b.includes(value));

/** What of a worker's record was changed, and nothing else: a member that is not sent stays as it is. */
function changesOf(before: Values, after: Values): PipelineWorkerChange {
  const name = after.name.trim();
  const note = after.sandboxNote.trim();
  return {
    ...(name !== before.name && { name }),
    ...(!sameSet(before.capabilities, after.capabilities) && { capabilities: after.capabilities }),
    ...(after.operatorUserId !== before.operatorUserId && { operatorUserId: after.operatorUserId }),
    ...(after.onDemand !== before.onDemand && { onDemand: after.onDemand }),
    ...(after.maxConcurrent !== before.maxConcurrent && { maxConcurrent: after.maxConcurrent }),
    ...(after.sandboxAttested !== before.sandboxAttested && { sandboxAttested: after.sandboxAttested }),
    ...(note !== before.sandboxNote && { sandboxNote: note }),
    ...(after.exactLocations !== before.exactLocations && { exactLocations: after.exactLocations }),
  };
}

/** Changes a build worker, as it was when the drawer was opened: a later look at the list does not move the fields. */
export function EditWorkerDrawer({
  worker,
  known,
  isFullAdmin,
  saving,
  onChange,
  onClose,
}: {
  worker: PipelineWorker;
  known: readonly string[];
  isFullAdmin: boolean;
  saving: boolean;
  onChange: (body: PipelineWorkerChange) => void;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const [form] = Form.useForm<Values>();
  const [before] = useState<Values>(() => ({
    name: worker.name,
    capabilities: worker.capabilities,
    operatorUserId: worker.operator?.id,
    onDemand: worker.onDemand,
    maxConcurrent: worker.maxConcurrent,
    sandboxAttested: worker.sandboxAttested,
    sandboxNote: worker.sandboxNote ?? '',
    exactLocations: worker.exactLocations,
  }));
  return (
    <Drawer
      open
      size="large"
      title={t('pipelineWorkers.editTitle', { name: worker.name })}
      mask={{ closable: false }}
      onClose={onClose}
      footer={
        <Flex gap={8} justify="end">
          <Button onClick={onClose}>{t('common.cancel')}</Button>
          <Button type="primary" loading={saving} onClick={() => form.submit()} data-testid="pipeline-worker-form-save">
            {t('common.save')}
          </Button>
        </Flex>
      }
    >
      <WorkerFields
        form={form}
        // What it may do now and no step asks for any more is still shown, so that it can be taken away.
        known={[...new Set([...known, ...worker.capabilities])]}
        operator={
          worker.operator
            ? { id: worker.operator.id, label: worker.operator.displayName ?? t('pipelineWorkers.operator.gone') }
            : null
        }
        isFullAdmin={isFullAdmin}
        initial={before}
        onFinish={(values) => onChange(changesOf(before, values))}
      />
    </Drawer>
  );
}
