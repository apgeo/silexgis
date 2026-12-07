// SPDX-License-Identifier: AGPL-3.0-or-later
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  CheckCircleTwoTone, CloseCircleTwoTone, FolderOpenOutlined, InboxOutlined,
  MinusCircleTwoTone, ReloadOutlined, StopOutlined,
} from '@ant-design/icons';
import {
  Alert, App, Checkbox, Drawer, Flex, Form, Input, Progress, Space, Tag, Typography,
  Upload, theme,
} from 'antd';
import Button from '../Button.tsx';
import { useIsMobile } from '../../hooks/useIsMobile.ts';
import { useTranslation } from 'react-i18next';
import { useQueryClient } from '@tanstack/react-query';
import { useFileConfig, useOpenUploadBatch, useCloseUploadBatch } from '../../api/hooks.ts';
import { formatSize } from '../attachments/fileFormat.ts';
import List from '../List.tsx';
import type { UploadItem } from './uploadPlan.ts';
import { uploadReasonKey } from './uploadReasons.ts';
import { useDuplicatePrompt } from './useDuplicatePrompt.ts';
import { useUploadQueue } from './useUploadQueue.ts';
import type { UploadTarget } from './uploadTransport.ts';

export interface UploadDrawerProps {
  open: boolean;
  onClose: () => void;
  /** The shelf everything is aimed at, when the drop names one. */
  cabinetId?: string;
  /** Shown so somebody can see where their files are about to go. */
  cabinetName?: string;
  /** The keys this shelf expects, so the checklist is visible before anything is uploaded. */
  requiredMetadataKeys?: readonly string[];
  /** The object to attach to, when the drop was started from one. */
  attach?: { entityType: string; entityId: string; role?: string };
  /** Called once the drop has finished and something actually landed. */
  onUploaded?: () => void;
}

/**
 * A drop: files or a whole folder, sent a few at a time, with a row per file saying what
 * became of it.
 *
 * <p>
 * The three things this exists to fix, in order of how often they bite: uploading is one drop
 * rather than one dialog per file; a folder keeps its structure instead of being flattened;
 * and a failure names the file it happened to, so twelve failures out of four hundred are
 * twelve things somebody can look at rather than a number.
 * </p>
 * <p>
 * The limits are shown before anything is chosen — size cap, accepted types, room left. A
 * quota discovered at the end of a 400 MB transfer is the same as no warning at all.
 * </p>
 */
