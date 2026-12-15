// SPDX-License-Identifier: AGPL-3.0-or-later
import { Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import type { ActivityNotice } from '../auth/useAuthConfig.ts';

/** How each thing the activity log may keep beyond its Basic profile is named to somebody about to sign in. */
const KEPT_KEYS: Record<string, string> = {
  pagesOpened: 'auth.activityNotice.kept.pagesOpened',
  browserErrors: 'auth.activityNotice.kept.browserErrors',
  sensitiveReads: 'auth.activityNotice.kept.sensitiveReads',
  anonymousVisits: 'auth.activityNotice.kept.anonymousVisits',
  searchWords: 'auth.activityNotice.kept.searchWords',
  networkAddress: 'auth.activityNotice.kept.networkAddress',
  browserDetails: 'auth.activityNotice.kept.browserDetails',
};

/**
 * The sign-in page's word on the activity log, shown only when the installation keeps more about
 * people than sign-ins, changes, exports and refusals: what more, and for how long. A name the page
 * does not know is left out rather than shown raw.
 */
export default function ActivityNoticeLine({ notice }: { notice: ActivityNotice }) {
  const { t, i18n } = useTranslation();
  const kept = notice.kept.filter((name) => name in KEPT_KEYS).map((name) => t(KEPT_KEYS[name]));
  const list = new Intl.ListFormat(i18n.resolvedLanguage, { type: 'conjunction' }).format(kept);
  return (
    <Typography.Paragraph type="secondary" style={{ marginTop: 16, marginBottom: 0, fontSize: 12 }} data-testid="activity-notice">
      {t('auth.activityNotice.text', { kept: list, days: notice.keepDays })}
    </Typography.Paragraph>
  );
}
