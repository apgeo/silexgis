// SPDX-License-Identifier: AGPL-3.0-or-later
import i18n from '../../../i18n';

type Translate = (key: string, options?: Record<string, unknown>) => string;

const HTTP_PREFIX = 'pipeline_webhook.http_';

/**
 * Why a delivery ended as it did, or why an address paused itself, in words: a code the server
 * declares has its sentence; an answer's status is said as the status; anything else as its code.
 */
export function webhookReasonText(code: string, t: Translate): string {
  if (code.startsWith(HTTP_PREFIX)) {
    return t('admin.pipelines.webhooks.reasons.http', { status: code.slice(HTTP_PREFIX.length) });
  }
  const key = `admin.pipelines.webhooks.reasons.${code.slice(code.indexOf('.') + 1)}`;
  return i18n.exists(key) ? t(key) : code;
}
