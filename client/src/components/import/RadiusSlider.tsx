// SPDX-License-Identifier: AGPL-3.0-or-later
import { Flex, Slider, Typography } from 'antd';
import { useTranslation } from 'react-i18next';

/**
 * A distance in metres chosen on a slider, with the chosen distance written beside it. A slider's
 * own value bubble shows only while the handle is held, so without the text a reader sees a bar
 * and cannot tell what distance the import will use.
 */
export default function RadiusSlider({
  value,
  onChange,
  min,
  max,
  step,
  label,
  testId,
}: {
  value: number;
  onChange: (value: number) => void;
  min: number;
  max: number;
  step?: number;
  /** The field's label: a screen reader reaches the handle, not the label above it. */
  label: string;
  testId: string;
}) {
  const { t } = useTranslation();
  const metres = (v: number | undefined) => t('importOptions.metres', { value: v ?? 0 });
  return (
    <Flex align="center" gap={12}>
      <Slider
        style={{ flex: 1 }}
        min={min}
        max={max}
        step={step}
        value={value}
        onChange={onChange}
        tooltip={{ formatter: metres }}
        ariaLabelForHandle={label}
        ariaValueTextFormatterForHandle={metres}
      />
      <Typography.Text data-testid={testId} className="import-radius-value">
        {metres(value)}
      </Typography.Text>
    </Flex>
  );
}
