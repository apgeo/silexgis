// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useState } from 'react';
import { CopyOutlined, DownloadOutlined, EditOutlined, EyeOutlined, PlusOutlined } from '@ant-design/icons';
import { Alert, App, Drawer, Flex, Form, Input, Modal, Popconfirm, Skeleton, Table, Tag, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client.ts';
import { saveBlob } from '../../api/download.ts';
import {
  useCan,
  useCreatePipelineTemplate,
  useDeletePipelineTemplate,
  useNewPipelineTemplateVersion,
  usePipelineSchema,
  usePipelineStatus,
  usePipelineTemplate,
  usePipelineTemplates,
  usePublishPipelineTemplate,
  useRetirePipelineTemplate,
  useUpdatePipelineTemplate,
  useValidatePipeline,
  type PipelineTemplate,
  type PipelineTemplateState,
  type PipelineTemplateSummary,
  type ValidatePipelineResult,
} from '../../api/hooks.ts';
import CodeText from '../../components/pipelines/editor/CodeText.tsx';
import { placeInJson } from '../../components/pipelines/editor/placeInJson.ts';
import type { SchemaNode } from '../../components/pipelines/editor/schemaCompletion.ts';
import Button from '../../components/Button.tsx';
import TemplateInputsForm from '../../components/pipelines/TemplateInputsForm.tsx';
import { PIPELINE_KIND, givenInputs, problemsIn, type DefinitionProblem } from '../../components/pipelines/pipelineDefinition.ts';
import i18n from '../../i18n';
import { codeTail, pipelineErrorText } from '../../components/pipelines/pipelineProblems.ts';
import { usePipelineTemplatesShown } from './pipelineTemplatesAccess.ts';

const STATE_COLOURS: Record<PipelineTemplateState, string> = { draft: 'gold', published: 'green', retired: 'default' };

/** The name a new template is given after `local/`: what the server accepts, said before it is asked. */
const LOCAL_NAME = /^[a-z][a-z0-9-]{0,39}$/;

/** The template's document, as the pipeline checker's `--templates` reads it. */
function templateDocument(template: PipelineTemplate): Record<string, unknown> {
  return {
    schema: 'silexgis/pipeline-template@1',
    name: template.name,
    version: template.version,
    kind: template.kind,
    title: template.title,
    ...(template.description ? { description: template.description } : {}),
    inputs: template.inputs,
    body: template.body,
    ...(template.example != null ? { example: template.example } : {}),
  };
}

function downloadTemplate(template: PipelineTemplate) {
  const file = `${template.name.replace('/', '-')}-${template.version}.json`;
  saveBlob(new Blob([`${JSON.stringify(templateDocument(template), null, 2)}\n`], { type: 'application/json' }), file);
}

/** What a template's write was refused with, in the reader's words where this client has them. */
function refusalText(error: unknown, t: (key: string) => string): string {
  if (error instanceof ApiError && error.code) {
    const key = `pipelines.templateErrors.${codeTail(error.code)}`;
    if (i18n.exists(key)) return t(key);
  }
  return t('common.saveFailed');
}

/** A problem of a template, in the reader's words where this client has them; the server's sentence otherwise. */
function templateProblemText(code: string, message: string, t: (key: string) => string): string {
  const key = `pipelines.templateErrors.${codeTail(code)}`;
  return code.startsWith('pipeline_template.') && i18n.exists(key) ? t(key) : pipelineErrorText(code, message, t as never);
}

/**
 * Settings › Pipeline templates: the templates a linked repository's settings and a repository's
 * pipeline file can extend — SilexGIS's own and the installation's. Everybody signed in reads them
 * here; copying, editing, trying, publishing, retiring and deleting are offered by the caller's own
 * rights over templates, and the server decides each of them again.
 *
 * A shipped template is read and copied, never changed. An installation's template is a series of
 * versions: a draft is edited and tried, then published, after which it never changes and is never
 * deleted, because a repository's file may name it; a published version can be retired, which
 * stops offering it without breaking anything that names it, and brought back.
 */
export default function PipelineTemplatesPage() {
  const { t } = useTranslation();
  const shown = usePipelineTemplatesShown();
  const mayCreate = useCan('pipelineTemplates', 'create');
  const mayWrite = useCan('pipelineTemplates', 'write');
  const mayDelete = useCan('pipelineTemplates', 'delete');
  const templates = usePipelineTemplates(shown);
  const [opened, setOpened] = useState<string | null>(null);
  const [editing, setEditing] = useState<string | null>(null);
  const [copying, setCopying] = useState<string | null>(null);

  if (!shown) {
    return <Alert type="info" showIcon title={t('pipelines.templates.notEnabled')} data-testid="pipeline-templates-not-enabled" />;
  }

  return (
    <Flex vertical gap={16} data-testid="pipeline-templates-page">
      <Typography.Paragraph type="secondary" style={{ margin: 0 }}>
        {t('pipelines.templates.intro')}
      </Typography.Paragraph>
      {templates.isPending ? (
        <Skeleton active paragraph={{ rows: 4 }} />
      ) : templates.isError ? (
        <Alert
          type="error"
          showIcon
          title={t('pipelines.templates.loadFailed')}
          action={<Button onClick={() => void templates.refetch()}>{t('common.retry')}</Button>}
        />
      ) : (
        <TemplateTable
          rows={templates.data}
          mayCreate={mayCreate}
          mayWrite={mayWrite}
          mayDelete={mayDelete}
          onOpen={setOpened}
          onEdit={setEditing}
          onCopy={setCopying}
        />
      )}
      {opened && <TemplateViewer reference={opened} onClose={() => setOpened(null)} />}
      {editing && <TemplateEditor reference={editing} onClose={() => setEditing(null)} />}
      {copying && (
        <CopyTemplateModal
          from={copying}
          onClose={() => setCopying(null)}
          onCopied={(reference) => {
            setCopying(null);
            setEditing(reference);
          }}
        />
      )}
    </Flex>
  );
}

function TemplateTable({
  rows,
  mayCreate,
  mayWrite,
  mayDelete,
  onOpen,
  onEdit,
  onCopy,
}: {
  rows: PipelineTemplateSummary[];
  mayCreate: boolean;
  mayWrite: boolean;
  mayDelete: boolean;
  onOpen: (reference: string) => void;
  onEdit: (reference: string) => void;
  onCopy: (reference: string) => void;
}) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const newVersion = useNewPipelineTemplateVersion();
  const publish = usePublishPipelineTemplate();
  const retire = useRetirePipelineTemplate();
  const remove = useDeletePipelineTemplate();
  // One draft per name: a name that has one offers no new version.
  const withDraft = new Set(rows.filter((row) => row.state === 'draft').map((row) => row.name));
  const newest = new Map<string, number>();
  for (const row of rows) newest.set(row.name, Math.max(newest.get(row.name) ?? 0, row.version));

  const act = async (action: () => Promise<unknown>, done: string) => {
    try {
      await action();
      message.success(t(done));
    } catch (error) {
      message.error(refusalText(error, t));
    }
  };

  return (
    <Table<PipelineTemplateSummary>
      rowKey="reference"
      size="small"
      pagination={false}
      scroll={{ x: 'max-content' }}
      dataSource={rows}
      data-testid="pipeline-templates"
      columns={[
        {
          title: t('pipelines.templates.titleColumn'),
          render: (_, row) => (
            <Flex vertical>
              <Typography.Text>{row.title}</Typography.Text>
              {row.copiedFrom && (
                <Typography.Text type="secondary">{t('pipelines.templates.copiedFrom', { reference: row.copiedFrom })}</Typography.Text>
              )}
            </Flex>
          ),
        },
        { title: t('pipelines.templates.reference'), render: (_, row) => <Typography.Text code>{row.reference}</Typography.Text> },
        {
          title: t('pipelines.templates.state'),
          render: (_, row) => (
            <Flex gap={4} wrap>
              <Tag color={STATE_COLOURS[row.state]} data-testid={`pipeline-template-state-${row.reference}`}>
                {t(`pipelines.templates.states.${row.state}`)}
              </Tag>
              {row.builtIn && <Tag color="purple">{t('pipelines.templates.builtInTag')}</Tag>}
            </Flex>
          ),
        },
        // The count is of links the caller could open; others are said to exist, never counted.
        ...(mayWrite
          ? [
              {
                title: t('pipelines.templates.usedBy'),
                render: (_: unknown, row: PipelineTemplateSummary) =>
                  row.usedByOthers ? t('pipelines.templates.usedByAndOthers', { seen: row.usedByLinks ?? 0 }) : (row.usedByLinks ?? 0),
              },
            ]
          : []),
        {
          title: t('pipelines.actions'),
          render: (_, row) => (
            <Flex gap={4} wrap>
              <Button size="small" icon={<EyeOutlined />} onClick={() => onOpen(row.reference)} data-testid={`pipeline-template-open-${row.reference}`}>
                {t('pipelines.templates.open')}
              </Button>
              {mayCreate && row.state !== 'draft' && (
                <Button size="small" icon={<CopyOutlined />} onClick={() => onCopy(row.reference)} data-testid={`pipeline-template-copy-${row.reference}`}>
                  {t('pipelines.templates.copy')}
                </Button>
              )}
              {mayWrite && !row.builtIn && row.state === 'draft' && (
                <Button size="small" icon={<EditOutlined />} onClick={() => onEdit(row.reference)} data-testid={`pipeline-template-edit-${row.reference}`}>
                  {t('common.edit')}
                </Button>
              )}
              {mayWrite && !row.builtIn && row.state !== 'draft' && !withDraft.has(row.name) && newest.get(row.name) === row.version && (
                <Button
                  size="small"
                  icon={<PlusOutlined />}
                  onClick={() =>
                    void newVersion
                      .mutateAsync(row.name)
                      .then((draft) => onEdit(draft.reference))
                      .catch((error: unknown) => message.error(refusalText(error, t)))
                  }
                  data-testid={`pipeline-template-new-version-${row.reference}`}
                >
                  {t('pipelines.templates.newVersion')}
                </Button>
              )}
              {mayWrite && !row.builtIn && row.state === 'draft' && (
                <Popconfirm title={t('pipelines.templates.publishConfirm')} onConfirm={() => act(() => publish.mutateAsync(row.reference), 'pipelines.templates.published')}>
                  <Button size="small" type="primary" data-testid={`pipeline-template-publish-${row.reference}`}>
                    {t('pipelines.templates.publish')}
                  </Button>
                </Popconfirm>
              )}
              {mayWrite && !row.builtIn && row.state !== 'draft' && (
                <Popconfirm
                  title={row.state === 'published' ? t('pipelines.templates.retireConfirm') : t('pipelines.templates.bringBackConfirm')}
                  onConfirm={() =>
                    act(() => retire.mutateAsync({ reference: row.reference, retired: row.state === 'published' }), 'common.saved')
                  }
                >
                  <Button size="small" data-testid={`pipeline-template-retire-${row.reference}`}>
                    {row.state === 'published' ? t('pipelines.templates.retire') : t('pipelines.templates.bringBack')}
                  </Button>
                </Popconfirm>
              )}
              {mayDelete && !row.builtIn && row.state === 'draft' && (
                <Popconfirm title={t('pipelines.templates.deleteConfirm')} onConfirm={() => act(() => remove.mutateAsync(row.reference), 'common.deleted')}>
                  <Button size="small" type="text" danger data-testid={`pipeline-template-delete-${row.reference}`}>
                    {t('pipelines.templates.delete')}
                  </Button>
                </Popconfirm>
              )}
            </Flex>
          ),
        },
      ]}
    />
  );
}

