// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { Card, Flex, Segmented } from 'antd';
import { useTranslation } from 'react-i18next';
import { rememberChoice } from '../i18n/languageStorage.ts';

interface AuthCardFrameProps {
  children: ReactNode;
  /**
   * Whether the frame is the page's main landmark. The pages reached from a mailed link draw it
   * inside a layout that already has one.
   */
  main?: boolean;
}

/**
 * The centred card every signed-out account page is drawn in: sign in, the reset mail, a new
 * account, setting a password, confirming an address. One width for all of them, so going from one
 * to the next does not make the card jump, and a side margin, so on a phone the card never runs
 * into the screen edge.
 */
export default function AuthCardFrame({ children, main = true }: AuthCardFrameProps) {
  const { t, i18n } = useTranslation();
  const language = i18n.resolvedLanguage?.startsWith('ro') ? 'ro' : 'en';
  return (
    <Flex
      component={main ? 'main' : 'div'}
      align="center"
      justify="center"
      style={{ minHeight: '100%', paddingInline: 16, paddingBlock: 24 }}
    >
      <Card style={{ width: 400, maxWidth: '100%' }}>
        {/* The language switch for somebody who has no account yet, or is not signed in: the
            choice is kept in this browser only, since there is no account to store it against,
            and the signed-in switch adopts it rather than overwriting it. Each option is written
            in its own language, for the reader who cannot read the one the page opened in. */}
        <Flex justify="end" style={{ marginBottom: 8 }}>
          <Segmented
            size="small"
            aria-label={t('common.language')}
            data-testid="auth-language"
            value={language}
            options={[
              { value: 'en', label: <span lang="en">EN</span> },
              { value: 'ro', label: <span lang="ro">RO</span> },
            ]}
            onChange={(value) => {
              void i18n.changeLanguage(value);
              rememberChoice(value);
            }}
          />
        </Flex>
        {children}
      </Card>
    </Flex>
  );
}
