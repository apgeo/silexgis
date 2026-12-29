// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useMemo, useState } from 'react';
import { DownloadOutlined } from '@ant-design/icons';
import { Alert, App, Checkbox, Flex, Form, Input, Modal, Radio, Segmented, Select, Switch, Tag, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client.ts';
import { downloadFile } from '../../api/download.ts';
import {
  pipelineDefinitionFileUrl,
  useCave,
  usePipelineLinkOptions,
  usePipelineRuns,
  usePipelineTemplate,
  usePipelineTemplates,
  useSavePipelineProject,
  useSetPipelineTagPublications,
  useValidatePipeline,
  type PipelineProject,
  type PipelineProjectRequest,
} from '../../api/hooks.ts';
import Button from '../../components/Button.tsx';
import DefinitionTextEditor from '../../components/pipelines/DefinitionTextEditor.tsx';
import { useAuth } from '../../auth/auth.tsx';
import TargetsForm, { type TargetErrors, type TargetField } from '../../components/pipelines/TargetsForm.tsx';
import TemplateInputsForm from '../../components/pipelines/TemplateInputsForm.tsx';
import PipelineWebhooksField from '../../components/pipelines/PipelineWebhooksField.tsx';
import { readEndpointLists, writeEndpointLists, type EndpointLists } from '../../components/pipelines/pipelineWebhookSteps.ts';
import {
  DEFAULT_TEMPLATE,
  NEW_LINK_TEMPLATE,
  audienceFromCave,
  audienceOf,
  audienceRequest,
  documentAsYaml,
  documentOf,
  inputOfPointer,
  levelFor,
  outputEntry,
  problemsIn,
  simpleDocument,
  targetFieldOfPointer,
  targetsFieldsOf,
  targetOfFields,
  targetsDocument,
  type AudienceChoice,
  type DefinitionLevel,
  type DefinitionProblem,
  type PipelineDocument,
  type TargetFields,
} from '../../components/pipelines/pipelineDefinition.ts';
import { PIPELINE_FILE_NAME, latestFromFile } from './pipelineFile.ts';
import { hostedCloneAddress, sourceRequest, type LinkSource } from './hostedLink.ts';
import { useDebouncedValue } from '../../hooks/useDebouncedValue.ts';
import { pipelineErrorText, pipelineRequestErrorText } from '../../components/pipelines/pipelineProblems.ts';

interface SourceForm {
  name: string;
  /** The repository's name on the installation's own git server, for a new hosted one. */
  hostedName?: string;
  /** The hosted repository another link already builds, for one attached. */
  hostedExisting?: string;
  repositoryUrl: string;
  branch: string;
  username?: string;
  token?: string;
  clearToken: boolean;
  watching: boolean;
}

const LEVELS: readonly DefinitionLevel[] = ['simple', 'all', 'text'];

const SOURCE_FIELDS: readonly string[] = ['name', 'repositoryUrl', 'branch', 'username', 'token'];

/** The refusals that are about the repository name typed for a new hosted repository, said beside that field. */
const HOSTED_NAME_CODES: readonly string[] = [
  'pipeline_project.repository_name_unavailable',
  'pipeline_project.repository_name_invalid',
];

/** What a template's inputs schema declares, by name; null while the schema is not known. */
function declaredInputs(schema: unknown): Set<string> | null {
  if (typeof schema !== 'object' || schema === null) return null;
  const properties = (schema as Record<string, unknown>).properties;
  return typeof properties === 'object' && properties !== null ? new Set(Object.keys(properties)) : null;
}

/**
 * Links a repository to a cave, or changes a linked repository's settings.
 *
 * Where it is fetched from — address, branch, user name, token — needs the right to change the
 * cave as well as the repository, and is read-only without it. The token a repository is read with
 * is never shown back: the form says whether one is kept, and replaces it only when a new one is
 * typed. Who sees the repository is one of three choices, each saying what it means; it is sent
 * only when it was changed, so a link bound to a club keeps that binding unless somebody moves it.
 *
 * What is built is edited at one of three levels: a template and its inputs, all the settings of
 * the one target, or the text of a pipeline file. Whichever is used, the dialog sends the settings
 * as one document of the pipeline file's format, so nothing it did not show is lost by saving: a
 * document it opened is sent back as it was, with only what was changed in it changed.
 */
export default function RepositoryLinkDialog({
  caveId,
  project,
  localRepositories,
  compilerAvailable = true,
  onClose,
  onSaved,
}: {
  caveId: string;
  project: PipelineProject | null;
  localRepositories: boolean;
  /** Whether this server compiles: the template that keeps the project's own exports is offered first only where it does. */
  compilerAvailable?: boolean;
  onClose: () => void;
  /** The link as the server answered the save: what it said of automatic publishing is in it. */
  onSaved?: (answer: PipelineProject) => void;
}) {
  const { t } = useTranslation();
  const { message, modal } = App.useApp();
  const [form] = Form.useForm<SourceForm>();
  const save = useSavePipelineProject(caveId);
  const validate = useValidatePipeline();
  const { data: cave } = useCave(caveId);
  const { data: linkOptions } = usePipelineLinkOptions(caveId, true);
  const { data: templates } = usePipelineTemplates();
  const { user } = useAuth();
  // While the repository's commits carry a pipeline file, the file says what is built; the
  // settings stay editable, because they apply again if the file is taken away.
  const { data: runs } = usePipelineRuns(project?.id ?? '', project !== null);
  const fromFile = latestFromFile(runs);
  const mayChangeSource = project === null || project.can.editSource;
  // The installation's own git server, where it has one: a new link may have a repository made
  // there or attach one another link builds; a hosted link keeps its repository.
  const gitServer = project === null && linkOptions?.gitServer?.available ? linkOptions.gitServer : null;
  const attachable = gitServer?.attachable ?? [];
  const hostedProject = project?.hosted ?? null;
  // Its own request, sent as the switch is turned: it is about the repository's publications and not
  // about what is built, so it does not wait for the rest of the form to be right.
  const setTags = useSetPipelineTagPublications(caveId, project);
  const [tagPublications, setTagPublications] = useState(hostedProject?.tagPublications ?? false);
  const changeTags = async (on: boolean) => {
    try {
      await setTags.mutateAsync(on);
      setTagPublications(on);
      message.success(t('common.saved'));
    } catch (error) {
      message.error(pipelineRequestErrorText(error, t));
    }
  };
  const [chosenSource, setSource] = useState<LinkSource | null>(null);
  const source: LinkSource = gitServer ? (chosenSource ?? 'hostedNew') : 'external';
  // The proposal follows the link's name until the person types a name of their own. The server
  // proposes it, from the name as typed, so the dialog never offers a name the server would refuse.
  const [hostedNameTouched, setHostedNameTouched] = useState(false);
  const typedName = Form.useWatch('name', form) ?? '';
  const askedName = useDebouncedValue(typedName.trim());
  const { data: proposal, isPlaceholderData: proposalStale } = usePipelineLinkOptions(
    caveId,
    gitServer !== null && source === 'hostedNew' && !hostedNameTouched,
    askedName,
  );
  const proposedName = proposal && !proposalStale ? (proposal.gitServer?.proposedName ?? '') : null;
  useEffect(() => {
    if (proposedName !== null && !hostedNameTouched) form.setFieldValue('hostedName', proposedName);
  }, [form, proposedName, hostedNameTouched]);
  const hostedName = Form.useWatch('hostedName', form);
  const hostedExisting = Form.useWatch('hostedExisting', form);
  const cloneAddress = gitServer
    ? hostedCloneAddress(gitServer.cloneUrlPrefix, source === 'hostedNew' ? hostedName : source === 'hostedExisting' ? hostedExisting : undefined)
    : null;
  // Who the link is shown to and which club's entry covers it decide what other people hold on
  // it, so changing either is a grant, and asks the right to manage the link.
  const mayChangeAudience = project === null || project.can.manage;

  const stored = useMemo(() => documentOf(project?.definition), [project]);
  const [level, setLevel] = useState<DefinitionLevel>(() => levelFor(stored));
  // A new link is offered the template that keeps the project's own exports, where the server has
  // it and can compile — without a compiler nothing is exported, and the first template is the one
  // a repository is most often built from; a link that names one keeps it.
  const [chosenTemplate, setTemplateRef] = useState<string | null>(() => (project ? (stored.extends ?? DEFAULT_TEMPLATE) : null));
  const offeredFirst =
    compilerAvailable && templates?.some((option) => option.reference === NEW_LINK_TEMPLATE && option.state === 'published')
      ? NEW_LINK_TEMPLATE
      : DEFAULT_TEMPLATE;
  const templateRef = chosenTemplate ?? offeredFirst;
  const [inputs, setInputs] = useState<Record<string, unknown>>(() => ({ ...(stored.inputs ?? {}) }));
  const [targets, setTargets] = useState<TargetFields[]>(() =>
    targetsFieldsOf(stored.targets, typeof stored.inputs?.thconfig === 'string' ? stored.inputs.thconfig : 'thconfig'),
  );
  // Members of the stored document that neither form shows are carried as they are. A document
  // that names a template and gives its own targets as well opens on the full settings, which do
  // not show the template: it is carried too, and the inputs with it.
  const [rest] = useState<Record<string, unknown>>(() => {
    const others: Record<string, unknown> = { ...stored };
    const carried = stored.targets !== undefined ? ['version', 'kind', 'targets'] : ['version', 'kind', 'extends', 'inputs', 'targets'];
    for (const member of carried) delete others[member];
    return others;
  });
  // The outside addresses told after a build and after a publication: steps of the stored
  // document that both forms leave alone, so they are edited beside them and written back into it.
  const [endpoints, setEndpoints] = useState<EndpointLists>(() => readEndpointLists(stored));
  const [text, setText] = useState<string>('');
  const [textEdited, setTextEdited] = useState(false);
  const [problems, setProblems] = useState<DefinitionProblem[]>([]);

  const ownAudience: { choice: AudienceChoice; club: string | null } = project
    ? { choice: audienceOf(project.visibility), club: project.cavingGroupId }
    : cave
      ? { choice: audienceOf(audienceFromCave(cave.visibility)), club: cave.cavingGroupId }
      : { choice: 'everyone', club: null };
  const [audience, setAudience] = useState<{ choice: AudienceChoice; club: string | null } | null>(null);
  const shownAudience = audience ?? ownAudience;

  const { data: template } = usePipelineTemplate(level === 'simple' ? templateRef : null);
  const declared = template?.reference === templateRef ? declaredInputs(template.inputs) : null;

  /** The document the two forms describe as they stand. */
  const formDocument = (): PipelineDocument => {
    if (level === 'all') return writeEndpointLists({ ...rest, ...targetsDocument(targets.map(targetOfFields)) }, endpoints);
    // Inputs the chosen template does not declare — carried over from another template — are left out.
    const kept = declared ? Object.fromEntries(Object.entries(inputs).filter(([name]) => declared.has(name))) : inputs;
    const { extends: _template, inputs: _inputs, ...others } = rest;
    return writeEndpointLists({ ...others, ...simpleDocument(templateRef, kept) }, endpoints);
  };

  const changeLevel = (next: DefinitionLevel) => {
    if (next === level) return;
    if (level === 'text' && textEdited) {
      modal.confirm({
        title: t('pipelines.definition.leaveTextTitle'),
        content: t('pipelines.definition.leaveText'),
        onOk: () => {
          setTextEdited(false);
          setLevel(next);
        },
      });
      return;
    }
    if (next === 'text') {
      setText(documentAsYaml(level === 'text' ? stored : formDocument()));
      setTextEdited(false);
      setLevel('text');
      return;
    }
    if (next === 'all' && level === 'simple') {
      modal.confirm({
        title: t('pipelines.definition.toAllTitle'),
        content: t('pipelines.definition.toAll'),
        onOk: async () => {
          // The template's targets, filled with the inputs as they stand, are where the full
          // settings start; the server resolves them, since only it holds every template.
          try {
            const answer = await validate.mutateAsync({ document: formDocument() });
            if (answer.targets.length > 0) {
              setTargets(
                targetsFieldsOf(
                  answer.targets.map((resolved) => {
                    const taken = resolved.outputs?.some((output) => output.fromThconfig != null) ?? false;
                    return {
                      id: resolved.id,
                      thconfig: resolved.thconfig,
                      ...(resolved.scale != null ? { scale: resolved.scale } : {}),
                      // A file of the project's own is written only by its own exports.
                      ...(taken ? { ownExports: true } : {}),
                      ...(resolved.outputs
                        ? {
                            outputs: resolved.outputs.flatMap((output) =>
                              output.export != null
                                ? [outputEntry({ id: output.id, export: output.export })]
                                : output.fromThconfig != null
                                  ? [{ id: output.id, 'from-thconfig': output.fromThconfig }]
                                  : [],
                            ),
                          }
                        : {}),
                    };
                  }),
                ),
              );
            }
          } catch {
            // Nothing resolved: the full settings start from what the form already holds.
          }
          setLevel('all');
        },
      });
      return;
    }
    if (next === 'simple' && level === 'all') {
      modal.confirm({
        title: t('pipelines.definition.toSimpleTitle'),
        content: t('pipelines.definition.toSimple'),
        onOk: () => {
          // Carried over under the names the shipped template's inputs have; the template chosen
          // keeps those it declares.
          const first = targets[0]!;
          const carried: Record<string, unknown> = { ...inputs, thconfig: first.thconfig };
          if (first.scale !== null) carried.scale = first.scale;
          const outputs = first.outputs.filter((row) => row.export !== '' && row.id === row.export).map((row) => row.export);
          if (outputs.length > 0) carried.outputs = outputs;
          setInputs(carried);
          setLevel('simple');
        },
      });
      return;
    }
    setLevel(next);
  };

  const submit = async () => {
    const values = await form.validateFields();
    setProblems([]);
    const body: PipelineProjectRequest = {
      name: values.name.trim(),
      ...sourceRequest(source, values, hostedProject?.name ?? null),
      branch: values.branch.trim(),
      watching: values.watching,
      ...(level === 'text' ? { definitionText: text } : { definition: formDocument() }),
      ...(audience ? audienceRequest(audience.choice, audience.club) : {}),
    };
    try {
      const answer = await save.mutateAsync({ id: project?.id, body });
      message.success(t('common.saved'));
      // What the change did to automatic publishing is said in the answer: switched off, or now
      // running in the caller's name — which then asks what it may do.
      if (answer.autoPublish === 'switchedOff') message.warning(t('pipelines.mode.switchedOff'));
      else if (answer.autoPublish === 'takenOver') message.info(t('pipelines.mode.takenOver'));
      onClose();
      onSaved?.(answer);
    } catch (error) {
      if (error instanceof ApiError && error.code && HOSTED_NAME_CODES.includes(error.code) && source === 'hostedNew') {
        form.setFields([{ name: 'hostedName', errors: [pipelineRequestErrorText(error, t)] }]);
        return;
      }
      if (error instanceof ApiError && error.status === 400) {
        // The server names each field it refused; the same fields carry the sentence here.
        const errors = (error.problem?.errors ?? {}) as Record<string, string[]>;
        const fields = Object.entries(errors)
          .map(([name, messages]) => ({
            name: (name.toLowerCase() === 'hosted.name' ? 'hostedName' : name.charAt(0).toLowerCase() + name.slice(1)) as keyof SourceForm,
            errors: messages,
          }))
          .filter((field) => SOURCE_FIELDS.includes(field.name) || field.name === 'hostedName');
        if (fields.length > 0) {
          form.setFields(fields);
          return;
        }
      }
      if (error instanceof ApiError && error.status === 422 && error.code === 'pipeline.definition_invalid') {
        setProblems(problemsIn(error.problem));
        return;
      }
      message.error(pipelineRequestErrorText(error, t));
    }
  };

  // Each problem goes to the field its pointer names, on the level that shows that field; the
  // rest are listed above the buttons. The text level lists its own, by line.
  const inputErrors: Record<string, string> = {};
  const targetErrors: Record<number, Partial<Record<TargetField, string>>> = {};
  const unplaced: DefinitionProblem[] = [];
  for (const problem of problems) {
    const input = level === 'simple' ? inputOfPointer(problem.pointer) : null;
    const member = level === 'all' ? targetFieldOfPointer(problem.pointer) : null;
    const sentence = pipelineErrorText(problem.code, problem.message, t);
    if (input) inputErrors[input] = sentence;
    else if (member) targetErrors[member.index] = { ...targetErrors[member.index], [member.member]: sentence };
    else if (level !== 'text') unplaced.push(problem);
  }

  const bindable = linkOptions?.cavingGroups ?? [];
  const clubOptions = [
    ...bindable.map((group) => ({ value: group.id, label: group.name })),
    ...(shownAudience.club && !bindable.some((group) => group.id === shownAudience.club)
      ? [{ value: shownAudience.club, label: t('pipelines.audience.currentClub') }]
      : []),
  ];

  // Under automatic publishing, a change made by somebody other than the account it runs as either
  // switches it off or moves it to the caller; which is the server's to decide (whether the caller
  // could publish every target), and the caller's own Publish right is the nearest the page knows.
  const automatic = project !== null && project.publishing.mode !== 'manual' && project.publishing.by != null;
  const autoWarning =
    automatic && project.publishing.by!.id !== user?.profile.sub
      ? t(project.can.publish ? 'pipelines.mode.willTakeOver' : 'pipelines.mode.willSwitchOff', { name: project.publishing.by!.name })
      : null;

  const templateOptions = (templates ?? [])
    .filter((option) => option.state === 'published' || (option.state === 'retired' && option.reference === project?.template))
    // A new link sees first the template it is offered.
    .toSorted((a, b) => (project === null ? Number(b.reference === offeredFirst) - Number(a.reference === offeredFirst) : 0))
    .map((option) => ({
      value: option.reference,
      title: option.title,
      label: (
        <Flex gap={6} align="center" wrap>
          <span>{option.title}</span>
          <Typography.Text type="secondary">{option.reference}</Typography.Text>
          {option.state === 'retired' && <Tag>{t('pipelines.templates.states.retired')}</Tag>}
        </Flex>
      ),
    }));

  return (
    <Modal
      title={project ? t('pipelines.editTitle') : t('pipelines.addTitle')}
      open
      onCancel={onClose}
      onOk={() => void submit()}
      okText={t('common.save')}
      confirmLoading={save.isPending}
      width="min(720px, 95vw)"
      destroyOnHidden
    >
      <Form<SourceForm>
        form={form}
        layout="vertical"
        initialValues={{
          name: project?.name ?? '',
          hostedName: '',
          hostedExisting: linkOptions?.gitServer?.attachable[0]?.name,
          repositoryUrl: project?.repositoryUrl ?? '',
          branch: project?.branch ?? 'main',
          username: project?.username ?? '',
          token: '',
          clearToken: false,
          watching: project?.watching ?? true,
        }}
        data-testid="pipeline-form"
        onValuesChange={(changed: Partial<SourceForm>) => {
          if (changed.hostedName !== undefined) setHostedNameTouched(true);
        }}
      >
        <Form.Item name="name" label={t('pipelines.name')} rules={[{ required: true, whitespace: true }]}>
          <Input maxLength={200} />
        </Form.Item>
        {gitServer && (
          <Form.Item label={t('pipelines.link.source.label')}>
            <Radio.Group value={source} onChange={(event) => setSource(event.target.value as LinkSource)} data-testid="pipeline-source">
              <Flex vertical gap={4}>
                <Radio value="hostedNew" data-testid="pipeline-source-hosted-new">
                  {t('pipelines.link.source.hostedNew')}
                </Radio>
                {attachable.length > 0 && (
                  <Radio value="hostedExisting" data-testid="pipeline-source-hosted-existing">
                    {t('pipelines.link.source.hostedExisting')}
                  </Radio>
                )}
                <Radio value="external" data-testid="pipeline-source-external">
                  {t('pipelines.link.source.external')}
                </Radio>
              </Flex>
            </Radio.Group>
          </Form.Item>
        )}
        {source === 'hostedNew' && (
          <Form.Item
            name="hostedName"
            label={t('pipelines.link.repositoryName')}
            rules={[{ required: true, whitespace: true }]}
            extra={
              <>
                <div>{t('pipelines.link.repositoryNameHelp')}</div>
                <div>{t('pipelines.link.repositoryNamePattern')}</div>
                {cloneAddress && <CloneAddressLine address={cloneAddress} />}
              </>
            }
          >
            <Input maxLength={60} autoComplete="off" style={{ maxWidth: 320 }} data-testid="pipeline-hosted-name" />
          </Form.Item>
        )}
        {source === 'hostedExisting' && (
          <Form.Item
            name="hostedExisting"
            label={t('pipelines.link.existingRepository')}
            rules={[{ required: true }]}
            extra={cloneAddress && <CloneAddressLine address={cloneAddress} />}
          >
            <Select
              options={attachable.map((repository) => ({ value: repository.name, label: repository.name }))}
              style={{ maxWidth: 320 }}
              data-testid="pipeline-hosted-existing"
            />
          </Form.Item>
        )}
        {hostedProject && (
          <Form.Item label={t('pipelines.link.hostedOn')}>
            <Flex vertical gap={2} data-testid="pipeline-hosted-source">
              <Typography.Text strong>{hostedProject.name}</Typography.Text>
              <Typography.Text code copyable={{ text: hostedProject.cloneUrl }}>
                {hostedProject.cloneUrl}
              </Typography.Text>
            </Flex>
          </Form.Item>
        )}
        {!mayChangeSource && (
          <Alert type="info" showIcon style={{ marginBottom: 12 }} title={t('pipelines.rights.sourceLocked')} data-testid="pipeline-source-locked" />
        )}
        {source === 'external' && !hostedProject && (
          <Form.Item
            name="repositoryUrl"
            label={t('pipelines.repositoryUrl')}
            extra={
              <>
                {localRepositories ? t('pipelines.repositoryUrlHintLocal') : t('pipelines.repositoryUrlHint')}
                {project && <div>{t('pipelines.rights.addressNeedsToken')}</div>}
              </>
            }
            rules={[{ required: true, whitespace: true }]}
          >
            <Input placeholder="https://git.example.org/club/cave.git" disabled={!mayChangeSource} />
          </Form.Item>
        )}
        <Form.Item name="branch" label={t('pipelines.branch')} rules={[{ required: true, whitespace: true }]}>
          <Input disabled={!mayChangeSource} style={{ maxWidth: 260 }} />
        </Form.Item>
        {source === 'external' && !hostedProject && (
          <Flex gap={12} wrap>
            <Form.Item name="username" label={t('pipelines.username')} style={{ flex: 1, minWidth: 160 }}>
              <Input autoComplete="off" disabled={!mayChangeSource} />
            </Form.Item>
            <Form.Item
              name="token"
              label={t('pipelines.token')}
              extra={project?.hasToken ? t('pipelines.tokenKept') : t('pipelines.tokenHint')}
              style={{ flex: 2, minWidth: 220 }}
            >
              <Input.Password autoComplete="new-password" disabled={!mayChangeSource} />
            </Form.Item>
          </Flex>
        )}
        {project?.hasToken && !hostedProject && (
          <Form.Item name="clearToken" valuePropName="checked">
            <Checkbox disabled={!mayChangeSource}>{t('pipelines.clearToken')}</Checkbox>
          </Form.Item>
        )}
        <Form.Item name="watching" valuePropName="checked" label={t('pipelines.watching')} extra={t('pipelines.watchingHint')}>
          <Switch />
        </Form.Item>
        {hostedProject && mayChangeSource && (
          // Who may push the link's branch. Only SilexGIS pushing it means changes arrive through an
          // approval made here, which this installation cannot do yet: shown so the choice is known,
          // and not offered.
          <Form.Item
            label={t('pipelines.link.protectBranch')}
            extra={t('pipelines.link.protectBranchLater')}
            data-testid="pipeline-protect-branch"
          >
            <Switch checked={hostedProject.protectBranch} disabled aria-label={t('pipelines.link.protectBranch')} />
          </Form.Item>
        )}
        {hostedProject && mayChangeSource && (
          <Form.Item
            label={t('pipelines.link.tagPublications')}
            extra={t('pipelines.link.tagPublicationsHelp')}
            data-testid="pipeline-tag-publications"
          >
            <Switch
              checked={tagPublications}
              loading={setTags.isPending}
              onChange={(on) => void changeTags(on)}
              aria-label={t('pipelines.link.tagPublications')}
            />
          </Form.Item>
        )}
      </Form>

      <Flex vertical gap={6} style={{ marginBottom: 16 }} data-testid="pipeline-audience">
        <Typography.Text strong id="pipeline-audience-title">
          {t('pipelines.audience.title')}
        </Typography.Text>
        {!mayChangeAudience && (
          <Typography.Text type="secondary" data-testid="pipeline-audience-locked">
            {t('pipelines.rights.audienceLocked')}
          </Typography.Text>
        )}
        {mayChangeAudience && project?.audienceWiderThanCave && audience === null && cave && (
          <Alert
            type="warning"
            showIcon
            title={t('pipelines.audience.widerThanCave')}
            action={
              <Button
                size="small"
                onClick={() => setAudience({ choice: audienceOf(audienceFromCave(cave.visibility)), club: cave.cavingGroupId })}
                data-testid="pipeline-audience-use-cave"
              >
                {t('pipelines.audience.useCaves')}
              </Button>
            }
          />
        )}
        <Radio.Group
          aria-labelledby="pipeline-audience-title"
          value={shownAudience.choice}
          onChange={(event) => {
            const choice = event.target.value as AudienceChoice;
            const club =
              choice === 'club' ? (shownAudience.club ?? clubOptions[0]?.value ?? null) : choice === 'private' ? null : shownAudience.club;
            setAudience({ choice, club });
          }}
        >
          <Flex vertical gap={6}>
            <Radio value="private" disabled={!mayChangeAudience} data-testid="pipeline-audience-private">
              {t('pipelines.audience.private')}
              <Typography.Text type="secondary" style={{ display: 'block' }}>
                {t('pipelines.audience.privateHint')}
              </Typography.Text>
            </Radio>
            <Radio value="club" disabled={!mayChangeAudience || clubOptions.length === 0} data-testid="pipeline-audience-club">
              {t('pipelines.audience.club')}
              <Typography.Text type="secondary" style={{ display: 'block' }}>
                {t('pipelines.audience.clubHint')}
              </Typography.Text>
            </Radio>
            {shownAudience.choice === 'club' && (
              <Select
                aria-label={t('pipelines.audience.clubLabel')}
                disabled={!mayChangeAudience}
                value={shownAudience.club ?? undefined}
                options={clubOptions}
                style={{ maxWidth: 320, marginInlineStart: 24 }}
                onChange={(club: string) => setAudience({ choice: 'club', club })}
              />
            )}
            <Radio value="everyone" disabled={!mayChangeAudience} data-testid="pipeline-audience-everyone">
              {t('pipelines.audience.everyone')}
              <Typography.Text type="secondary" style={{ display: 'block' }}>
                {t('pipelines.audience.everyoneHint')}
              </Typography.Text>
            </Radio>
          </Flex>
        </Radio.Group>
      </Flex>

      <Flex vertical gap={8} data-testid="pipeline-definition">
        <Flex justify="space-between" align="center" gap={8} wrap>
          <Typography.Text strong>{t('pipelines.definition.title')}</Typography.Text>
          {project && (
            <Button
              size="small"
              icon={<DownloadOutlined />}
              onClick={() => void downloadFile(pipelineDefinitionFileUrl(project.id)).catch(() => message.error(t('pipelines.definition.copyFailed')))}
              data-testid="pipeline-copy-as-file"
            >
              {t('pipelines.definition.copyAsFile')}
            </Button>
          )}
        </Flex>
        {fromFile && (
          <Alert
            type="info"
            showIcon
            title={t('pipelines.fieldUnusedWithFile', { file: PIPELINE_FILE_NAME })}
            data-testid="pipeline-definition-unused"
          />
        )}
        <Segmented<DefinitionLevel>
          value={level}
          onChange={changeLevel}
          options={LEVELS.map((value) => ({ value, label: t(`pipelines.definition.levels.${value}`) }))}
          data-testid="pipeline-definition-level"
        />
        {level === 'simple' && (
          <Flex vertical gap={8}>
            <Form layout="vertical" component={false}>
              <Form.Item label={t('pipelines.definition.template')} htmlFor="pipeline-template" style={{ marginBottom: 8 }}>
                <Select
                  id="pipeline-template"
                  value={templateRef}
                  options={templateOptions}
                  optionLabelProp="title"
                  onChange={(next: string) => setTemplateRef(next)}
                  data-testid="pipeline-template"
                />
              </Form.Item>
            </Form>
            {template && template.reference === templateRef && (
              <TemplateInputsForm template={template} values={inputs} onChange={setInputs} errors={inputErrors} />
            )}
          </Flex>
        )}
        {level === 'all' && <TargetsForm targets={targets} onChange={setTargets} errors={targetErrors as TargetErrors} />}
        {level === 'text' && (
          <DefinitionTextEditor
            value={text}
            onChange={(next) => {
              setText(next);
              setTextEdited(true);
            }}
            problems={problems}
          />
        )}
        {project && level !== 'text' && (
          <Form layout="vertical" component={false}>
            <PipelineWebhooksField projectId={project.id} value={endpoints} onChange={setEndpoints} />
          </Form>
        )}
        {autoWarning && <Alert type="warning" showIcon title={autoWarning} data-testid="pipeline-auto-publish-warning" />}
        {unplaced.length > 0 && (
          <Alert
            type="error"
            showIcon
            data-testid="pipeline-definition-problems"
            title={t('pipelines.definition.problems')}
            description={
              <Flex vertical>
                {unplaced.map((problem, index) => (
                  <span key={`${problem.code}-${index}`}>{pipelineErrorText(problem.code, problem.message, t)}</span>
                ))}
              </Flex>
            }
          />
        )}
      </Flex>
    </Modal>
  );
}

/** The exact address the repository will be cloned from, as the server will give it once the link is saved. */
function CloneAddressLine({ address }: { address: string }) {
  const { t } = useTranslation();
  return (
    <div data-testid="pipeline-hosted-clone-address">
      {t('pipelines.link.cloneAddressWillBe')} <Typography.Text code>{address}</Typography.Text>
    </div>
  );
}
