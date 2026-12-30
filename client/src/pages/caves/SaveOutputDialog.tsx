// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Alert, Flex, Input, Modal, Radio, Spin, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router-dom';
import { ApiError } from '../../api/client.ts';
import {
  usePipelineOutputDocument,
  useSavePipelineOutput,
  type PipelineArtefact,
  type PipelineOutputSaved,
} from '../../api/hooks.ts';
import { pipelineRequestErrorText } from '../../components/pipelines/pipelineProblems.ts';
import { uploadReasonKey } from '../../components/uploads/uploadReasons.ts';
import Button from '../../components/Button.tsx';

/** The longest title a document takes. */
const MAX_TITLE = 300;

/** What the server answers a saving with, in the reader's words. */
const OUTCOME_KEYS: Record<string, string> = {
  created: 'pipelines.saveDocument.outcome.created',
  revised: 'pipelines.saveDocument.outcome.revised',
  unchanged: 'pipelines.saveDocument.outcome.unchanged',
};

/** Why the document is private, by the reason the server gives. */
const PRIVATE_KEYS: Record<string, string> = {
  protected: 'pipelines.saveDocument.private',
  readByFewer: 'pipelines.saveDocument.privateReadByFewer',
};

/**
 * Saves one of a build's compiled files as a document of the cave its target feeds.
 *
 * The server says first what it would make: of which cave, under which title, and whether it stays
 * private because of a cave the repository covers. An output saved before is
 * offered as a revision of the same document, which is what a newer drawing of the same map is; a
 * second document is still a choice, never the default.
 */
export default function SaveOutputDialog({ runId, file, onClose }: { runId: string; file: PipelineArtefact; onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const offer = usePipelineOutputDocument(runId, file.id);
  const save = useSavePipelineOutput(runId, file.id);
  const [asNew, setAsNew] = useState(false);
  const [title, setTitle] = useState<string | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  const [saved, setSaved] = useState<PipelineOutputSaved | null>(null);

  const existing = offer.data?.existing ?? null;
  const revising = existing !== null && !asNew;
  const shownTitle = title ?? offer.data?.title ?? '';
  const ready = offer.data !== undefined && (revising ? !existing.sameFile : shownTitle.trim() !== '');

  const submit = async () => {
    setFailure(null);
    try {
      setSaved(
        await save.mutateAsync(revising ? { revisionOf: existing.documentId, title: null } : { title: shownTitle.trim(), revisionOf: null }),
      );
    } catch (error) {
      setFailure(errorText(error));
    }
  };

  // The store's own limits are worded as for an upload: a file saved here answers to the same ones.
  const errorText = (error: unknown) =>
    error instanceof ApiError && error.code?.startsWith('file.')
      ? t(uploadReasonKey(error.code, 'failed', error.status))
      : pipelineRequestErrorText(error, t);

  return (
    <Modal
      open
      title={t('pipelines.saveDocument.title', { file: file.fileName })}
      onCancel={onClose}
      footer={
        saved || offer.isError ? (
          <Button onClick={onClose}>{t('common.close')}</Button>
        ) : (
          <Flex gap={8} justify="end">
            <Button onClick={onClose}>{t('common.cancel')}</Button>
            <Button
              type="primary"
              disabled={!ready}
              loading={save.isPending}
              onClick={() => void submit()}
              data-testid="save-output-confirm"
            >
              {revising ? t('pipelines.saveDocument.addRevision') : t('pipelines.saveDocument.create')}
            </Button>
          </Flex>
        )
      }
      destroyOnHidden
    >
      <Flex vertical gap={12} data-testid="save-output-dialog">
        {offer.isError ? (
          <Alert type="error" showIcon title={errorText(offer.error)} />
        ) : !offer.data ? (
          <Spin />
        ) : saved ? (
          <>
            <Alert
              type="success"
              showIcon
              title={t(OUTCOME_KEYS[saved.outcome] ?? 'pipelines.saveDocument.outcome.created')}
              description={<Link to={`/documents/${saved.documentId}`}>{t('documents.open')}</Link>}
              data-testid="save-output-done"
            />
            {(saved.narrowed || saved.detached) && (
              <Alert type="info" showIcon title={t('pipelines.saveDocument.narrowed')} data-testid="save-output-narrowed" />
            )}
            {saved.attachedElsewhere > 0 && (
              <Alert
                type="warning"
                showIcon
                title={t('pipelines.saveDocument.attachedElsewhere', { count: saved.attachedElsewhere })}
                data-testid="save-output-elsewhere"
              />
            )}
          </>
        ) : (
          <>
            <Typography.Text>
              {t(offer.data.private ? 'pipelines.saveDocument.ofCavePrivate' : 'pipelines.saveDocument.ofCave', { cave: offer.data.caveName })}
            </Typography.Text>
            {existing && (
              <Radio.Group value={asNew ? 'new' : 'revision'} onChange={(event) => setAsNew(event.target.value === 'new')}>
                <Flex vertical gap={4}>
                  <Radio value="revision" data-testid="save-output-revision">
                    {t('pipelines.saveDocument.revisionOf', {
                      title: existing.title,
                      date: new Date(existing.savedAt).toLocaleDateString(i18n.resolvedLanguage),
                    })}
                  </Radio>
                  <Radio value="new" data-testid="save-output-new">
                    {t('pipelines.saveDocument.another')}
                  </Radio>
                </Flex>
              </Radio.Group>
            )}
            {revising && existing.sameFile && (
              <Alert type="info" showIcon title={t('pipelines.saveDocument.sameFile')} data-testid="save-output-same" />
            )}
            {!revising && (
              <Input
                value={shownTitle}
                maxLength={MAX_TITLE}
                onChange={(event) => setTitle(event.target.value)}
                aria-label={t('pipelines.saveDocument.documentTitle')}
                data-testid="save-output-title"
              />
            )}
            {offer.data.private && (
              <Alert type="warning" showIcon title={t(PRIVATE_KEYS[offer.data.privateReason ?? ''] ?? 'pipelines.saveDocument.private')} data-testid="save-output-private" />
            )}
            {failure && <Alert type="error" showIcon title={failure} data-testid="save-output-failure" />}
          </>
        )}
      </Flex>
    </Modal>
  );
}
