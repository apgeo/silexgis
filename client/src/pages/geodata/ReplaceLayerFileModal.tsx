// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Alert, App, Flex, Modal, Spin, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { isConcurrencyConflict } from '../../api/client.ts';
import { useGeofileForEdit, useReplaceGeofileFile, type GeofileInfo } from '../../api/hooks.ts';
import Button from '../../components/Button.tsx';
import { refusalText } from '../../components/geodata/refusalText.ts';
import { uploadErrorText } from '../../components/geodata/uploadErrorText.ts';

/** Who a layer is drawn for, in a sentence. */
const SEEN_BY: Record<GeofileInfo['visibility'], string> = {
  private: 'geodata.replaceLayer.seenBy.private',
  cavingGroup: 'geodata.replaceLayer.seenBy.cavingGroup',
  authenticated: 'geodata.replaceLayer.seenBy.authenticated',
  public: 'geodata.replaceLayer.seenBy.public',
};

/**
 * Asks before a layer's file is replaced: which file goes into which layer, and who the layer is
 * drawn for — the new file reaches all of them, and nothing in it is looked at for whose cave it
 * draws.
 *
 * The layer is read afresh for the question, and the version of that reading goes with the file: an
 * audience widened or a file replaced by somebody else meanwhile is refused, and the question is
 * then asked again about the layer as it is now.
 */
export default function ReplaceLayerFileModal({ layer, file, onClose }: { layer: GeofileInfo; file: File; onClose: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const read = useGeofileForEdit(layer.id);
  const replace = useReplaceGeofileFile();
  const [failure, setFailure] = useState<string | null>(null);
  const now = read.data?.value;

  const submit = async () => {
    setFailure(null);
    try {
      await replace.mutateAsync({ id: layer.id, file, version: read.data?.version });
      message.success(t('geodata.layerReplaceQueued', { name: now?.name ?? layer.name }));
      onClose();
    } catch (error) {
      if (isConcurrencyConflict(error)) {
        // The application says by itself that the record changed; here the question starts over.
        void read.refetch();
      } else {
        setFailure(uploadErrorText(error, t));
      }
    }
  };

  return (
    <Modal
      open
      title={t('geodata.replaceLayer.title')}
      onCancel={onClose}
      footer={
        <Flex gap={8} justify="end">
          <Button onClick={onClose}>{t('common.cancel')}</Button>
          <Button
            type="primary"
            disabled={!now || read.isFetching}
            loading={replace.isPending}
            onClick={() => void submit()}
            data-testid="replace-layer-confirm"
          >
            {t('geodata.replaceLayer.confirm')}
          </Button>
        </Flex>
      }
      destroyOnHidden
    >
      <Flex vertical gap={12} data-testid="replace-layer-dialog">
        {read.isError ? (
          <Alert type="error" showIcon title={refusalText(read.error, t, 'geodata.editLoadFailed')} />
        ) : !now ? (
          <Spin />
        ) : (
          <>
            <Typography.Text>{t('geodata.replaceLayer.question', { file: file.name, layer: now.name })}</Typography.Text>
            <Typography.Text data-testid="replace-layer-audience">{t(SEEN_BY[now.visibility])}</Typography.Text>
            <Alert type="warning" showIcon title={t('geodata.replaceLayer.protected')} />
          </>
        )}
        {failure && <Alert type="error" showIcon title={failure} data-testid="replace-layer-failure" />}
      </Flex>
    </Modal>
  );
}
