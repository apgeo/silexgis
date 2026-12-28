// SPDX-License-Identifier: AGPL-3.0-or-later
import { type ComponentType } from 'react';
import {
  AimOutlined,
  AppstoreOutlined,
  BranchesOutlined,
  BellOutlined,
  CameraOutlined,
  CloudUploadOutlined,
  EnvironmentOutlined,
  DeploymentUnitOutlined,
  ExperimentOutlined,
  FieldTimeOutlined,
  FileImageOutlined,
  GlobalOutlined,
  ImportOutlined,
  MailOutlined,
  SettingOutlined,
  MobileOutlined,
  SafetyOutlined,
  SyncOutlined,
} from '@ant-design/icons';
import {
  Alert,
  Divider,
  Flex,
  Tabs,
  Typography,
} from 'antd';
import { useQueryClient } from '@tanstack/react-query';
import ReadFailedAlert from '../../components/ReadFailedAlert.tsx';
import MapBackgroundsForm from './MapBackgroundsForm.tsx';
import WorkspaceDefaultForm from './WorkspaceDefaultForm.tsx';
import SurveyUploadsSettingsForm from './SurveyUploadsSettingsForm.tsx';
import RepositoryBuildsSettingsForm from './RepositoryBuildsSettingsForm.tsx';
import RepositoryBuildLimitsForm from './RepositoryBuildLimitsForm.tsx';
import KarstAnalysesSettingsForm from './KarstAnalysesSettingsForm.tsx';
import TestDataSettingsForm from './TestDataSettingsForm.tsx';
import MapSymbolsSettingsForm from './MapSymbolsSettingsForm.tsx';
import ActivityLogSettingsForm from './ActivityLogSettingsForm.tsx';
import SelfHostedBasemapPanel from './SelfHostedBasemapPanel.tsx';
import SyncSettingsForm from './SyncSettingsForm.tsx';
import { useTranslation } from 'react-i18next';
import {
  hasAccessAction,
  queryKeys,
  useAdminSettings,
  useCapabilities,
  useMe,
  type AdminSettings,
} from '../../api/hooks.ts';
import MailForm from './MailForm.tsx';
import SmsForm from './SmsForm.tsx';
import PolicyForm from './PolicyForm.tsx';
import NewAccountsForm from './NewAccountsForm.tsx';
import SamplePasswordsWarning from './SamplePasswordsWarning.tsx';
import ProtectionForm from './ProtectionForm.tsx';
import ImportForm from './ImportForm.tsx';
import NotificationsForm from './NotificationsForm.tsx';
import AnnouncementsForm from './AnnouncementsForm.tsx';
import PhotoLibrariesForm from './PhotoLibrariesForm.tsx';
import { SectionSource, type SectionProps } from './settingsSection.tsx';

/**
 * Mail, SMS and sign-in policy for the whole installation.
 *
 * The same values can come from the deployment's environment; a section saved here replaces them
 * whole, and each section says which of the two is in force.
 * Secrets are write-only — the page is told only whether one is stored, so a saved password can
 * never be read back out of it.
 */
