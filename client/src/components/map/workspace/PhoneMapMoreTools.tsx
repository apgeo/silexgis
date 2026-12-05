// SPDX-License-Identifier: AGPL-3.0-or-later
import { EllipsisOutlined, FullscreenExitOutlined, FullscreenOutlined, GlobalOutlined, QuestionCircleOutlined } from '@ant-design/icons';
import { Dropdown, type MenuProps } from 'antd';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router-dom';
import Button from '../../Button.tsx';

/**
 * The map's tools a phone has no room for on the map itself, behind one "More tools" button: the
 * whole screen for the map, the 3D view, and the help. On a desktop these are buttons of their
 * own and the 3D scene opens as a pane beside the map; a phone has no room for a second pane, so
 * the 3D view opens as its own page. Arranging panes (the workspace menu) is left out: a phone
 * shows one pane, and its side panels are drawers.
 */
export default function PhoneMapMoreTools({ onOpenHelp }: { onOpenHelp: () => void }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  // Not every phone browser lets a page take the whole screen (an iPhone's does not); the entry
  // is offered only where it can work.
  const fullscreenOffered = typeof document !== 'undefined' && document.fullscreenEnabled === true;
  const [fullscreen, setFullscreen] = useState(() => typeof document !== 'undefined' && document.fullscreenElement !== null);

  useEffect(() => {
    const follow = () => setFullscreen(document.fullscreenElement !== null);
    document.addEventListener('fullscreenchange', follow);
    return () => document.removeEventListener('fullscreenchange', follow);
  }, []);

  const items: NonNullable<MenuProps['items']> = [
    ...(fullscreenOffered
      ? [{
          key: 'fullscreen',
          icon: fullscreen ? <FullscreenExitOutlined /> : <FullscreenOutlined />,
          label: fullscreen ? t('map.phoneExitFullscreen') : t('map.phoneFullscreen'),
          onClick: () => {
            const asked = fullscreen ? document.exitFullscreen() : document.documentElement.requestFullscreen();
            // A refusal (no user gesture recognised, a policy) leaves the page as it was.
            void asked.catch(() => undefined);
          },
        }]
      : []),
    { key: 'scene3d', icon: <GlobalOutlined />, label: t('map.phoneOpen3d'), onClick: () => void navigate('/map3d') },
    { key: 'help', icon: <QuestionCircleOutlined />, label: t('shortcuts.title'), onClick: onOpenHelp },
  ];

  return (
    <Dropdown trigger={['click']} menu={{ items }} placement="bottomRight">
      <Button size="small" icon={<EllipsisOutlined />} aria-label={t('map.phoneMoreTools')} data-testid="map-more-tools" />
    </Dropdown>
  );
}
