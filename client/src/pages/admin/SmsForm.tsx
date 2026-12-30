// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import {
  App,
  Alert,
  Card,
  Flex,
  Form,
  Input,
  InputNumber,
  Select,
  Switch,
} from 'antd';
import Button from '../../components/Button.tsx';
import { useTranslation } from 'react-i18next';
import { api } from '../../api/client.ts';
import { type SmsSettingsWrite } from '../../api/hooks.ts';
import { useSectionFields } from './useSectionFields.ts';
import { isSettingsConflict, sectionIfMatch, settingsSaveProblem, testSendProblem } from './settingsProblems.ts';
import { headersFromText } from './smsHeaders.ts';
import { type SectionProps, SECRET_KEPT, SaveNotices, StatusBanner, UnreadableSecrets } from './settingsSection.tsx';

type SmsFields = Omit<SmsSettingsWrite, 'headers'> & { authHeader?: string; headersText?: string };

export default function SmsForm({ settings, onSaved, onStale }: SectionProps) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const [form] = Form.useForm<SmsFields>();
  const [saving, setSaving] = useState(false);
  // Notes the last accepted save came back with (a stored secret dropped because its server
  // moved). Kept on screen until the next save rather than flashed, because each asks the
  // administrator to do something.
  const [notices, setNotices] = useState<string[]>([]);
  const [testing, setTesting] = useState(false);
  const [testTo, setTestTo] = useState('');

  const unreadable = (settings.unreadableSecrets ?? []).filter((secret) => secret.startsWith('sms.'));
  const fieldNames: Record<string, string> = {
    'sms.url': t('admin.messaging.smsUrl'),
    'sms.bodyTemplate': t('admin.messaging.smsBody'),
    'sms.authHeader': t('admin.messaging.smsAuthHeader'),
    'sms.headers': t('admin.messaging.smsHeaders'),
  };
  const again = (secret: string) => (unreadable.includes(secret) ? t('admin.messaging.secretEnterAgain') : undefined);
  const headerNames = settings.sms.headerNames ?? [];

  useSectionFields(form, settings.sms, 'authHeader');

  const save = async ({ headersText, ...values }: SmsFields) => {
    setSaving(true);
    try {
      const { data, error } = await api.PUT('/api/v1/admin/settings/sms', {
        headers: sectionIfMatch(settings.versions?.sms),
        body: {
          ...values,
          // Like the authorisation header, the stored ones are never sent here, so an empty field
          // means "leave them alone".
          headers: headersFromText(headersText) ?? null,
          authHeader: !values.authHeader || values.authHeader === SECRET_KEPT ? null : values.authHeader,
        },
      });
      if (error !== undefined || !data) {
        message.error(settingsSaveProblem(error, t));
        if (isSettingsConflict(error)) {
          onStale?.();
        }
        return;
      }
      onSaved(data);
      form.setFieldsValue({ authHeader: undefined, headersText: undefined });
      setNotices(data.notices ?? []);
      message.success(t('common.saved'));
    } catch {
      // The request never reached the server (a dropped connection): said, not left unhandled.
      message.error(t('common.saveFailed'));
    } finally {
      setSaving(false);
    }
  };

  const sendTest = async () => {
    setTesting(true);
    try {
      const { data, error } = await api.POST('/api/v1/admin/settings/sms/test', {
        body: { recipient: testTo },
      });
      if (error !== undefined || !data) {
        message.error(testSendProblem(error, t));
        return;
      }
      if (data.sent) {
        message.success(t('admin.messaging.testSent'));
      } else {
        message.error(t('admin.messaging.testFailed', { error: data.error ?? '' }));
      }
    } catch {
      // The request never reached the server: said, not left as an unhandled rejection.
      message.error(t('admin.messaging.testRequestFailed'));
    } finally {
      setTesting(false);
    }
  };

  return (
    <Flex vertical gap={16}>
      <SaveNotices codes={notices} />
      {unreadable.length > 0 ? (
        <UnreadableSecrets names={unreadable.map((secret) => fieldNames[secret] ?? secret)} />
      ) : (
        <StatusBanner
          configured={settings.smsConfigured}
          okText={t('admin.messaging.smsWorking')}
          offText={t('admin.messaging.smsInactive')}
        />
      )}
      <Alert type="info" showIcon title={t('admin.messaging.smsIntro')} />

      <Form form={form} layout="vertical" onFinish={save} requiredMark={false} style={{ maxWidth: 640 }}>
        <Form.Item name="enabled" label={t('admin.messaging.enabled')} valuePropName="checked">
          <Switch />
        </Form.Item>
        <Form.Item
          name="url"
          label={t('admin.messaging.smsUrl')}
          extra={again('sms.url') ?? t('admin.messaging.smsUrlHint')}
        >
          <Input placeholder="https://gateway.example.org/send" />
        </Form.Item>
        <Form.Item name="method" label={t('admin.messaging.smsMethod')}>
          <Select
            options={[
              { value: 'POST', label: 'POST' },
              { value: 'GET', label: 'GET' },
              { value: 'PUT', label: 'PUT' },
            ]}
          />
        </Form.Item>
        <Form.Item name="contentType" label={t('admin.messaging.smsContentType')}>
          <Select
            options={[
              { value: 'application/x-www-form-urlencoded', label: 'application/x-www-form-urlencoded' },
              { value: 'application/json', label: 'application/json' },
            ]}
          />
        </Form.Item>
        <Form.Item name="bodyTemplate" label={t('admin.messaging.smsBody')} extra={again('sms.bodyTemplate') ?? t('admin.messaging.smsBodyHint')}>
          <Input.TextArea rows={4} spellCheck={false} />
        </Form.Item>
        <Form.Item
          name="authHeader"
          label={t('admin.messaging.smsAuthHeader')}
          extra={
            again('sms.authHeader')
            ?? (settings.sms.hasAuthHeader ? t('admin.messaging.secretStored') : t('admin.messaging.smsAuthHint'))
          }
        >
          <Input.Password
            autoComplete="new-password"
            placeholder={settings.sms.hasAuthHeader ? SECRET_KEPT : 'Basic …'}
          />
        </Form.Item>
        <Form.Item
          name="headersText"
          label={t('admin.messaging.smsHeaders')}
          rules={[
            {
              validator: (_, value?: string) =>
                headersFromText(value) === undefined
                  ? Promise.reject(new Error(t('admin.messaging.smsHeadersInvalid')))
                  : Promise.resolve(),
            },
          ]}
          extra={
            again('sms.headers')
            ?? (headerNames.length > 0
              ? t('admin.messaging.smsHeadersStored', { names: headerNames.join(', ') })
              : t('admin.messaging.smsHeadersHint'))
          }
        >
          <Input.TextArea rows={2} spellCheck={false} autoComplete="off" placeholder="X-Api-Key: …" />
        </Form.Item>
        <Form.Item name="from" label={t('admin.messaging.smsFrom')}>
          <Input placeholder="+40712345678" />
        </Form.Item>
        <Form.Item name="timeoutSeconds" label={t('admin.messaging.timeout')}>
          <InputNumber min={1} max={120} />
        </Form.Item>
        <Button type="primary" htmlType="submit" loading={saving}>
          {t('common.save')}
        </Button>
      </Form>

      <Card size="small" title={t('admin.messaging.testTitle')}>
        <Flex gap={8} wrap>
          <Input
            style={{ width: 260 }}
            aria-label={t('admin.messaging.testRecipient')}
            placeholder="+40712345678"
            value={testTo}
            onChange={(e) => setTestTo(e.target.value)}
          />
          <Button loading={testing} disabled={!settings.smsConfigured || !testTo} onClick={() => void sendTest()}>
            {t('admin.messaging.sendTest')}
          </Button>
        </Flex>
      </Card>
    </Flex>
  );
}
