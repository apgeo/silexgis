// SPDX-License-Identifier: AGPL-3.0-or-later
import { Alert, App, Flex, Popconfirm, Typography } from 'antd';
import { DeleteOutlined } from '@ant-design/icons';
import { useTranslation } from 'react-i18next';
import { useDeleteWithheldLayer, useWithheldLayers } from '../../api/hooks.ts';
import Button from '../../components/Button.tsx';
import { refusalText } from '../../components/geodata/refusalText.ts';

/**
 * The reader's own layers and maps that are tied to a cave they may not see: one line each, by kind
 * and the day it was uploaded, with a way to delete it. Nothing else is said, because nothing else is
 * known here: the server withholds the title, which usually names the cave. Shows nothing at all when
 * there are none, which is nearly always.
 */
export default function WithheldLayers() {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const { data } = useWithheldLayers();
  const remove = useDeleteWithheldLayer();

  if (!data || data.length === 0) return null;

  const onDelete = async (id: string) => {
    try {
      await remove.mutateAsync(id);
    } catch (error) {
      message.error(refusalText(error, t, 'geodata.deleteFailed'));
    }
  };

  return (
    <Alert
      type="info"
      showIcon
      style={{ marginBottom: 16 }}
      data-testid="withheld-layers"
      title={t('geodata.withheld.title')}
      description={
        <Flex vertical gap={8}>
          <Typography.Text type="secondary">{t('geodata.withheld.explain')}</Typography.Text>
          <ul style={{ margin: 0, paddingInlineStart: 20 }}>
            {data.map((layer) => {
              // The day is a calendar day, so it is read as one and not shifted into the reader's zone.
              const day = new Date(`${layer.uploadedOn}T00:00:00Z`).toLocaleDateString(i18n.language, { timeZone: 'UTC' });
              const line = t(`geodata.withheld.line.${layer.kind}`, { day });
              return (
                <li key={layer.id}>
                  <Flex align="center" gap={8} wrap>
                    <span>{line}</span>
                    {layer.canDelete && (
                      <Popconfirm
                        title={t('geodata.withheld.deleteConfirm')}
                        okText={t('iconButtons.delete')}
                        onConfirm={() => onDelete(layer.id)}
                      >
                        <Button size="small" danger icon={<DeleteOutlined />} aria-label={`${t('iconButtons.delete')}: ${line}`}>
                          {t('iconButtons.delete')}
                        </Button>
                      </Popconfirm>
                    )}
                  </Flex>
                </li>
              );
            })}
          </ul>
        </Flex>
      }
    />
  );
}
