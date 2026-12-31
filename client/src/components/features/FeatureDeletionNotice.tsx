// SPDX-License-Identifier: AGPL-3.0-or-later
import { useTranslation } from 'react-i18next';
import { useFeatureConfig } from '../../api/hooks.ts';
import { formatDays } from '../trips/tripRestoreWindow.ts';

/**
 * What a confirmation says a delete of a cave, an entrance or a surface feature leaves
 * recoverable, followed, where the installation removes such things after a while, by after how
 * long. Without a window, or until the server has said, the sentence stands alone.
 */
export default function FeatureDeletionNotice({ children }: { children: string }) {
  const { t, i18n } = useTranslation();
  const { data: config } = useFeatureConfig();
  const days = config?.deletedRetentionDays;
  return (
    <>
      {children}
      {typeof days === 'number' && (
        <> {t('features.deleted.removedAfter', { period: formatDays(days, i18n.resolvedLanguage) })}</>
      )}
    </>
  );
}
