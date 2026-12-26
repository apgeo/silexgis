// SPDX-License-Identifier: AGPL-3.0-or-later
import { useId } from 'react';
import { SettingOutlined } from '@ant-design/icons';
import { Flex, Popover, Select, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import Button from '../Button.tsx';
import { NEIGHBOUR_LIMITS } from '../../graph/neighbourLimit.ts';
import { useUiPrefsStore } from '../../stores/uiPrefsStore.ts';

/** The graph's own settings, one press from the drawing. They are kept with the person's account. */
export default function GraphSettingsButton() {
  const { t } = useTranslation();
  const labelId = useId();
  const limit = useUiPrefsStore((s) => s.graphNeighbourLimit);
  const setLimit = useUiPrefsStore((s) => s.setGraphNeighbourLimit);
  return (
    <Popover
      trigger="click"
      placement="bottomLeft"
      title={t('graph.settings.title')}
      content={
        <Flex vertical gap={8} style={{ maxWidth: 280 }} role="group" aria-label={t('graph.settings.title')} data-testid="graph-settings">
          <Typography.Text id={labelId}>{t('graph.settings.neighbourLimit')}</Typography.Text>
          <Select
            aria-labelledby={labelId}
            value={limit}
            onChange={setLimit}
            options={NEIGHBOUR_LIMITS.map((value) => ({ value, label: String(value) }))}
            data-testid="graph-neighbour-limit"
          />
          <Typography.Text type="secondary">{t('graph.settings.neighbourLimitHint')}</Typography.Text>
        </Flex>
      }
    >
      <Button icon={<SettingOutlined />} data-testid="graph-settings-button">
        {t('graph.settings.title')}
      </Button>
    </Popover>
  );
}
