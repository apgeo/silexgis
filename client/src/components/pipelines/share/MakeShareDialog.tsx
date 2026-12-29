// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Alert, App, Checkbox, DatePicker, Flex, Form, Input, Modal, Radio, Select, Spin, Typography } from 'antd';
import dayjs, { type Dayjs } from 'dayjs';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../../api/client.ts';
import type { PipelineProject } from '../../../api/hooks.ts';
import {
  useChangePipelineShare,
  useMakePipelineShare,
  usePipelineShareOptions,
  CONFIRMABLE_SHARE_STATES,
  type PipelineShare,
  type PipelineShareOption,
} from '../../../api/hooks/pipelineShares.ts';
import { pipelineRequestErrorText } from '../pipelineProblems.ts';

interface MakeShareDialogProps {
  caveId: string;
  project: PipelineProject;
  /** The share to change and confirm again; absent to make a new one. */
  share?: PipelineShare;
  /** Called with the new share's address once one is made. */
  onMade?: (address: string | null | undefined) => void;
  onClose: () => void;
}

/** Refusals that say the protected caves, or the version, are not what the dialog showed. */
const PROTECTION_MOVED: ReadonlySet<string | undefined> = new Set([
  'pipeline_share.cave_protected',
  'pipeline_share.protected_caves_changed',
  'pipeline_share.version_not_available',
]);

const optionKey = (targetId: string, outputId: string) => `${targetId}/${outputId}`;

/**
 * Making a public share of a repository's published files, or changing one and confirming it again.
 *
 * The six sentences are always shown and both boxes must be ticked: the first says the person read
 * what cannot be undone, the second is the one check the server cannot make — that the drawings show
 * no other cave whose location is protected — and names the caves the server says the repository
 * covers now. Those caves go back with the request, so a repository bound to another cave while the
 * dialog was open is refused and the dialog asks again rather than sharing over caves nobody named.
 *
 * Files of a cave whose location is protected add a step of their own: what sharing them gives
 * away, said over those caves by name, and a third box that is ticked for exactly the caves it names.
 * A tick given for one set of caves does not count for another, so choosing another version, or a
 * cave becoming protected while the dialog is open, asks again.
 *
 * Files made while the repository was linked to a cave it is not linked to now may show that cave: it
 * is named above the boxes and in the second one, and goes back with the request like the others.
 *
 * Whether the share follows the newest version or keeps one is chosen when it is made and only shown
 * afterwards.
 */
