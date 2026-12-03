// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { Card, Flex } from 'antd';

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
  return (
    <Flex
      component={main ? 'main' : 'div'}
      align="center"
      justify="center"
      style={{ minHeight: '100%', paddingInline: 16, paddingBlock: 24 }}
    >
      <Card style={{ width: 400, maxWidth: '100%' }}>{children}</Card>
    </Flex>
  );
}
