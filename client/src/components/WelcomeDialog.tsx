// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Flex, Modal, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router-dom';
import { useCapabilities, useMe } from '../api/hooks.ts';
import Button from './Button.tsx';
import { rememberWelcome, welcomeSeen } from './welcomeSeen.ts';

/** An account this young is new enough to be greeted; an older one has found its way already. */
const NEW_FOR_DAYS = 14;
const DAY_MS = 24 * 60 * 60 * 1000;

interface Props {
  /** The clock the account's age is read against; the tests pin it. */
  now?: Date;
}

/**
 * The first thing a new account is told. A self-registered account otherwise lands in the full map
 * with no word about where it stands: that it sees only what is shared with every account until a
 * club takes it in, and that its address is not yet confirmed. Shown once in this browser, and only
 * in the account's first days, so nobody who has been here a while is greeted.
 */
export default function WelcomeDialog({ now }: Props) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { data: me } = useMe();
  const { data: capabilities } = useCapabilities();
  const [closed, setClosed] = useState(false);

  const isNew =
    me !== undefined &&
    (now ?? new Date()).getTime() - new Date(me.createdAt).getTime() < NEW_FOR_DAYS * DAY_MS;
  // An administrator — the installation's first account among them — already sees everything, so
  // nothing here would be true of them. Until the rights are known nothing is said, rather than
  // the wrong thing; a read that failed simply greets on a later visit.
  // The caller's own caving groups are the ones a create of theirs may be bound to: an account an
  // administrator placed in a group is told so, not sent to ask for a place it already has.
  const inCavingGroup = Object.values(capabilities?.createInCavingGroups ?? {}).some((groups) => groups.length > 0);
  const open = !closed && isNew && capabilities !== undefined && !capabilities.isFullAdmin && !welcomeSeen();

  const close = () => {
    rememberWelcome();
    setClosed(true);
  };
  const go = (to: string) => {
    close();
    navigate(to);
  };

  return (
    <Modal
      open={open}
      title={t('welcome.title')}
      onCancel={close}
      footer={
        <Flex gap={8} wrap justify="end">
          <Button onClick={() => go('/caves')}>{t('welcome.toCaves')}</Button>
          <Button onClick={() => go('/dashboard')}>{t('welcome.toDashboard')}</Button>
          <Button onClick={() => go('/settings/profile')}>{t('welcome.toSettings')}</Button>
          <Button type="primary" onClick={close}>
            {t('welcome.close')}
          </Button>
        </Flex>
      }
      data-testid="welcome-dialog"
    >
      <Flex vertical gap={8}>
        {inCavingGroup ? (
          <Typography.Paragraph style={{ marginBottom: 0 }}>{t('welcome.inGroup')}</Typography.Paragraph>
        ) : (
          <>
            <Typography.Paragraph style={{ marginBottom: 0 }}>{t('welcome.seeNow')}</Typography.Paragraph>
            <Typography.Paragraph style={{ marginBottom: 0 }}>{t('welcome.joinGroup')}</Typography.Paragraph>
          </>
        )}
        {me && !me.emailConfirmed && (
          <Typography.Paragraph style={{ marginBottom: 0 }}>
            {t('welcome.confirmEmail', { email: me.email })}
          </Typography.Paragraph>
        )}
      </Flex>
    </Modal>
  );
}
