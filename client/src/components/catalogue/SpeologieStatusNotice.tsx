// SPDX-License-Identifier: AGPL-3.0-or-later
import { Alert, Flex, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import ReadFailedAlert from '../ReadFailedAlert.tsx';
import { useIsFullAdmin } from '../reslinks/permissions.ts';

/**
 * Why the catalogue screens cannot ask the catalogue anything, when they cannot: the installation
 * has no key for it, or whether it has one could not be read. Without this a screen waits on reads
 * that are never sent — a search button that stays off, an import that spins — and says nothing.
 */
export default function SpeologieStatusNotice({
  status,
}: {
  status: { data?: { configured: boolean }; isError: boolean; error: unknown; refetch: () => unknown };
}) {
  const { t } = useTranslation();
  const fullAdmin = useIsFullAdmin();
  if (status.data && !status.data.configured) {
    // Who can do something about it is told how; everybody else is told whom to ask. The key is
    // a setting of the server, not of any screen here, so even an administrator is sent there.
    return (
      <Alert
        type="warning"
        showIcon
        title={t('speologie.notConfigured.title')}
        description={
          <Flex vertical gap={4}>
            <span>{t('speologie.notConfigured.body')}</span>
            <Typography.Text type="secondary">
              {fullAdmin ? t('speologie.notConfigured.adminHow') : t('speologie.notConfigured.askAdmin')}
            </Typography.Text>
          </Flex>
        }
        data-testid="speologie-not-configured"
      />
    );
  }
  return (
    <ReadFailedAlert
      isError={status.isError && status.data === undefined}
      error={status.error}
      held={false}
      onRetry={status.refetch}
      title={t('speologie.statusLoadFailed')}
      testId="speologie-status-failed"
      style={{ marginBottom: 0 }}
    />
  );
}
