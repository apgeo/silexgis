// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Alert, App, Form, Radio } from 'antd';
import { useTranslation } from 'react-i18next';
import Button from '../../components/Button.tsx';
import { api } from '../../api/client.ts';
import type { AdminSettings, KarstAnalysisSettings } from '../../api/hooks.ts';
import { useSectionFields } from './useSectionFields.ts';
import { isSettingsConflict, sectionIfMatch, settingsSaveProblem } from './settingsProblems.ts';

const RUN_BY: readonly KarstAnalysisSettings['runBy'][] = ['caveEditors', 'administrators', 'caveReaders'];

/** Who may ask the karstnet worker for an analysis of a cave's passage network. */
export default function KarstAnalysesSettingsForm({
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
  const [form] = Form.useForm<KarstAnalysisSettings>();
  const [saving, setSaving] = useState(false);

  useSectionFields(form, { runBy: settings.karstAnalyses.runBy });

  const save = async (values: KarstAnalysisSettings) => {
    setSaving(true);
    try {
      const { data, error } = await api.PUT('/api/v1/admin/settings/karst-analyses', {
        headers: sectionIfMatch(settings.versions?.karstAnalyses),
        body: { runBy: values.runBy },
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
      <Alert type="info" showIcon title={t('admin.messaging.karstAnalysesIntro')} style={{ marginBottom: 16 }} />
      <Form.Item name="runBy" label={t('admin.messaging.karstAnalysesRunBy')}>
        <Radio.Group
          vertical
          options={RUN_BY.map((value) => ({ value, label: t(`admin.messaging.karstAnalysesRunByOption.${value}`) }))}
        />
      </Form.Item>
      <Button type="primary" htmlType="submit" loading={saving} data-testid="admin-karst-analyses-save">
        {t('common.save')}
      </Button>
    </Form>
  );
}