/** One version opened: its inputs as the form they give, filled with its example, and its body. */
function TemplateViewer({ reference, onClose }: { reference: string; onClose: () => void }) {
  const { t } = useTranslation();
  const { data: template } = usePipelineTemplate(reference);
  return (
    <Drawer open onClose={onClose} size="large" title={template?.title ?? reference} destroyOnHidden data-testid="pipeline-template-viewer">
      {!template ? (
        <Skeleton active />
      ) : (
        <Flex vertical gap={12}>
          <Typography.Text code>{template.reference}</Typography.Text>
          {template.description && <Typography.Paragraph style={{ margin: 0 }}>{template.description}</Typography.Paragraph>}
          <Button icon={<DownloadOutlined />} style={{ alignSelf: 'flex-start' }} onClick={() => downloadTemplate(template)} data-testid="pipeline-template-download">
            {t('pipelines.templates.download')}
          </Button>
          <Typography.Title level={3} className="page-title-5" style={{ margin: 0 }}>
            {t('pipelines.templates.inputs')}
          </Typography.Title>
          <TemplateInputsForm
            template={template}
            values={(typeof template.example === 'object' && template.example !== null ? template.example : {}) as Record<string, unknown>}
            readOnly
            idPrefix="template-view"
          />
          <Typography.Title level={3} className="page-title-5" style={{ margin: 0 }}>
            {t('pipelines.templates.body')}
          </Typography.Title>
          <pre style={{ margin: 0, whiteSpace: 'pre-wrap' }}>{JSON.stringify(template.body, null, 2)}</pre>
        </Flex>
      )}
    </Drawer>
  );
}

