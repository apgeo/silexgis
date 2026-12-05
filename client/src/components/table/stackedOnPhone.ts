// SPDX-License-Identifier: AGPL-3.0-or-later
import type { HTMLAttributes } from 'react';
import type { TableColumnsType } from 'antd';

/**
 * The class a table takes on a phone to draw each row as a card of its own: one line per column,
 * the column's name beside its value. A list whose meaning is in its columns side by side (who,
 * what, when; the value now and the value proposed) cannot be read on a phone by scrolling a wide
 * table sideways — only the first column or two are ever on screen, and long values break mid-word.
 */
export const STACKED_TABLE_CLASS = 'table-stacked-on-phone';

/**
 * The columns with each cell carrying its column's name, which the stacked layout draws before
 * the value. A column whose heading is not plain text (a check box, a heading only a screen reader
 * hears) gets no name, and its cell is drawn on its own. Harmless on a wide screen, where the
 * attribute is not drawn.
 */
export function labelledCells<T>(columns: TableColumnsType<T>): TableColumnsType<T> {
  return columns.map((column) => {
    if (typeof column.title !== 'string') return column;
    const label = column.title;
    const own = column.onCell;
    return {
      ...column,
      onCell: (record: T, index?: number) =>
        ({ ...(own?.(record, index) ?? {}), 'data-label': label }) as HTMLAttributes<HTMLElement>,
    };
  });
}
