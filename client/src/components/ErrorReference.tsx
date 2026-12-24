// SPDX-License-Identifier: AGPL-3.0-or-later
import { App, Typography } from 'antd';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { referenceOfError, takeReference } from '../api/errorReference.ts';

type MessageApi = ReturnType<typeof App.useApp>['message'];

function Reference({ reference }: { reference: string }) {
  const { t } = useTranslation();
  return (
    <Typography.Text type="secondary" style={{ fontSize: 'smaller' }} data-testid="error-reference">
      {t('common.errorReference', { reference })}
    </Typography.Text>
  );
}

/** What went wrong, followed by the failed request's reference when the failure carries one. */
export function WithReference({ error, children }: { error: unknown; children: ReactNode }) {
  const reference = referenceOfError(error);
  return reference ? (
    <>
      <span>{children}</span> <Reference reference={reference} />
    </>
  ) : (
    children
  );
}

const referring = new WeakSet<MessageApi>();

/**
 * Makes every error message of the application end with the reference of the request that failed.
 *
 * Done once on the message service every screen shares, because the screens that show such a message
 * are hundreds and each words its own; none of them has to know. The words stay in an element of
 * their own, so they are still found and read whole.
 */
function referToFailures(message: MessageApi): void {
  if (referring.has(message)) {
    return;
  }
  referring.add(message);
  const show = message.error;
  message.error = (content, ...rest) => {
    const reference = takeReference();
    if (!reference) {
      return show(content, ...rest);
    }
    const withReference = (words: ReactNode) => (
      <>
        <span>{words}</span> <Reference reference={reference} />
      </>
    );
    return content !== null && typeof content === 'object' && 'content' in content
      ? show({ ...content, content: withReference(content.content) }, ...rest)
      : show(withReference(content as ReactNode), ...rest);
  };
}

/** Placed once inside the provider of the message service. */
export default function ErrorReferences({ children }: { children: ReactNode }) {
  const { message } = App.useApp();
  // Before the screens below it render, so that no message of theirs can come first.
  referToFailures(message);
  return children;
}