/** Asks the name of a copy, then makes it as the installation's draft. */
function CopyTemplateModal({ from, onClose, onCopied }: { from: string; onClose: () => void; onCopied: (reference: string) => void }) {
  const { t } = useTranslation();
  const create = useCreatePipelineTemplate();
  const [name, setName] = useState('');
  const [refusal, setRefusal] = useState<string | null>(null);
  const valid = LOCAL_NAME.test(name);

  const submit = async () => {
    setRefusal(null);
    try {
      const draft = await create.mutateAsync({ name: `local/${name}`, copyFrom: from });
      onCopied(draft.reference);
    } catch (error) {
      setRefusal(refusalText(error, t));
    }
  };

  return (
    <Modal
      open
      title={t('pipelines.templates.copyTitle', { reference: from })}
      okText={t('pipelines.templates.copy')}
      okButtonProps={{ disabled: !valid }}
      confirmLoading={create.isPending}
      onOk={() => void submit()}
      onCancel={onClose}
      destroyOnHidden
    >
      <Form layout="vertical" component={false}>
        <Form.Item
          label={t('pipelines.templates.copyName')}
          htmlFor="pipeline-template-copy-name"
          extra={t('pipelines.templates.copyNameHint')}
          validateStatus={name !== '' && !valid ? 'error' : undefined}
        >
          <Input id="pipeline-template-copy-name" prefix="local/" value={name} onChange={(event) => setName(event.target.value.trim())} />
        </Form.Item>
      </Form>
      {refusal && <Alert type="error" showIcon title={refusal} />}
    </Modal>
  );
}

