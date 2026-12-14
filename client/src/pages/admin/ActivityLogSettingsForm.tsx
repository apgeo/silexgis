// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Alert, App, Col, Form, InputNumber, Radio, Row, Space, Switch, Tag, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import Button from '../../components/Button.tsx';
import { api } from '../../api/client.ts';
import type { ActivityLogProfile, ActivityLogSettings } from '../../api/hooks.ts';
import { useSectionFields } from './useSectionFields.ts';
import { isSettingsConflict, sectionIfMatch, settingsSaveProblem } from './settingsProblems.ts';
import { type SectionProps } from './settingsSection.tsx';

type SwitchName = keyof {
  [K in keyof ActivityLogSettings as ActivityLogSettings[K] extends boolean ? K : never]: true;
};
type KeepName = keyof {
  [K in keyof ActivityLogSettings as K extends `keep${string}Days` ? K : never]: true;
};

const PROFILES: { value: ActivityLogProfile; label: string; hint: string }[] = [
  { value: 'off', label: 'activityLog.settings.profiles.off', hint: 'activityLog.settings.profiles.offHint' },
  { value: 'basic', label: 'activityLog.settings.profiles.basic', hint: 'activityLog.settings.profiles.basicHint' },
  { value: 'standard', label: 'activityLog.settings.profiles.standard', hint: 'activityLog.settings.profiles.standardHint' },
  { value: 'full', label: 'activityLog.settings.profiles.full', hint: 'activityLog.settings.profiles.fullHint' },
  { value: 'custom', label: 'activityLog.settings.profiles.custom', hint: 'activityLog.settings.profiles.customHint' },
];

/** What a custom profile is made of: the kinds of act, then what is kept with each. */
const RECORDED: { name: SwitchName; label: string; hint: string; later?: boolean }[] = [
  { name: 'signIns', label: 'activityLog.settings.signIns', hint: 'activityLog.settings.signInsHint' },
  { name: 'changingActions', label: 'activityLog.settings.changingActions', hint: 'activityLog.settings.changingActionsHint' },
  { name: 'exports', label: 'activityLog.settings.exports', hint: 'activityLog.settings.exportsHint' },
  { name: 'refusedAttempts', label: 'activityLog.settings.refusedAttempts', hint: 'activityLog.settings.refusedAttemptsHint' },
  { name: 'sensitiveReads', label: 'activityLog.settings.sensitiveReads', hint: 'activityLog.settings.sensitiveReadsHint' },
  { name: 'pagesOpened', label: 'activityLog.settings.pagesOpened', hint: 'activityLog.settings.pagesOpenedHint' },
  { name: 'browserErrors', label: 'activityLog.settings.browserErrors', hint: 'activityLog.settings.browserErrorsHint' },
  { name: 'anonymousVisits', label: 'activityLog.settings.anonymousVisits', hint: 'activityLog.settings.anonymousVisitsHint' },
  { name: 'backgroundJobs', label: 'activityLog.settings.backgroundJobs', hint: 'activityLog.settings.backgroundJobsHint', later: true },
  { name: 'searchWords', label: 'activityLog.settings.searchWords', hint: 'activityLog.settings.searchWordsHint', later: true },
];

const KEPT_WITH: { name: SwitchName; label: string; hint: string }[] = [
  { name: 'networkAddress', label: 'activityLog.settings.networkAddress', hint: 'activityLog.settings.networkAddressHint' },
  { name: 'browserDetails', label: 'activityLog.settings.browserDetails', hint: 'activityLog.settings.browserDetailsHint' },
  { name: 'appVersion', label: 'activityLog.settings.appVersion', hint: 'activityLog.settings.appVersionHint' },
];

