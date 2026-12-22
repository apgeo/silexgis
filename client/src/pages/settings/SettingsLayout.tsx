// SPDX-License-Identifier: AGPL-3.0-or-later
import {
  BellOutlined,
  EnvironmentOutlined,
  EyeOutlined,
  FieldTimeOutlined,
  FilterOutlined,
  CloudUploadOutlined,
  ControlOutlined,
  BranchesOutlined,
  CodeOutlined,
  IdcardOutlined,
  KeyOutlined,
  MailOutlined,
  MobileOutlined,
  SafetyOutlined,
  SlidersOutlined,
  UserOutlined,
} from '@ant-design/icons';
import type { ReactNode } from 'react';
import { Flex, Menu, Select, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { Outlet, useLocation, useNavigate } from 'react-router-dom';
import { useIsMobile } from '../../hooks/useIsMobile.ts';
import { usePipelineTemplatesShown } from './pipelineTemplatesAccess.ts';
import { useGitServerShown } from '../../api/hooks/gitAccess.ts';
import { SETTINGS_SECTIONS, sectionFromPath, type SettingsSection } from './sections.ts';
import './SettingsLayout.css';

const SECTION_ICONS: Record<SettingsSection, ReactNode> = {
  profile: <UserOutlined />,
  account: <IdcardOutlined />,
  emails: <MailOutlined />,
  notifications: <BellOutlined />,
  security: <SafetyOutlined />,
  accessibility: <EyeOutlined />,
  filters: <FilterOutlined />,
  coordinates: <EnvironmentOutlined />,
  sync: <MobileOutlined />,
  'access-keys': <KeyOutlined />,
  'git-access': <CodeOutlined />,
  'survey-uploads': <CloudUploadOutlined />,
  'scan-profiles': <ControlOutlined />,
  'pipeline-templates': <BranchesOutlined />,
  activity: <FieldTimeOutlined />,
  advanced: <SlidersOutlined />,
};

/**
 * The settings shell: a vertical section nav beside the section itself.
 *
 * Each section is a real route rather than a tab, so a section can be linked to, bookmarked and
 * reached with the back button — which is also what lets the address-confirmation link land
 * directly on the emails section.
 */
export default function SettingsLayout() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const location = useLocation();
  const isMobile = useIsMobile();
  const section = sectionFromPath(location.pathname);

  // The templates section exists only where the installation builds repositories; there, everybody
  // signed in may read the templates, and the page offers each writing act by the caller's rights.
  const templatesShown = usePipelineTemplatesShown();
  // Git access exists only where the installation runs a git server of its own.
  const gitShown = useGitServerShown();
  const items = SETTINGS_SECTIONS.filter(
    (key) => (key !== 'pipeline-templates' || templatesShown) && (key !== 'git-access' || gitShown),
  ).map((key) => ({
    key,
    icon: SECTION_ICONS[key],
    label: t(`settings.nav.${key}`),
  }));

  // Drawn here, once, rather than by each section: the sections used to open each in their own
  // way — a heading with an icon, a hint line, a card title — and read as different products.
  const sectionHeading = (
    <Typography.Title level={2} className="page-title-4" style={{ marginTop: 0 }} data-testid="settings-section-heading">
      {t(`settings.nav.${section}`)}
    </Typography.Title>
  );

  return (
    <div style={{ padding: 24 }}>
      <Typography.Title level={1} className="page-title-3" style={{ marginTop: 0 }}>
        {t('settings.title')}
      </Typography.Title>

      {isMobile ? (
        // A picker rather than a second off-canvas drawer: the shell already puts one on this
        // screen edge, and this many items overflow a segmented control.
        <Flex vertical gap={16}>
          <Select
            value={section}
            onChange={(key) => navigate(`/settings/${key}`)}
            options={items.map(({ key, label }) => ({ value: key, label }))}
            style={{ width: '100%' }}
            aria-label={t('settings.title')}
          />
          {sectionHeading}
          <Outlet />
        </Flex>
      ) : (
        <Flex gap={24} align="flex-start">
          <Menu
            mode="inline"
            selectedKeys={[section]}
            onClick={({ key }) => navigate(`/settings/${key}`)}
            items={items}
            className="settings-nav"
            // No rail border: this menu is inline content, not a sider.
            style={{ width: 220, borderInlineEnd: 0, position: 'sticky', top: 24, alignSelf: 'flex-start' }}
          />
          {/* minWidth 0 lets a wide child scroll inside itself instead of widening the page. */}
          <div style={{ flex: 1, maxWidth: 760, minWidth: 0 }}>
            {sectionHeading}
            <Outlet />
          </div>
        </Flex>
      )}
    </div>
  );
}
