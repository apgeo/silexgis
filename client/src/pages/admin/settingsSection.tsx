// SPDX-License-Identifier: AGPL-3.0-or-later
import { Alert, Flex, Tag, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { type AdminSettings } from '../../api/hooks.ts';
import { settingsNotice } from './settingsProblems.ts';

/** Stands in for a secret that is already stored; the real one is never sent to the browser. */
export const SECRET_KEPT = '••••••••';

/** What every section form of the installation settings page is given. */
export interface SectionProps {
  settings: AdminSettings;
  onSaved: (next: AdminSettings) => void;
  /** Called when a save was refused because the section was saved over since it was read. */
  onStale?: () => void;
}

/** The notes a save came back with, each said as a warning the administrator can act on. */
export function SaveNotices({ codes }: { codes: string[] }) {
  const { t } = useTranslation();
  if (codes.length === 0) {
    return null;
  }
  return (
    <>
      {codes.map((code) => (
        <Alert key={code} type="warning" showIcon title={settingsNotice(code, t)} />
      ))}
    </>
  );
}

/**
 * Which of the two places a section can be set in is in force, said above its form.
 *
 * A saved section replaces the deployment's configuration whole, so an operator who changes a
 * value there after somebody saved the section here sees nothing happen, and somebody saving one
 * value here takes over all the others with it. Neither is visible in the fields themselves.
 */
export function SectionSource({ saved }: { saved: boolean | undefined }) {
  const { t } = useTranslation();
  if (saved === undefined) {
    return null;
  }
  return (
    <Flex gap={8} align="baseline" data-testid="settings-section-source">
      <Tag color={saved ? 'blue' : undefined} style={{ flexShrink: 0 }}>
        {saved ? t('admin.messaging.sourceSaved') : t('admin.messaging.sourceDeployment')}
      </Tag>
      <Typography.Text type="secondary">
        {saved ? t('admin.messaging.sourceSavedHint') : t('admin.messaging.sourceDeploymentHint')}
      </Typography.Text>
    </Flex>
  );
}

/**
 * Says that stored secrets cannot be read any more and have to be typed again. The server names
 * them and never sends what it holds, encrypted or not.
 */
export function UnreadableSecrets({ names }: { names: string[] }) {
  const { t } = useTranslation();
  if (names.length === 0) {
    return null;
  }
  return (
    <Alert
      type="error"
      showIcon
      data-testid="settings-secrets-unreadable"
      title={t('admin.messaging.secretsUnreadable', { fields: names.join(', ') })}
      description={t('admin.messaging.secretsUnreadableHint')}
    />
  );
}

export function StatusBanner({ configured, okText, offText }: { configured: boolean; okText: string; offText: string }) {
  return configured ? <Tag color="green">{okText}</Tag> : <Alert type="warning" showIcon title={offText} />;
}
