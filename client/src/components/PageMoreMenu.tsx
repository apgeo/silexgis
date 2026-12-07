// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { DownOutlined } from '@ant-design/icons';
import { Dropdown, type MenuProps } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router-dom';
import Button from './Button.tsx';

/** One action offered under a page's "More". */
export interface PageMoreAction {
  key: string;
  label: ReactNode;
  icon?: ReactNode;
  /** A place to go rather than a thing to do: drawn as a link, so it can be opened in a new tab. */
  to?: string;
  onClick?: () => void;
  disabled?: boolean;
  testId?: string;
}

interface Props {
  /** The page's less frequent actions, in the order they are listed. */
  actions: PageMoreAction[];
  /**
   * The one action that destroys (Delete). Always the last item, under a rule, whatever else the
   * page lists — so it keeps one place whatever the language or the record's stage does to the rest.
   */
  remove?: PageMoreAction;
  testId: string;
}

/**
 * The page header's "More" menu: the actions that are not the page's main ones, folded into one
 * control so the header keeps the few a person reaches for in view.
 *
 * A single action is drawn as a button of its own: a menu around one item is a press spent on
 * nothing, and for a reader the one action is usually the only one they have.
 */
export default function PageMoreMenu({ actions, remove, testId }: Props) {
  const { t } = useTranslation();

  if (actions.length === 0 && !remove) {
    return null;
  }
  if (actions.length === 1 && !remove) {
    const [only] = actions;
    const button = (
      <Button icon={only.icon} disabled={only.disabled} onClick={only.onClick} data-testid={only.testId}>
        {only.label}
      </Button>
    );
    return only.to ? <Link to={only.to}>{button}</Link> : button;
  }

  const asItem = (action: PageMoreAction, danger = false) => ({
    key: action.key,
    label: action.to ? <Link to={action.to}>{action.label}</Link> : action.label,
    icon: action.icon,
    disabled: action.disabled,
    danger,
    'data-testid': action.testId,
  });
  const items: MenuProps['items'] = [
    ...actions.map((action) => asItem(action)),
    ...(remove ? [...(actions.length > 0 ? [{ type: 'divider' as const }] : []), asItem(remove, true)] : []),
  ];
  const byKey = new Map([...actions, ...(remove ? [remove] : [])].map((action) => [action.key, action]));

  return (
    <Dropdown
      trigger={['click']}
      menu={{ items, onClick: ({ key }) => byKey.get(key)?.onClick?.() }}
    >
      <Button icon={<DownOutlined />} iconPlacement="end" data-testid={testId}>
        {t('common.moreActions')}
      </Button>
    </Dropdown>
  );
}
