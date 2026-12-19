// SPDX-License-Identifier: AGPL-3.0-or-later
import { usePipelineStatus } from '../../api/hooks.ts';

/**
 * Whether the templates page — and its entry in the settings menu — is shown: wherever the
 * installation builds repositories at all, to everybody signed in. Reading a template needs no right
 * beyond a session, since a template holds a form and a skeleton of settings and no survey; the
 * page's writing controls follow the caller's own rights over templates, each asked where it is
 * drawn.
 *
 * One home for the rule, so the menu and the page cannot disagree.
 */
export function usePipelineTemplatesShown(): boolean {
  const { data: status } = usePipelineStatus();
  return status?.enabled === true;
}
