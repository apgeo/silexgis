// SPDX-License-Identifier: AGPL-3.0-or-later
import { Segmented, Space, Typography } from 'antd';
import { useTranslation } from 'react-i18next';

import { STRUCTURE_LINES, type StructureLines } from './structureLines.ts';

/**
 * Which mapped lines the rose of structure is built from. Whenever lineaments are in it, what a
 * lineament is and which way a shaded relief biases them is said beside the choice: the rose
 * itself cannot show it.
 */
export default function StructureLinesSelect({
  value,
  onChange,
  testId,
}: {
  value: StructureLines;
  onChange: (value: StructureLines) => void;
  testId: string;
}) {
  const { t } = useTranslation();
  return (
    <div style={{ marginBottom: 12 }}>
      <Space size={8} wrap>
        <Typography.Text>{t('structureComparison.linesLabel')}</Typography.Text>
        <Segmented<StructureLines>
          data-testid={testId}
          aria-label={t('structureComparison.linesLabel')}
          size="small"
          value={value}
          onChange={onChange}
          options={STRUCTURE_LINES.map((each) => ({ value: each, label: t(`structureComparison.lines.${each}`) }))}
        />
      </Space>
      {value !== 'faults' && (
        <Typography.Paragraph type="secondary" style={{ marginTop: 8, marginBottom: 0 }} data-testid={`${testId}-note`}>
          {t('structureComparison.lineamentsNote')}
        </Typography.Paragraph>
      )}
    </div>
  );
}
