// SPDX-License-Identifier: AGPL-3.0-or-later
import { useId, type ReactNode } from 'react';
import { Flex, Space, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import Button from '../Button.tsx';

interface Props {
  onAll: () => void;
  onNone: () => void;
  onInvert: () => void;
  disabled?: boolean;
  size?: 'small' | 'middle' | 'large';
  /** Test ids for the All and None buttons, where a page's browser specs press them by id. */
  allTestId?: string;
  noneTestId?: string;
  /** Said after the buttons: how many rows are chosen, out of how many. */
  status?: ReactNode;
}

/**
 * All / None / Invert over the rows of an import review. Every review that lets rows be chosen
 * offers these three, worded alike, so choosing rows is one skill however the file came in.
 * "All" and "Invert" act on what the review says may be taken — the whole file, never only the
 * page on screen.
 */
export default function RowPickButtons({
  onAll,
  onNone,
  onInvert,
  disabled,
  size = 'small',
  allTestId,
  noneTestId,
  status,
}: Props) {
  const { t } = useTranslation();
  const labelId = useId();

  return (
    <Flex gap={8} wrap align="center">
      {/* Named, so three joined buttons beside a filter do not read as one more filter: these
          choose rows to import. */}
      <Typography.Text type="secondary" id={labelId}>
        {t('vectorImport.selectRows')}
      </Typography.Text>
      <Space.Compact role="group" aria-labelledby={labelId}>
        <Button size={size} disabled={disabled} onClick={onAll} data-testid={allTestId}>
          {t('vectorImport.selectAll')}
        </Button>
        <Button size={size} disabled={disabled} onClick={onNone} data-testid={noneTestId}>
          {t('vectorImport.selectNone')}
        </Button>
        <Button size={size} disabled={disabled} onClick={onInvert}>
          {t('vectorImport.selectInvert')}
        </Button>
      </Space.Compact>
      {status && <Typography.Text type="secondary">{status}</Typography.Text>}
    </Flex>
  );
}
