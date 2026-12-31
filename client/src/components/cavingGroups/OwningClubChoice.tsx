// SPDX-License-Identifier: AGPL-3.0-or-later
import { useId } from 'react';
import { Alert, Flex, Select, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import type { OwningClub } from './useOwningClub.ts';

interface Props {
  club: OwningClub;
  /** What will belong to the group: files uploaded here, or the trips an import creates. */
  what: 'files' | 'trips';
}

/**
 * Says which caving group what is about to arrive will belong to, or asks — shown only to somebody
 * whose right to create reaches through their groups and no further. Everybody else sees nothing.
 *
 * With one group it names it. With several it asks, and offers exactly the groups the server said
 * it would accept. Either way it says what belonging means: the group's own rules decide what its
 * members may do with it, whatever its visibility says.
 */
export default function OwningClubChoice({ club, what }: Props) {
  const { t } = useTranslation();
  const id = useId();
  if (!club.mustBind) {
    return null;
  }

  const only = club.groups.length === 1 ? club.groups[0] : null;
  return (
    <Alert
      type={club.waiting ? 'warning' : 'info'}
      showIcon
      style={{ marginBottom: 16 }}
      data-testid="owning-club"
      title={only ? t(`owningClub.only.${what}`, { group: only.name }) : t(`owningClub.several.${what}`)}
      description={
        <Flex vertical gap={8}>
          {!only && (
            <Flex gap={8} align="center" wrap>
              <label htmlFor={id}>{t('trips.owningGroup.label')}</label>
              <Select
                id={id}
                style={{ minWidth: 240, maxWidth: '100%' }}
                data-testid="owning-club-choice"
                placeholder={t('trips.owningGroup.placeholder')}
                value={club.groupId}
                onChange={club.choose}
                options={club.groups.map((group) => ({ value: group.id, label: group.name }))}
              />
            </Flex>
          )}
          <Typography.Text type="secondary">{t('owningClub.meaning')}</Typography.Text>
        </Flex>
      }
    />
  );
}
