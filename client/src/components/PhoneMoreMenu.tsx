// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { EllipsisOutlined } from '@ant-design/icons';
import { Dropdown, type MenuProps } from 'antd';
import { useTranslation } from 'react-i18next';
import Button from './Button.tsx';
import { useIsMobile } from '../hooks/useIsMobile.ts';

interface PhoneMoreMenuProps {
  /** The same actions as menu entries, offered behind "More" on a phone. */
  items: NonNullable<MenuProps['items']>;
  /** The page's own buttons, drawn unchanged on a wider screen. */
  children: ReactNode;
  'data-testid'?: string;
}

/**
 * A list page's less-used buttons (show on map, export, the deleted records, the charts) gathered
 * behind one "More" button on a phone, so the page's main action and its first rows are not pushed
 * below a column of buttons. On a wider screen the buttons are drawn exactly as the page lays them
 * out; the page hands over the same actions twice, as buttons and as menu entries.
 */
export default function PhoneMoreMenu({ items, children, 'data-testid': testId }: PhoneMoreMenuProps) {
  const { t } = useTranslation();
  const phone = useIsMobile();

  if (!phone) return <>{children}</>;
  if (items.length === 0) return null;

  return (
    <Dropdown trigger={['click']} menu={{ items }}>
      <Button icon={<EllipsisOutlined />} data-testid={testId}>
        {t('common.pageMore')}
      </Button>
    </Dropdown>
  );
}