export default function UploadDrawer({
  open,
  onClose,
  cabinetId,
  cabinetName,
  requiredMetadataKeys,
  attach,
  onUploaded,
}: UploadDrawerProps) {
  const { t } = useTranslation();
  const { modal, message } = App.useApp();
  const isMobile = useIsMobile();
  // A notice left over from what was done before — "Saved", "Filed" — sits over the drawer's own
  // title while the drawer is the thing being looked at; it is taken down as the drawer opens.
  useEffect(() => {
    if (open) {
      message.destroy();
    }
  }, [open, message]);
  const queryClient = useQueryClient();
  const { data: config } = useFileConfig();
  const openBatch = useOpenUploadBatch();
  const closeBatch = useCloseUploadBatch();

  const [label, setLabel] = useState('');
  const [tagName, setTagName] = useState('');
  const [expandArchives, setExpandArchives] = useState(true);
  const [batchId, setBatchId] = useState<string>();

  // Held in a ref as well: the queue's target function is called from the upload loop, which
  // does not re-read React state.
  const batchRef = useRef<string | undefined>(undefined);
  batchRef.current = batchId;

  const limits = useMemo(
    () => ({
      chunkBytes: config?.chunkBytes ?? 8 * 1024 * 1024,
      resumableThresholdBytes: config?.resumableThresholdBytes ?? 0,
    }),
    [config],
  );

  const askAboutDuplicate = useDuplicatePrompt();
  const queue = useUploadQueue(
    limits,
    (item: UploadItem): UploadTarget => ({
      cabinetId,
      relativePath: item.relativePath,
      attachEntityType: attach?.entityType,
      attachEntityId: attach?.entityId,
      attachRole: attach?.role,
      batchId: batchRef.current,
      expandArchive: expandArchives && item.file.name.toLowerCase().endsWith('.zip'),
    }),
    {
      onDuplicate: (documentId, fileName) => askAboutDuplicate({ fileName, documentId }),
    },
  );

  const { summary, items, add, retryFailed, clear } = queue;

  // The opening request itself, shared by every file that arrives while it is on its way.
  const openingRef = useRef<Promise<void> | undefined>(undefined);

  // A drop is opened lazily, on the first file: opening one for a drawer somebody closed
  // without uploading anything would leave an empty record behind every time. The upload
  // control hands over every file of a multi-file drop in the same tick, so the request is
  // remembered while it is in flight — waiting for its answer before remembering it would let
  // each file of the drop open a batch of its own.
  const ensureBatch = () => {
    if (batchRef.current) {
      return Promise.resolve();
    }

    openingRef.current ??= openBatch
      .mutateAsync({
        label: label.trim() || null,
        cabinetId: cabinetId ?? null,
        tagName: tagName.trim() || null,
      })
      .then(
        (created) => {
          batchRef.current = created.id;
          setBatchId(created.id);
        },
        () => {
          // A drop that could not be opened is not a reason to refuse the upload: the files
          // land exactly as they would have, they simply carry no batch reference.
        },
      );
    return openingRef.current;
  };

  const invalidateLanded = useCallback(() => {
    void queryClient.invalidateQueries({ queryKey: ['cabinets'] });
    void queryClient.invalidateQueries({ queryKey: ['documents'] });
    void queryClient.invalidateQueries({ queryKey: ['attachments'] });
    void queryClient.invalidateQueries({ queryKey: ['upload-batches'] });
    void queryClient.invalidateQueries({ queryKey: ['file-config'] });
    onUploaded?.();
  }, [queryClient, onUploaded]);

  // Everything the archive touched — the tree, its listings, the inbox — is stale once
  // anything lands.
  useEffect(() => {
    if (!summary.running && summary.stored > 0) {
      invalidateLanded();
    }
    // Deliberately keyed on the finished-ness rather than on every progress tick, so a drop
    // of four hundred files does not invalidate the tree four hundred times.
  }, [summary.running, summary.stored, invalidateLanded]);

  const finish = () => {
    if (batchRef.current) {
      void closeBatch.mutateAsync(batchRef.current).catch(() => undefined);
    }
    // Stopped part-way, what did land is still news to the lists behind the drawer — and the
    // effect above will not see it, because the list it reads is about to be emptied.
    if (summary.running && summary.stored > 0) {
      invalidateLanded();
    }
    batchRef.current = undefined;
    openingRef.current = undefined;
    setBatchId(undefined);
    clear();
    setLabel('');
    setTagName('');
    onClose();
  };

  // Closing while files are still going stops them, so it is asked rather than done on a
  // stray Escape or a click beside the drawer; the answer says what is kept and what is not.
  const close = () => {
    if (!summary.running) {
      finish();
      return;
    }

    modal.confirm({
      title: t('uploads.stopTitle'),
      content: t('uploads.stopContent', {
        stored: summary.stored,
        total: summary.total,
        rest: summary.total - summary.stored - summary.skipped - summary.failed,
      }),
      okText: t('uploads.stopConfirm'),
      okButtonProps: { danger: true },
      cancelText: t('uploads.keepGoing'),
      onOk: finish,
    });
  };

  const accept = async (file: File) => {
    await ensureBatch();
    add([file]);
    // False keeps antd from doing an upload of its own: the queue owns the transfer.
    return false as const;
  };

  // Close is a plain button: the drawer's own cross sits beside it, and a primary one read as a
  // second, weightier action rather than the same one.
  const controls = (
    <Space>
      {summary.running && (
        <Button icon={<StopOutlined />} danger onClick={close} data-testid="upload-stop">
          {t('uploads.stop')}
        </Button>
      )}
      {summary.failed > 0 && (
        <Button icon={<ReloadOutlined />} onClick={retryFailed} disabled={summary.running}>
          {t('uploads.retryFailed', { count: summary.failed })}
        </Button>
      )}
      {/* Named for a test as well as for a person: the drawer draws a close control of
          its own, and two buttons with the same label are two things a spec cannot tell
          apart. */}
      <Button
        onClick={finish}
        disabled={summary.running}
        data-testid="upload-done"
      >
        {t('common.close')}
      </Button>
    </Space>
  );

  return (
    <Drawer
      open={open}
      onClose={close}
      size="large"
      destroyOnHidden
      title={cabinetName ? t('uploads.titleInto', { cabinet: cabinetName }) : t('uploads.title')}
      // On a phone the title and three buttons do not fit on one line; the buttons go under it.
      extra={isMobile ? undefined : controls}
    >
      {isMobile && (
        <Flex justify="flex-end" style={{ marginBottom: 12 }}>
          {controls}
        </Flex>
      )}

      {config && (
        <Alert
          type="info"
          showIcon
          style={{ marginBottom: 12 }}
          title={t('uploads.limitsTitle')}
          description={
            <Space orientation="vertical" size={2}>
              <span>{t('uploads.limitMaxSize', { size: formatSize(config.maxUploadBytes) })}</span>
              {config.remainingBytes !== null && config.remainingBytes !== undefined && (
                <span>{t('uploads.limitRemaining', { size: formatSize(config.remainingBytes) })}</span>
              )}
              <span>
                {config.acceptedExtensions.length > 0
                  ? t('uploads.limitAccepted', { types: config.acceptedExtensions.join(', ') })
                  : t('uploads.limitAcceptsAnything')}
              </span>
              {config.refusedExtensions.length > 0 && (
                <span>{t('uploads.limitRefused', { types: config.refusedExtensions.join(', ') })}</span>
              )}
            </Space>
          }
        />
      )}

      {requiredMetadataKeys && requiredMetadataKeys.length > 0 && (
        <Alert
          type="warning"
          showIcon
          style={{ marginBottom: 12 }}
          title={t('uploads.expectsMetadata')}
          description={
            <Space wrap size={4}>
              {requiredMetadataKeys.map((key) => (
                <Tag key={key}>{key}</Tag>
              ))}
            </Space>
          }
        />
      )}

      <Form layout="vertical" size="small" disabled={Boolean(batchId)}>
        <Form.Item label={t('uploads.label')} help={t('uploads.labelHint')}>
          <Input value={label} onChange={(e) => setLabel(e.target.value)} maxLength={200} />
        </Form.Item>
        <Form.Item label={t('uploads.tag')} help={t('uploads.tagHint')}>
          <Input value={tagName} onChange={(e) => setTagName(e.target.value)} maxLength={100} />
        </Form.Item>
      </Form>

      <Checkbox
        checked={expandArchives}
        onChange={(e) => setExpandArchives(e.target.checked)}
        style={{ marginBottom: 12 }}
      >
        {t('uploads.expandArchives')}
      </Checkbox>

      {/* On a phone the two stack: side by side, the drop zone's words wrap a letter at a time. */}
      <Flex vertical={isMobile} gap={8} style={{ marginBottom: 12 }}>
        {/* Two zones rather than one with a switch: a browser cannot offer files and folders
            from the same control, and hiding that behind a toggle makes the folder case
            undiscoverable — which is the case a club handing over its archive needs. */}
        {/* The identifiers sit on wrappers rather than on the upload components: those do not
            forward unknown props to their element, and a spec reaching for a file input without
            one has previously posted a batch of photographs to an entirely different endpoint. */}
        <div data-testid="upload-files" style={{ flex: 1 }}>
          <Upload.Dragger multiple showUploadList={false} beforeUpload={accept}>
            <p className="ant-upload-drag-icon">
              <InboxOutlined />
            </p>
            <p className="ant-upload-text">{t(isMobile ? 'uploads.dropFilesTouch' : 'uploads.dropFiles')}</p>
          </Upload.Dragger>
        </div>
        <div data-testid="upload-folder">
          <Upload directory multiple showUploadList={false} beforeUpload={accept}>
            <Button icon={<FolderOpenOutlined />} block={isMobile} style={{ height: '100%' }}>
              {t('uploads.chooseFolder')}
            </Button>
          </Upload>
        </div>
      </Flex>

      {items.length > 0 && (
        <>
          <Typography.Text strong>
            {t('uploads.summary', {
              stored: summary.stored,
              total: summary.total,
              skipped: summary.skipped,
              failed: summary.failed,
            })}
          </Typography.Text>
          <List
            size="small"
            style={{ marginTop: 8 }}
            dataSource={items}
            renderItem={(item) => <UploadRow item={item} />}
          />
        </>
      )}
    </Drawer>
  );
}

