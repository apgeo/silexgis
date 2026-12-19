// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMemo, useState } from 'react';
import { Alert, App, Form, InputNumber } from 'antd';
import { useTranslation } from 'react-i18next';
import Button from '../../components/Button.tsx';
import { api } from '../../api/client.ts';
import type { AdminSettings, RepositoryBuildLimits } from '../../api/hooks.ts';
import { useSectionFields } from './useSectionFields.ts';
import { isSettingsConflict, sectionIfMatch, settingsSaveProblem } from './settingsProblems.ts';

const GIB = 1024 * 1024 * 1024;

/** The form's own shape: the two space limits are typed in gigabytes, the server keeps bytes. */
interface LimitFields {
  keepRuns: number;
  keepNewestRuns: number;
  projectStoreMaxGb: number;
  storeMaxGb: number;
}

/** Bytes as the gigabytes a field shows, to two decimals; 0 stays 0, which means no limit. */
function bytesToGb(bytes: number): number {
  return Math.round((bytes / GIB) * 100) / 100;
}

/** Gigabytes typed into a field as the whole bytes the server stores. */
function gbToBytes(gb: number): number {
  return Math.round(gb * GIB);
}

/**
 * How much room the builds of linked Therion repositories may take on the server.
 *
 * How many builds each repository keeps, how many of its newest are never deleted to make room,
 * and two space limits — one per repository, one for all of them — past which the oldest builds
 * are deleted before a new one starts, or the new one is refused when only the newest are left.
 * A limit of 0 means none. The installation's deployment sets the starting values; what is saved
 * here replaces them, and the whole section is sent on save because the server replaces it whole.
 */
export default function RepositoryBuildLimitsForm({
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
  const [form] = Form.useForm<LimitFields>();
  const [saving, setSaving] = useState(false);

  const stored = settings.repositoryBuildLimits;
  const fields = useMemo<LimitFields>(
    () => ({
      keepRuns: stored.keepRuns,
      keepNewestRuns: stored.keepNewestRuns,
      projectStoreMaxGb: bytesToGb(stored.projectStoreMaxBytes),
      storeMaxGb: bytesToGb(stored.storeMaxBytes),
    }),
    [stored],
  );
  useSectionFields(form, fields);

  const save = async (values: LimitFields) => {
    setSaving(true);
    try {
      const body: RepositoryBuildLimits = {
        keepRuns: values.keepRuns,
        keepNewestRuns: values.keepNewestRuns,
        projectStoreMaxBytes: gbToBytes(values.projectStoreMaxGb),
        storeMaxBytes: gbToBytes(values.storeMaxGb),
      };
      const { data, error } = await api.PUT('/api/v1/admin/settings/repository-build-limits', {
        headers: sectionIfMatch(settings.versions?.repositoryBuildLimits),
        body,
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
      <Alert type="info" showIcon title={t('admin.messaging.buildLimitsIntro')} style={{ marginBottom: 16 }} />
      <Form.Item
        name="keepRuns"
        label={t('admin.messaging.buildLimitsKeepRuns')}
        extra={t('admin.messaging.buildLimitsKeepRunsHint')}
        rules={[{ required: true }]}
      >
        <InputNumber min={1} max={1000} precision={0} data-testid="admin-build-limits-keep-runs" />
      </Form.Item>
      <Form.Item
        name="keepNewestRuns"
        label={t('admin.messaging.buildLimitsKeepNewest')}
        extra={t('admin.messaging.buildLimitsKeepNewestHint')}
        rules={[{ required: true }]}
      >
        <InputNumber min={1} max={20} precision={0} data-testid="admin-build-limits-keep-newest" />
      </Form.Item>
      <Form.Item
        name="projectStoreMaxGb"
        label={t('admin.messaging.buildLimitsProjectMax')}
        extra={t('admin.messaging.buildLimitsProjectMaxHint')}
        rules={[{ required: true }]}
      >
        <InputNumber min={0} max={102400} step={1} precision={2} suffix="GB" style={{ width: 200 }} data-testid="admin-build-limits-project-max" />
      </Form.Item>
      <Form.Item
        name="storeMaxGb"
        label={t('admin.messaging.buildLimitsStoreMax')}
        extra={t('admin.messaging.buildLimitsStoreMaxHint')}
        rules={[{ required: true }]}
      >
        <InputNumber min={0} max={102400} step={1} precision={2} suffix="GB" style={{ width: 200 }} data-testid="admin-build-limits-store-max" />
      </Form.Item>
      <Button type="primary" htmlType="submit" loading={saving} data-testid="admin-build-limits-save">
        {t('common.save')}
      </Button>
    </Form>
  );
}
