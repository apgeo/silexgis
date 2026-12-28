// SPDX-License-Identifier: AGPL-3.0-or-later
import { Alert } from 'antd';
import { useTranslation } from 'react-i18next';
import { useCapabilities, useSamplePasswords } from '../../api/hooks.ts';

/**
 * Says that this installation still uses a password published in the sample settings file: the
 * database's, or a full administrator's. Shown to full administrators alone, who are the only
 * ones the server tells, and not closable, because it stays true until the password is changed.
 */
export default function SamplePasswordsWarning() {
  const { t } = useTranslation();
  const { data: capabilities } = useCapabilities();
  const { data: found } = useSamplePasswords(capabilities?.isFullAdmin === true);

  if (!found || (!found.database && found.administrators.length === 0)) {
    return null;
  }

  return (
    <Alert
      type="error"
      showIcon
      data-testid="sample-passwords-warning"
      title={t('admin.samplePasswords.title')}
      description={
        <>
          {found.administrators.length > 0 && (
            <div>{t('admin.samplePasswords.administrators', { names: found.administrators.join(', ') })}</div>
          )}
          {found.database && <div>{t('admin.samplePasswords.database')}</div>}
        </>
      }
    />
  );
}