/** One file's row: its path, where it got to, and why it did not get further. */
function UploadRow({ item }: { item: UploadItem }) {
  const { t } = useTranslation();
  const { token } = theme.useToken();

  const icon = {
    stored: <CheckCircleTwoTone twoToneColor={token.colorSuccess} />,
    skipped: <MinusCircleTwoTone twoToneColor={token.colorWarning} />,
    failed: <CloseCircleTwoTone twoToneColor={token.colorError} />,
    pending: null,
    uploading: null,
  }[item.status];

  return (
    <List.Item>
      <List.Item.Meta
        avatar={icon}
        title={
          <Typography.Text ellipsis style={{ maxWidth: 340 }}>
            {item.relativePath}
          </Typography.Text>
        }
        description={
          item.status === 'uploading' || item.status === 'pending' ? (
            <Progress
              percent={Math.round(item.progress * 100)}
              size="small"
              status={item.status === 'pending' ? 'normal' : 'active'}
            />
          ) : (
            <Typography.Text type={item.status === 'failed' ? 'danger' : 'secondary'}>
              {item.status === 'stored'
                ? formatSize(item.file.size)
                : t(uploadReasonKey(item.errorCode, item.status, item.errorStatus))}
            </Typography.Text>
          )
        }
      />
    </List.Item>
  );
}

