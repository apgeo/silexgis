// SPDX-License-Identifier: AGPL-3.0-or-later
import { Alert } from 'antd';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router-dom';
import { holdsInvertedWindow } from './tripListFilter.ts';

/**
 * Says that the address named days the wrong way round, and that the trips shown are therefore not
 * narrowed by days at all. It goes with the address: the first change to the filter writes one
 * without them.
 */
export default function DroppedWindowNotice() {
  const { t } = useTranslation();
  const [params] = useSearchParams();
  return holdsInvertedWindow(params) ? (
    <Alert
      type="warning"
      showIcon
      style={{ marginBottom: 12 }}
      data-testid="trip-window-dropped"
      title={t('trips.filters.windowDropped')}
    />
  ) : null;
}
