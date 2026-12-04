// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { Flex, Typography, theme } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router-dom';

/**
 * A photo page seen without an account, under a slim header: whose pages these are, and a way in.
 *
 * Without the header, an album opened from a link showed a title and pictures and nothing else —
 * no word of what it came from, and nothing for a member who arrived signed out to press. The
 * name is the application's own; an installation's own name is not something an anonymous page
 * can read today. Every state of the page is framed, a link that opens nothing included, since a
 * signed-out member is exactly who needs the way in when it does.
 */
export default function PublicPageFrame({ children }: { children: ReactNode }) {
  const { t } = useTranslation();
  const { token } = theme.useToken();
  return (
    <div style={{ height: '100%', overflow: 'auto' }}>
      <Flex
        component="header"
        align="center"
        justify="space-between"
        gap={12}
        wrap
        data-testid="public-page-header"
        style={{
          padding: `${token.paddingXS}px ${token.padding}px`,
          borderBottom: `1px solid ${token.colorBorderSecondary}`,
          background: token.colorBgContainer,
        }}
      >
        <Typography.Text strong>{t('app.name')}</Typography.Text>
        <Link to="/login">{t('auth.signIn')}</Link>
      </Flex>
      <div style={{ padding: 24 }}>{children}</div>
    </div>
  );
}
