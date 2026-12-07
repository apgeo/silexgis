// SPDX-License-Identifier: AGPL-3.0-or-later
import { useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import { Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import Button from './Button.tsx';

interface FoldedHintProps {
  children: ReactNode;
  /** Extra class for the paragraph, e.g. `hint-text` for the smaller hint size. */
  className?: string;
  'data-testid'?: string;
}

/**
 * A long explanation shown folded to its first line, with "More" to read the rest. The whole text
 * stays in the page (and is read out by a screen reader); only its height is held to one line, so a
 * section opens on its task rather than on a paragraph that runs to a screenful on a phone.
 *
 * "More" is offered unless the paragraph is measured to fit its one line already — a layout that
 * cannot be measured (no size at all) keeps the button rather than hiding text without a way back.
 */
export default function FoldedHint({ children, className, 'data-testid': testId }: FoldedHintProps) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const [fits, setFits] = useState(false);
  const ref = useRef<HTMLDivElement>(null);

  useLayoutEffect(() => {
    const node = ref.current;
    if (!node || open) return;
    const measure = () => setFits(node.scrollHeight > 0 && node.scrollHeight <= node.clientHeight + 1);
    measure();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(measure);
    observer.observe(node);
    return () => observer.disconnect();
  }, [open, children]);

  return (
    <Typography.Paragraph
      type="secondary"
      className={['folded-hint', className].filter(Boolean).join(' ')}
      data-testid={testId}
    >
      <div ref={ref} className={open ? undefined : 'folded-hint-text'} data-folded={open ? 'false' : 'true'}>
        {children}
      </div>
      {(open || !fits) && (
        <Button
          type="link"
          size="small"
          className="folded-hint-toggle"
          aria-expanded={open}
          onClick={() => setOpen((was) => !was)}
        >
          {open ? t('common.foldLess') : t('common.foldMore')}
        </Button>
      )}
    </Typography.Paragraph>
  );
}