export default function MakeShareDialog({ caveId, project, share, onMade, onClose }: MakeShareDialogProps) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const [keeps, setKeeps] = useState(Boolean(share?.version));
  const [version, setVersion] = useState<number | null>(share?.version?.publication ?? null);
  const publication = keeps ? version : null;
  const options = usePipelineShareOptions(project.id, true, publication);
  const make = useMakePipelineShare(caveId, project.id);
  const change = useChangePipelineShare(caveId, project.id);
  const [title, setTitle] = useState(share?.title ?? '');
  const [text, setText] = useState(share?.text ?? '');
  const [expiresAt, setExpiresAt] = useState<Dayjs | null>(share?.expiresAt ? dayjs(share.expiresAt) : null);
  const [picked, setPicked] = useState<string[]>(share ? share.items.map((i) => optionKey(i.targetId, i.outputId)) : []);
  const [understood, setUnderstood] = useState(false);
  /** The caves the second box was ticked for, as one key; null while it is not ticked. */
  const [checkedFor, setCheckedFor] = useState<string | null>(null);
  /** The protected caves the third box was ticked for, as one key; null while it is not ticked. */
  const [confirmed, setConfirmed] = useState<string | null>(null);
  const pending = make.isPending || change.isPending;

  const outputs = options.data?.outputs ?? [];
  const caves = options.data?.coveredCaves ?? [];
  const heldCaves = options.data?.heldCaves ?? [];
  const shown = [...caves, ...heldCaves];
  const shownKey = shown.map((c) => c.id).join();
  const checked = checkedFor === shownKey;
  const protectedCaves = options.data?.protectedCaves ?? [];
  const protectedKey = protectedCaves.map((c) => c.id).join();
  const protectedNames = protectedCaves.map((c) => c.name).join(', ');
  const versions = options.data?.versions ?? [];
  const maxDays = options.data?.maxLifetimeDays ?? null;
  const available = new Set(outputs.map((o) => optionKey(o.targetId, o.outputId)));
  const chosen = picked.filter((key) => available.has(key));
  const ready =
    !pending &&
    options.isSuccess &&
    !options.isPlaceholderData &&
    (!keeps || version !== null) &&
    title.trim() !== '' &&
    chosen.length > 0 &&
    understood &&
    checked &&
    (protectedCaves.length === 0 || confirmed === protectedKey);

  const submit = async () => {
    const kept = new Map((share?.items ?? []).map((i) => [optionKey(i.targetId, i.outputId), i]));
    const body = {
      title: title.trim(),
      text: text.trim() === '' ? null : text,
      expiresAt: expiresAt ? expiresAt.endOf('day').toISOString() : null,
      items: chosen.map((key) => {
        const [target, output] = key.split('/') as [string, string];
        const before = kept.get(key);
        return { target, output, label: before?.label ?? null, slug: before?.slug ?? null };
      }),
      understood,
      checked,
      coveredCaves: caves.map((c) => c.id),
      publication,
      ...(protectedCaves.length > 0 && { protectedCaves: protectedCaves.map((c) => c.id) }),
      ...(heldCaves.length > 0 && { heldCaves: heldCaves.map((c) => c.id) }),
    };
    try {
      if (share) {
        await change.mutateAsync({ shareId: share.id, body });
        message.success(t('pipelines.share.changed'));
      } else {
        const made = await make.mutateAsync(body);
        message.success(t('pipelines.share.made'));
        onMade?.(made.address);
      }
      onClose();
    } catch (error) {
      // The caves changed while the dialog was open: what the second box named is no longer true,
      // so the box is cleared and asked again over the caves as they are now.
      if (error instanceof ApiError && error.code === 'pipeline_share.caves_changed') {
        setCheckedFor(null);
        void options.refetch();
      } else if (error instanceof ApiError && PROTECTION_MOVED.has(error.code)) {
        setConfirmed(null);
        void options.refetch();
      }
      message.error(pipelineRequestErrorText(error, t));

      // Somebody else changed or opened it meanwhile: what this dialog was opened with is no longer
      // the share, and the list behind it is read again.
      if (error instanceof ApiError && error.code === 'pipeline_share.changed_since_seen') {
        onClose();
      }
    }
  };

  const versionText = (n: number, publishedAt: string) =>
    t('pipelines.share.versionOption', { n, date: new Date(publishedAt).toLocaleDateString(i18n.language) });

  const label = (option: PipelineShareOption) =>
    `${option.targetId} / ${option.outputId} — ${option.fileName} (${t('pipelines.share.releaseOf', { n: option.latestReleaseNumber })})`;

  return (
    <Modal
      open
      width={640}
      title={t(share ? (CONFIRMABLE_SHARE_STATES.has(share.state) ? 'pipelines.share.confirmTitle' : 'pipelines.share.editTitle') : 'pipelines.share.makeTitle')}
      okText={t(share ? 'pipelines.share.saveChange' : 'pipelines.share.save')}
      okButtonProps={{ disabled: !ready, 'data-testid': 'make-share-save' } as never}
      confirmLoading={pending}
      onOk={() => void submit()}
      onCancel={onClose}
      destroyOnHidden
      data-testid="make-share-dialog"
    >
      {options.isPending ? (
        <Spin />
      ) : options.isError ? (
        <Alert type="error" showIcon title={pipelineRequestErrorText(options.error, t) || t('pipelines.share.optionsFailed')} />
      ) : (
        <Flex vertical gap={12}>
          <Form layout="vertical" component="div">
            <Form.Item label={t('pipelines.share.fieldTitle')} required>
              <Input value={title} maxLength={200} onChange={(e) => setTitle(e.target.value)} data-testid="make-share-title" />
            </Form.Item>
            <Form.Item label={t('pipelines.share.fieldText')}>
              <Input.TextArea value={text} maxLength={2000} rows={3} onChange={(e) => setText(e.target.value)} data-testid="make-share-text" />
            </Form.Item>
            <Form.Item
              label={t('pipelines.share.fieldExpires')}
              extra={maxDays ? t('pipelines.share.fieldExpiresMax', { days: maxDays }) : undefined}
            >
              <DatePicker
                value={expiresAt}
                onChange={setExpiresAt}
                allowClear={!maxDays}
                placeholder={maxDays ? undefined : t('pipelines.share.fieldExpiresNone')}
                disabledDate={(day) => day.isBefore(dayjs(), 'day') || (maxDays !== null && day.isAfter(dayjs().add(maxDays, 'day'), 'day'))}
                data-testid="make-share-expires"
              />
            </Form.Item>
            <Form.Item label={t('pipelines.share.fieldVersion')} extra={t('pipelines.share.versionStays')}>
              <Flex vertical gap={8}>
                <Radio.Group
                  value={keeps}
                  disabled={Boolean(share)}
                  onChange={(e) => setKeeps(e.target.value as boolean)}
                  data-testid="make-share-version"
                >
                  <Flex vertical gap={4}>
                    <Radio value={false}>{t('pipelines.share.versionNewest')}</Radio>
                    <Radio value>{t('pipelines.share.versionFixed')}</Radio>
                  </Flex>
                </Radio.Group>
                {keeps && share?.version && (
                  <Typography.Text data-testid="make-share-version-kept">
                    {versionText(share.version.releaseNumber, share.version.publishedAt)}
                  </Typography.Text>
                )}
                {keeps && !share && (
                  <Select
                    value={version}
                    onChange={setVersion}
                    placeholder={t('pipelines.share.versionPick')}
                    aria-label={t('pipelines.share.versionPick')}
                    notFoundContent={t('pipelines.share.versionNone')}
                    options={versions.map((v) => ({ value: v.publication, label: versionText(v.releaseNumber, v.publishedAt) }))}
                    data-testid="make-share-version-pick"
                  />
                )}
              </Flex>
            </Form.Item>
            <Form.Item label={t('pipelines.share.fieldFiles')} required>
              {outputs.length === 0 ? (
                <Typography.Text type="secondary" data-testid="make-share-nothing">
                  {t('pipelines.share.nothingPublished')}
                </Typography.Text>
              ) : (
                <Checkbox.Group value={chosen} onChange={(values) => setPicked(values as string[])} data-testid="make-share-files">
                  <Flex vertical gap={4}>
                    {outputs.map((option) => (
                      <Checkbox key={optionKey(option.targetId, option.outputId)} value={optionKey(option.targetId, option.outputId)}>
                        {label(option)}
                      </Checkbox>
                    ))}
                  </Flex>
                </Checkbox.Group>
              )}
            </Form.Item>
          </Form>
          <Flex vertical gap={4} data-testid="make-share-warnings">
            {(keeps
              ? (['anybody', 'copies', 'fixed', 'lookedFixed', 'address', 'closes'] as const)
              : (['anybody', 'copies', 'latest', 'looked', 'address', 'closes'] as const)
            ).map((sentence) => (
              <Typography.Paragraph key={sentence} style={{ margin: 0 }}>
                {t(`pipelines.share.warn.${sentence}`)}
              </Typography.Paragraph>
            ))}
            {caves.length > 1 && <Alert type="warning" showIcon title={t('pipelines.share.severalCaves')} />}
            {heldCaves.length > 0 && (
              <Alert
                type="warning"
                showIcon
                data-testid="make-share-held"
                title={t('pipelines.share.heldCaves', {
                  caves: heldCaves.map((c) => c.name).join(', '),
                  interpolation: { escapeValue: false },
                })}
              />
            )}
          </Flex>
          <span data-testid="make-share-understood">
            <Checkbox checked={understood} onChange={(e) => setUnderstood(e.target.checked)}>
              {t('pipelines.share.understood')}
            </Checkbox>
          </span>
          <span data-testid="make-share-checked">
            <Checkbox checked={checked} onChange={(e) => setCheckedFor(e.target.checked ? shownKey : null)}>
              {t('pipelines.share.checked', {
                caves: shown.map((c) => c.name).join(', '),
                interpolation: { escapeValue: false },
              })}
            </Checkbox>
          </span>
          {protectedCaves.length > 0 && (
            <Alert
              type="error"
              showIcon
              data-testid="make-share-protected"
              title={t('pipelines.share.protected.title', { caves: protectedNames, interpolation: { escapeValue: false } })}
              description={
                <Flex vertical gap={8}>
                  <span>{t('pipelines.share.protected.where')}</span>
                  <span>{t('pipelines.share.protected.forever')}</span>
                  <span>{t('pipelines.share.protected.yours')}</span>
                  <span data-testid="make-share-protected-confirm">
                    <Checkbox checked={confirmed === protectedKey} onChange={(e) => setConfirmed(e.target.checked ? protectedKey : null)}>
                      {t('pipelines.share.protected.confirm', { caves: protectedNames, interpolation: { escapeValue: false } })}
                    </Checkbox>
                  </span>
                </Flex>
              }
            />
          )}
          <Typography.Text type="secondary">{t('pipelines.share.waits')}</Typography.Text>
        </Flex>
      )}
    </Modal>
  );
}
