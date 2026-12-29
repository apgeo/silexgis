// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * The words for each action the server records. The column is open-ended by design, so an action
 * this client has no words for is shown as its stored name rather than hidden.
 */
export const AUDIT_ACTION_KEYS: Record<string, string> = {
  created: 'audit.actions.created',
  updated: 'audit.actions.updated',
  deleted: 'audit.actions.deleted',
  permission_changed: 'audit.actions.permission_changed',
  notification_retried: 'audit.actions.notification_retried',
  login: 'audit.actions.login',
  two_factor_reset: 'audit.actions.two_factor_reset',
  upload_review_marked: 'audit.actions.upload_review_marked',
  external_account_linked: 'audit.actions.external_account_linked',
  exported: 'audit.actions.exported',
  storage_reclaimed: 'audit.actions.storage_reclaimed',
  children_removed: 'audit.actions.children_removed',
  account_created: 'audit.actions.account_created',
  account_registered: 'audit.actions.account_registered',
  account_invited: 'audit.actions.account_invited',
  account_locked: 'audit.actions.account_locked',
  account_unlocked: 'audit.actions.account_unlocked',
  account_deleted: 'audit.actions.account_deleted',
  username_changed: 'audit.actions.username_changed',
  password_changed: 'audit.actions.password_changed',
  password_reset: 'audit.actions.password_reset',
  invitation_accepted: 'audit.actions.invitation_accepted',
  email_changed: 'audit.actions.email_changed',
  phone_changed: 'audit.actions.phone_changed',
  two_factor_changed: 'audit.actions.two_factor_changed',
  recovery_codes_regenerated: 'audit.actions.recovery_codes_regenerated',
  external_login_linked: 'audit.actions.external_login_linked',
  external_login_unlinked: 'audit.actions.external_login_unlinked',
  webhook_endpoint_changed: 'audit.actions.webhook_endpoint_changed',
  link_webhook_allowed: 'audit.actions.link_webhook_allowed',
  pipeline_join_downloaded: 'audit.actions.pipeline_join_downloaded',
  pipeline_share_changed: 'audit.actions.pipeline_share_changed',
  pipeline_share_opened: 'audit.actions.pipeline_share_opened',
  pipeline_shares_revoked: 'audit.actions.pipeline_shares_revoked',
  survey_data_allowed: 'audit.actions.survey_data_allowed',
  survey_binding_changed: 'audit.actions.survey_binding_changed',
};