type JsonBox = 'inputs' | 'body' | 'example';

const pretty = (value: unknown) => JSON.stringify(value ?? {}, null, 2);

function parsed(text: string): { value: unknown; ok: boolean } {
  try {
    return { value: JSON.parse(text) as unknown, ok: true };
  } catch {
    return { value: undefined, ok: false };
  }
}

/** The box of the editor a template problem's pointer is in, or null for one about the whole. */
function boxOf(pointer: string | null | undefined): JsonBox | null {
  const match = /^\/(inputs|body|example)(?:\/|$)/.exec(pointer ?? '');
  return match ? (match[1] as JsonBox) : null;
}

/**
 * A draft edited: its title and description, and its inputs, body and example as JSON, with the
 * form the inputs give drawn live beside them. The server checks it whole when it is saved and
 * says where each problem is. **Try it** resolves a pipeline definition against the draft as last
 * saved, with inputs the author types, and shows the targets it would build — nothing is stored,
 * and the draft still resolves for nobody else.
 */
function TemplateEditor({ reference, onClose }: { reference: string; onClose: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const { data: template } = usePipelineTemplate(reference);
  const update = useUpdatePipelineTemplate();
  const validate = useValidatePipeline();
  const [title, setTitle] = useState('');
  const [description, setDescription] = useState('');
  const [boxes, setBoxes] = useState<Record<JsonBox, string>>({ inputs: '{}', body: '{}', example: '{}' });
  const [problems, setProblems] = useState<DefinitionProblem[]>([]);
  const [tryInputs, setTryInputs] = useState<Record<string, unknown>>({});
  const [tried, setTried] = useState<ValidatePipelineResult | null>(null);
  const [loadedFrom, setLoadedFrom] = useState<string | null>(null);

  useEffect(() => {
    if (template && loadedFrom !== template.reference) {
      setLoadedFrom(template.reference);
      setTitle(template.title);
      setDescription(template.description ?? '');
      setBoxes({ inputs: pretty(template.inputs), body: pretty(template.body), example: pretty(template.example) });
    }
  }, [template, loadedFrom]);

  const { data: status } = usePipelineStatus();
  const { data: fileSchema } = usePipelineSchema(status?.fileSchema);
  const { data: templateSchema } = usePipelineSchema(status?.templateSchema);
  // The body holds the sections a pipeline file has; the inputs are described by the template's own schema.
  const inputsSchema = templateSchema as SchemaNode | undefined;
  const schemas: Record<JsonBox, SchemaNode | undefined> = {
    inputs: inputsSchema && { ...inputsSchema.properties?.inputs, $defs: inputsSchema.$defs },
    body: fileSchema as SchemaNode | undefined,
    example: undefined,
  };

  const inputs = parsed(boxes.inputs);
  const sent = { inputs, body: parsed(boxes.body), example: parsed(boxes.example) };
  const allParse = sent.inputs.ok && sent.body.ok && sent.example.ok;

  const saveDraft = async () => {
    setProblems([]);
    try {
      await update.mutateAsync({
        reference,
        body: {
          title: title.trim(),
          description: description.trim() || null,
          inputs: sent.inputs.value as never,
          body: sent.body.value as never,
          example: sent.example.value as never,
        },
      });
      message.success(t('common.saved'));
    } catch (error) {
      if (error instanceof ApiError && error.status === 422) setProblems(problemsIn(error.problem));
      message.error(refusalText(error, t));
    }
  };

  const tryIt = async () => {
    setTried(null);
    try {
      const document = { version: 1, kind: PIPELINE_KIND, extends: reference, inputs: givenInputs(tryInputs) };
      setTried(await validate.mutateAsync({ document, draft: reference }));
    } catch (error) {
      message.error(refusalText(error, t));
    }
  };

  const problemsAt = (box: JsonBox | null) => problems.filter((problem) => boxOf(problem.pointer) === box);
  // A template is sent as a document, so its problems say where by a pointer; the box shows a text.
  const marksIn = (box: JsonBox) =>
    problemsAt(box).flatMap((problem) => {
      const place = placeInJson(boxes[box], (problem.pointer ?? '').split('/').slice(2));
      return place ? [{ ...place, message: templateProblemText(problem.code, problem.message, t) }] : [];
    });
  const problemList = (list: DefinitionProblem[], testId: string) =>
    list.length > 0 && (
      <Flex vertical data-testid={testId}>
        {list.map((problem, index) => (
          <Typography.Text key={`${problem.code}-${index}`} type="danger">
            {problem.pointer && <Typography.Text code>{problem.pointer}</Typography.Text>} {templateProblemText(problem.code, problem.message, t)}
          </Typography.Text>
        ))}
      </Flex>
    );

  const preview = inputs.ok ? { reference, builtIn: false, inputs: inputs.value, example: sent.example.value } : null;

  return (
    <Drawer
      open
      onClose={onClose}
      size="large"
      title={t('pipelines.templates.editTitle', { reference })}
      destroyOnHidden
      data-testid="pipeline-template-editor"
      extra={
        <Button type="primary" onClick={() => void saveDraft()} loading={update.isPending} disabled={!allParse} data-testid="pipeline-template-save">
          {t('common.save')}
        </Button>
      }
    >
      {!template ? (
        <Skeleton active />
      ) : (
        <Flex vertical gap={12}>
          <Alert type="warning" showIcon title={t('pipelines.templates.everybodyReads')} data-testid="pipeline-template-everybody-reads" />
          {problemList(problemsAt(null), 'pipeline-template-problems')}
          <Form layout="vertical" component={false}>
            <Form.Item label={t('pipelines.templates.titleColumn')} htmlFor="pipeline-template-title" required>
              <Input id="pipeline-template-title" value={title} maxLength={80} onChange={(event) => setTitle(event.target.value)} />
            </Form.Item>
            <Form.Item label={t('pipelines.templates.description')} htmlFor="pipeline-template-description">
              <Input.TextArea
                id="pipeline-template-description"
                value={description}
                maxLength={400}
                autoSize={{ minRows: 2 }}
                onChange={(event) => setDescription(event.target.value)}
              />
            </Form.Item>
            {(['inputs', 'body', 'example'] as const).map((box) => (
              <Form.Item
                key={box}
                label={t(`pipelines.templates.boxes.${box}`)}
                htmlFor={`pipeline-template-${box}`}
                extra={t(`pipelines.templates.boxes.${box}Hint`)}
                validateStatus={!sent[box].ok || problemsAt(box).length > 0 ? 'error' : undefined}
                help={!sent[box].ok ? t('pipelines.templates.notJson') : undefined}
              >
                <Flex vertical gap={4}>
                  <CodeText
                    id={`pipeline-template-${box}`}
                    label={t(`pipelines.templates.boxes.${box}`)}
                    value={boxes[box]}
                    schema={schemas[box]}
                    marks={marksIn(box)}
                    onChange={(text) => setBoxes((all) => ({ ...all, [box]: text }))}
                  />
                  {problemList(problemsAt(box), `pipeline-template-problems-${box}`)}
                </Flex>
              </Form.Item>
            ))}
          </Form>
          <Typography.Title level={3} className="page-title-5" style={{ margin: 0 }}>
            {t('pipelines.templates.preview')}
          </Typography.Title>
          <Typography.Text type="secondary">{t('pipelines.templates.tryHint')}</Typography.Text>
          {preview && (
            <TemplateInputsForm template={preview} values={tryInputs} onChange={setTryInputs} idPrefix="template-try" />
          )}
          <Button onClick={() => void tryIt()} loading={validate.isPending} style={{ alignSelf: 'flex-start' }} data-testid="pipeline-template-try">
            {t('pipelines.templates.tryIt')}
          </Button>
          {tried && <TryResult result={tried} />}
        </Flex>
      )}
    </Drawer>
  );
}

/** What trying a draft gave: the targets it would build, or what is wrong. */
function TryResult({ result }: { result: ValidatePipelineResult }) {
  const { t } = useTranslation();
  if (!result.valid) {
    return (
      <Alert
        type="error"
        showIcon
        data-testid="pipeline-template-tried"
        title={t('pipelines.templates.triedInvalid')}
        description={
          <Flex vertical>
            {result.problems.map((problem, index) => (
              <span key={`${problem.code}-${index}`}>{pipelineErrorText(problem.code, problem.message, t)}</span>
            ))}
          </Flex>
        }
      />
    );
  }
  return (
    <Flex vertical gap={4} data-testid="pipeline-template-tried">
      <Typography.Text type="success">{t('pipelines.templates.triedValid')}</Typography.Text>
      {result.targets.map((target) => (
        <Typography.Text key={target.id} data-testid="pipeline-template-tried-target">
          {t('pipelines.templates.triedTarget', {
            id: target.id,
            thconfig: target.thconfig,
            scale: target.scale ?? '—',
            outputs: target.outputs?.map((output) => output.id).join(', ') ?? t('pipelines.templates.defaultOutputs'),
          })}
        </Typography.Text>
      ))}
    </Flex>
  );
}