const KEEP: { name: KeepName; label: string }[] = [
  { name: 'keepSignInsDays', label: 'activityLog.settings.keepSignInsDays' },
  { name: 'keepActionsDays', label: 'activityLog.settings.keepActionsDays' },
  { name: 'keepExportsDays', label: 'activityLog.settings.keepExportsDays' },
  { name: 'keepJobsDays', label: 'activityLog.settings.keepJobsDays' },
  { name: 'keepErrorsDays', label: 'activityLog.settings.keepErrorsDays' },
  { name: 'keepPagesDays', label: 'activityLog.settings.keepPagesDays' },
  { name: 'keepVisitsDays', label: 'activityLog.settings.keepVisitsDays' },
];

/**
 * What the installation's activity log records and how long it keeps it. A named profile is a
 * fixed set of switches the server owns; "custom" opens the switches one by one, starting from
 * whatever was last saved.
 */
export default function ActivityLogSettingsForm({ settings, onSaved, onStale }: SectionProps) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const [form] = Form.useForm<ActivityLogSettings>();
  const [saving, setSaving] = useState(false);
  const profile = Form.useWatch('profile', form) ?? settings.activityLog.profile;

  useSectionFields(form, settings.activityLog);

  const save = async (values: ActivityLogSettings) => {
    setSaving(true);
    try {
      const { data, error } = await api.PUT('/api/v1/admin/settings/activity-log', {
        headers: sectionIfMatch(settings.versions?.activityLog),
        // Every switch is sent, shown or not: a named profile's are replaced by the server.
        body: { ...settings.activityLog, ...values },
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

  const switchItem = (item: { name: SwitchName; label: string; hint: string; later?: boolean }) => (
    <Form.Item
      key={item.name}
      name={item.name}
      valuePropName="checked"
      label={
        <Space size={4}>
          {t(item.label)}
          {item.later && <Tag>{t('activityLog.settings.later')}</Tag>}
        </Space>
      }
      extra={t(item.hint)}
      style={{ marginBottom: 12 }}
    >
      <Switch disabled={item.later} data-testid={`activity-switch-${item.name}`} />
    </Form.Item>
  );

  return (
    <Form form={form} layout="vertical" onFinish={save} requiredMark={false} style={{ maxWidth: 760 }}>
      <Alert
        type="info"
        showIcon
        title={t('activityLog.settings.intro')}
        description={<Link to="/admin/activity">{t('activityLog.settings.openLog')}</Link>}
        style={{ marginBottom: 16 }}
      />
      <Form.Item name="profile" label={t('activityLog.settings.profile')}>
        <Radio.Group data-testid="activity-profile">
          <Space orientation="vertical">
            {PROFILES.map((p) => (
              <Radio key={p.value} value={p.value}>
                <Typography.Text strong>{t(p.label)}</Typography.Text>
                <br />
                <Typography.Text type="secondary">{t(p.hint)}</Typography.Text>
              </Radio>
            ))}
          </Space>
        </Radio.Group>
      </Form.Item>

      {/* The switches stay mounted under a named profile, so the custom choice starts from them. */}
      <div hidden={profile !== 'custom'} data-testid="activity-switches">
        <Typography.Title level={5}>{t('activityLog.settings.recorded')}</Typography.Title>
        {RECORDED.map(switchItem)}
        <Typography.Title level={5}>{t('activityLog.settings.keptWith')}</Typography.Title>
        {KEPT_WITH.map(switchItem)}
      </div>

      <Typography.Title level={5}>{t('activityLog.settings.keepFor')}</Typography.Title>
      <Typography.Paragraph type="secondary">{t('activityLog.settings.keepForHint')}</Typography.Paragraph>
      <Row gutter={16}>
        {KEEP.map((item) => (
          <Col key={item.name} xs={24} sm={12} md={8}>
            <Form.Item name={item.name} label={t(item.label)} rules={[{ required: true }]}>
              <InputNumber min={1} max={3650} step={30} style={{ width: '100%' }} />
            </Form.Item>
          </Col>
        ))}
      </Row>

      <Button type="primary" htmlType="submit" loading={saving} data-testid="activity-settings-save">
        {t('common.save')}
      </Button>
    </Form>
  );
}
