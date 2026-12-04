// SPDX-License-Identifier: AGPL-3.0-or-later
import { Card, Flex, Select, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { useLanguageChoice } from '../../i18n/languageChoice.ts';

/**
 * The language the application speaks to this account. Under Account rather than among the
 * appearance switches, because it is not a matter of looks: it is stored on the account and is
 * the language every message the account is sent is written in.
 */
export default function LanguageRegionCard() {
  const { t } = useTranslation();
  const { language, choose } = useLanguageChoice();

  return (
    <Card size="small" title={t('settings.account.languageRegion')} data-testid="settings-language-region">
      <Flex vertical gap={12}>
        <Typography.Text type="secondary">{t('settings.account.languageRegionHint')}</Typography.Text>
        <Flex gap={12} align="center" wrap>
          <Typography.Text style={{ minWidth: 160 }}>{t('common.language')}</Typography.Text>
          <Select
            style={{ width: 200 }}
            value={language}
            onChange={choose}
            aria-label={t('common.language')}
            options={[
              { value: 'en', label: 'English' },
              { value: 'ro', label: 'Română' },
            ]}
          />
        </Flex>
      </Flex>
    </Card>
  );
}
