// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { App, Form, Select, Typography } from 'antd';
import Button from '../../components/Button.tsx';
import { useTranslation } from 'react-i18next';
import { api } from '../../api/client.ts';
import {
  hasAccessAction,
  useCapabilities,
  usePermissionGroups,
  type NewAccountSettings,
} from '../../api/hooks.ts';
import { builtInName } from '../../i18n/builtInNames.ts';
import { useSectionFields } from './useSectionFields.ts';
import { isSettingsConflict, sectionIfMatch, settingsSaveProblem } from './settingsProblems.ts';
import { type SectionProps } from './settingsSection.tsx';

/** Every account is in the first already, and nobody is put in the second by a setting. */
const NEVER_OFFERED = new Set(['all-users', 'full-administrators']);

/**
 * The permission groups every new account joins.
 *
 * Changing the list takes more than changing the settings: the server holds it to what the person
 * saving could hand one account directly. Whoever may not read the permission groups could not
 * choose among them either, so they are shown what stands and nothing to change it with. A name
 * that stands on the list and belongs to no group any more is shown as it is written, so that it
 * can be seen and taken off.
 */
export default function NewAccountsForm({ settings, onSaved, onStale }: SectionProps) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const [form] = Form.useForm<NewAccountSettings>();
  const [saving, setSaving] = useState(false);
  const { data: capabilities } = useCapabilities();
  const maySee = hasAccessAction(capabilities?.domains.permissionGroups, 'read');
  const { data: groups, isLoading } = usePermissionGroups(maySee);

  useSectionFields(form, settings.newAccounts);

  const save = async (values: NewAccountSettings) => {
    setSaving(true);
    try {
      const { data, error } = await api.PUT('/api/v1/admin/settings/new-accounts', {
        headers: sectionIfMatch(settings.versions?.newAccounts),
        body: values,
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
    <Form
      form={form}
      layout="vertical"
      onFinish={save}
      requiredMark={false}
      style={{ maxWidth: 640 }}
      data-testid="new-accounts-form"
    >
      <Typography.Title level={2} className="page-title-4">
        {t('admin.messaging.newAccountsTitle')}
      </Typography.Title>
      <Form.Item
        name="defaultPermissionGroups"
        label={t('admin.messaging.newAccountsGroups')}
        extra={maySee ? t('admin.messaging.newAccountsHint') : t('admin.messaging.newAccountsReadOnly')}
      >
        <Select
          mode="multiple"
          disabled={!maySee}
          loading={isLoading}
          showSearch={{ optionFilterProp: 'label' }}
          placeholder={t('admin.messaging.newAccountsNone')}
          options={(groups ?? [])
            .filter((group) => !NEVER_OFFERED.has(group.slug))
            .map((group) => ({ value: group.slug, label: builtInName('permissionGroups', { code: group.slug, name: group.name }, t) }))}
        />
      </Form.Item>
      {maySee && (
        <Button type="primary" htmlType="submit" loading={saving}>
          {t('common.save')}
        </Button>
      )}
    </Form>
  );
}
