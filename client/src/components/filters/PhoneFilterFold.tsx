// SPDX-License-Identifier: AGPL-3.0-or-later
import { useId, useState, type ReactNode } from 'react';
import { FilterOutlined } from '@ant-design/icons';
import { Flex } from 'antd';
import { useTranslation } from 'react-i18next';
import Button from '../Button.tsx';
import { useIsMobile } from '../../hooks/useIsMobile.ts';

interface PhoneFilterFoldProps {
  /** How many of the folded filters are on, said on the button so a narrowed list is never a surprise. */
  count: number;
  children: ReactNode;
  'data-testid'?: string;
}

/**
 * A list's secondary filters, folded behind one "Filters (n)" button on a phone so the first result
 * is on the first screen; on a wider screen the filters are left exactly where the page put them.
 * The search box stays outside this fold — it is the filter used most and costs one line.
 */
export default function PhoneFilterFold({ count, children, 'data-testid': testId }: PhoneFilterFoldProps) {
  const { t } = useTranslation();
  const phone = useIsMobile();
  const [open, setOpen] = useState(false);
  const panelId = useId();

  if (!phone) return <>{children}</>;

  return (
    <>
      <Button
        icon={<FilterOutlined />}
        type={count > 0 ? 'primary' : 'default'}
        ghost={count > 0}
        aria-expanded={open}
        aria-controls={panelId}
        onClick={() => setOpen((was) => !was)}
        data-testid={testId ? `${testId}-toggle` : undefined}
      >
        {count > 0 ? t('filters.phoneFoldCount', { count }) : t('filters.phoneFold')}
      </Button>
      {open && (
        <Flex id={panelId} vertical gap={8} style={{ width: '100%' }} data-testid={testId}>
          {children}
        </Flex>
      )}
    </>
  );
}
