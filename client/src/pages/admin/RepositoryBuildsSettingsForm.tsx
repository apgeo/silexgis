// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Alert, App, Form, Switch } from 'antd';
import { useTranslation } from 'react-i18next';
import Button from '../../components/Button.tsx';
import { api } from '../../api/client.ts';
import type { AdminSettings, RepositoryBuildSettings } from '../../api/hooks.ts';
import { useSectionFields } from './useSectionFields.ts';
import { isSettingsConflict, sectionIfMatch, settingsSaveProblem } from './settingsProblems.ts';

/**
 * What the installation decides about the builds of linked Therion repositories.
 *
 * One switch: whether every commit is compiled and made a version, even one that changes nothing
 * a build reads. Off — the default — a commit that changes only a README or a photo reuses the
 * version an earlier commit made. A link can ask for every commit on its own; this switch asks it
 * for all of them. The whole section is sent on save, because the server replaces it whole.
 */
export default function RepositoryBuildsSettingsForm({
  settings,
  onSaved,
  onStale,
}: {
  settings: AdminSettings;
  onSaved: (next: AdminSettings) => void;
  /** Called when a save was refused because the section was saved over since it was read. */
  onStale?: () => void;
}) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const [form] = Form.useForm<RepositoryBuildSettings>();
  const [saving, setSaving] = useState(false);

  useSectionFields(form, settings.repositoryBuilds);

  const save = async (values: RepositoryBuildSettings) => {
    setSaving(true);
    try {
      const { data, error } = await api.PUT('/api/v1/admin/settings/repository-builds', {
        headers: sectionIfMatch(settings.versions?.repositoryBuilds),
        body: { ...settings.repositoryBuilds, ...values },
      });
      if (error !== undefined || !data) {
        message.error(settingsSaveProblem(error, t));
        if (isSettingsConflict(error)) {
          onStale?.();
        }
        return;
      }
      onSaved(data);
      message.success(t('common.saved'));
    } catch {
      // The request never reached the server (a dropped connection): said, not left unhandled.
      message.error(t('common.saveFailed'));
    } finally {
      setSaving(false);
    }
  };

  return (
    <Form form={form} layout="vertical" onFinish={save} requiredMark={false} style={{ maxWidth: 640 }}>
      <Alert type="info" showIcon title={t('admin.messaging.repositoryBuildsIntro')} style={{ marginBottom: 16 }} />
      <Form.Item
        name="compileEveryCommit"
        label={t('admin.messaging.compileEveryCommit')}
        valuePropName="checked"
        extra={t('admin.messaging.compileEveryCommitHint')}
      >
        <Switch data-testid="admin-repository-builds-every-commit" />
      </Form.Item>
      <Button type="primary" htmlType="submit" loading={saving} data-testid="admin-repository-builds-save">
        {t('common.save')}
      </Button>
    </Form>
  );
}
