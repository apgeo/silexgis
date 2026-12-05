// SPDX-License-Identifier: AGPL-3.0-or-later
import { useId, type ReactNode } from 'react';
import { Flex, Switch, Typography } from 'antd';

interface Props {
  label: string;
  checked: boolean;
  onChange: (checked: boolean) => void;
  /** What turning it on does, in a sentence. Said under the label and read out with the switch. */
  description: ReactNode;
  testId?: string;
}

/**
 * One setting that is a switch: its name, the switch, and what it does.
 *
 * The one place a switch's description is laid out. Pages used to set each one by hand — beside
 * some switches, under others, missing from the rest — so the same kind of setting read three
 * ways on one screen, and a screen reader heard the name of a switch without what it changes.
 */
export default function SettingSwitchRow({ label, checked, onChange, description, testId }: Props) {
  const descriptionId = useId();
  return (
    <Flex vertical gap={2}>
      <Flex gap={12} align="center" wrap>
        <Typography.Text style={{ minWidth: 160 }}>{label}</Typography.Text>
        <Switch
          checked={checked}
          onChange={onChange}
          aria-label={label}
          aria-describedby={descriptionId}
          data-testid={testId}
        />
      </Flex>
      <Typography.Text type="secondary" className="hint-text" id={descriptionId}>
        {description}
      </Typography.Text>
    </Flex>
  );
}
