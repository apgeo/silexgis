// SPDX-License-Identifier: AGPL-3.0-or-later
import { DeleteOutlined, PlusOutlined } from '@ant-design/icons';
import { Checkbox, Empty, Flex, Form, Input, InputNumber, Select, Switch } from 'antd';
import { useTranslation } from 'react-i18next';
import i18n from '../../i18n';
import { parameterGroups, type ParameterField } from '../scanProfiles/parameterSchema.ts';
import Button from '../Button.tsx';
import { isGiven } from './pipelineDefinition.ts';

/** What the form needs of a template: where its inputs' words come from, and the inputs themselves. */
export interface TemplateForForm {
  /** `namespace/name@version`. */
  reference: string;
  /** Shipped with SilexGIS: its inputs are named in the reader's language where this client has the words. */
  builtIn: boolean;
  /** The JSON Schema of the template's inputs. */
  inputs: unknown;
  /** Inputs the template was checked with; shown as each field's placeholder. */
  example?: unknown;
}

interface TemplateInputsFormProps {
  template: TemplateForForm;
  values: Record<string, unknown>;
  onChange?: (values: Record<string, unknown>) => void;
  readOnly?: boolean;
  /** What the server said is wrong with an input, by the input's name. */
  errors?: Readonly<Record<string, string>>;
  /** Prefixes the controls' ids, so two forms on one page do not share them. */
  idPrefix?: string;
}

/** The template's own name (`default` of `silexgis/default@1`), under which its translated words are kept. */
function shortName(reference: string): string {
  const slash = reference.indexOf('/');
  const at = reference.lastIndexOf('@');
  return reference.slice(slash + 1, at < 0 ? undefined : at);
}

function exampleText(example: unknown, key: string): string | undefined {
  if (typeof example !== 'object' || example === null || Array.isArray(example)) return undefined;
  const value = (example as Record<string, unknown>)[key];
  if (value === undefined || value === null) return undefined;
  return Array.isArray(value) ? value.join(', ') : String(value);
}

/**
 * The form a template's inputs give: one field per input, in the order the template's schema
 * lists them — never in the order a link's stored inputs happen to come back in.
 *
 * Each field is labelled by the input's title, helped by its description and prompted by the
 * template's example. A value left empty is left out of the inputs altogether, so the template's
 * default — or, with none, the installation's own — applies. The shipped templates' inputs are
 * named in the reader's language; an installation's own template is shown as its author wrote it.
 */
export default function TemplateInputsForm({
  template,
  values,
  onChange,
  readOnly = false,
  errors,
  idPrefix = 'template-input',
}: TemplateInputsFormProps) {
  const { t } = useTranslation();
  const fields = parameterGroups(template.inputs, {}).flatMap((group) => group.fields);
  if (fields.length === 0) {
    return <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('pipelines.templates.noInputs')} data-testid="template-inputs-empty" />;
  }

  const words = (field: ParameterField, part: 'title' | 'help', fallback: string | undefined) => {
    if (!template.builtIn) return fallback;
    const key = `pipelines.templates.builtIn.${shortName(template.reference)}.${field.key}.${part}`;
    return i18n.exists(key) ? t(key) : fallback;
  };

  const set = (key: string, value: unknown) => {
    const next = { ...values };
    if (isGiven(value)) next[key] = value;
    else delete next[key];
    onChange?.(next);
  };

  return (
    <Form layout="vertical" component={false}>
      <Flex vertical gap={0} data-testid="template-inputs">
        {fields.map((field) => {
          const id = `${idPrefix}-${field.key}`;
          const error = errors?.[field.key];
          const help = words(field, 'help', field.description);
          return (
            <Form.Item
              key={field.key}
              label={words(field, 'title', field.title) ?? field.key}
              htmlFor={id}
              required={field.required}
              extra={help}
              validateStatus={error ? 'error' : undefined}
              help={error}
              data-testid="template-input"
              data-key={field.key}
            >
              <InputControl
                id={id}
                field={field}
                value={values[field.key]}
                placeholder={exampleText(template.example, field.key)}
                readOnly={readOnly}
                onSet={(value) => set(field.key, value)}
                memberLabel={(member) => {
                  const key = `pipelines.templates.builtIn.${shortName(template.reference)}.${field.key}.member.${member.key}`;
                  return template.builtIn && i18n.exists(key) ? t(key) : (member.title ?? member.key);
                }}
              />
            </Form.Item>
          );
        })}
      </Flex>
    </Form>
  );
}

