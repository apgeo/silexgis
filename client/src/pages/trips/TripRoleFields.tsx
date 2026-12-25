// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { PlusOutlined } from '@ant-design/icons';
import { Card, Dropdown, Flex, Typography } from 'antd';
import Button from '../../components/Button.tsx';
import ReadFailedAlert from '../../components/ReadFailedAlert.tsx';
import { useTranslation } from 'react-i18next';
import { useResLinksForTarget } from '../../api/hooks.ts';
import RoleField from '../../components/reslinks/RoleField.tsx';
import { TRIP_ROLE_CODES, tripRoleLabelKey } from '../../components/reslinks/relations.ts';

/**
 * The two roles a trip report is expected to state, so their fields stand whether or not
 * anything is recorded in them yet. Every other role appears once it holds something —
 * ten empty boxes is the difference between a report written and a report not written.
 */
const ALWAYS_PRESENT: readonly string[] = ['trip-work-area', 'trip-objective'];

/**
 * How many role links are read. A role is normally one link, and stays one in practice because a
 * second author amends the existing link rather than opening a rival one — but nothing forces
 * that, so the bound is generous and the section says so when the server counted more.
 */
const MAX_ROWS = 200;

/**
 * What this trip did, as one labelled field per role.
 *
 * Every field is a filtered view of the same links list — nothing here is a store of its
 * own — so a role is whatever links carry its relation, merged, and a link recorded from
 * anywhere else shows up in its field without being told to.
 *
 * The fields are written through the link routes rather than through the trip, which is
 * why they live on the page and not in the trip form: the form submits one trip write, and
 * a trip has to exist before anything can link to it. It is the same split the tags and the
 * attachments on this page already follow.
 */
export default function TripRoleFields({
  tripId,
  tripTitle,
  canEdit,
  readOnly,
}: {
  tripId: string;
  tripTitle?: string | null;
  canEdit: boolean;
  /** The report's read-out: plain chips, nothing to remove or write in place. */
  readOnly?: boolean;
}) {
  const { t } = useTranslation();
  const [revealed, setRevealed] = useState<readonly string[]>([]);

  // One read of every role link answers for all the fields: which roles hold something, and what.
  const { data, isError, error, refetch } = useResLinksForTarget('tripLog', tripId, {
    relation: [...TRIP_ROLE_CODES],
    pageSize: MAX_ROWS,
  });
  const links = data?.items ?? [];
  const total = data?.totalItems ?? 0;
  const linksOf = (code: string) => links.filter((link) => link.relationType?.code === code);

  // The always-present two and anything revealed are invitations to write, so they stand
  // only for somebody who can accept the invitation; a reader sees the roles that hold
  // something, and a trip that recorded none of them shows no section at all.
  const shown = TRIP_ROLE_CODES.filter(
    (code) =>
      linksOf(code).length > 0 ||
      (canEdit && (ALWAYS_PRESENT.includes(code) || revealed.includes(code))),
  );
  const hidden = TRIP_ROLE_CODES.filter((code) => !shown.includes(code));

  // A failed read hides nothing: the roles it would have found are said to be unread, not absent.
  const readFailed = isError && data === undefined;
  if (shown.length === 0 && !readFailed) {
    return null;
  }

  return (
    <Card size="small" title={t('trips.rolesTitle')} style={{ marginTop: 16 }}>
      <Flex vertical gap={8}>
        <ReadFailedAlert
          isError={readFailed}
          error={error}
          held={false}
          onRetry={refetch}
          title={t('trips.rolesLoadFailed')}
          testId="trip-roles-load-failed"
          style={{ marginBottom: 0 }}
        />
        {shown.map((code) => (
          <RoleField
            key={code}
            entityType="tripLog"
            entityId={tripId}
            entityTitle={tripTitle}
            relationCode={code}
            links={linksOf(code)}
            label={t(tripRoleLabelKey(code))}
            canAdd={canEdit}
            // Where the trip worked is a passage or a sector, and those names repeat
            // across the installation — a "Galeria Mare" in every second cave — so this
            // is the one field where the name alone does not say which one. The path is
            // derived from the hierarchy at read time, never recorded on the link: a
            // stored path is one that lies the first time a passage is re-parented.
            showPath={code === 'trip-work-area'}
            // A lead is a continuation somebody will come back for, and what was left is
            // the whole of what the field says — a cave's name alone would not tell the
            // next party where to go. The other roles name a thing and mean it.
            showNotes={code === 'trip-lead'}
            readOnly={readOnly}
          />
        ))}
        {/* Said once for the section, because the read is one: which role the rest belong to is not
            known, and a role that looks empty may be among them. Counts links, not chips. */}
        {total > links.length && (
          <Typography.Text type="secondary">
            {t('trips.roleShowingFirst', { count: links.length, total })}
          </Typography.Text>
        )}
        {canEdit && hidden.length > 0 && (
          <Dropdown
            trigger={['click']}
            menu={{
              items: hidden.map((code) => ({ key: code, label: t(tripRoleLabelKey(code)) })),
              onClick: ({ key }) => setRevealed((codes) => [...codes, key]),
            }}
          >
            <Button type="link" size="small" icon={<PlusOutlined />} style={{ alignSelf: 'start' }}>
              {t('trips.roleOther')}
            </Button>
          </Dropdown>
        )}
      </Flex>
    </Card>
  );
}