export default function MessagingSettingsPage() {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const { data: me } = useMe();
  const { data: capabilities } = useCapabilities();
  const canRead = hasAccessAction(capabilities?.domains.settings, 'read');
  const { data: settings, isLoading, isError, error, refetch } = useAdminSettings(canRead);

  const onSaved = (next: AdminSettings) => queryClient.setQueryData(queryKeys.adminSettings, next);
  // A section somebody saved over since this page read it: the stored values are read again, and
  // the form refills from them with the version a save of them is held to.
  const onStale = () => void refetch();

  // Every stored section opens with which of its two sources is in force. Beside the form rather
  // than in it, so a section added to the page cannot be written without choosing one.
  const section = (name: keyof AdminSettings['savedHere'], Form: ComponentType<SectionProps>) =>
    settings ? (
      <Flex vertical gap={16}>
        <SectionSource saved={settings.savedHere?.[name]} />
        <Form settings={settings} onSaved={onSaved} onStale={onStale} />
      </Flex>
    ) : null;

  // While capabilities load, render nothing rather than flashing a refusal at people
  // who do hold the right; the server enforces regardless.
  if (!capabilities) {
    return null;
  }
  if (!canRead) {
    return <Alert type="error" showIcon title={t('admin.forbidden')} style={{ margin: 16 }} />;
  }

  return (
    <Flex vertical gap={16} style={{ padding: 16 }}>
      <Typography.Title level={1} className="page-title-4" style={{ margin: 0 }}>
        <SettingOutlined /> {t('admin.messaging.title')}
      </Typography.Title>
      <Typography.Paragraph type="secondary" style={{ margin: 0 }} data-testid="installation-settings-intro">
        {t('admin.messaging.intro')}
      </Typography.Paragraph>

      <SamplePasswordsWarning />

      <ReadFailedAlert
        isError={isError}
        error={error}
        held={settings !== undefined}
        onRetry={refetch}
        title={t('admin.settingsLoadFailed')}
        testId="messaging-settings-load-failed"
        style={{ marginBottom: 0 }}
      />

      {isLoading || !settings ? null : (
        <Tabs
          items={[
            {
              key: 'mail',
              label: (
                <span>
                  <MailOutlined /> {t('admin.messaging.mailTab')}
                </span>
              ),
              children: (
                <Flex vertical gap={16}>
                  <SectionSource saved={settings.savedHere?.mail} />
                  <MailForm settings={settings} onSaved={onSaved} onStale={onStale} defaultTestRecipient={me?.email ?? ''} />
                </Flex>
              ),
            },
            {
              key: 'sms',
              label: (
                <span>
                  <MobileOutlined /> {t('admin.messaging.smsTab')}
                </span>
              ),
              children: section('sms', SmsForm),
            },
            {
              key: 'policy',
              label: (
                <span>
                  <SafetyOutlined /> {t('admin.messaging.policyTab')}
                </span>
              ),
              children: (
                <Flex vertical gap={32}>
                  {section('security', PolicyForm)}
                  {section('newAccounts', NewAccountsForm)}
                </Flex>
              ),
            },
            {
              key: 'protection',
              label: (
                <span>
                  <EnvironmentOutlined /> {t('admin.messaging.protectionTab')}
                </span>
              ),
              children: section('protection', ProtectionForm),
            },
            {
              key: 'import',
              label: (
                <span>
                  <ImportOutlined /> {t('admin.messaging.importTab')}
                </span>
              ),
              children: section('import', ImportForm),
            },
            {
              key: 'sync',
              label: (
                <span>
                  <SyncOutlined /> {t('admin.messaging.syncTab')}
                </span>
              ),
              children: section('sync', SyncSettingsForm),
            },
            {
              key: 'notifications',
              label: (
                <span>
                  <BellOutlined /> {t('admin.messaging.notificationsTab')}
                </span>
              ),
              children: (
                <Flex vertical gap={32}>
                  {section('notifications', NotificationsForm)}
                  {section('announcements', AnnouncementsForm)}
                </Flex>
              ),
            },
            {
              key: 'photo-libraries',
              label: (
                <span>
                  <CameraOutlined /> {t('admin.messaging.photoLibrariesTab')}
                </span>
              ),
              children: section('photoLibraries', PhotoLibrariesForm),
            },
            {
              key: 'survey-uploads',
              label: (
                <span>
                  <CloudUploadOutlined /> {t('admin.messaging.surveyUploadsTab')}
                </span>
              ),
              children: section('surveyUploads', SurveyUploadsSettingsForm),
            },
            {
              key: 'repository-builds',
              label: (
                <span>
                  <BranchesOutlined /> {t('admin.messaging.repositoryBuildsTab')}
                </span>
              ),
              children: (
                <>
                  {section('repositoryBuilds', RepositoryBuildsSettingsForm)}
                  <Divider />
                  {section('repositoryBuildLimits', RepositoryBuildLimitsForm)}
                </>
              ),
            },
            {
              key: 'map-symbols',
              label: (
                <span>
                  <AimOutlined /> {t('mapSymbols.tab')}
                </span>
              ),
              children: section('mapSymbols', MapSymbolsSettingsForm),
            },
            {
              key: 'activity-log',
              label: (
                <span>
                  <FieldTimeOutlined /> {t('activityLog.settings.tab')}
                </span>
              ),
              children: section('activityLog', ActivityLogSettingsForm),
            },
            {
              key: 'karst-analyses',
              label: (
                <span>
                  <DeploymentUnitOutlined /> {t('admin.messaging.karstAnalysesTab')}
                </span>
              ),
              children: section('karstAnalyses', KarstAnalysesSettingsForm),
            },
            {
              key: 'test-data',
              label: (
                <span>
                  <ExperimentOutlined /> {t('admin.messaging.testDataTab')}
                </span>
              ),
              children: section('testData', TestDataSettingsForm),
            },
            {
              key: 'workspace',
              label: (
                <span>
                  <AppstoreOutlined /> {t('workspace.admin.tab')}
                </span>
              ),
              children: section('interface', WorkspaceDefaultForm),
            },
            {
              // Not a section of the stored settings: it is kept on the catalogue's own rows,
              // so the form reads and writes for itself. It sits here because it is governed by
              // the same right and is the same kind of thing — the installation's answer to a
              // question only its administrators can answer.
              key: 'map-backgrounds',
              label: (
                <span>
                  <FileImageOutlined /> {t('admin.mapBackgrounds.tab')}
                </span>
              ),
              children: <MapBackgroundsForm />,
            },
            {
              // The installation's own vector basemap: read and downloaded on its own routes,
              // under the same right as the backgrounds above it.
              key: 'basemap',
              label: (
                <span>
                  <GlobalOutlined /> {t('admin.basemap.tab')}
                </span>
              ),
              children: <SelfHostedBasemapPanel />,
            },
          ]}
        />
      )}
    </Flex>
  );
}