function InputControl({
  id,
  field,
  value,
  placeholder,
  readOnly,
  onSet,
  ariaLabel,
  memberLabel,
}: {
  id: string;
  field: ParameterField;
  value: unknown;
  placeholder: string | undefined;
  readOnly: boolean;
  onSet: (value: unknown) => void;
  /** The control's name where no label is drawn for it: a member of a list's row. */
  ariaLabel?: string;
  /** What a list's member is called, in the reader's language where the template is shipped. */
  memberLabel?: (member: ParameterField) => string;
}) {
  switch (field.kind) {
    case 'boolean':
      return (
        <Switch
          id={id}
          checked={value === undefined ? field.defaultValue === true : value === true}
          disabled={readOnly}
          onChange={(checked) => onSet(checked)}
        />
      );
    case 'integer':
    case 'number':
      return (
        <InputNumber
          id={id}
          value={typeof value === 'number' ? value : null}
          min={field.minimum}
          max={field.maximum}
          precision={field.kind === 'integer' ? 0 : undefined}
          placeholder={placeholder}
          disabled={readOnly}
          style={{ width: 200 }}
          onChange={(next) => onSet(typeof next === 'number' && Number.isFinite(next) ? next : undefined)}
        />
      );
    case 'choice':
      return (
        <Select
          id={id}
          aria-label={ariaLabel}
          allowClear
          value={typeof value === 'string' ? value : undefined}
          placeholder={placeholder}
          options={(field.options ?? []).map((option) => ({ value: option, label: option }))}
          disabled={readOnly}
          style={{ minWidth: 200 }}
          onChange={(next) => onSet(next)}
        />
      );
    case 'objectList':
      return <ObjectListInput id={id} field={field} value={value} readOnly={readOnly} onSet={onSet} memberLabel={memberLabel} />;
    case 'choiceList':
      return (
        <div id={id} role="group">
          <Checkbox.Group
            value={Array.isArray(value) ? (value as string[]) : []}
            options={(field.options ?? []).map((option) => ({ value: option, label: option }))}
            disabled={readOnly}
            onChange={(next) => onSet(next)}
          />
        </div>
      );
    default:
      return (
        <Input
          id={id}
          aria-label={ariaLabel}
          value={typeof value === 'string' ? value : ''}
          placeholder={placeholder}
          disabled={readOnly}
          onChange={(event) => onSet(event.target.value)}
        />
      );
  }
}

/**
 * A list of records, one row per item and one control per member — the files of a project's own a
 * template takes, each an id, a path and where it goes. A member left empty is left out of its
 * item, so the template's rule for it applies; the server checks the items as it checks a file.
 */
function ObjectListInput({
  id,
  field,
  value,
  readOnly,
  onSet,
  memberLabel = (member) => member.title ?? member.key,
}: {
  id: string;
  field: ParameterField;
  value: unknown;
  readOnly: boolean;
  onSet: (value: unknown) => void;
  memberLabel?: (member: ParameterField) => string;
}) {
  const { t } = useTranslation();
  const items = Array.isArray(value) ? (value as Record<string, unknown>[]) : [];
  const members = field.itemFields ?? [];
  const setMember = (index: number, member: string, next: unknown) =>
    onSet(
      items.map((item, i) => {
        if (i !== index) return item;
        const copy = { ...item };
        if (isGiven(next)) copy[member] = next;
        else delete copy[member];
        return copy;
      }),
    );
  const full = field.maxItems !== undefined && items.length >= field.maxItems;
  return (
    <Flex vertical gap={6} id={id} role="group" data-testid={`${id}-list`}>
      {items.map((item, index) => (
        <Flex key={index} gap={8} align="center" wrap data-testid={`${id}-item`}>
          {members.map((member) => (
            <div key={member.key} style={{ minWidth: 140 }}>
              <InputControl
                id={`${id}-${index}-${member.key}`}
                field={member}
                value={item[member.key]}
                placeholder={memberLabel(member)}
                ariaLabel={memberLabel(member)}
                readOnly={readOnly}
                onSet={(next) => setMember(index, member.key, next)}
              />
            </div>
          ))}
          {!readOnly && (
            <Button
              size="small"
              type="text"
              icon={<DeleteOutlined />}
              aria-label={t('pipelines.templates.removeItem')}
              onClick={() => onSet(items.filter((_, i) => i !== index))}
            />
          )}
        </Flex>
      ))}
      {!readOnly && (
        <Button
          size="small"
          icon={<PlusOutlined />}
          style={{ alignSelf: 'flex-start' }}
          disabled={full}
          onClick={() => onSet([...items, {}])}
          data-testid={`${id}-add`}
        >
          {t('pipelines.templates.addItem')}
        </Button>
      )}
    </Flex>
  );
}
